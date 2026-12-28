using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Confluent.Kafka;
using Inkora.Booking.Endpoints;
using Npgsql;

namespace Inkora.Tests;

public class BookingTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Criar_reserva_publica_o_evento_no_formato_do_contrato()
    {
        var booking = await CreateAsync("ana", daysAhead: 10);

        using var consumer = new ConsumerBuilder<string, string>(new ConsumerConfig
        {
            BootstrapServers = app.KafkaServers,
            GroupId = Guid.NewGuid().ToString(),
            AutoOffsetReset = AutoOffsetReset.Earliest
        }).Build();
        consumer.Subscribe("booking.events");

        var deadline = DateTime.UtcNow.AddSeconds(60);
        ConsumeResult<string, string>? message = null;
        while (message is null && DateTime.UtcNow < deadline)
        {
            var next = consumer.Consume(TimeSpan.FromSeconds(1));
            if (next?.Message.Key == booking.Id.ToString())
                message = next;
        }

        Assert.NotNull(message); // a chave é o bookingId
        Contract.AssertValid("BookingRequested", message.Message.Value);
        Assert.DoesNotContain("cliente@inkora.test", message.Message.Value); // ADR 0014
        Assert.DoesNotContain("Cliente Teste", message.Message.Value);
    }

    [Fact]
    public async Task Um_tatuador_nao_ve_a_reserva_de_outro()
    {
        var booking = await CreateAsync("ana", daysAhead: 11);

        var ana = await app.ClientFor(BookingApp.Ana).GetFromJsonAsync<List<BookingResponse>>("/v1/bookings", Ct);
        var bruno = await app.ClientFor(BookingApp.Bruno).GetFromJsonAsync<List<BookingResponse>>("/v1/bookings", Ct);

        Assert.Contains(ana!, b => b.Id == booking.Id);
        Assert.DoesNotContain(bruno!, b => b.Id == booking.Id);
    }

    [Fact]
    public async Task Sem_tenant_definido_o_banco_nao_entrega_nenhuma_reserva()
    {
        await CreateAsync("ana", daysAhead: 12);

        await using var database = NpgsqlDataSource.Create(app.AppConnectionString);
        await using var command = database.CreateCommand("SELECT count(*) FROM bookings");

        Assert.Equal(0L, await command.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task Rota_interna_so_atende_outro_servico()
    {
        var booking = await CreateAsync("ana", daysAhead: 13);
        var url = $"/internal/v1/bookings/{booking.Id}/contact?tenantId={BookingApp.Ana}";

        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync(url, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.ClientFor(BookingApp.Ana).GetAsync(url, Ct)).StatusCode);

        var service = app.ClientWith(new Claim("roles", "booking-internal"));
        var contact = await service.GetFromJsonAsync<BookingContact>(url, Ct);
        Assert.Equal("cliente@inkora.test", contact!.ClientEmail);
    }

    [Fact]
    public async Task Dados_invalidos_nao_criam_reserva()
    {
        var response = await app.CreateClient().PostAsJsonAsync("/v1/public/ana/bookings",
            new CreateBookingRequest("", "sem-arroba", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(-2)), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(4, problem.GetProperty("errors").EnumerateObject().Count());
    }

    [Theory]
    [InlineData("Cliente", "Outra Pessoa <cliente@inkora.test>", "clientEmail")]
    [InlineData("Cliente\n\nClique aqui", "cliente@inkora.test", "clientName")]
    public async Task Nome_e_email_nao_carregam_texto_extra(string name, string email, string field)
    {
        var start = DateTimeOffset.UtcNow.AddDays(20);
        var response = await app.CreateClient().PostAsJsonAsync("/v1/public/ana/bookings",
            new CreateBookingRequest(name, email, start, start.AddHours(1)), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _));
    }

    private async Task<BookingResponse> CreateAsync(string slug, int daysAhead)
    {
        var start = DateTimeOffset.UtcNow.AddDays(daysAhead);
        var response = await app.CreateClient().PostAsJsonAsync($"/v1/public/{slug}/bookings",
            new CreateBookingRequest("Cliente Teste", "cliente@inkora.test", start, start.AddHours(2)), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<BookingResponse>(Ct))!;
    }
}
