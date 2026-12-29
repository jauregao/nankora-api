using Nankora.Booking.Agenda;
using Nankora.Booking.Studio;

namespace Nankora.Tests;

public class FreeSlotsTests
{
    private static readonly TimeZoneInfo SaoPaulo = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    // 4 de janeiro de 2027 é uma segunda-feira.
    private static readonly DateOnly Monday = new(2027, 1, 4);
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static DraftSchedule Schedule(string from = "09:00", string to = "18:00", string? lunchFrom = null,
        string? lunchTo = null, int rest = 0, int notice = 0) =>
        new([new DraftDay(1, from, to)], lunchFrom, lunchTo, rest, notice, 3);

    private static DateTimeOffset At(DateOnly date, int hour, int minute = 0) =>
        new(date.Year, date.Month, date.Day, hour, minute, 0, TimeSpan.FromHours(-3));

    private static List<string> Hours(DraftSchedule schedule, int minutes, params Busy[] busy) =>
        FreeSlots.Between(schedule, SaoPaulo, minutes, Now, busy, Monday, Monday)
            .SelectMany(d => d.Starts).Select(s => s.ToString("HH:mm")).ToList();

    [Fact]
    public void Passos_de_30_minutos_e_a_sessao_inteira_cabe_no_expediente() =>
        Assert.Equal(["09:00", "09:30", "10:00"], Hours(Schedule("09:00", "12:00"), 120));

    [Fact]
    public void Os_horarios_saem_no_fuso_do_estudio()
    {
        var start = FreeSlots.Between(Schedule(), SaoPaulo, 60, Now, [], Monday, Monday)[0].Starts[0];

        Assert.Equal(At(Monday, 9), start);
        Assert.Equal(TimeSpan.FromHours(-3), start.Offset);
    }

    [Fact]
    public void A_sessao_nao_atravessa_o_almoco() =>
        Assert.Equal(["09:00", "09:30", "10:00", "13:00", "13:30", "14:00"],
            Hours(Schedule("09:00", "16:00", "12:00", "13:00"), 120));

    [Fact]
    public void A_folga_fica_depois_da_reserva_existente_e_depois_da_nova()
    {
        // Ocupado das 12h às 14h, com 30 min de folga gravados até 14h30.
        var busy = new Busy(At(Monday, 12), At(Monday, 14, 30));

        Assert.Equal(["09:00", "09:30", "10:00", "10:30", "14:30", "15:00", "15:30", "16:00", "16:30", "17:00"],
            Hours(Schedule(rest: 30), 60, busy));
    }

    [Fact]
    public void Dia_sem_expediente_ou_sessao_longa_demais_nao_tem_horario()
    {
        var tuesday = Monday.AddDays(1);

        Assert.Empty(FreeSlots.Between(Schedule(), SaoPaulo, 60, Now, [], tuesday, tuesday));
        Assert.Empty(Hours(Schedule("09:00", "12:00"), 240));
        Assert.Empty(Hours(Schedule(lunchFrom: "12:00", lunchTo: "13:00"), 360));
    }

    [Fact]
    public void Antecedencia_e_90_dias_limitam_o_calendario()
    {
        var days = FreeSlots.Between(Schedule(notice: 10), SaoPaulo, 60, Now, [], new(2026, 12, 1), new(2027, 12, 31));

        // Hoje é 28/12 (segunda): com 10 dias de antecedência, o primeiro é 11/01; o último cabe até 28/03.
        Assert.Equal(new DateOnly(2027, 1, 11), days[0].Date);
        Assert.Equal(new DateOnly(2027, 3, 22), days[^1].Date);
        Assert.All(days, d => Assert.Equal(DayOfWeek.Monday, d.Date.DayOfWeek));
    }

    [Fact]
    public void Hoje_so_oferece_o_que_ainda_nao_passou()
    {
        var today = new DateOnly(2026, 12, 28);

        var starts = FreeSlots.Between(Schedule("08:00", "11:00"), SaoPaulo, 60, Now, [], today, today);

        // 12h em UTC são 9h em São Paulo; o horário das 9h já começou.
        Assert.Equal(["09:30", "10:00"], starts.Single().Starts.Select(s => s.ToString("HH:mm")));
    }

    [Fact]
    public void So_aceita_marcar_o_que_o_calendario_ofereceria()
    {
        bool Offers(DateTimeOffset start) => FreeSlots.Offers(Schedule(), SaoPaulo, 60, Now, [], start);

        Assert.True(Offers(At(Monday, 10)));
        Assert.True(Offers(At(Monday, 10).ToUniversalTime()));
        Assert.False(Offers(At(Monday, 10, 15)));
        Assert.False(Offers(At(Monday, 18)));
        Assert.False(Offers(At(Monday.AddDays(1), 10)));
    }
}
