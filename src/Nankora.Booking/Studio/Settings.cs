using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Events;
using Nankora.Booking.Orders;
using Wolverine.EntityFrameworkCore;

namespace Nankora.Booking.Studio;

public record StudioSettingsView(string Slug, OnboardingData Data);

/// <summary>
/// Configurações: o que foi respondido na liberação, editado por partes depois de publicado. Os preços têm a
/// própria tela. Como no formulário, nada do que é digitado vai para log.
/// </summary>
public static partial class OnboardingEndpoints
{
    /// <summary>Cada cartão da tela e os campos que ele confere.</summary>
    private static readonly Dictionary<string, string[]> Sections = new()
    {
        ["profile"] = ["displayName", "city", "instagram", "bio", "whatsApp", "ownerName"],
        ["deposit"] = ["deposit."],
        ["schedule"] = ["schedule.days", "schedule.lunchFrom"],
        ["rules"] = ["schedule.breakMinutes", "schedule.noticeDays", "schedule.replyDays", "policies.", "minimumAge"]
    };

    public static void MapSettings(this RouteGroupBuilder studio)
    {
        studio.MapGet("/settings", GetSettingsAsync);
        studio.MapPut("/settings/{section}", PutSettingsAsync);
    }

    private static async Task<IResult> GetSettingsAsync(ClaimsPrincipal user, BookingDbContext db, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        if (tenant.PublishedAt is null)
            return NotPublished();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        return Results.Ok(new StudioSettingsView(tenant.Slug, await SettingsOfAsync(db, tenant, ct)));
    }

    private static async Task<IResult> PutSettingsAsync(string section, OnboardingData change, ClaimsPrincipal user,
        IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        var db = outbox.DbContext;
        if (!Sections.TryGetValue(section, out var fields))
            return Results.NotFound();
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        if (tenant.PublishedAt is null)
            return NotPublished();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        // Dois cartões salvos ao mesmo tempo não apagam um ao outro; e a agenda não muda no meio de uma marcação.
        await Sessions.LockAgendaAsync(db, tenantId, ct);
        var stored = await SettingsOfAsync(db, tenant, ct);
        var data = section switch
        {
            "profile" => stored with
            {
                DisplayName = change.DisplayName, City = change.City, Instagram = change.Instagram, Bio = change.Bio,
                WhatsApp = change.WhatsApp, OwnerName = change.OwnerName
            },
            "deposit" => stored with { Deposit = change.Deposit },
            "schedule" => stored with
            {
                Schedule = (stored.Schedule ?? EmptySchedule) with
                {
                    Days = change.Schedule?.Days, LunchFrom = change.Schedule?.LunchFrom, LunchTo = change.Schedule?.LunchTo
                }
            },
            _ => stored with
            {
                MinimumAge = change.MinimumAge,
                Schedule = (stored.Schedule ?? EmptySchedule) with
                {
                    BreakMinutes = change.Schedule?.BreakMinutes, NoticeDays = change.Schedule?.NoticeDays,
                    ReplyDays = change.Schedule?.ReplyDays
                },
                Policies = (change.Policies ?? new DraftPolicies(null, null, null, null)) with { Faq = stored.Policies?.Faq }
            }
        };

        var errors = new Dictionary<string, string[]>();
        Validate(data, errors);
        Contact(data, errors);
        var found = errors.Where(e => fields.Any(f => f.EndsWith('.') ? e.Key.StartsWith(f) : e.Key == f))
            .ToDictionary();
        var json = JsonSerializer.Serialize(data, JsonSerializerOptions.Web);
        if (json.Length > MaxDraftLength || json.Contains("\\u0000"))
            found["data"] = ["Texto grande demais ou inválido."];
        if (found.Count > 0)
            return Results.ValidationProblem(found);

        var now = clock.GetUtcNow();
        if (section is "profile" or "rules")
        {
            var name = data.DisplayName?.Trim() ?? tenant.DisplayName;
            var bio = Clean(data.Bio);
            var city = Clean(data.City);
            var instagram = Clean(data.Instagram)?.TrimStart('@');
            await db.Tenants.Where(t => t.Id == tenantId).ExecuteUpdateAsync(set => set
                .SetProperty(t => t.DisplayName, name)
                .SetProperty(t => t.Bio, bio)
                .SetProperty(t => t.City, city)
                .SetProperty(t => t.Instagram, instagram)
                .SetProperty(t => t.MinimumAge, data.MinimumAge), ct);
        }
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO studio_settings (tenant_id, data, updated_at) VALUES ({tenantId}, {json}::jsonb, {now})
            ON CONFLICT (tenant_id) DO UPDATE SET data = excluded.data, updated_at = excluded.updated_at
            """, ct);
        await outbox.PublishKnowledgeChangedAsync(tenantId, now);
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return Results.Ok(new StudioSettingsView(tenant.Slug, data));
    }

    private static DraftSchedule EmptySchedule => new([], null, null, null, null, null);

    /// <summary>Campos que só existem nas configurações; o formulário de liberação não os pergunta.</summary>
    private static void Contact(OnboardingData data, Dictionary<string, string[]> errors)
    {
        var phone = Clean(data.WhatsApp);
        if (phone is not null && (phone.Length > 20 || phone.Count(char.IsAsciiDigit) is < 10 or > 13
                || !phone.All(c => char.IsAsciiDigit(c) || c is ' ' or '-' or '(' or ')' or '+')))
            errors["whatsApp"] = ["Informe o número com DDD."];
        if (Clean(data.OwnerName) is { } owner && (owner.Length > 120 || owner.Any(char.IsControl)))
            errors["ownerName"] = ["Preencha com até 120 caracteres, em uma linha."];
    }

    /// <summary>Exige a transação do estúdio. Estúdio publicado sem respostas guardadas parte dos dados dele.</summary>
    private static async Task<OnboardingData> SettingsOfAsync(BookingDbContext db, Tenant tenant, CancellationToken ct)
    {
        var json = await db.StudioSettings.AsNoTracking().Select(s => s.Data).SingleOrDefaultAsync(ct);
        return json is null
            ? Initial(tenant) with { City = tenant.City, Instagram = tenant.Instagram }
            : JsonSerializer.Deserialize<OnboardingData>(json, JsonSerializerOptions.Web)!;
    }

    private static IResult NotPublished() =>
        Results.Problem("Termine o formulário de liberação antes.", statusCode: StatusCodes.Status409Conflict);
}
