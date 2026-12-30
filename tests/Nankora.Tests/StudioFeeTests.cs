using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Nankora.Booking.Orders;
using Nankora.Booking.StudioFees;

namespace Nankora.Tests;

/// <summary>As contas da taxa do estúdio, sem banco (ADR 0030).</summary>
public class FeeRulesTests
{
    private static DateOnly Day(int month, int day) => new(2027, month, day);

    [Fact]
    public void Periodos_vao_de_segunda_a_domingo_por_quinzena_e_por_mes()
    {
        Assert.Equal((Day(1, 4), Day(1, 10)), FeeRules.PeriodOf("week", Day(1, 10)));
        Assert.Equal((Day(1, 11), Day(1, 17)), FeeRules.PeriodOf("week", Day(1, 11)));
        Assert.Equal((Day(1, 1), Day(1, 15)), FeeRules.PeriodOf("fortnight", Day(1, 15)));
        Assert.Equal((Day(2, 16), Day(2, 28)), FeeRules.PeriodOf("fortnight", Day(2, 16)));
        Assert.Equal((Day(2, 1), Day(2, 28)), FeeRules.PeriodOf("month", Day(2, 9)));
    }

    [Fact]
    public void O_vencimento_e_o_primeiro_dia_de_acerto_depois_do_periodo()
    {
        // Semana de 4 a 10 de janeiro, acerto às sextas: dia 15.
        Assert.Equal(Day(1, 15), FeeRules.DueOn("week", Day(1, 10), (int)DayOfWeek.Friday));
        // Acerto no próprio dia em que o período acaba fica para a semana seguinte.
        Assert.Equal(Day(1, 17), FeeRules.DueOn("week", Day(1, 10), (int)DayOfWeek.Sunday));
        Assert.Equal(Day(1, 18), FeeRules.DueOn("fortnight", Day(1, 15), (int)DayOfWeek.Monday));
        Assert.Equal(Day(2, 28), FeeRules.DueOn("month", Day(1, 31), 31));
        Assert.Equal(Day(2, 10), FeeRules.DueOn("month", Day(1, 31), 10));
    }

    [Fact]
    public void Cada_modelo_tem_a_sua_conta()
    {
        // Um projeto de R$ 900 em três sessões: cada uma vale R$ 300.
        FeeSession[] sessions = [new(Day(1, 4), 300), new(Day(1, 4), 300), new(Day(1, 8), 300)];
        Assert.Equal(270, FeeRules.Amount("percent", 30, sessions));
        Assert.Equal(160, FeeRules.Amount("day", 80, sessions));
        Assert.Equal(240, FeeRules.Amount("day", 80, sessions, days: 3));
        Assert.Equal(900, FeeRules.Amount("month", 900, sessions));
        Assert.Equal(900, FeeRules.Amount("month", 900, []));
        Assert.Equal(0, FeeRules.Amount("percent", 30, []));
    }
}

