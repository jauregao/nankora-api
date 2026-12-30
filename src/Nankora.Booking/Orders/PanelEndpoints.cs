using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Studio;
using Nankora.Booking.StudioFees;

namespace Nankora.Booking.Orders;

public record SessionView(Guid Id, Guid OrderId, string ClientName, string Title, string BodyPart, int Number, int Total,
    string Status, DateTimeOffset StartsAt, DateTimeOffset EndsAt, decimal? Deposit, DateTimeOffset? ProposedStartsAt);

public record BlockView(Guid Id, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string? Note);

public record CalendarView(string Month, string TimeZone, IReadOnlyList<SessionView> Sessions, IReadOnlyList<BlockView> Blocks);

public record ProofToReview(Guid OrderId, string ClientName, decimal? Deposit, DateTimeOffset SubmittedAt, DateTimeOffset StartsAt);

public record OrderToAnswer(Guid OrderId, string ClientName, string Title, string BodyPart, DateTimeOffset ExpiresAt);

public record WeekSummary(int Total, int Confirmed, int AwaitingDeposit, decimal Expected);

public record HomeView(string Slug, string StudioName, DateTimeOffset Now, IReadOnlyList<ProofToReview> Proofs,
    IReadOnlyList<OrderToAnswer> Orders, IReadOnlyList<SessionView> Today, WeekSummary Week, bool OpenOrders, HomeFee? Fee = null);

/// <summary>O Início e o calendário do painel.</summary>
public static class PanelEndpoints
{
    private const int MaxReminders = 20;

    public static void MapPanelEndpoints(this IEndpointRouteBuilder app)
    {
        var studio = app.MapGroup("/v1/studio").RequireAuthorization(BookingEndpoints.TattooerPolicy);
        studio.MapGet("/home", HomeAsync);
        studio.MapGet("/calendar", CalendarAsync);
    }

    private static async Task<IResult> CalendarAsync(string month, ClaimsPrincipal user, BookingDbContext db,
        CancellationToken ct)
    {
        if (!DateOnly.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["month"] = ["Informe o mês como 2027-01."] });
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var zone = await SessionEndpoints.ZoneAsync(db, tenantId, ct);
        var from = SessionEndpoints.Instant(first.ToDateTime(TimeOnly.MinValue), zone);
        var to = SessionEndpoints.Instant(first.AddMonths(1).ToDateTime(TimeOnly.MinValue), zone);
        var blocks = await db.AgendaBlocks.AsNoTracking().Where(b => b.StartsAt < to && b.EndsAt > from)
            .OrderBy(b => b.StartsAt).ToListAsync(ct);
        return Results.Ok(new CalendarView(month, zone.Id, await SessionsAsync(db, zone, from, to, ct),
            [.. blocks.Select(b => new BlockView(b.Id, TimeZoneInfo.ConvertTime(b.StartsAt, zone),
                TimeZoneInfo.ConvertTime(b.EndsAt, zone), b.Note))]));
    }

    private static async Task<IResult> HomeAsync(ClaimsPrincipal user, BookingDbContext db, TimeProvider clock,
        CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(tenant.TimeZone);
        var now = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone);
        DateTimeOffset Local(DateTimeOffset moment) => TimeZoneInfo.ConvertTime(moment, zone);
        DateTimeOffset Midnight(DateOnly date) => SessionEndpoints.Instant(date.ToDateTime(TimeOnly.MinValue), zone);

        var proofs = await db.Bookings.AsNoTracking()
            .Where(b => b.Status == BookingStatus.Reviewing && b.OrderId != null)
            .OrderBy(b => b.StartsAt).Take(MaxReminders).ToListAsync(ct);
        var waiting = await db.Orders.AsNoTracking().Where(o => o.Status == OrderStatus.Sent)
            .OrderBy(o => o.UpdatedAt).Take(MaxReminders).ToListAsync(ct);
        var replyDays = await Sessions.ReplyDaysAsync(db, ct);

        var today = DateOnly.FromDateTime(now.DateTime);
        var sunday = today.AddDays(-(int)today.DayOfWeek);
        var week = await SessionsAsync(db, zone, Midnight(sunday), Midnight(sunday.AddDays(7)), ct);
        var orderIds = week.Select(s => s.OrderId).Distinct().ToList();
        var prices = await db.Orders.AsNoTracking().Where(o => orderIds.Contains(o.Id))
            .ToDictionaryAsync(o => o.Id, o => (o.Price ?? 0) / o.Sessions, ct);
        var expected = week.Where(s => s.Status != BookingStatus.NoShow)
            .Select(s => new FeeSession(DateOnly.FromDateTime(s.StartsAt.DateTime), prices.GetValueOrDefault(s.OrderId)))
            .ToList();
        var fee = await FeeLedger.HomeAsync(db, zone, today, expected, ct);
        // Pedido em andamento em qualquer semana: o Início só convida a divulgar o link quando não há nenhum.
        var open = await db.Orders.AnyAsync(o => o.Status == OrderStatus.Sent || o.Status == OrderStatus.InfoRequested
            || o.Status == OrderStatus.Approved || o.Status == OrderStatus.Reviewing
            || o.Status == OrderStatus.ProofRejected || o.Status == OrderStatus.Confirmed, ct);
        await transaction.CommitAsync(ct);

        return Results.Ok(new HomeView(tenant.Slug, tenant.DisplayName, now,
            [.. proofs.Select(b => new ProofToReview(b.OrderId!.Value, b.ClientName, b.Deposit,
                Local(b.ProofSubmittedAt ?? b.CreatedAt), Local(b.StartsAt)))],
            [.. waiting.Select(o => new OrderToAnswer(o.Id, o.ClientName, o.Idea, o.BodyPart,
                Local(o.UpdatedAt.AddDays(replyDays))))],
            [.. week.Where(s => DateOnly.FromDateTime(s.StartsAt.DateTime) == today)],
            new WeekSummary(week.Count, week.Count(s => s.Status is BookingStatus.Confirmed or BookingStatus.Done),
                week.Count(s => s.Status is BookingStatus.Reviewing or BookingStatus.Rejected),
                Math.Round(expected.Sum(s => s.Value), 2)), open, fee));
    }

    private static async Task<List<SessionView>> SessionsAsync(BookingDbContext db, TimeZoneInfo zone, DateTimeOffset from,
        DateTimeOffset to, CancellationToken ct)
    {
        var found = await (
            from b in db.Bookings.AsNoTracking()
            join o in db.Orders.AsNoTracking() on b.OrderId equals (Guid?)o.Id
            where b.Status != BookingStatus.Expired && b.Status != BookingStatus.Canceled
                && b.StartsAt >= @from && b.StartsAt < to
            orderby b.StartsAt
            select new { Booking = b, Order = o }).ToListAsync(ct);
        return [.. found.Select(f => new SessionView(f.Booking.Id, f.Order.Id, f.Order.ClientName, f.Order.Idea,
            f.Order.BodyPart, f.Booking.SessionNumber, f.Order.Sessions, f.Booking.Status,
            TimeZoneInfo.ConvertTime(f.Booking.StartsAt, zone), TimeZoneInfo.ConvertTime(f.Booking.EndsAt, zone),
            f.Booking.Deposit,
            f.Booking.ProposedStartsAt is { } proposed ? TimeZoneInfo.ConvertTime(proposed, zone) : null))];
    }
}
