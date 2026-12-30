using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Agenda;
using Nankora.Booking.Data;
using Nankora.Booking.Events;
using Wolverine.EntityFrameworkCore;

namespace Nankora.Booking.Orders;

/// <summary>O que o cliente desfaz ou muda sozinho: recusar o orçamento, cancelar e remarcar (quadro E).</summary>
public static partial class SessionEndpoints
{
    public const string CanceledByClient = "Cancelado pelo cliente.";

    /// <summary>Até quando o cliente remarca sozinho; depois disso, fala com o estúdio.</summary>
    public static readonly TimeSpan ClientMoveNotice = TimeSpan.FromHours(48);

    private static void MapClientChanges(IEndpointRouteBuilder app)
    {
        var client = app.MapGroup("/v1/orders/{orderId:guid}").RequireAuthorization(OrderEndpoints.ClientPolicy);
        client.MapPost("/decline", DeclineAsync);
        client.MapPost("/cancel", ClientCancelAsync);
        client.MapGet("/move", MoveSlotsAsync);
        client.MapPost("/move", MoveAsync);
    }

    private static async Task<IResult> DeclineAsync(Guid orderId, TextRequest request, ClaimsPrincipal user,
        IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        // O motivo é opcional; quando vem, fica junto da conversa do pedido.
        var reason = request.Text?.Trim();
        if (reason is { Length: > 500 }
            || reason?.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) == true)
            return Invalid("text", "O motivo pode ter até 500 caracteres.");
        var db = outbox.DbContext;
        if (await OrderEndpoints.OwnedAsync(db, user, orderId, ct) is not { } tenantId)
            return Results.NotFound();

        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var order = await OrderEndpoints.LockAsync(db, orderId, ct);
        if (order is null)
            return Results.NotFound();
        if (order.Status != OrderStatus.Approved || await db.Bookings.AnyAsync(b => b.OrderId == orderId
                && (b.Status == BookingStatus.Done || b.Status == BookingStatus.NoShow), ct))
            return Conflict("Este orçamento não está esperando a sua resposta.");

