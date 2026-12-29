using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Events;
using Nankora.Booking.Orders;
using Nankora.Booking.Proofs;
using Npgsql;
using Wolverine.EntityFrameworkCore;

namespace Nankora.Booking.Studio;

public record OnboardingData(string? DisplayName, string? City, string? Slug, string? Instagram, string? Bio,
    int? MinimumAge, DraftPrices? Prices, DraftDeposit? Deposit, DraftSchedule? Schedule, DraftCare? Care,
    DraftPolicies? Policies, string? WhatsApp = null, string? OwnerName = null);

public record DraftPrices(decimal? MinimumPrice, decimal? PricePerCm2, decimal? ColorExtraPercent,
    decimal? ShadingExtraPercent, decimal? Cm2PerHour, decimal? RangePercent, Dictionary<string, decimal>? BodyParts);

public record DraftDeposit(string? PixKeyType, string? PixKey, string? PixName, string? Type, decimal? Value,
    int? DeadlineHours);

public record DraftDay(int Day, string? From, string? To);

public record DraftSchedule(List<DraftDay>? Days, string? LunchFrom, string? LunchTo, int? BreakMinutes,
    int? NoticeDays, int? ReplyDays);

public record DraftCare(string? Before, string? After, string? Warnings);

public record Faq(string? Question, string? Answer);

public record DraftPolicies(string? Reschedule, string? Cancel, string? NoShow, List<Faq>? Faq);

public record Onboarding(bool Submitted, int Step, DateTimeOffset? UpdatedAt, OnboardingData Data);

public record SaveOnboarding(int Step, OnboardingData? Data);

public record SavedAt(DateTimeOffset UpdatedAt);

public record SlugCheck(bool Available, string? Reason, IReadOnlyList<string> Suggestions);

public record SubmitOnboarding(bool Confirmed);

public record PricePreview(string BodyPart, decimal WidthCm, decimal HeightCm, decimal MinPrice, decimal MaxPrice,
    int EstimatedMinutes);

/// <summary>
/// Formulário de liberação: o rascunho aceita qualquer coisa incompleta; só o envio confere tudo, publica o
/// estúdio e libera o painel. Nada do que é digitado vai para log: há chave Pix e nome de pessoa.
/// </summary>
public static partial class OnboardingEndpoints
{
    private const int MaxDraftLength = 40_000;
    private const int MaxPhotoBytes = 5 * 1024 * 1024;

