using System.Net;
using System.Net.Http.Json;
using Nankora.Booking.Expiration;
using Nankora.Booking.Health;
using Nankora.Booking.Orders;
using Microsoft.Extensions.DependencyInjection;

namespace Nankora.Tests;

/// <summary>O painel do tatuador: sessões, calendário, bloqueios, Início e ficha de saúde (ADR 0027).</summary>
public class PanelTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Studio => app.ClientFor(BookingApp.Ana);

    private async Task<OrderView> Order(HttpClient customer, Guid id) =>
        (await customer.GetFromJsonAsync<OrderView>($"/v1/orders/{id}", Ct))!;

    private static object At(DateTimeOffset start) => new SessionStart(start.ToString("yyyy-MM-dd'T'HH:mm:sszzz"));

    private async Task<List<DateTimeOffset>> Free(HttpClient customer, Guid orderId) =>
        [.. (await customer.Availability(orderId)).Days.SelectMany(d => d.Starts)];

    private async Task<(HttpClient Customer, OrderView Order)> Confirmed(int sessions = 1)
    {
        var customer = app.Customer();
        var order = await app.ApprovedOrder(customer);
        if (sessions > 1)
            await app.Sql($"UPDATE orders SET sessions = {sessions} WHERE id = '{order.Id}' RETURNING sessions");
        var start = (await Free(customer, order.Id))[0];
        var booked = await (await customer.Book(order.Id, start)).OrderOf();
        (await app.Review(booked.Booking!.Id, "approve")).EnsureSuccessStatusCode();
        return (customer, await Order(customer, order.Id));
    }

    /// <summary>Leva a sessão para o passado, para poder concluir. Cada uma num dia, para não se sobreporem.</summary>
    private Task<object?> Past(Guid sessionId, int daysAgo) => app.Sql($"""
        UPDATE bookings SET starts_at = now() - interval '{daysAgo} days',
            ends_at = now() - interval '{daysAgo} days' + interval '1 hour',
            blocked_until = now() - interval '{daysAgo} days' + interval '2 hours'
        WHERE id = '{sessionId}' RETURNING id
        """);

    [Fact]
    public async Task Projeto_com_duas_sessoes_termina_na_ultima()
    {
        var customer = app.Customer();
        var order = await app.ApprovedOrder(customer);
        var approved = await (await Studio.GetAsync($"/v1/studio/orders/{order.Id}", Ct)).OrderOf();
        Assert.Equal(1, approved.Sessions);
        await app.Sql($"UPDATE orders SET sessions = 2 WHERE id = '{order.Id}' RETURNING sessions");

        // O sinal é por sessão: 30% de R$ 300.
        Assert.Equal(90m, (await customer.Availability(order.Id)).Deposit.Amount);
        var booked = await (await customer.Book(order.Id, (await Free(customer, order.Id))[0])).OrderOf();
        (await app.Review(booked.Booking!.Id, "approve")).EnsureSuccessStatusCode();

        var other = (await Studio.GetFromJsonAsync<List<DateTimeOffset>>(
            $"/v1/studio/slots?date={booked.Booking.StartsAt.AddDays(14):yyyy-MM-dd}&minutes=60", Ct))!;
        Assert.Equal(HttpStatusCode.NoContent,
            (await Studio.PostAsJsonAsync($"/v1/studio/orders/{order.Id}/sessions", At(other[0]), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await Studio.PostAsJsonAsync($"/v1/studio/orders/{order.Id}/sessions", At(other[^1]), Ct)).StatusCode);

        var both = (await Order(customer, order.Id)).History;
        Assert.Equal([1, 2], both.Select(s => s.SessionNumber));

        // Antes da hora não dá para concluir.
        Assert.Equal(HttpStatusCode.Conflict,
            (await Studio.PostAsync($"/v1/studio/sessions/{both[0].Id}/complete", null, Ct)).StatusCode);
        await Past(both[0].Id, 40);
        await Past(both[1].Id, 20);
        (await Studio.PostAsync($"/v1/studio/sessions/{both[0].Id}/complete", null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("Confirmada", (await Order(customer, order.Id)).Status);
        (await Studio.PostAsync($"/v1/studio/sessions/{both[1].Id}/no-show", null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("Falta", (await Order(customer, order.Id)).Status);
    }

    [Fact]
    public async Task Faturamento_separa_por_situacao_e_so_do_proprio_estudio()
    {
        // Os outros testes dividem o estúdio: cada sessão vai para um dia antigo, que só este consulta.
        var (_, done) = await Confirmed();
        await Past(done.Booking!.Id, 400);
        (await Studio.PostAsync($"/v1/studio/sessions/{done.Booking.Id}/complete", null, Ct)).EnsureSuccessStatusCode();
        var (_, confirmed) = await Confirmed();
        await Past(confirmed.Booking!.Id, 401);

        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        var url = $"/v1/studio/billing?from={day.AddDays(-403):yyyy-MM-dd}&to={day.AddDays(-398):yyyy-MM-dd}";
        var billing = (await Studio.GetFromJsonAsync<BillingView>(url, Ct))!;

        Assert.Equal(done.Price + confirmed.Price, billing.Total);
        Assert.Equal([("aguardando", 0), ("confirmado", 1), ("realizado", 1)],
            billing.Groups.Select(g => (g.Status, g.Sessions)));
        Assert.Equal(2, billing.Clients.Sum(c => c.Sessions));
        Assert.DoesNotContain("@", await Studio.GetStringAsync(url, Ct));
        Assert.Equal(0, (await app.ClientFor(BookingApp.Bruno).GetFromJsonAsync<BillingView>(url, Ct))!.Total);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Studio.GetAsync("/v1/studio/billing?from=2027-02-01&to=2027-01-01", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync(url, Ct)).StatusCode);
    }

    [Fact]
    public async Task Cancelar_libera_o_horario_e_o_cliente_marca_de_novo()
    {
        var (customer, order) = await Confirmed();
        var session = order.Booking!;

        var other = app.ClientFor(BookingApp.Bruno);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync($"/v1/studio/sessions/{session.Id}/cancel",
            new CancelSession("Não é meu"), Ct)).StatusCode);
        (await Studio.PostAsJsonAsync($"/v1/studio/sessions/{session.Id}/cancel", new CancelSession("Fiquei doente"), Ct))
            .EnsureSuccessStatusCode();

        var canceled = await Order(customer, order.Id);
        Assert.Equal(("Aprovado", "Cancelada", "Fiquei doente"),
            (canceled.Status, Assert.Single(canceled.History).Status, canceled.History[0].RejectionNote));
        var again = await (await customer.Book(order.Id, session.StartsAt)).OrderOf();
        Assert.Equal(("EmAnalise", 1), (again.Status, again.Booking!.SessionNumber));
    }

    [Fact]
    public async Task O_cliente_remarca_com_antecedencia_cancela_e_recusa_o_orcamento()
    {
        var (customer, order) = await Confirmed();
        var url = $"/v1/orders/{order.Id}";
        var stranger = app.Customer();
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsync($"{url}/cancel", null, Ct)).StatusCode);
        // Com o horário marcado, já não dá para recusar o orçamento.
        Assert.Equal(HttpStatusCode.Conflict, (await customer.PostAsJsonAsync($"{url}/decline", new { }, Ct)).StatusCode);

        // Em cima da hora, não remarca; com folga, remarca.
        // De madrugada no estúdio, para não bater com as sessões dos outros testes.
        const string soon = "date_trunc('day', now(), 'UTC') + interval '27 hours'";
        await app.Sql($"UPDATE bookings SET starts_at = {soon}, ends_at = {soon} + interval '1 hour', blocked_until = {soon} + interval '2 hours' WHERE id = '{order.Booking!.Id}' RETURNING id");
        Assert.Equal(HttpStatusCode.Conflict, (await customer.GetAsync($"{url}/move", Ct)).StatusCode);
        await Past(order.Booking.Id, -40);
        var free = (await customer.GetFromJsonAsync<Availability>($"{url}/move", Ct))!;
        var next = free.Days[^1].Starts[0];
        var moved = await (await customer.PostAsJsonAsync($"{url}/move", new { startsAt = next }, Ct)).OrderOf();
        Assert.Equal(("Confirmada", next.ToUniversalTime()), (moved.Status, moved.Booking!.StartsAt.ToUniversalTime()));

        var canceled = await (await customer.PostAsync($"{url}/cancel", null, Ct)).OrderOf();
        Assert.Equal(("Aprovado", "Cancelada"), (canceled.Status, Assert.Single(canceled.History).Status));
        Assert.Equal(HttpStatusCode.BadRequest,
            (await customer.PostAsJsonAsync($"{url}/decline", new { text = new string('a', 501) }, Ct)).StatusCode);
        var declined = await (await customer.PostAsJsonAsync($"{url}/decline", new { text = "Preço" }, Ct)).OrderOf();
        Assert.Equal(("Desistido", "decline", "Preço"),
            (declined.Status, declined.Messages[^1].From, declined.Messages[^1].Text));
        Assert.Equal(HttpStatusCode.Conflict, (await customer.GetAsync($"{url}/availability", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await customer.PostAsync($"{url}/cancel", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Remarcar_so_vale_quando_o_cliente_aceita()
    {
        var (customer, order) = await Confirmed();
        var session = order.Booking!;
        var day = session.StartsAt.AddDays(7).ToString("yyyy-MM-dd");
        var free = (await Studio.GetFromJsonAsync<List<DateTimeOffset>>($"/v1/studio/slots?date={day}&minutes=60", Ct))!;

        (await Studio.PostAsJsonAsync($"/v1/studio/sessions/{session.Id}/reschedule", At(free[0]), Ct)).EnsureSuccessStatusCode();
        var proposed = (await Order(customer, order.Id)).Booking!;
        Assert.Equal((session.StartsAt, free[0]), (proposed.StartsAt, proposed.ProposedStartsAt!.Value));
        // O horário proposto fica guardado.
        var someone = app.Customer();
        Assert.DoesNotContain(free[0], await Free(someone, (await app.ApprovedOrder(someone)).Id));

        var declined = await (await customer.PostAsJsonAsync($"/v1/orders/{order.Id}/reschedule", new RescheduleAnswer(false), Ct)).OrderOf();
        Assert.Equal((session.StartsAt, null), (declined.Booking!.StartsAt, declined.Booking.ProposedStartsAt));

        (await Studio.PostAsJsonAsync($"/v1/studio/sessions/{session.Id}/reschedule", At(free[0]), Ct)).EnsureSuccessStatusCode();
        var accepted = await (await customer.PostAsJsonAsync($"/v1/orders/{order.Id}/reschedule", new RescheduleAnswer(true), Ct)).OrderOf();
        Assert.Equal((free[0], null), (accepted.Booking!.StartsAt, accepted.Booking.ProposedStartsAt));
    }

    [Fact]
    public async Task Bloqueio_tira_o_dia_e_nao_passa_por_cima_de_sessao()
    {
        var (_, booked) = await Confirmed();
        var customer = app.Customer();
        var order = await app.ApprovedOrder(customer);
        var day = DateOnly.FromDateTime((await Free(customer, order.Id))[^1].DateTime);

        var over = DateOnly.FromDateTime(booked.Booking!.StartsAt.DateTime).ToString("yyyy-MM-dd");
        Assert.Equal(HttpStatusCode.Conflict,
            (await Studio.PostAsJsonAsync("/v1/studio/blocks", new BlockRequest(over, over, null, null, null), Ct)).StatusCode);

        var text = day.ToString("yyyy-MM-dd");
        var created = await Studio.PostAsJsonAsync("/v1/studio/blocks", new BlockRequest(text, text, null, null, "Folga"), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.DoesNotContain(await Free(customer, order.Id), s => DateOnly.FromDateTime(s.DateTime) == day);

        var month = (await Studio.GetFromJsonAsync<CalendarView>($"/v1/studio/calendar?month={day:yyyy-MM}", Ct))!;
        var block = Assert.Single(month.Blocks);
        Assert.Equal("Folga", block.Note);
        Assert.Equal(HttpStatusCode.NotFound,
            (await app.ClientFor(BookingApp.Bruno).DeleteAsync($"/v1/studio/blocks/{block.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Studio.DeleteAsync($"/v1/studio/blocks/{block.Id}", Ct)).StatusCode);
        Assert.Contains(await Free(customer, order.Id), s => DateOnly.FromDateTime(s.DateTime) == day);
    }

    [Fact]
    public async Task Ficha_de_saude_e_cifrada_so_do_estudio_e_registra_a_abertura()
    {
        var (customer, order) = await Confirmed();
        var url = $"/v1/orders/{order.Id}/health";
        var form = new HealthForm(false, false, true, false, false, "Queloide no ombro", true);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await customer.PutAsJsonAsync(url, form with { Accepted = false }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await customer.PutAsJsonAsync(url, form, Ct)).StatusCode);
        Assert.True((await Order(customer, order.Id)).HasHealth);
        var stored = (byte[])(await app.Sql($"SELECT data FROM health_records WHERE order_id = '{order.Id}'"))!;
        Assert.DoesNotContain("Queloide", System.Text.Encoding.UTF8.GetString(stored));

        Assert.Equal(HttpStatusCode.NotFound, (await app.Customer().GetAsync(url, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await app.ClientFor(BookingApp.Bruno).GetAsync($"/v1/studio/orders/{order.Id}/health", Ct)).StatusCode);
        var seen = (await Studio.GetFromJsonAsync<HealthView>($"/v1/studio/orders/{order.Id}/health", Ct))!;
        Assert.Equal((true, "Queloide no ombro"), (seen.Keloid, seen.Notes));
        Assert.Equal(1L, await app.Sql($"SELECT count(*) FROM health_accesses WHERE order_id = '{order.Id}'"));

        Assert.Equal(HttpStatusCode.NoContent, (await customer.DeleteAsync(url, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await Studio.GetAsync($"/v1/studio/orders/{order.Id}/health", Ct)).StatusCode);
    }

    [Fact]
    public async Task Inicio_mostra_o_que_espera_e_o_pedido_sem_resposta_expira()
    {
        var (customer, waiting) = await app.Reserve();
        var form = new MultipartFormDataContent
        {
            {
                new StringContent("""{"clientName":"Bia","idea":"Flash de cobra","bodyPart":"braco","widthCm":10,"heightCm":10,"color":false,"shading":false,"adultConfirmed":true}"""),
                "data"
            }
        };
        var sent = await (await customer.PostAsync("/v1/orders/ana", form, Ct)).OrderOf();

        var home = (await Studio.GetFromJsonAsync<HomeView>("/v1/studio/home", Ct))!;
        Assert.Contains(home.Proofs, p => p.OrderId == waiting.Id && p.Deposit == 180m);
        Assert.Contains(home.Orders, o => o.OrderId == sent.Id && o.Title == "Flash de cobra");

        await app.Sql($"UPDATE orders SET updated_at = now() - interval '4 days' WHERE id = '{sent.Id}' RETURNING id");
        await app.Services.GetRequiredService<ExpirationService>().ExpireDueAsync(Ct);
        Assert.Equal("Expirado", (await Order(customer, sent.Id)).Status);
    }
}
