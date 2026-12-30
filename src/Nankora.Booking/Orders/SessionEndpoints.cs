using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Agenda;
using Nankora.Booking.Data;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Events;
using Nankora.Booking.Studio;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace Nankora.Booking.Orders;

public record SessionStart(string? StartsAt);
public record CancelSession(string? Reason);
public record RescheduleAnswer(bool Accept, Guid? SessionId);
/// <summary>O cliente sempre diz de qual sessão fala: repetir a chamada não atinge a seguinte.</summary>
public record SessionRef(Guid? SessionId);
public record MoveRequest(Guid? SessionId, string? StartsAt);
/// <summary>Datas no fuso do estúdio. Sem horas, o dia todo.</summary>
public record BlockRequest(string? From, string? To, string? FromTime, string? ToTime, string? Note);

/// <summary>O que o tatuador faz com a agenda: remarcar, cancelar, concluir, registrar falta e bloquear (ADR 0027).</summary>
public static partial class SessionEndpoints
{
    private const int MaxBlockDays = 90;
    private static readonly string[] Instants = ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss'Z'"];

    public static void MapSessionEndpoints(this IEndpointRouteBuilder app)
    {
        var studio = app.MapGroup("/v1/studio").RequireAuthorization(BookingEndpoints.TattooerPolicy);
        studio.MapGet("/slots", SlotsAsync);
        studio.MapPost("/sessions/{sessionId:guid}/reschedule", RescheduleAsync);
        studio.MapPost("/sessions/{sessionId:guid}/cancel", CancelAsync);
        studio.MapPost("/sessions/{sessionId:guid}/complete", (Guid sessionId, ClaimsPrincipal user,
                IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock, CancellationToken ct) =>
            FinishAsync(sessionId, BookingStatus.Done, user, outbox, clock, ct));
        studio.MapPost("/sessions/{sessionId:guid}/no-show", (Guid sessionId, ClaimsPrincipal user,
                IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock, CancellationToken ct) =>
            FinishAsync(sessionId, BookingStatus.NoShow, user, outbox, clock, ct));
        studio.MapPost("/orders/{orderId:guid}/sessions", AddAsync);
        studio.MapPost("/blocks", BlockAsync);
        studio.MapDelete("/blocks/{blockId:guid}", UnblockAsync);

        MapClientChanges(app);
        app.MapPost("/v1/orders/{orderId:guid}/reschedule", AnswerAsync)
            .RequireAuthorization(OrderEndpoints.ClientPolicy);
    }

    /// <summary>Horários livres num dia, para remarcar ou marcar a próxima sessão. A antecedência não vale aqui.</summary>
    private static async Task<IResult> SlotsAsync(DateOnly date, int minutes, ClaimsPrincipal user, BookingDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();
        if (minutes is < 30 or > 720)
            return Invalid("minutes", "A duração vai de 30 minutos a 12 horas.");

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        if (await ScheduleEndpoints.AgendaOfAsync(db, ct) is not { } agenda)
            return ScheduleEndpoints.NoAgenda();
        var zone = await ZoneAsync(db, tenantId, ct);
        var now = clock.GetUtcNow();
        var days = FreeSlots.Between(agenda.Schedule with { NoticeDays = 0 }, zone, minutes, now,
            await Sessions.BusyAsync(db, now, null, ct), date, date);
        return Results.Ok(days.SelectMany(d => d.Starts));
    }

