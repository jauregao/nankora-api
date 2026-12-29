using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Studio;

namespace Nankora.Booking.Orders;

/// <summary><c>Status</c>: <c>aguardando</c> (sinal não conferido), <c>confirmado</c> ou <c>realizado</c>.</summary>
public record BillingGroup(string Status, int Sessions, decimal Value);

public record BillingClient(string Name, int Sessions, decimal Total, DateOnly LastSession);

public record BillingView(DateOnly From, DateOnly To, decimal Total, IReadOnlyList<BillingGroup> Groups,
    IReadOnlyList<BillingClient> Clients);

/// <summary>Faturamento: os valores vêm dos orçamentos aprovados, divididos pelas sessões marcadas no período.</summary>
public static class BillingEndpoints
{
    private const int MaxDays = 366 * 2;

    public static void MapBillingEndpoints(this IEndpointRouteBuilder app) =>
        app.MapGroup("/v1/studio").RequireAuthorization(BookingEndpoints.TattooerPolicy)
            .MapGet("/billing", BillingAsync);

    private static async Task<IResult> BillingAsync(string from, string to, ClaimsPrincipal user, BookingDbContext db,
        CancellationToken ct)
    {
        if (!Day(from, out var first) || !Day(to, out var last) || last < first || last.DayNumber - first.DayNumber > MaxDays)
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["period"] = ["Informe as duas datas, como 2027-01-31, com no máximo dois anos entre elas."]
            });
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var zone = await SessionEndpoints.ZoneAsync(db, tenantId, ct);
        var start = SessionEndpoints.Instant(first.ToDateTime(TimeOnly.MinValue), zone);
        var end = SessionEndpoints.Instant(last.AddDays(1).ToDateTime(TimeOnly.MinValue), zone);

        // Falta e reserva cancelada ou expirada não entram.
        var found = await (
            from b in db.Bookings.AsNoTracking()
            join o in db.Orders.AsNoTracking() on b.OrderId equals (Guid?)o.Id
            where b.Status != BookingStatus.Expired && b.Status != BookingStatus.Canceled
                && b.Status != BookingStatus.NoShow && b.StartsAt >= start && b.StartsAt < end
            select new { b.Status, b.StartsAt, o.ClientName, o.ClientEmail, o.Price, o.Sessions }).ToListAsync(ct);
        var sessions = found.Select(f => new
        {
            Group = f.Status switch
            {
                BookingStatus.Confirmed => "confirmado",
                BookingStatus.Done => "realizado",
                _ => "aguardando"
            },
            f.StartsAt,
            f.ClientName,
            Client = f.ClientEmail.ToLowerInvariant(),
            Value = (f.Price ?? 0) / f.Sessions
        }).ToList();

        return Results.Ok(new BillingView(first, last, Money(sessions.Sum(s => s.Value)),
            [.. new[] { "aguardando", "confirmado", "realizado" }.Select(group => new BillingGroup(group,
                sessions.Count(s => s.Group == group), Money(sessions.Where(s => s.Group == group).Sum(s => s.Value))))],
            [.. sessions.GroupBy(s => s.Client).Select(client =>
            {
                var latest = client.MaxBy(s => s.StartsAt)!;
                return new BillingClient(latest.ClientName, client.Count(), Money(client.Sum(s => s.Value)),
                    DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(latest.StartsAt, zone).DateTime));
            }).OrderByDescending(c => c.Total).ThenBy(c => c.Name)]));
    }

    private static bool Day(string text, out DateOnly day) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

    private static decimal Money(decimal value) => Math.Round(value, 2);
}