    public static void MapOnboarding(this RouteGroupBuilder studio)
    {
        var form = studio.MapGroup("/onboarding");
        form.MapGet("", GetAsync);
        form.MapPut("", PutAsync);
        form.MapGet("/slug", CheckSlugAsync);
        form.MapPost("/preview", Preview);
        form.MapPost("/submit", SubmitAsync);
        // Sem antiforgery do ASP.NET: o gateway já exige o cabeçalho X-CSRF em quem tem sessão.
        form.MapPut("/photo", PutPhotoAsync).DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(MaxPhotoBytes + 64 * 1024));
        form.MapGet("/photo", GetPhotoAsync);
        form.MapDelete("/photo", DeletePhotoAsync);
    }

    private static async Task<IResult> GetAsync(ClaimsPrincipal user, BookingDbContext db, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var draft = await db.Onboardings.AsNoTracking().SingleOrDefaultAsync(ct);
        var data = draft is null
            ? Initial(tenant)
            : JsonSerializer.Deserialize<OnboardingData>(draft.Data, JsonSerializerOptions.Web)!;
        return Results.Ok(new Onboarding(tenant.PublishedAt is not null, draft?.Step ?? 1, draft?.UpdatedAt, data));
    }

    private static async Task<IResult> PutAsync(SaveOnboarding request, ClaimsPrincipal user, BookingDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        var json = request.Data is null ? null : JsonSerializer.Serialize(request.Data, JsonSerializerOptions.Web);
        // O PostgreSQL não guarda o caractere nulo em jsonb.
        if (request.Step is < 1 or > 7 || json is null || json.Length > MaxDraftLength || json.Contains("\\u0000"))
            return Results.ValidationProblem(Error("data", "Rascunho inválido ou grande demais."));
        if (await db.Tenants.AnyAsync(t => t.Id == tenantId && t.PublishedAt != null, ct))
            return AlreadySent();

        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO studio_onboarding (tenant_id, data, step, updated_at)
            VALUES ({tenantId}, {json}::jsonb, {request.Step}, {now})
            ON CONFLICT (tenant_id) DO UPDATE SET data = excluded.data, step = excluded.step, updated_at = excluded.updated_at
            """, ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(new SavedAt(now));
    }

    /// <summary>Uma foto ou logo por estúdio, sempre no mesmo nome: a nova substitui a anterior.</summary>
    private static string PhotoKey(Guid tenantId) => $"{tenantId}/estudio/foto";

    private static async Task<IResult> PutPhotoAsync(IFormFile? photo, ClaimsPrincipal user, BookingDbContext db,
        ProofStorage storage, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();
        if (photo is null || photo.Length is 0 or > MaxPhotoBytes)
            return Results.ValidationProblem(Error("photo", "A imagem pode ter até 5 MB."));

        using var content = new MemoryStream();
        await photo.CopyToAsync(content, ct);
        // O tipo vem do conteúdo; local e aparelho saem antes de guardar.
        if (PhotoSanitizer.Clean(content.GetBuffer().AsSpan(0, (int)content.Length)) is not { } clean)
            return Results.ValidationProblem(Error("photo", "Envie uma imagem em JPG ou PNG."));
        using var stream = new MemoryStream(clean.Content);
        await storage.SaveAsync(PhotoKey(tenantId), stream, clean.ContentType, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> GetPhotoAsync(ClaimsPrincipal user, BookingDbContext db, ProofStorage storage,
        HttpContext http, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();
        if (await storage.FindAsync(PhotoKey(tenantId), ct) is not { } photo)
            return Results.NotFound();
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.CacheControl = "private, no-store";
        return Results.Stream(photo.Content, photo.ContentType);
    }

    private static async Task<IResult> DeletePhotoAsync(ClaimsPrincipal user, BookingDbContext db, ProofStorage storage,
        CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();
        await storage.DeleteAsync(PhotoKey(tenantId), ct);
        return Results.NoContent();
    }

    private static async Task<IResult> CheckSlugAsync(string? value, ClaimsPrincipal user, BookingDbContext db, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        var slug = value ?? "";
        if (!IsSlug(slug))
            return Results.Ok(new SlugCheck(false, "invalid", []));
        var reason = CreateStudio.Reserved.Contains(slug) ? "reserved"
            : await db.Tenants.AnyAsync(t => t.Slug == slug && t.Id != tenantId, ct) ? "taken"
            : null;
        if (reason != "taken")
            return Results.Ok(new SlugCheck(reason is null, reason, []));

        var candidates = new[] { $"{slug}tattoo", $"estudio{slug}", $"{slug}-ink" }.Where(IsSlug).ToList();
        var used = await db.Tenants.Where(t => candidates.Contains(t.Slug)).Select(t => t.Slug).ToListAsync(ct);
        return Results.Ok(new SlugCheck(false, reason, candidates.Except(used).Take(2).ToList()));
    }

    private static async Task<IResult> Preview(DraftPrices prices, ClaimsPrincipal user, BookingDbContext db, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is null)
            return Results.Forbid();

        var errors = new Dictionary<string, string[]>();
        if (PriceTableFrom(prices, errors) is not { } dto)
            return Results.ValidationProblem(errors);

        var part = dto.BodyPartMultipliers!.ContainsKey("antebraco") ? "antebraco" : dto.BodyPartMultipliers.Keys.Order().First();
        var table = new PriceTable
        {
            PricePerCm2 = dto.PricePerCm2, MinimumPrice = dto.MinimumPrice, ColorMultiplier = dto.ColorMultiplier,
            ShadingMultiplier = dto.ShadingMultiplier, Cm2PerHour = dto.Cm2PerHour, RangePercent = dto.RangePercent,
            BodyPartMultipliers = dto.BodyPartMultipliers
        };
        var quote = QuoteCalculator.Calculate(table, new QuoteInput(10, 15, part, false, false));
        return Results.Ok(new PricePreview(part, 10, 15, quote.MinPrice, quote.MaxPrice, quote.EstimatedMinutes));
    }

    private static async Task<IResult> SubmitAsync(SubmitOnboarding request, ClaimsPrincipal user, IDbContextOutbox<BookingDbContext> outbox,
        TimeProvider clock, ILoggerFactory loggers, CancellationToken ct)
    {
        var db = outbox.DbContext;
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();
        if (await db.Tenants.AnyAsync(t => t.Id == tenantId && t.PublishedAt != null, ct))
            return AlreadySent();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var json = await db.Onboardings.AsNoTracking().Select(d => d.Data).SingleOrDefaultAsync(ct);
        var data = json is null ? null : JsonSerializer.Deserialize<OnboardingData>(json, JsonSerializerOptions.Web);
        var errors = new Dictionary<string, string[]>();
        var prices = Validate(data, errors);
        if (!request.Confirmed)
            errors["confirmed"] = ["Confira a chave Pix e os preços antes de enviar."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var now = clock.GetUtcNow();
        var name = data!.DisplayName!.Trim();
        var bio = Clean(data.Bio);
        var city = data.City!.Trim();
        var instagram = Clean(data.Instagram)?.TrimStart('@');
        var slug = data.Slug!;
        try
        {
            // A condição evita que dois envios ao mesmo tempo publiquem duas vezes.
            var published = await db.Tenants.Where(t => t.Id == tenantId && t.PublishedAt == null)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(t => t.Slug, slug)
                    .SetProperty(t => t.DisplayName, name)
                    .SetProperty(t => t.Bio, bio)
                    .SetProperty(t => t.City, city)
                    .SetProperty(t => t.Instagram, instagram)
                    .SetProperty(t => t.MinimumAge, data.MinimumAge)
                    .SetProperty(t => t.PublishedAt, now), ct);
            if (published == 0)
                return AlreadySent();
        }
        catch (Exception e) when ((e as PostgresException ?? e.InnerException as PostgresException)
            is { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Results.ValidationProblem(Error("slug", "Esse endereço acabou de ser tomado."),
                statusCode: StatusCodes.Status409Conflict);
        }

        await StudioEndpoints.SavePriceTableAsync(db, tenantId, prices!, now, ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO studio_settings (tenant_id, data, updated_at) VALUES ({tenantId}, {json}::jsonb, {now})
            ON CONFLICT (tenant_id) DO UPDATE SET data = excluded.data, updated_at = excluded.updated_at
            """, ct);
        await outbox.PublishKnowledgeChangedAsync(tenantId, now);
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        loggers.CreateLogger(nameof(OnboardingEndpoints)).LogInformation("Estúdio {TenantId} publicado", tenantId);
        return Results.Ok(new MyStudio(slug, name, true));
    }

    private static OnboardingData Initial(Tenant tenant) => new(
        tenant.DisplayName, null, tenant.Slug, null, tenant.Bio, 18,
        new DraftPrices(null, null, 30, 20, 60, 15, new()
        {
            ["antebraco"] = 0, ["braco"] = 0, ["perna"] = 0, ["coxa"] = 0,
            ["peito"] = 10, ["costas"] = 10, ["costela"] = 30, ["pescoco"] = 30
        }),
        new DraftDeposit("cpf", null, null, "percent", 30, 48),
        new DraftSchedule([], null, null, 30, 2, 3),
        new DraftCare(null, null, null),
        new DraftPolicies(null, null, null, []));

    private static PriceTableDto? PriceTableFrom(DraftPrices? prices, Dictionary<string, string[]> errors)
    {
        const string prefix = "prices.";
        void Required(string field, object? value)
        {
            if (value is null)
                errors[prefix + field] = ["Preencha este campo."];
        }

        Required("minimumPrice", prices?.MinimumPrice);
        Required("pricePerCm2", prices?.PricePerCm2);
        Required("colorExtraPercent", prices?.ColorExtraPercent);
        Required("shadingExtraPercent", prices?.ShadingExtraPercent);
        Required("cm2PerHour", prices?.Cm2PerHour);
        Required("rangePercent", prices?.RangePercent);
        if (prices?.BodyParts is not { Count: > 0 })
            errors[prefix + "bodyParts"] = ["Marque ao menos um local em que você tatua."];
        else if (prices.BodyParts.Any(p => !QuoteCalculator.BodyParts.Contains(p.Key) || p.Value is < 0 or > 400))
            errors[prefix + "bodyParts"] = ["O acréscimo de cada local vai de 0 a 400%."];
        if (errors.Keys.Any(k => k.StartsWith(prefix)))
            return null;

        // Percentual fora do razoável é barrado antes da conta, para não estourar o decimal.
        foreach (var (field, value) in new[] { ("colorExtraPercent", prices!.ColorExtraPercent!.Value), ("shadingExtraPercent", prices.ShadingExtraPercent!.Value) })
            if (value is < 0 or > 400)
                errors[prefix + field] = ["O acréscimo vai de 0 a 400%."];
        if (errors.Keys.Any(k => k.StartsWith(prefix)))
            return null;

        var table = new PriceTableDto(prices.PricePerCm2!.Value, prices.MinimumPrice!.Value,
            1 + prices.ColorExtraPercent!.Value / 100, 1 + prices.ShadingExtraPercent!.Value / 100,
            prices.Cm2PerHour!.Value, prices.RangePercent!.Value,
            prices.BodyParts!.ToDictionary(p => p.Key, p => 1 + p.Value / 100));
        foreach (var (field, messages) in StudioEndpoints.Validate(table))
        {
            var name = field switch
            {
                "colorMultiplier" => "colorExtraPercent",
                "shadingMultiplier" => "shadingExtraPercent",
                "bodyPartMultipliers" => "bodyParts",
                _ => field
            };
            errors[prefix + name] = messages;
        }
        return errors.Keys.Any(k => k.StartsWith(prefix)) ? null : table;
    }

    private static PriceTableDto? Validate(OnboardingData? data, Dictionary<string, string[]> errors)
    {
        void Line(string field, string? value, int max, bool required = true)
        {
            var text = Clean(value);
            if (text is null ? required : text.Length > max || text.Any(char.IsControl))
                errors[field] = [$"Preencha com até {max} caracteres, em uma linha."];
        }

        void Text(string field, string? value, int max)
        {
            if (value is not null && (value.Length > max || value.Any(c => char.IsControl(c) && c is not ('\n' or '\r'))))
                errors[field] = [$"Use até {max} caracteres."];
        }

        Line("displayName", data?.DisplayName, 120);
        Line("city", data?.City, 80);
        Line("instagram", data?.Instagram, 30, required: false);
        Text("bio", data?.Bio, 500);
        if (data?.Slug is not { } slug || !IsSlug(slug))
            errors["slug"] = ["Use de 3 a 40 letras minúsculas, números e hífen."];
        else if (CreateStudio.Reserved.Contains(slug))
            errors["slug"] = ["Esse endereço é reservado."];
        if (data?.MinimumAge is not (>= 18 and <= 99))
            errors["minimumAge"] = ["A idade mínima é de 18 anos ou mais."];

        var prices = PriceTableFrom(data?.Prices, errors);

        var deposit = data?.Deposit;
        if (!IsPixKey(deposit?.PixKeyType, deposit?.PixKey))
            errors["deposit.pixKey"] = ["Informe uma chave Pix do tipo escolhido."];
        Line("deposit.pixName", deposit?.PixName, 120);
        if (deposit?.Type is not ("percent" or "fixed"))
            errors["deposit.type"] = ["Escolha como calcular o sinal."];
        else if (deposit.Value is not { } value || value < 1 || value > (deposit.Type == "percent" ? 100 : 100_000))
            errors["deposit.value"] = [deposit.Type == "percent" ? "Informe de 1 a 100%." : "Informe um valor de R$ 1 a R$ 100.000."];
        if (deposit?.DeadlineHours is not (24 or 48 or 72))
            errors["deposit.deadlineHours"] = ["Escolha 24, 48 ou 72 horas."];

        var schedule = data?.Schedule;
        if (schedule?.Days is not { Count: > 0 and <= 7 } days || days.Any(d => d is null || d.Day is < 0 or > 6 || !IsRange(d.From, d.To))
            || days.Select(d => d.Day).Distinct().Count() != days.Count)
            errors["schedule.days"] = ["Marque ao menos um dia, com o fim depois do início."];
        if ((schedule?.LunchFrom is not null || schedule?.LunchTo is not null) && !IsRange(schedule.LunchFrom, schedule.LunchTo))
            errors["schedule.lunchFrom"] = ["Informe o início e o fim do intervalo."];
        if (schedule?.BreakMinutes is < 0 or > 240)
            errors["schedule.breakMinutes"] = ["Use de 0 a 240 minutos."];
        if (schedule?.NoticeDays is not (>= 0 and <= 90))
            errors["schedule.noticeDays"] = ["Use de 0 a 90 dias."];
        if (schedule?.ReplyDays is not (>= 1 and <= 30))
            errors["schedule.replyDays"] = ["Use de 1 a 30 dias."];

        Text("care.before", data?.Care?.Before, 2000);
        Text("care.after", data?.Care?.After, 2000);
        Text("care.warnings", data?.Care?.Warnings, 2000);
        Text("policies.reschedule", data?.Policies?.Reschedule, 2000);
        Text("policies.cancel", data?.Policies?.Cancel, 2000);
        Text("policies.noShow", data?.Policies?.NoShow, 2000);
        if (data?.Policies?.Faq is { } faq && (faq.Count > 30 || faq.Any(f => f is null
                || Clean(f.Question) is not { Length: <= 200 } || Clean(f.Answer) is not { Length: <= 1000 })))
            errors["policies.faq"] = ["Até 30 perguntas, cada uma com pergunta e resposta."];
        return prices;
    }

    private static bool IsPixKey(string? type, string? key)
    {
        var text = Clean(key);
        if (text is null || text.Length > 77 || text.Any(char.IsControl))
            return false;
        var digits = new string(text.Where(char.IsAsciiDigit).ToArray());
        var onlyPunctuation = text.All(c => char.IsAsciiDigit(c) || c is ' ' or '.' or '-' or '(' or ')' or '+');
        return type switch
        {
            "cpf" => onlyPunctuation && digits.Length == 11,
            "phone" => onlyPunctuation && digits.Length is >= 10 and <= 13,
            "email" => EmailShape().IsMatch(text),
            "random" => Guid.TryParse(text, out _),
            _ => false
        };
    }

    private static bool IsRange(string? from, string? to) =>
        TimeOnly.TryParseExact(from, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
        && TimeOnly.TryParseExact(to, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end)
        && end > start;

    private static bool IsSlug(string slug) => slug.Length is >= 3 and <= 40 && SlugShape().IsMatch(slug);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Dictionary<string, string[]> Error(string field, string message) => new() { [field] = [message] };

    private static IResult AlreadySent() =>
        Results.Problem("O formulário já foi enviado.", statusCode: StatusCodes.Status409Conflict);

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex SlugShape();

    [GeneratedRegex("^[^@\\s]+@[^@\\s]+\\.[^@\\s]+$")]
    private static partial Regex EmailShape();
}
