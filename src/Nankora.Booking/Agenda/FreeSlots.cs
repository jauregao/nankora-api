using System.Globalization;
using Nankora.Booking.Studio;

namespace Nankora.Booking.Agenda;

/// <summary>Um intervalo já tomado: do início da sessão até o fim da folga que vem depois dela.</summary>
public record Busy(DateTimeOffset From, DateTimeOffset Until);

/// <summary>Os horários em que uma sessão cabe num dia, no fuso do estúdio.</summary>
public record FreeDay(DateOnly Date, IReadOnlyList<DateTimeOffset> Starts);

/// <summary>
/// Horários livres a partir da agenda que o tatuador informou (dias, horas, almoço, folga e antecedência).
/// Só calcula: quem garante que dois clientes não ficam com o mesmo horário é o banco (ADR 0006).
/// </summary>
public static class FreeSlots
{
    public const int DaysAhead = 90;
    private const int StepMinutes = 30;

    /// <summary>Dias com ao menos um horário, de <paramref name="from"/> a <paramref name="to"/>, inclusive.</summary>
    public static IReadOnlyList<FreeDay> Between(DraftSchedule schedule, TimeZoneInfo zone, int durationMinutes,
        DateTimeOffset now, IReadOnlyCollection<Busy> busy, DateOnly from, DateOnly to)
    {
        var (first, last) = Window(schedule, zone, now);
        var days = new List<FreeDay>();
        for (var date = from > first ? from : first; date <= (to < last ? to : last); date = date.AddDays(1))
        {
            var starts = On(schedule, zone, durationMinutes, now, busy, date);
            if (starts.Count > 0)
                days.Add(new FreeDay(date, starts));
        }
        return days;
    }

    /// <summary>Se este é um dos horários que o calendário ofereceria agora.</summary>
    public static bool Offers(DraftSchedule schedule, TimeZoneInfo zone, int durationMinutes, DateTimeOffset now,
        IReadOnlyCollection<Busy> busy, DateTimeOffset start)
    {
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, zone).DateTime);
        return Between(schedule, zone, durationMinutes, now, busy, date, date)
            .Any(day => day.Starts.Contains(start));
    }

    /// <summary>Primeiro e último dia que podem ser marcados.</summary>
    public static (DateOnly First, DateOnly Last) Window(DraftSchedule schedule, TimeZoneInfo zone, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        return (today.AddDays(schedule.NoticeDays ?? 0), today.AddDays(DaysAhead));
    }

    private static List<DateTimeOffset> On(DraftSchedule schedule, TimeZoneInfo zone, int durationMinutes,
        DateTimeOffset now, IReadOnlyCollection<Busy> busy, DateOnly date)
    {
        var starts = new List<DateTimeOffset>();
        var day = schedule.Days?.FirstOrDefault(d => d.Day == (int)date.DayOfWeek);
        if (day is null || durationMinutes <= 0 || Minutes(day.From) is not { } open || Minutes(day.To) is not { } close)
            return starts;

        var lunchFrom = Minutes(schedule.LunchFrom);
        var lunchTo = Minutes(schedule.LunchTo);
        var rest = TimeSpan.FromMinutes(schedule.BreakMinutes ?? 0);
        var duration = TimeSpan.FromMinutes(durationMinutes);
        for (var minute = open; minute + durationMinutes <= close; minute += StepMinutes)
        {
            if (lunchFrom is { } lunch && lunchTo is { } back && minute < back && lunch < minute + durationMinutes)
                continue;
            var local = date.ToDateTime(TimeOnly.MinValue).AddMinutes(minute);
            // Na virada do horário de verão há horas que não existem.
            if (zone.IsInvalidTime(local))
                continue;
            var start = new DateTimeOffset(local, zone.GetUtcOffset(local));
            var until = start + duration + rest;
            if (start > now && !busy.Any(b => start < b.Until && b.From < until))
                starts.Add(start);
        }
        return starts;
    }

    private static int? Minutes(string? time) =>
        TimeOnly.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)
            ? value.Hour * 60 + value.Minute
            : null;
}