public class StudioFeeTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Studio => app.ClientFor(BookingApp.Ana);

    private static FeeSettings Weekly(decimal value = 30, bool reminder = false, string model = "percent") =>
        new(true, "Galpão 9", model, value, "week", (int)DayOfWeek.Friday, reminder, 2);

    private async Task Save(FeeSettings settings) =>
        (await Studio.PutAsJsonAsync("/v1/studio/fee", settings, Ct)).EnsureSuccessStatusCode();

    private async Task<FeeStatement> Statement() =>
        (await Studio.GetFromJsonAsync<FeeStatement>("/v1/studio/fee/statement", Ct))!;

    private Task<object?> Clean() => app.Sql("DELETE FROM studio_fee_charges; DELETE FROM studio_fees; SELECT 1");

    /// <summary>Como se a taxa tivesse sido ligada há várias semanas.</summary>
    private Task<object?> Since(int daysAgo) => app.Sql(
        $"UPDATE studio_fees SET charge_from = date_trunc('week', now() - interval '{daysAgo} days')::date RETURNING 1");

    /// <summary>Os testes dividem o banco: as sessões já feitas saem das contas e liberam o horário.</summary>
    private Task<object?> Shelve() => app.Sql(
        "UPDATE bookings SET status = 'Expirada' WHERE status = 'Concluida'; SELECT 1");

    /// <summary>Uma sessão de R$ 600 realizada há tantos dias.</summary>
    private async Task Done(int daysAgo, int hoursEarlier = 0)
    {
        var (_, order) = await app.Reserve();
        var id = order.Booking!.Id;
        (await app.Review(id, "approve")).EnsureSuccessStatusCode();
        await app.Sql($"""
            UPDATE bookings SET starts_at = now() - interval '{daysAgo} days {hoursEarlier} hours',
                ends_at = now() - interval '{daysAgo} days {hoursEarlier} hours' + interval '1 hour',
                blocked_until = now() - interval '{daysAgo} days {hoursEarlier} hours' + interval '2 hours'
            WHERE id = '{id}' RETURNING id
            """);
        (await Studio.PostAsync($"/v1/studio/sessions/{id}/complete", null, Ct)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Sem_configurar_nada_as_telas_vem_zeradas()
    {
        await Clean();
        var settings = (await Studio.GetFromJsonAsync<FeeSettings>("/v1/studio/fee", Ct))!;
        Assert.Equal((false, null, null), (settings.Enabled, settings.Model, settings.Value));
        var statement = await Statement();
        Assert.Equal((null, 0m, null), (statement.Fee, statement.Due, statement.Month));
        Assert.Empty(statement.Charges);
        var home = (await Studio.GetFromJsonAsync<HomeView>("/v1/studio/home", Ct))!;
        Assert.Null(home.Fee);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync("/v1/studio/fee", Ct)).StatusCode);

        var invalid = await Studio.PutAsJsonAsync("/v1/studio/fee",
            new FeeSettings(true, " ", "percent", 101, "week", 7, false, 0), Ct);
        var body = await invalid.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.All(new[] { "place", "value", "dueDay" }, field => Assert.Contains($"\"{field}\"", body));
    }

    [Fact]
    public async Task O_valor_digitado_substitui_o_calculado_e_a_sessao_atrasada_so_e_avisada()
    {
        await Clean();
        await Shelve();
        await Save(Weekly());
        await Since(28);
        await Done(21);
        var charge = Assert.Single((await Statement()).Charges);
        var path = $"/v1/studio/fee/charges/{charge.Id}";
        async Task<HttpStatusCode> Type(HttpClient client, decimal? amount) =>
            (await client.PutAsJsonAsync($"{path}/amount", new FeeAmount(amount), Ct)).StatusCode;
        async Task<(decimal, bool, int)> Shown() =>
            Assert.Single((await Statement()).Charges) is var c ? (c.Amount, c.Custom, c.LateSessions) : default;

        Assert.Equal(HttpStatusCode.BadRequest, await Type(Studio, 0));
        Assert.Equal(HttpStatusCode.NotFound, await Type(app.ClientFor(BookingApp.Bruno), 10));
        Assert.Equal(HttpStatusCode.NoContent, await Type(Studio, 150));
        Assert.Equal((150m, true, 0), await Shown());
        // O mês usa o valor digitado, se o período termina nele.
        var typed = await Statement();
        Assert.Equal(charge.To >= typed.Month!.From ? 150m : 0m, typed.Month.Fee);
        Assert.Equal(typed.Month.Realized - typed.Month.Fee, typed.Month.Keep);
        Assert.Equal(HttpStatusCode.NoContent, await Type(Studio, null));
        Assert.Equal((180m, false, 0), await Shown());

        // Paga, a sessão que entra depois só é avisada: o valor não muda.
        (await Studio.PostAsJsonAsync($"{path}/pay", new FeePayment(null, null, null, null), Ct)).EnsureSuccessStatusCode();
        await Done(21, hoursEarlier: 3);
        Assert.Equal((180m, false, 1), await Shown());
        Assert.Equal(HttpStatusCode.BadRequest, await Type(Studio, null));
        Assert.Equal(HttpStatusCode.NoContent, await Type(Studio, 360));
        Assert.Equal((360m, true, 0), await Shown());
        await Shelve();
    }

    [Fact]
    public async Task Periodo_fechado_nao_muda_com_a_taxa_e_o_pagamento_pode_ser_desfeito()
    {
        await Clean();
        await Save(Weekly());
        await Since(28);
        await Done(21);
        var closed = await Statement();
        var charge = Assert.Single(closed.Charges);
        Assert.Equal((180m, 180m, 1, 600m, 1), (charge.Amount, closed.Due, charge.Sessions, charge.SessionsValue, charge.Days));

        // A mudança vale dali em diante; o outro estúdio não vê nem paga a cobrança.
        await Save(Weekly(value: 100, model: "day"));
        Assert.Equal(("percent", 180m), Assert.Single((await Statement()).Charges) is var same ? (same.Model, same.Amount) : default);
        var pay = $"/v1/studio/fee/charges/{charge.Id}/pay";
        var other = app.ClientFor(BookingApp.Bruno);
        Assert.Empty((await other.GetFromJsonAsync<FeeStatement>("/v1/studio/fee/statement", Ct))!.Charges);
        Assert.Equal(HttpStatusCode.NotFound,
            (await other.PostAsJsonAsync(pay, new FeePayment(null, null, null, null), Ct)).StatusCode);

        // Dias só se corrigem no modelo por dia.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Studio.PostAsJsonAsync(pay, new FeePayment(null, null, null, 2), Ct)).StatusCode);
        (await Studio.PostAsJsonAsync(pay, new FeePayment(null, null, "Pix", null), Ct)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict,
            (await Studio.PostAsJsonAsync(pay, new FeePayment(null, null, null, null), Ct)).StatusCode);
        var paid = await Statement();
        Assert.Equal((0m, 180m, "Pix", paid.Today), paid.Charges.Single() is var p ? (paid.Due, p.Amount, p.Note, p.PaidOn!.Value) : default);

        (await Studio.DeleteAsync(pay, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(180m, (await Statement()).Due);

        // Desligar tira do Início e guarda o histórico; religar não cobra o intervalo.
        await Save(new FeeSettings(false, null, null, null, null, null, false, 0));
        Assert.Null((await Studio.GetFromJsonAsync<HomeView>("/v1/studio/home", Ct))!.Fee);
        Assert.Equal((false, 1), await Statement() is var off ? (off.Fee!.Enabled, off.Charges.Count) : default);

        // O arquivo do estúdio leva a taxa e as cobranças (ADR 0028).
        await using var zip = await Studio.GetStreamAsync("/v1/studio/data", Ct);
        var buffer = new MemoryStream();
        await zip.CopyToAsync(buffer, Ct);
        using var archive = new ZipArchive(buffer);
        using var reader = new StreamReader(archive.GetEntry("dados.json")!.Open());
        var data = await reader.ReadToEndAsync(Ct);
        Assert.Contains("\"studioFeeCharges\"", data);
        Assert.Contains("Galp", data);
    }

    [Fact]
    public async Task O_lembrete_sai_uma_vez_e_nao_sai_depois_de_pago()
    {
        await Clean();
        await Save(Weekly(value: 900, reminder: true, model: "month"));
        // Mensal fixo: a cobrança existe mesmo sem sessão.
        await app.Sql("UPDATE studio_fees SET charge_from = (date_trunc('month', now()) - interval '1 month')::date RETURNING 1");
        var charge = (await Statement()).Charges.Single();
        Assert.Equal((900m, 0), (charge.Amount, charge.Sessions));

        var service = app.Services.GetRequiredService<FeeReminderService>();
        var today = (await Statement()).Today;
        async Task Due(DateOnly on) =>
            await app.Sql($"UPDATE studio_fee_charges SET due_on = '{on:yyyy-MM-dd}' WHERE id = '{charge.Id}' RETURNING 1");
        Task<object?> Sent() => app.Sql($"""
            SELECT concat((reminded_before_at IS NOT NULL)::int, (reminded_due_at IS NOT NULL)::int)
            FROM studio_fee_charges WHERE id = '{charge.Id}'
            """);

        await Due(today.AddDays(3));
        await service.ApplyAsync(Ct);
        Assert.Equal("00", await Sent());
        await Due(today.AddDays(2));
        await service.ApplyAsync(Ct);
        await service.ApplyAsync(Ct);
        Assert.Equal("10", await Sent());
        await Due(today);
        await service.ApplyAsync(Ct);
        await service.ApplyAsync(Ct);
        Assert.Equal("11", await Sent());

        var events = Consume("StudioFeeReminderDue", charge.Id);
        Assert.Equal(2, events.Count);
        Assert.All(events, e => Contract.AssertValid("StudioFeeReminderDue", e));

        var contact = $"/internal/v1/studio-fee/charges/{charge.Id}/contact?tenantId={BookingApp.Ana}";
        var internalClient = app.ClientWith(new System.Security.Claims.Claim("roles", "booking-internal"));
        Assert.True((await internalClient.GetFromJsonAsync<FeeContact>(contact, Ct))!.Open);
        (await Studio.PostAsJsonAsync($"/v1/studio/fee/charges/{charge.Id}/pay", new FeePayment(null, null, null, null), Ct))
            .EnsureSuccessStatusCode();
        Assert.False((await internalClient.GetFromJsonAsync<FeeContact>(contact, Ct))!.Open);

        // Paga, ou já vencida, não é lembrada.
        await app.Sql($"UPDATE studio_fee_charges SET reminded_before_at = NULL, reminded_due_at = NULL WHERE id = '{charge.Id}' RETURNING 1");
        await service.ApplyAsync(Ct);
        Assert.Equal("00", await Sent());
        (await Studio.DeleteAsync($"/v1/studio/fee/charges/{charge.Id}/pay", Ct)).EnsureSuccessStatusCode();
        await Due(today.AddDays(-1));
        await service.ApplyAsync(Ct);
        Assert.Equal("00", await Sent());
    }

    private List<string> Consume(string type, Guid key)
    {
        using var consumer = new ConsumerBuilder<string, string>(new ConsumerConfig
        {
            BootstrapServers = app.KafkaServers, GroupId = Guid.NewGuid().ToString(),
            AutoOffsetReset = AutoOffsetReset.Earliest
        }).Build();
        consumer.Subscribe("booking.events");
        var found = new List<string>();
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (found.Count < 2 && DateTime.UtcNow < deadline)
        {
            var next = consumer.Consume(TimeSpan.FromSeconds(1));
            if (next?.Message.Key == key.ToString() && next.Message.Value.Contains(type))
                found.Add(next.Message.Value);
        }
        return found;
    }
}
