using System.Net.Mail;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;

namespace Nankora.Booking.Admin;

/// <summary>Quanto o tatuador usou. Só contagem: nada sobre os clientes dele.</summary>
public record PilotStudio(string Slug, bool Published, int Bookings, DateTimeOffset? LastBookingAt);

public record PilotEntry(string Email, string Status, DateTimeOffset RequestedAt, DateTimeOffset? DecidedAt,
    IReadOnlyList<PilotStudio> Studios);

public record PilotEmail(string? Email);

/// <summary>Quem entra no piloto (ADR 0023). Só a administração, com segundo fator (ADR 0033).</summary>
public static class PilotEndpoints
{
    public static void MapPilotEndpoints(this IEndpointRouteBuilder app)
    {
        // O e-mail vai no corpo, nunca na URL: endereço de requisição vai para log e para trace.
        var pilot = app.MapGroup("/v1/admin/pilot").RequireAuthorization(AdminAccess.Policy);
        pilot.MapGet("", ListAsync);
        pilot.MapPost("/approve", (PilotEmail request, ClaimsPrincipal user, BookingDbContext db, TimeProvider clock,
            ILoggerFactory loggers, CancellationToken ct) =>
            DecideAsync(request, PilotAccess.Approved, user, db, clock, loggers, ct));
        pilot.MapPost("/revoke", (PilotEmail request, ClaimsPrincipal user, BookingDbContext db, TimeProvider clock,
            ILoggerFactory loggers, CancellationToken ct) =>
            DecideAsync(request, PilotAccess.Revoked, user, db, clock, loggers, ct));
    }

    private static async Task<IResult> ListAsync(BookingDbContext db, CancellationToken ct)
    {
        // Pendentes primeiro: são os que esperam uma decisão.
        var accesses = await db.PilotAccesses.AsNoTracking()
            .OrderByDescending(a => a.Status == PilotAccess.Pending).ThenByDescending(a => a.RequestedAt)
            .Take(200).ToListAsync(ct);
        var emails = accesses.Select(a => a.Email).ToList();
        var tenants = await db.Tenants.AsNoTracking()
            .Where(t => emails.Contains(t.Email.ToLower()))
            .Select(t => new { t.Id, t.Slug, t.Email, t.PublishedAt })
            .ToListAsync(ct);

        var studios = new List<(string Email, PilotStudio Studio)>();
        // Um tenant por transação: o Row-Level Security vale também para a administração (ADR 0003).
        foreach (var tenant in tenants)
        {
            await using var transaction = await db.BeginTenantTransactionAsync(tenant.Id, ct);
            var bookings = await db.Bookings.CountAsync(ct);
            var last = await db.Bookings.MaxAsync(b => (DateTimeOffset?)b.CreatedAt, ct);
            studios.Add((PilotAccess.Normalize(tenant.Email),
                new PilotStudio(tenant.Slug, tenant.PublishedAt is not null, bookings, last)));
        }

        return Results.Ok(accesses.Select(a => new PilotEntry(a.Email, a.Status, a.RequestedAt, a.DecidedAt,
            studios.Where(s => s.Email == a.Email).Select(s => s.Studio).ToList())));
    }

    private static async Task<IResult> DecideAsync(PilotEmail request, string status, ClaimsPrincipal user,
        BookingDbContext db, TimeProvider clock, ILoggerFactory loggers, CancellationToken ct)
    {
        if (request.Email is not { Length: <= 254 } raw
            || !MailAddress.TryCreate(raw.Trim(), out var address) || address.Address != raw.Trim())
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["email"] = ["Informe um e-mail válido."] });

        var email = PilotAccess.Normalize(raw);
        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO pilot_access (email, status, requested_at, decided_at) VALUES ({email}, {status}, {now}, {now})
            ON CONFLICT (email) DO UPDATE SET status = EXCLUDED.status, decided_at = EXCLUDED.decided_at
            """, ct);

        DateTimeOffset? suspendedAt = status == PilotAccess.Revoked ? now : null;
        var tenants = await db.Tenants.Where(t => t.Email.ToLower() == email).Select(t => t.Id).ToListAsync(ct);
        foreach (var tenantId in tenants)
        {
            // Só a própria linha do tenant da transação pode ser alterada.
            await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
            // Estúdio suspenso pela administração não volta por um convite (ADR 0033).
            await db.Tenants.Where(t => t.Id == tenantId && (suspendedAt != null || t.BlockedAt == null))
                .ExecuteUpdateAsync(set => set.SetProperty(t => t.SuspendedAt, suspendedAt), ct);
            await transaction.CommitAsync(ct);
        }

        db.Record(user, clock,
            status == PilotAccess.Approved ? AuditActions.PilotApproved : AuditActions.PilotRevoked, Mask(email));
        await db.SaveChangesAsync(ct);

        loggers.CreateLogger(nameof(PilotEndpoints))
            .LogInformation("Acesso ao piloto alterado para {Status}, {Studios} estúdio(s)", status, tenants.Count);
        return Results.NoContent();
    }

    /// <summary>A auditoria não é apagada: guarda só o bastante do e-mail para reconhecer (ADR 0028).</summary>
    internal static string Mask(string email)
    {
        var at = email.IndexOf('@');
        return $"{email[..Math.Min(2, at)]}***{email[at..]}";
    }
}