        order.Status = OrderStatus.Declined;
        if (!string.IsNullOrEmpty(reason))
            order.Messages = [.. order.Messages, new("decline", reason, now)];
        order.UpdatedAt = now;
        await PublishAsync(outbox, order, OrderChanged.Declined, now);
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return await ViewAsync(db, order, tenantId, ct);
    }

    private static async Task<IResult> ClientCancelAsync(Guid orderId, SessionRef request, ClaimsPrincipal user,
        IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        if (request.SessionId is not { } sessionId)
            return NoSessionGiven();
        var db = outbox.DbContext;
        if (await OrderEndpoints.OwnedAsync(db, user, orderId, ct) is not { } tenantId)
            return Results.NotFound();

        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        // A reserva antes do pedido, como na expiração e na conferência.
        var booking = await db.Bookings.FromSql($"""
            SELECT * FROM bookings WHERE id = {sessionId} AND order_id = {orderId}
                AND status IN ('EmAnalise', 'Recusada', 'Confirmada') AND starts_at > {now} FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        var order = await OrderEndpoints.LockAsync(db, orderId, ct);
        if (order is null)
            return Results.NotFound();
        if (booking is null)
            return Conflict("Esta sessão já foi cancelada ou não pode mais ser cancelada.");

        booking.Status = BookingStatus.Canceled;
        booking.RejectionNote = CanceledByClient;
        booking.ProposedStartsAt = booking.ProposedEndsAt = null;
        order.Status = await Sessions.StatusOfAsync(db, order, booking, ct);
        order.UpdatedAt = now;
        await PublishAsync(outbox, order, OrderChanged.ClientCanceled, now);
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return await ViewAsync(db, order, tenantId, ct);
    }

    private static async Task<IResult> MoveSlotsAsync(Guid orderId, Guid? sessionId, ClaimsPrincipal user,
        BookingDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (sessionId is null)
            return NoSessionGiven();
        if (await OrderEndpoints.OwnedAsync(db, user, orderId, ct) is not { } tenantId)
            return Results.NotFound();

        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var booking = await db.Bookings.AsNoTracking()
            .Where(b => b.Id == sessionId && b.OrderId == orderId && b.Status == BookingStatus.Confirmed && b.StartsAt > now)
            .SingleOrDefaultAsync(ct);
        if (booking is null || booking.StartsAt - now < ClientMoveNotice)
            return TooLateToMove();
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        if (tenant.SuspendedAt is not null || await ScheduleEndpoints.AgendaOfAsync(db, ct) is not { } agenda)
            return ScheduleEndpoints.NoAgenda();

        var zone = TimeZoneInfo.FindSystemTimeZoneById(tenant.TimeZone);
        var minutes = (int)(booking.EndsAt - booking.StartsAt).TotalMinutes;
        var (first, last) = FreeSlots.Window(agenda.Schedule, zone, now);
        var days = FreeSlots.Between(agenda.Schedule, zone, minutes, now,
            await Sessions.BusyAsync(db, now, booking.Id, ct), first, last);
        return Results.Ok(new Availability(minutes, tenant.TimeZone, new DepositInfo(booking.Deposit ?? 0, "", "", ""), days));
    }

    private static async Task<IResult> MoveAsync(Guid orderId, MoveRequest request, ClaimsPrincipal user,
        IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        if (Parse(request.StartsAt) is not { } startsAt)
            return Invalid("startsAt", "Escolha um dos horários livres.");
        if (request.SessionId is not { } sessionId)
            return NoSessionGiven();
        var db = outbox.DbContext;
        if (await OrderEndpoints.OwnedAsync(db, user, orderId, ct) is not { } tenantId)
            return Results.NotFound();

        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var booking = await db.Bookings.FromSql($"""
            SELECT * FROM bookings WHERE id = {sessionId} AND order_id = {orderId} AND status = 'Confirmada'
                AND starts_at > {now} FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        var order = await OrderEndpoints.LockAsync(db, orderId, ct);
        if (order is null)
            return Results.NotFound();
        if (booking is null || booking.StartsAt - now < ClientMoveNotice)
            return TooLateToMove();
        if (await ScheduleEndpoints.AgendaOfAsync(db, ct) is not { } agenda)
            return ScheduleEndpoints.NoAgenda();

        await Sessions.LockAgendaAsync(db, tenantId, ct);
        var zone = await ZoneAsync(db, tenantId, ct);
        var duration = booking.EndsAt - booking.StartsAt;
        if (!FreeSlots.Offers(agenda.Schedule, zone, (int)duration.TotalMinutes, now,
                await Sessions.BusyAsync(db, now, booking.Id, ct), startsAt))
            return ScheduleEndpoints.SlotTaken();

        var rest = booking.BlockedUntil - booking.EndsAt;
        booking.StartsAt = startsAt;
        booking.EndsAt = startsAt + duration;
        booking.BlockedUntil = booking.EndsAt + rest;
        booking.ProposedStartsAt = booking.ProposedEndsAt = null;
        order.UpdatedAt = now;
        await PublishAsync(outbox, order, OrderChanged.ClientRescheduled, now);
        try
        {
            await outbox.SaveChangesAndFlushMessagesAsync(ct);
        }
        catch (Exception e) when (ScheduleEndpoints.IsTakenSlot(e))
        {
            return ScheduleEndpoints.SlotTaken();
        }
        return await ViewAsync(db, order, tenantId, ct);
    }

    private static IResult NoSessionGiven() => Invalid("sessionId", "Diga qual é a sessão.");

    private static IResult TooLateToMove() =>
        Conflict("A remarcação vale até 48 horas antes. Fale com o estúdio.");

    private static async Task<IResult> ViewAsync(BookingDbContext db, Order order, Guid tenantId, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        return Results.Ok(await OrderEndpoints.FullViewAsync(db, order, tenant, ct, forClient: true));
    }
}
