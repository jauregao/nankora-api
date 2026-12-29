using System.Diagnostics.Metrics;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Events;
using Wolverine.EntityFrameworkCore;
using Nankora.Booking.Endpoints;

namespace Nankora.Booking.Studio;

/// <summary>O que a página pública mostra. Cidade, Instagram e cuidados vêm do formulário de liberação.</summary>
public record PublicStudio(string Slug, string DisplayName, string? Bio, string TimeZone, IReadOnlyList<string> BodyParts,
    string? City, string? Instagram, string? CareBefore, string? WhatsApp = null, int? MinimumAge = null, IReadOnlyList<Faq>? Faq = null,
    IReadOnlyList<string>? Policies = null, PageConfig? Page = null, string? CareAfter = null, bool Chat = true);

public record QuoteRequest(decimal WidthCm, decimal HeightCm, string? BodyPart, bool Color, bool Shading);

public record Profile(string? DisplayName, string? Bio);

/// <summary>O estúdio de quem está logado.</summary>
public record MyStudio(string Slug, string DisplayName, bool Published);

public record PriceTableDto(
    decimal PricePerCm2,
    decimal MinimumPrice,
    decimal ColorMultiplier,
    decimal ShadingMultiplier,
    decimal Cm2PerHour,
    decimal RangePercent,
    Dictionary<string, decimal>? BodyPartMultipliers);

public static class StudioEndpoints
{
    public const string MeterName = "Nankora.Booking";

    private static readonly Meter Meter = new(MeterName);
    private static readonly Counter<long> Quotes = Meter.CreateCounter<long>("nankora.quotes");
    internal static readonly Counter<long> PilotRequests = Meter.CreateCounter<long>("nankora.pilot.requests");

    public const string StudioSuspended = "urn:nankora:studio-suspended";
    public const string StudioOffline = "urn:nankora:studio-offline";

    public static void MapStudioEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/public/{slug}", PublicStudioAsync).AllowAnonymous();
        app.MapPost("/v1/public/{slug}/quotes", QuoteAsync).AllowAnonymous();

