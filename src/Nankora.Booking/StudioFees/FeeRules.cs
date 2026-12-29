namespace Nankora.Booking.StudioFees;

/// <summary>Uma sessão realizada: o dia, no fuso do estúdio, e o quanto do orçamento cabe a ela.</summary>
public record FeeSession(DateOnly Day, decimal Value);

/// <summary>As contas da taxa (ADR 0030), sem banco.</summary>
public static class FeeRules
{
    public const string PerDay = "day";
    public const string PerMonth = "month";
    public const string Percent = "percent";

    public const string Weekly = "week";
    public const string Fortnightly = "fortnight";
    public const string Monthly = "month";

    /// <summary>A semana (de segunda a domingo), a quinzena ou o mês que contém o dia.</summary>
    public static (DateOnly From, DateOnly To) PeriodOf(string cycle, DateOnly day)
    {
        if (cycle == Weekly)
        {
            var monday = day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
            return (monday, monday.AddDays(6));
        }
        var first = new DateOnly(day.Year, day.Month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        if (cycle != Fortnightly)
            return (first, last);
        return day.Day <= 15 ? (first, first.AddDays(14)) : (first.AddDays(15), last);
    }

    /// <summary>O primeiro dia de acerto depois de o período terminar.</summary>
    public static DateOnly DueOn(string cycle, DateOnly periodTo, int dueDay)
    {
        if (cycle != Monthly)
        {
            var wait = (dueDay - (int)periodTo.DayOfWeek + 7) % 7;
            return periodTo.AddDays(wait == 0 ? 7 : wait);
        }
        var next = new DateOnly(periodTo.Year, periodTo.Month, 1).AddMonths(1);
        return new DateOnly(next.Year, next.Month, Math.Min(dueDay, DateTime.DaysInMonth(next.Year, next.Month)));
    }

    /// <summary>
    /// Quanto se deve sobre essas sessões. Por dia, o tatuador pode corrigir o número de dias; por mês, o valor
    /// é fixo, com ou sem sessão.
    /// </summary>
    public static decimal Amount(string model, decimal value, IReadOnlyCollection<FeeSession> sessions, int? days = null) =>
        Math.Round(model switch
        {
            PerDay => value * (days ?? sessions.Select(s => s.Day).Distinct().Count()),
            PerMonth => value,
            _ => sessions.Sum(s => s.Value) * value / 100
        }, 2, MidpointRounding.AwayFromZero);
}
