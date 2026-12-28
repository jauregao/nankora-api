using System.Net;
using System.Net.Http.Json;
using System.Text;
using Nankora.Booking.Endpoints;

namespace Nankora.Tests;

public class AgendaTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Day(int day, int hour = 14) =>
        new DateTimeOffset(2090, 1, 1, hour, 0, 0, TimeSpan.Zero).AddDays(day);

    private Task<HttpResponseMessage> Book(DateTimeOffset start, int hours = 2, string slug = "ana",
        string? key = null, string name = "Cliente Teste")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/public/{slug}/bookings")
        {
            Content = JsonContent.Create(new CreateBookingRequest(name, "cliente@nankora.test", start, start.AddHours(hours)))
        };
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        return app.CreateClient().SendAsync(request, Ct);
    }

    private static async Task<Guid> IdOf(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<BookingResponse>(Ct))!.Id;
    }

    [Fact]
    public async Task De_muitos_pedidos_simultaneos_no_mesmo_horario_so_um_passa()
    {
        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Book(Day(1))));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(19, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Sobreposicao_parcial_e_recusada_e_horario_colado_ou_de_outro_tatuador_passa()
    {
        await IdOf(await Book(Day(2, 14)));

        Assert.Equal(HttpStatusCode.Conflict, (await Book(Day(2, 15))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Book(Day(2, 13))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Book(Day(2, 12), hours: 6)).StatusCode);
        await IdOf(await Book(Day(2, 16)));
        await IdOf(await Book(Day(2, 12)));
        await IdOf(await Book(Day(2, 14), slug: "bruno"));
    }

    [Fact]
    public async Task Repetir_com_a_mesma_chave_devolve_a_mesma_reserva()
    {
        var key = Guid.NewGuid().ToString();

        var first = await IdOf(await Book(Day(3), key: key));
        var again = await IdOf(await Book(Day(3), key: key));

        Assert.Equal(first, again);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Book(Day(3), key: key, name: "Outra Pessoa")).StatusCode);
        await IdOf(await Book(Day(4), slug: "bruno", key: key)); // a chave é por tatuador
    }

    [Fact]
    public async Task Reenvios_simultaneos_com_a_mesma_chave_criam_uma_reserva_so()
    {
        var key = Guid.NewGuid().ToString();

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Book(Day(5), key: key)));
        var ids = new List<Guid>();
        foreach (var response in responses)
            ids.Add(await IdOf(response));

        Assert.Single(ids.Distinct());
    }

    [Fact]
    public async Task Um_pedido_recusado_nao_gasta_a_chave()
    {
        var key = Guid.NewGuid().ToString();
        await IdOf(await Book(Day(6)));

        Assert.Equal(HttpStatusCode.Conflict, (await Book(Day(6), key: key)).StatusCode);
        await IdOf(await Book(Day(7), key: key));
    }

    [Theory]
    [InlineData("2090-03-01T14:00:00", "2090-03-01T16:00:00-03:00", "startsAt")]
    [InlineData("2090-03-01T14:00:00Z", "2090-03-01T16:00:00", "endsAt")]
    [InlineData("2090-03-01", "2090-03-01T16:00:00Z", "startsAt")]
    public async Task Horario_sem_fuso_e_recusado(string start, string end, string field)
    {
        var json = $$"""{"clientName":"Cliente","clientEmail":"c@nankora.test","startsAt":"{{start}}","endsAt":"{{end}}"}""";

        var response = await app.CreateClient().PostAsync("/v1/public/ana/bookings",
            new StringContent(json, Encoding.UTF8, "application/json"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains($"\"{field}\"", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Chave_longa_demais_e_recusada() =>
        Assert.Equal(HttpStatusCode.BadRequest, (await Book(Day(8), key: new string('k', 101))).StatusCode);
}