        var studio = app.MapGroup("/v1/studio").RequireAuthorization(BookingEndpoints.TattooerPolicy);
        studio.MapGet("/me", GetMeAsync);
        studio.MapPut("/me", CreateStudio.PutMeAsync);
        studio.MapGet("/profile", GetProfileAsync);
        studio.MapPut("/profile", PutProfileAsync);
        studio.MapGet("/price-table", GetPriceTableAsync);
        studio.MapPut("/price-table", PutPriceTableAsync);
        studio.MapOnboarding();
        studio.MapSettings();
        studio.MapPreferences();
    }

    private static async Task<IResult> PublicStudioAsync(string slug, BookingDbContext db, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking().Online().SingleOrDefaultAsync(t => t.Slug == slug, ct);
        if (tenant is null)
            // O suspenso diz que está fora do ar, sem o motivo; o resto é endereço que não existe.
            return await db.Tenants.AnyAsync(t => t.Slug == slug && t.BlockedAt != null && t.DeletedAt == null, ct)
                ? Results.Problem("Esta página está fora do ar.", type: StudioOffline,
                    statusCode: StatusCodes.Status404NotFound)
                : Results.NotFound();

        var table = await PriceTableOfAsync(db, tenant.Id, ct);
        // Sem tabela, a lista vem vazia e a página não oferece orçamento. Os preços em si não saem daqui.
        var parts = table?.BodyPartMultipliers.Keys.Order().ToList() ?? [];
        var data = await OnboardingOfAsync(db, tenant.Id, ct);
        PageConfig page;
        await using (await db.BeginTenantTransactionAsync(tenant.Id, ct))
            page = await PageEndpoints.PublishedOfAsync(db, ct);
        // Pergunta sem resposta fica de fora.
        var faq = data?.Policies?.Faq?.Where(f => !string.IsNullOrWhiteSpace(f.Question) && !string.IsNullOrWhiteSpace(f.Answer))
            .ToList();
        return Results.Ok(new PublicStudio(tenant.Slug, tenant.DisplayName, tenant.Bio, tenant.TimeZone, parts,
            data?.City, data?.Instagram, data?.Care?.Before, data?.WhatsApp, tenant.MinimumAge, faq ?? [], Policies(data), page, data?.Care?.After, tenant.ChatEnabled));
    }

    /// <summary>O sinal e as regras do estúdio, em frases. A chave Pix não entra.</summary>
    private static List<string> Policies(OnboardingData? data)
    {
        var lines = new List<string>();
        var brazil = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
        if (data?.Deposit is { Value: > 0 } deposit)
            lines.Add(deposit.Type == "fixed"
                ? $"Sinal de {deposit.Value.Value.ToString("C", brazil)} para reservar."
                : $"Sinal de {deposit.Value.Value.ToString("0.##", brazil)}% para reservar.");
        foreach (var text in new[] { data?.Policies?.Reschedule, data?.Policies?.Cancel, data?.Policies?.NoShow })
            if (!string.IsNullOrWhiteSpace(text))
                lines.Add(text.Trim());
        return lines;
    }

    private static async Task<IResult> QuoteAsync(string slug, QuoteRequest request, BookingDbContext db, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.WidthCm is < 1 or > 100)
            errors["widthCm"] = ["Informe a largura, de 1 a 100 cm."];
        if (request.HeightCm is < 1 or > 100)
            errors["heightCm"] = ["Informe a altura, de 1 a 100 cm."];
        if (request.BodyPart is null || !QuoteCalculator.BodyParts.Contains(request.BodyPart))
            errors["bodyPart"] = [$"Escolha uma parte do corpo: {string.Join(", ", QuoteCalculator.BodyParts)}."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var tenant = await db.Tenants.AsNoTracking().Online().SingleOrDefaultAsync(t => t.Slug == slug, ct);
        if (tenant is null)
            return Results.NotFound();

        var table = await PriceTableOfAsync(db, tenant.Id, ct);
        if (table is null)
            return Results.Problem("Este tatuador ainda não publicou os preços.", statusCode: StatusCodes.Status409Conflict);
        if (!table.BodyPartMultipliers.ContainsKey(request.BodyPart!))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["bodyPart"] = ["Este tatuador não atende essa parte do corpo."]
            });

        var quote = QuoteCalculator.Calculate(table,
            new QuoteInput(request.WidthCm, request.HeightCm, request.BodyPart!, request.Color, request.Shading));
        Quotes.Add(1);
        return Results.Ok(quote);
    }

    private static async Task<IResult> GetMeAsync(ClaimsPrincipal user, BookingDbContext db, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
        {
            var userId = user.FindFirstValue("sub");
            var blocked = await db.StudioMembers.AnyAsync(m => m.UserId == userId
                && db.Tenants.Any(t => t.Id == m.TenantId && t.BlockedAt != null), ct);
            return blocked
                ? Results.Problem("O estúdio está suspenso.", type: StudioSuspended, statusCode: StatusCodes.Status403Forbidden)
                : Results.Forbid();
        }

        var studio = await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId)
            .Select(t => new MyStudio(t.Slug, t.DisplayName, t.PublishedAt != null)).SingleAsync(ct);
        return Results.Ok(studio);
    }

    private static async Task<IResult> GetProfileAsync(ClaimsPrincipal user, BookingDbContext db, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        var tenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(t => t.Id == tenantId, ct);
        return tenant is null ? Results.NotFound() : Results.Ok(new Profile(tenant.DisplayName, tenant.Bio));
    }

    private static async Task<IResult> PutProfileAsync(Profile profile, ClaimsPrincipal user, IDbContextOutbox<BookingDbContext> outbox,
        TimeProvider clock, CancellationToken ct)
    {
        var db = outbox.DbContext;
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        var name = profile.DisplayName?.Trim();
        var bio = string.IsNullOrWhiteSpace(profile.Bio) ? null : profile.Bio.Trim();
        var errors = new Dictionary<string, string[]>();
        // O nome vai para o corpo dos e-mails: uma linha só.
        if (string.IsNullOrEmpty(name) || name.Length > 120 || name.Any(char.IsControl))
            errors["displayName"] = ["Informe o nome, com até 120 caracteres, em uma linha."];
        if (bio is not null && (bio.Length > 500 || bio.Any(c => char.IsControl(c) && c is not ('\n' or '\r'))))
            errors["bio"] = ["A apresentação pode ter até 500 caracteres."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var changed = await db.Tenants.Where(t => t.Id == tenantId)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.DisplayName, name!).SetProperty(t => t.Bio, bio), ct);
        if (changed > 0)
            await outbox.PublishKnowledgeChangedAsync(tenantId, clock.GetUtcNow());
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return changed == 0 ? Results.NotFound() : Results.Ok(new Profile(name, bio));
    }

    private static async Task<IResult> GetPriceTableAsync(ClaimsPrincipal user, BookingDbContext db, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        var table = await PriceTableOfAsync(db, tenantId, ct);
        return table is null
            ? Results.NotFound()
            : Results.Ok(new PriceTableDto(table.PricePerCm2, table.MinimumPrice, table.ColorMultiplier,
                table.ShadingMultiplier, table.Cm2PerHour, table.RangePercent, table.BodyPartMultipliers));
    }

    private static async Task<IResult> PutPriceTableAsync(
        PriceTableDto table, ClaimsPrincipal user, IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock,
        CancellationToken ct)
    {
        var db = outbox.DbContext;
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        var errors = Validate(table);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        await SavePriceTableAsync(db, tenantId, table, clock.GetUtcNow(), ct);
        await outbox.PublishKnowledgeChangedAsync(tenantId, clock.GetUtcNow());
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return Results.Ok(table);
    }

    /// <summary>Dentro da transação do tenant. Um comando só: dois envios ao mesmo tempo não disputam.</summary>
    internal static Task<int> SavePriceTableAsync(BookingDbContext db, Guid tenantId, PriceTableDto table, DateTimeOffset now,
        CancellationToken ct)
    {
        var parts = JsonSerializer.Serialize(table.BodyPartMultipliers);
        return db.Database.ExecuteSqlAsync($"""
            INSERT INTO price_tables (tenant_id, price_per_cm2, minimum_price, color_multiplier, shading_multiplier,
                                      cm2_per_hour, range_percent, body_part_multipliers, updated_at)
            VALUES ({tenantId}, {table.PricePerCm2}, {table.MinimumPrice}, {table.ColorMultiplier}, {table.ShadingMultiplier},
                    {table.Cm2PerHour}, {table.RangePercent}, {parts}::jsonb, {now})
            ON CONFLICT (tenant_id) DO UPDATE SET
                price_per_cm2 = excluded.price_per_cm2, minimum_price = excluded.minimum_price,
                color_multiplier = excluded.color_multiplier, shading_multiplier = excluded.shading_multiplier,
                cm2_per_hour = excluded.cm2_per_hour, range_percent = excluded.range_percent,
                body_part_multipliers = excluded.body_part_multipliers, updated_at = excluded.updated_at
            """, ct);
    }

    private static async Task<OnboardingData?> OnboardingOfAsync(BookingDbContext db, Guid tenantId, CancellationToken ct)
    {
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var json = await db.StudioSettings.AsNoTracking().Select(s => s.Data).SingleOrDefaultAsync(ct);
        return json is null ? null : JsonSerializer.Deserialize<OnboardingData>(json, JsonSerializerOptions.Web);
    }

    private static async Task<PriceTable?> PriceTableOfAsync(BookingDbContext db, Guid tenantId, CancellationToken ct)
    {
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        return await db.PriceTables.AsNoTracking().SingleOrDefaultAsync(ct); // o RLS deixa passar só a do tenant
    }

    internal static Dictionary<string, string[]> Validate(PriceTableDto table)
    {
        var errors = new Dictionary<string, string[]>();
        void Range(string field, decimal value, decimal min, decimal max)
        {
            // Duas casas: é o que o banco guarda; mais que isso seria arredondado em silêncio.
            if (value < min || value > max || decimal.Round(value, 2) != value)
                errors[field] = [FormattableString.Invariant($"Informe um valor de {min} a {max}, com até duas casas.")];
        }

        Range("pricePerCm2", table.PricePerCm2, 0.01m, 1000);
        Range("minimumPrice", table.MinimumPrice, 0, 100_000);
        Range("colorMultiplier", table.ColorMultiplier, 0.5m, 5);
        Range("shadingMultiplier", table.ShadingMultiplier, 0.5m, 5);
        Range("cm2PerHour", table.Cm2PerHour, 1, 1000);
        Range("rangePercent", table.RangePercent, 0, 50);

        var parts = table.BodyPartMultipliers;
        if (parts is not { Count: > 0 } || parts.Any(p => !QuoteCalculator.BodyParts.Contains(p.Key)
                || p.Value < 0.5m || p.Value > 5 || decimal.Round(p.Value, 2) != p.Value))
            errors["bodyPartMultipliers"] =
                [$"Informe ao menos uma parte do corpo ({string.Join(", ", QuoteCalculator.BodyParts)}), com fator de 0,5 a 5."];
        return errors;
    }
}
