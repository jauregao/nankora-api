using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Agenda;
using Nankora.Booking.Data;
using Nankora.Booking.Studio;

namespace Nankora.Booking.Orders;

/// <summary>
/// Regras das sessões de um pedido (ADR 0027): qual vale agora, em que situação o pedido fica e o que está
/// tomado na agenda. Tudo aqui exige a transação do estúdio.
/// </summary>
public static class Sessions
{
    private const int DefaultReplyDays = 3;

    /// <summary>A que espera alguma ação; senão a próxima marcada; senão a última que aconteceu.</summary>
    public static Data.Booking? Current(IReadOnlyList<Data.Booking>? bookings)
    {
        var live = (bookings ?? []).Where(b => !BookingStatus.IsDead(b.Status)).ToList();
        return live.FirstOrDefault(b => b.Status is BookingStatus.Reviewing or BookingStatus.Rejected)
            ?? live.Where(b => b.Status == BookingStatus.Confirmed).MinBy(b => b.StartsAt)
            ?? live.MaxBy(b => b.SessionNumber);
    }

    /// <summary>A situação do pedido pelas sessões dele. As que estão em memória valem como estão.</summary>
    public static async Task<string> StatusOfAsync(BookingDbContext db, Order order, Data.Booking changed, CancellationToken ct)
    {
        var bookings = await db.Bookings.Where(b => b.OrderId == order.Id && b.Id != changed.Id).ToListAsync(ct);
        bookings.Add(changed);
        var live = bookings.Where(b => !BookingStatus.IsDead(b.Status)).ToList();
        if (live.Any(b => b.Status == BookingStatus.Reviewing))
            return OrderStatus.Reviewing;
        if (live.Any(b => b.Status == BookingStatus.Rejected))
            return OrderStatus.ProofRejected;
        if (live.Any(b => b.Status == BookingStatus.Confirmed))
            return OrderStatus.Confirmed;
        var spent = live.Where(b => b.Status is BookingStatus.Done or BookingStatus.NoShow).ToList();
        if (spent.Count < order.Sessions)
            return OrderStatus.Approved;
        return spent.MaxBy(b => b.StartsAt)!.Status == BookingStatus.NoShow ? OrderStatus.NoShow : OrderStatus.Done;
    }

    /// <summary>O número da próxima sessão a marcar, ou nulo se todas já têm horário.</summary>
    public static async Task<int?> NextNumberAsync(BookingDbContext db, Order order, CancellationToken ct)
    {
        var used = await db.Bookings.AsNoTracking()
            .Where(b => b.OrderId == order.Id && b.Status != BookingStatus.Expired && b.Status != BookingStatus.Canceled)
            .Select(b => b.SessionNumber).ToListAsync(ct);
        return Enumerable.Range(1, order.Sessions).Except(used).Select(n => (int?)n).FirstOrDefault();
    }

    /// <summary>Reservas, horários propostos e bloqueios que ainda não passaram.</summary>
    public static async Task<List<Busy>> BusyAsync(BookingDbContext db, DateTimeOffset now, Guid? except, CancellationToken ct)
    {
        var bookings = await db.Bookings.AsNoTracking()
            .Where(b => b.Status != BookingStatus.Expired && b.Status != BookingStatus.Canceled && b.Id != except
                && (b.BlockedUntil > now || b.ProposedEndsAt > now))
            .ToListAsync(ct);
        var blocks = await db.AgendaBlocks.AsNoTracking().Where(b => b.EndsAt > now)
            .Select(b => new Busy(b.StartsAt, b.EndsAt)).ToListAsync(ct);
        return
        [
            .. bookings.Select(b => new Busy(b.StartsAt, b.BlockedUntil)),
            // O horário proposto fica guardado até o cliente responder.
            .. bookings.Where(b => b.ProposedStartsAt is not null)
                .Select(b => new Busy(b.ProposedStartsAt!.Value, b.ProposedEndsAt!.Value)),
            .. blocks
        ];
    }

    /// <summary>
    /// Uma mudança na agenda de cada vez por estúdio: a exclusion constraint não enxerga bloqueios nem
    /// propostas. Sempre depois de travar a reserva e o pedido.
    /// </summary>
    public static Task LockAgendaAsync(BookingDbContext db, Guid tenantId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({tenantId.ToString()}, 1))", ct);

    /// <summary>Em quantos dias um pedido sem resposta expira.</summary>
    public static async Task<int> ReplyDaysAsync(BookingDbContext db, CancellationToken ct)
    {
        var json = await db.StudioSettings.AsNoTracking().Select(s => s.Data).SingleOrDefaultAsync(ct);
        var data = json is null ? null : JsonSerializer.Deserialize<OnboardingData>(json, JsonSerializerOptions.Web);
        return data?.Schedule?.ReplyDays is int days and > 0 ? days : DefaultReplyDays;
    }
}
