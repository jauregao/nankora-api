using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Orders;

namespace Nankora.Booking.StudioFees;

/// <summary><c>FirstDay</c> e <c>LastDay</c> são os das sessões; sem sessão, ficam nulos.</summary>
public record ChargeView(Guid Id, DateOnly From, DateOnly To, DateOnly? FirstDay, DateOnly? LastDay, DateOnly DueOn,
    string Place, string Model, decimal Value, int Sessions, decimal SessionsValue, int Days, decimal Amount,
    DateOnly? PaidOn, string? Note, bool Custom, int LateSessions);

/// <summary>A conta da semana no Início: uma previsão sobre as sessões marcadas.</summary>
public record WeekFee(string Model, decimal Value, int Days, decimal Amount, decimal Keep);

/// <summary><c>Week</c> é nulo na taxa fixa por mês, que não se divide por semana.</summary>
public record HomeFee(string Place, DateOnly Today, IReadOnlyList<ChargeView> Due, WeekFee? Week);

/// <summary>As cobranças de um estúdio. Tudo aqui exige a transação do estúdio.</summary>
public static class FeeLedger
{
    public const int MaxCharges = 60;

    public static DateOnly Day(DateTimeOffset moment, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, zone).DateTime);

    /// <summary>A taxa, travada até o fim da transação: duas leituras juntas não fecham o mesmo período.</summary>
    public static Task<StudioFee?> LockAsync(BookingDbContext db, CancellationToken ct) =>
        db.StudioFees.FromSql($"SELECT * FROM studio_fees FOR UPDATE").SingleOrDefaultAsync(ct);

    /// <summary>
    /// Fecha os períodos que já terminaram, com o modelo e o valor de agora. Roda antes de qualquer mudança na
    /// taxa, para o que já passou não mudar.
    /// </summary>
    public static async Task<StudioFee?> CloseDueAsync(BookingDbContext db, DateOnly today, CancellationToken ct)
    {
        if (await LockAsync(db, ct) is not { } fee || !fee.Enabled)
            return await db.StudioFees.SingleOrDefaultAsync(ct);
        while (FeeRules.PeriodOf(fee.Cycle, fee.ChargeFrom).To is var to && to < today)
        {
            db.StudioFeeCharges.Add(new StudioFeeCharge
            {
                Id = Guid.CreateVersion7(), TenantId = fee.TenantId, PeriodFrom = fee.ChargeFrom, PeriodTo = to,
                DueOn = FeeRules.DueOn(fee.Cycle, to, fee.DueDay), Place = fee.Place, Model = fee.Model, Value = fee.Value
            });
            fee.ChargeFrom = to.AddDays(1);
        }
        await db.SaveChangesAsync(ct);
        return fee;
    }

    /// <summary>As sessões realizadas entre os dois dias, inclusive.</summary>
    public static async Task<List<FeeSession>> DoneAsync(BookingDbContext db, TimeZoneInfo zone, DateOnly from,
        DateOnly to, CancellationToken ct)
    {
        var start = SessionEndpoints.Instant(from.ToDateTime(TimeOnly.MinValue), zone);
        var end = SessionEndpoints.Instant(to.AddDays(1).ToDateTime(TimeOnly.MinValue), zone);
        var found = await (
            from b in db.Bookings.AsNoTracking()
            join o in db.Orders.AsNoTracking() on b.OrderId equals (Guid?)o.Id
            where b.Status == BookingStatus.Done && b.StartsAt >= start && b.StartsAt < end
            select new { b.StartsAt, o.Price, o.Sessions }).ToListAsync(ct);
        return [.. found.Select(f => new FeeSession(Day(f.StartsAt, zone), (f.Price ?? 0) / f.Sessions))];
    }

    /// <summary>As cobranças com o total, da mais recente para a mais antiga. Sem valor e sem pagamento, ficam de fora.</summary>
    public static async Task<List<ChargeView>> ViewsAsync(BookingDbContext db, TimeZoneInfo zone,
        IReadOnlyList<StudioFeeCharge> charges, CancellationToken ct)
    {
        if (charges.Count == 0)
            return [];
        var done = await DoneAsync(db, zone, charges.Min(c => c.PeriodFrom), charges.Max(c => c.PeriodTo), ct);
        return [.. charges.OrderByDescending(c => c.PeriodFrom)
            .Select(c => View(c, [.. done.Where(s => s.Day >= c.PeriodFrom && s.Day <= c.PeriodTo)]))
            .Where(v => v.PaidOn is not null || v.Amount > 0)];
    }

    private static ChargeView View(StudioFeeCharge c, List<FeeSession> sessions) => new(c.Id, c.PeriodFrom, c.PeriodTo,
        sessions.Count > 0 ? sessions.Min(s => s.Day) : null, sessions.Count > 0 ? sessions.Max(s => s.Day) : null,
        c.DueOn, c.Place, c.Model, c.Value, sessions.Count, Math.Round(sessions.Sum(s => s.Value), 2),
        c.PaidDays ?? sessions.Select(s => s.Day).Distinct().Count(),
        c.PaidAmount ?? c.CustomAmount ?? FeeRules.Amount(c.Model, c.Value, sessions), c.PaidOn, c.Note,
        c.CustomAmount is not null,
        // Na fixa do mês, uma sessão a mais não muda o valor: não há o que avisar.
        c.PaidOn is null || c.Model == FeeRules.PerMonth ? 0 : Math.Max(0, sessions.Count - (c.PaidSessions ?? sessions.Count)));

    /// <summary>
    /// O que o Início mostra com a taxa ligada: o que está a pagar, do vencimento mais antigo em diante, e a
    /// previsão sobre as sessões da semana.
    /// </summary>
    public static async Task<HomeFee?> HomeAsync(BookingDbContext db, TimeZoneInfo zone, DateOnly today,
        IReadOnlyList<FeeSession> week, CancellationToken ct)
    {
        if (await CloseDueAsync(db, today, ct) is not { Enabled: true } fee)
            return null;
        var open = await db.StudioFeeCharges.AsNoTracking().Where(c => c.PaidOn == null)
            .OrderByDescending(c => c.PeriodFrom).Take(MaxCharges).ToListAsync(ct);
        var due = await ViewsAsync(db, zone, open, ct);
        WeekFee? forecast = null;
        if (fee.Model != FeeRules.PerMonth)
        {
            var amount = FeeRules.Amount(fee.Model, fee.Value, week);
            forecast = new WeekFee(fee.Model, fee.Value, week.Select(s => s.Day).Distinct().Count(), amount,
                Math.Round(week.Sum(s => s.Value), 2) - amount);
        }
        return new HomeFee(fee.Place, today, [.. due.OrderBy(v => v.DueOn)], forecast);
    }
}