    private static async Task<IResult> RescheduleAsync(Guid sessionId, SessionStart request, ClaimsPrincipal user,
        IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        if (Parse(request.StartsAt) is not { } startsAt)
            return Invalid("startsAt", "Escolha um dos horários livres.");
        var db = outbox.DbContext;
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var (booking, order) = await LockSessionAsync(db, sessionId, ct);
        if (booking is null || order is null)
            return Results.NotFound();
        if (booking.Status != BookingStatus.Confirmed || booking.StartsAt <= now)
            return Conflict("Só dá para remarcar uma sessão confirmada que ainda não começou.");
        if (await ScheduleEndpoints.AgendaOfAsync(db, ct) is not { } agenda)
            return ScheduleEndpoints.NoAgenda();

        await Sessions.LockAgendaAsync(db, tenantId, ct);
        var zone = await ZoneAsync(db, tenantId, ct);
        var minutes = (int)(booking.EndsAt - booking.StartsAt).TotalMinutes;
        if (!FreeSlots.Offers(agenda.Schedule with { NoticeDays = 0 }, zone, minutes, now,
                await Sessions.BusyAsync(db, now, booking.Id, ct), startsAt))
            return ScheduleEndpoints.SlotTaken();

        booking.ProposedStartsAt = startsAt;
        booking.ProposedEndsAt = startsAt.AddMinutes(minutes) + (booking.BlockedUntil - booking.EndsAt);
        order.UpdatedAt = now;
        await PublishAsync(outbox, order, OrderChanged.RescheduleProposed, now);
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>O cliente aceita o horário novo ou fica com o que já tinha.</summary>
    private static async Task<IResult> AnswerAsync(Guid orderId, RescheduleAnswer answer, ClaimsPrincipal user,
        IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        if (answer.SessionId is not { } sessionId)
            return NoSessionGiven();
        var db = outbox.DbContext;
        if (await OrderEndpoints.OwnedAsync(db, user, orderId, ct) is not { } tenantId)
            return Results.NotFound();

        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var booking = await db.Bookings.FromSql($"""
            SELECT * FROM bookings WHERE id = {sessionId} AND order_id = {orderId} AND proposed_starts_at IS NOT NULL
                AND status = 'Confirmada' FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        var order = await OrderEndpoints.LockAsync(db, orderId, ct);
        if (order is null)
            return Results.NotFound();
        if (booking is null)
            return Conflict("Não há horário novo esperando a sua resposta.");

        if (answer.Accept)
        {
            if (booking.ProposedStartsAt <= now)
                return Conflict("Esse horário já passou. Peça outro ao estúdio.");
            await Sessions.LockAgendaAsync(db, tenantId, ct);
            var rest = booking.BlockedUntil - booking.EndsAt;
            var (from, to) = (booking.ProposedStartsAt!.Value, booking.ProposedEndsAt!.Value);
            if (await db.AgendaBlocks.AnyAsync(b => b.StartsAt < to && from < b.EndsAt, ct))
                return Conflict("O estúdio bloqueou esse horário. Fique com o atual ou peça outro.");
            var duration = booking.EndsAt - booking.StartsAt;
            booking.StartsAt = booking.ProposedStartsAt!.Value;
            booking.EndsAt = booking.StartsAt + duration;
            booking.BlockedUntil = booking.EndsAt + rest;
        }
        booking.ProposedStartsAt = booking.ProposedEndsAt = null;
        order.UpdatedAt = now;
        await PublishAsync(outbox, order,
            answer.Accept ? OrderChanged.RescheduleAccepted : OrderChanged.RescheduleDeclined, now);
        try
        {
            await outbox.SaveChangesAndFlushMessagesAsync(ct);
        }
        catch (Exception e) when (ScheduleEndpoints.IsTakenSlot(e))
        {
            return ScheduleEndpoints.SlotTaken();
        }
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        return Results.Ok(await OrderEndpoints.FullViewAsync(db, order, tenant, ct, forClient: true));
    }

    private static async Task<IResult> CancelAsync(Guid sessionId, CancelSession request, ClaimsPrincipal user,
        IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        if (request.Reason?.Trim() is not { Length: > 0 and <= 500 } reason
            || reason.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
            return Invalid("reason", "Escreva o motivo, com até 500 caracteres.");
        var db = outbox.DbContext;
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var (booking, order) = await LockSessionAsync(db, sessionId, ct);
        if (booking is null || order is null)
            return Results.NotFound();
        if (booking.Status is not (BookingStatus.Confirmed or BookingStatus.Reviewing or BookingStatus.Rejected))
            return Conflict("Esta sessão não pode mais ser cancelada.");

        booking.Status = BookingStatus.Canceled;
        booking.RejectionNote = reason;
        booking.ProposedStartsAt = booking.ProposedEndsAt = null;
        // O cliente pode escolher outro horário, com o prazo contando de agora.
        order.Status = await Sessions.StatusOfAsync(db, order, booking, ct);
        order.UpdatedAt = now;
        await PublishAsync(outbox, order, OrderChanged.SessionCanceled, now);
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>Concluída ou falta. Só depois que a sessão começou.</summary>
    private static async Task<IResult> FinishAsync(Guid sessionId, string status, ClaimsPrincipal user,
        IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        var db = outbox.DbContext;
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var (booking, order) = await LockSessionAsync(db, sessionId, ct);
        if (booking is null || order is null)
            return Results.NotFound();
        if (booking.Status != BookingStatus.Confirmed || booking.StartsAt > now)
            return Conflict("Só dá para fechar uma sessão confirmada que já começou.");

        booking.Status = status;
        booking.ProposedStartsAt = booking.ProposedEndsAt = null;
        order.Status = await Sessions.StatusOfAsync(db, order, booking, ct);
        order.UpdatedAt = now;
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>
    /// A próxima sessão de um projeto, marcada pelo estúdio. A primeira passa sempre pelo cliente, com o sinal.
    /// </summary>
    private static async Task<IResult> AddAsync(Guid orderId, SessionStart request, ClaimsPrincipal user,
        IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        if (Parse(request.StartsAt) is not { } startsAt)
            return Invalid("startsAt", "Escolha um dos horários livres.");
        var db = outbox.DbContext;
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var order = await OrderEndpoints.LockAsync(db, orderId, ct);
        if (order is null)
            return Results.NotFound();
        var started = await db.Bookings.AnyAsync(b => b.OrderId == orderId
            && (b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.Done || b.Status == BookingStatus.NoShow), ct);
        if (!started || await Sessions.NextNumberAsync(db, order, ct) is not { } number)
            return Conflict("Este pedido não tem sessão para o estúdio marcar.");
        if (await ScheduleEndpoints.AgendaOfAsync(db, ct) is not { } agenda)
            return ScheduleEndpoints.NoAgenda();

        await Sessions.LockAgendaAsync(db, tenantId, ct);
        var zone = await ZoneAsync(db, tenantId, ct);
        if (!FreeSlots.Offers(agenda.Schedule with { NoticeDays = 0 }, zone, order.Minutes!.Value, now,
                await Sessions.BusyAsync(db, now, null, ct), startsAt))
            return ScheduleEndpoints.SlotTaken();

        var endsAt = startsAt.AddMinutes(order.Minutes.Value);
        var booking = new Data.Booking
        {
            Id = Guid.CreateVersion7(), TenantId = tenantId, OrderId = orderId, ClientName = order.ClientName,
            ClientEmail = order.ClientEmail, StartsAt = startsAt, EndsAt = endsAt,
            BlockedUntil = endsAt.AddMinutes(agenda.Schedule.BreakMinutes ?? 0), SessionNumber = number,
            Status = BookingStatus.Confirmed, ProofDeadline = now, CreatedAt = now
        };
        order.Status = await Sessions.StatusOfAsync(db, order, booking, ct);
        order.UpdatedAt = now;
        db.Bookings.Add(booking);
        await PublishAsync(outbox, order, OrderChanged.SessionScheduled, now);
        try
        {
            await outbox.SaveChangesAndFlushMessagesAsync(ct);
        }
        catch (Exception e) when (ScheduleEndpoints.IsTakenSlot(e))
        {
            return ScheduleEndpoints.SlotTaken();
        }
        return Results.NoContent();
    }

    private static async Task<IResult> BlockAsync(BlockRequest request, ClaimsPrincipal user, BookingDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        if (!Date(request.From, out var from) || !Date(request.To, out var to) || to < from
            || to.DayNumber - from.DayNumber >= MaxBlockDays)
            return Invalid("to", $"Escolha um período de até {MaxBlockDays} dias.");
        if (!Time(request.FromTime, TimeOnly.MinValue, out var fromTime) | !Time(request.ToTime, TimeOnly.MinValue, out var toTime))
            return Invalid("fromTime", "Informe as horas como 09:00.");
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (note is { Length: > 120 })
            return Invalid("note", "A anotação pode ter até 120 caracteres.");
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        await Sessions.LockAgendaAsync(db, tenantId, ct);
        var zone = await ZoneAsync(db, tenantId, ct);
        var start = Instant(from.ToDateTime(fromTime), zone);
        // Sem hora de fim, vai até o fim do último dia.
        var end = Instant(string.IsNullOrEmpty(request.ToTime) ? to.AddDays(1).ToDateTime(TimeOnly.MinValue) : to.ToDateTime(toTime), zone);
        if (end <= start)
            return Invalid("to", "O fim precisa ser depois do começo.");
        if (end <= clock.GetUtcNow())
            return Invalid("to", "Esse período já passou.");
        if (await db.Bookings.AnyAsync(b => b.Status != BookingStatus.Expired && b.Status != BookingStatus.Canceled
                && b.StartsAt < end && start < b.EndsAt, ct))
            return Conflict("Há sessões nesse período. Remarque ou cancele antes de bloquear.");
        // Horário proposto e ainda sem resposta também está ocupado.
        if (await db.Bookings.AnyAsync(b => b.Status == BookingStatus.Confirmed && b.ProposedStartsAt < end
                && start < b.ProposedEndsAt, ct))
            return Conflict("Há um horário proposto nesse período, esperando o cliente. Espere a resposta ou cancele a sessão.");

        var block = new AgendaBlock { Id = Guid.CreateVersion7(), TenantId = tenantId, StartsAt = start, EndsAt = end, Note = note };
        db.AgendaBlocks.Add(block);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Created($"/v1/studio/blocks/{block.Id}", new { block.Id });
    }

    private static async Task<IResult> UnblockAsync(Guid blockId, ClaimsPrincipal user, BookingDbContext db,
        CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var removed = await db.AgendaBlocks.Where(b => b.Id == blockId).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        return removed == 0 ? Results.NotFound() : Results.NoContent();
    }

    /// <summary>A reserva e o pedido dela, travados nesta ordem, como na expiração e na conferência.</summary>
    private static async Task<(Data.Booking?, Order?)> LockSessionAsync(BookingDbContext db, Guid sessionId, CancellationToken ct)
    {
        var booking = await db.Bookings.FromSql($"SELECT * FROM bookings WHERE id = {sessionId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        return booking?.OrderId is { } orderId
            ? (booking, await OrderEndpoints.LockAsync(db, orderId, ct))
            : (null, null);
    }

    internal static async Task<TimeZoneInfo> ZoneAsync(BookingDbContext db, Guid tenantId, CancellationToken ct) =>
        TimeZoneInfo.FindSystemTimeZoneById(
            await db.Tenants.Where(t => t.Id == tenantId).Select(t => t.TimeZone).SingleAsync(ct));

    internal static DateTimeOffset Instant(DateTime local, TimeZoneInfo zone)
    {
        // Na virada do horário de verão há horas que não existem.
        if (zone.IsInvalidTime(local))
            local = local.AddHours(1);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    private static DateTimeOffset? Parse(string? value) =>
        DateTimeOffset.TryParseExact(value, Instants, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal,
            out var parsed)
            ? parsed.ToUniversalTime()
            : null;

    private static bool Date(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static bool Time(string? value, TimeOnly fallback, out TimeOnly time)
    {
        time = fallback;
        return string.IsNullOrEmpty(value)
            || TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }

    private static ValueTask PublishAsync(IDbContextOutbox<BookingDbContext> outbox, Order order, string change,
        DateTimeOffset now) =>
        outbox.PublishAsync(new OrderChanged(Guid.CreateVersion7(), now, order.TenantId, order.Id, change),
            new DeliveryOptions { PartitionKey = order.Id.ToString() });

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static IResult Conflict(string message) => Results.Problem(message, statusCode: StatusCodes.Status409Conflict);
}
