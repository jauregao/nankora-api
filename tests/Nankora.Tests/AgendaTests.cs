using System.Net;
using System.Net.Http.Json;
using Nankora.Booking.Orders;

namespace Nankora.Tests;

/// <summary>Marcar o horário de um pedido aprovado (ADR 0006 e 0026).</summary>
public class AgendaTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task So_pedido_aprovado_ve_os_horarios_o_pix_e_o_sinal()
    {
        var customer = app.Customer();
        var order = await app.ApprovedOrder(customer, minutes: 180);

        var availability = await customer.Availability(order.Id);

        Assert.Equal((180, "America/Sao_Paulo"), (availability.Minutes, availability.TimeZone));
        // 30% de R$ 600, a regra da Ana.
        Assert.Equal((180m, "ana@nankora.test", "Ana Souza"),
            (availability.Deposit.Amount, availability.Deposit.PixKey, availability.Deposit.PixName));
        Assert.All(availability.Days, day => Assert.NotEqual(DayOfWeek.Sunday, day.Date.DayOfWeek));
        Assert.All(availability.Days.SelectMany(d => d.Starts), start => Assert.Equal(TimeSpan.FromHours(-3), start.Offset));
        Assert.Equal(HttpStatusCode.NotFound,
            (await app.Customer().GetAsync($"/v1/orders/{order.Id}/availability", Ct)).StatusCode);

        await (await customer.Book(order.Id, availability.Days[0].Starts[0])).OrderOf();
        Assert.Equal(HttpStatusCode.Conflict,
            (await customer.GetAsync($"/v1/orders/{order.Id}/availability", Ct)).StatusCode);
    }

    [Fact]
    public async Task Marcado_o_pedido_vai_para_analise_com_o_sinal_e_o_fim_da_sessao()
    {
        var customer = app.Customer();
        var order = await app.ApprovedOrder(customer, minutes: 120);
        var start = (await customer.Availability(order.Id)).Days[5].Starts[0];

        var booked = await (await customer.Book(order.Id, start)).OrderOf();

        Assert.Equal("EmAnalise", booked.Status);
        Assert.Equal((start, start.AddHours(2), 180m, "EmAnalise"),
            (booked.Booking!.StartsAt, booked.Booking.EndsAt, booked.Booking.Deposit, booked.Booking.Status));
        var mine = await customer.GetFromJsonAsync<List<OrderView>>("/v1/orders", Ct);
        Assert.Equal(booked.Booking.Id, Assert.Single(mine!).Booking!.Id);
        var studio = await app.ClientFor(BookingApp.Ana).GetFromJsonAsync<OrderView>($"/v1/studio/orders/{order.Id}", Ct);
        Assert.Equal(start, studio!.Booking!.StartsAt);
        Assert.Equal(HttpStatusCode.Conflict, (await customer.Book(order.Id, start.AddDays(7))).StatusCode);
    }

    [Fact]
    public async Task De_muitos_clientes_no_mesmo_horario_so_um_fica_com_ele()
    {
        var customers = new List<(HttpClient Client, Guid Order)>();
        for (var i = 0; i < 8; i++)
        {
            var client = app.Customer();
            customers.Add((client, (await app.ApprovedOrder(client)).Id));
        }
        var start = (await customers[0].Client.Availability(customers[0].Order)).Days[10].Starts[0];

        var responses = await Task.WhenAll(customers.Select(c => c.Client.Book(c.Order, start)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(7, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task A_folga_entre_sessoes_tambem_fica_tomada()
    {
        var first = app.Customer();
        var second = app.Customer();
        var one = await app.ApprovedOrder(first);
        var two = await app.ApprovedOrder(second);
        var day = (await first.Availability(one.Id)).Days[20];
        var start = day.Starts[0]; // 10:00; a sessão de 1 h com 30 min de folga ocupa até 11:30

        await (await first.Book(one.Id, start)).OrderOf();

        var after = (await second.Availability(two.Id)).Days.Single(d => d.Date == day.Date);
        Assert.DoesNotContain(start.AddHours(1), after.Starts);
        Assert.Equal(HttpStatusCode.Conflict, (await second.Book(two.Id, start.AddHours(1))).StatusCode);
        // O banco garante o mesmo, sem depender da conta feita antes.
        var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => app.Sql($"""
            INSERT INTO bookings (id, tenant_id, client_name, client_email, starts_at, ends_at, blocked_until, status,
                proof_deadline, created_at, proof_attempts, reminders_sent)
            VALUES ('{Guid.CreateVersion7()}', '{BookingApp.Ana}', 'x', 'x@x.test', '{start.AddHours(1):O}',
                '{start.AddHours(2):O}', '{start.AddHours(2):O}', 'EmAnalise', now(), now(), 0, 0)
            """));
        Assert.Equal(Npgsql.PostgresErrorCodes.ExclusionViolation, error.SqlState);
        await (await second.Book(two.Id, start.AddMinutes(180))).OrderOf();
    }

    [Theory]
    [InlineData(10)] // fora dos passos de meia hora
    [InlineData(-60)] // antes do expediente
    [InlineData(120)] // no almoço
    public async Task Horario_que_o_calendario_nao_oferece_e_recusado(int minutesAfterOpening)
    {
        var customer = app.Customer();
        var order = await app.ApprovedOrder(customer);
        var open = (await customer.Availability(order.Id)).Days[30].Starts[0];

        var response = await customer.Book(order.Id, open.AddMinutes(minutesAfterOpening));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Sem_fuso_sem_comprovante_ou_com_arquivo_errado_nao_marca()
    {
        var customer = app.Customer();
        var order = await app.ApprovedOrder(customer);
        var start = (await customer.Availability(order.Id)).Days[31].Starts[0];
        var noOffset = new MultipartFormDataContent
        {
            { new StringContent(start.ToString("yyyy-MM-dd'T'HH:mm:ss")), "startsAt" },
            { new ByteArrayContent(Scheduling.Pdf), "file", "a.pdf" }
        };

        Assert.Equal(HttpStatusCode.BadRequest,
            (await customer.PostAsync($"/v1/orders/{order.Id}/booking", noOffset, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await customer.Book(order.Id, start, "<html>"u8.ToArray())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await customer.Book(order.Id, start, [])).StatusCode);
        Assert.Equal("Aprovado",
            (await customer.GetFromJsonAsync<OrderView>($"/v1/orders/{order.Id}", Ct))!.Status);
    }

    [Fact]
    public async Task Reenvio_com_a_mesma_chave_nao_marca_duas_vezes()
    {
        var customer = app.Customer();
        var order = await app.ApprovedOrder(customer);
        var start = (await customer.Availability(order.Id)).Days[32].Starts[0];
        var key = Guid.NewGuid().ToString();

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => customer.Book(order.Id, start, key: key)));
        var ids = new List<Guid>();
        foreach (var response in responses)
            ids.Add((await response.OrderOf()).Booking!.Id);

        Assert.Single(ids.Distinct());
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await customer.Book(order.Id, start.AddHours(3), key: key)).StatusCode);
    }
}
