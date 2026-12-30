using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Orders;

namespace Nankora.Booking.Studio;

public record AgendaEntry(DateTimeOffset StartsAt, string ClientName);

public record StudioAgenda(string TattooerEmail, string PanelLink, string TimeZone, bool Wanted,
    IReadOnlyList<AgendaEntry> Sessions);

/// <summary>O resumo do dia: o contato e os primeiros nomes saem daqui, e não no evento (ADR 0014).</summary>
public static class AgendaSummary
{
    public static void MapAgendaSummary(this IEndpointRouteBuilder app) =>
        app.MapGet("/internal/v1/studios/{tenantId:guid}/agenda", GetAsync)
            .RequireAuthorization(Endpoints.BookingEndpoints.InternalPolicy);

    /// <summary>Exige a transação do estúdio. Só as sessões confirmadas do dia, no fuso dele.</summary>
    internal static async Task<List<AgendaEntry>> SessionsAsync(BookingDbContext db, Tenant tenant, DateOnly date,
        CancellationToken ct)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(tenant.TimeZone);
        DateTimeOffset StartOf(DateOnly day) => new DateTimeOffset(
            TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), zone), TimeSpan.Zero);
        var from = StartOf(date);
        var to = StartOf(date.AddDays(1));
        var found = await db.Bookings.AsNoTracking()
            .Where(b => b.Status == BookingStatus.Confirmed && b.StartsAt >= from && b.StartsAt < to)
            .OrderBy(b => b.StartsAt).ToListAsync(ct);
        return found.Select(b => new AgendaEntry(TimeZoneInfo.ConvertTime(b.StartsAt, zone), b.ClientName.Trim().Split(' ')[0])).ToList();
    }

    private static async Task<IResult> GetAsync(Guid tenantId, DateOnly date, BookingDbContext db,
        IConfiguration configuration, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking().Online().SingleOrDefaultAsync(t => t.Id == tenantId, ct);
        if (tenant is null)
            return Results.NotFound();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        return Results.Ok(new StudioAgenda(tenant.Email, $"{configuration["Web:BaseUrl"]}/painel/calendario",
            tenant.TimeZone, EmailChoices.Of(tenant.EmailChoices).AgendaSummary,
            await SessionsAsync(db, tenant, date, ct)));
    }
}
