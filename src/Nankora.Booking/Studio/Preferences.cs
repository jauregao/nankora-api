using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;

namespace Nankora.Booking.Studio;

/// <summary>Os e-mails que o tatuador escolhe receber (ADR 0031). Os de conta e segurança saem do Keycloak.</summary>
public record EmailChoices(bool NewOrder = true, bool ProofSubmitted = true, bool ProofReminder = true,
    bool Changes = true, bool AgendaSummary = false)
{
    public static EmailChoices Of(string? json) =>
        json is null ? new() : JsonSerializer.Deserialize<EmailChoices>(json, JsonSerializerOptions.Web)!;

    public string ToJson() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);

    /// <summary>O que o Notification deixa de mandar, pelos nomes do contrato entre os serviços.</summary>
    public IReadOnlyList<string> Muted()
    {
        var muted = new List<string>();
        if (!NewOrder) muted.Add("newOrder");
        if (!ProofSubmitted) muted.Add("proofSubmitted");
        if (!ProofReminder) muted.Add("proofReminder");
        if (!Changes) muted.Add("changes");
        return muted;
    }
}

public record Preferences(bool? ChatEnabled, EmailChoices? Emails);

/// <summary>Os interruptores das configurações: o chat da página e os e-mails.</summary>
public static class PreferenceEndpoints
{
    public static void MapPreferences(this RouteGroupBuilder studio)
    {
        studio.MapGet("/preferences", GetAsync);
        studio.MapPut("/preferences", PutAsync);
    }

    private static async Task<IResult> GetAsync(ClaimsPrincipal user, BookingDbContext db, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        return Results.Ok(new Preferences(tenant.ChatEnabled, EmailChoices.Of(tenant.EmailChoices)));
    }

    private static async Task<IResult> PutAsync(Preferences change, ClaimsPrincipal user, BookingDbContext db,
        CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();
        if (change.ChatEnabled is not { } chat || change.Emails is not { } emails)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["preferences"] = ["Envie o chat e os e-mails."]
            });

        var json = emails.ToJson();
        // A linha do estúdio só pode ser alterada dentro da transação dele (RLS).
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        await db.Tenants.Where(t => t.Id == tenantId).ExecuteUpdateAsync(set => set
            .SetProperty(t => t.ChatEnabled, chat)
            .SetProperty(t => t.EmailChoices, json), ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(change);
    }
}
