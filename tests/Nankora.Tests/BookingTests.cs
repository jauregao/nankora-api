using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Confluent.Kafka;
using Nankora.Booking.Endpoints;
using Npgsql;

namespace Nankora.Tests;

public class BookingTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static int _slot;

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
        Assert.DoesNotContain("cliente@nankora.test", message.Message.Value); // ADR 0014
        Assert.DoesNotContain("Cliente Teste", message.Message.Value);
    }

    [Fact]
    public async Task Um_tatuador_nao_ve_a_reserva_de_outro()
    {
        var booking = await CreateAsync("ana", daysAhead: 3000);

        var ana = await app.ClientFor(BookingApp.Ana).GetFromJsonAsync<BookingPage>("/v1/bookings", Ct);
        var bruno = await app.ClientFor(BookingApp.Bruno).GetFromJsonAsync<BookingPage>("/v1/bookings", Ct);

        Assert.Contains(ana!.Items, b => b.Id == booking.Id);
        Assert.DoesNotContain(bruno!.Items, b => b.Id == booking.Id);
    }

    [Fact]
    public async Task A_lista_e_paginada_sem_repetir_nem_perder_reservas()
    {
        var created = new List<Guid>();
        for (var i = 0; i < 25; i++)
            created.Add((await CreateAsync("ana", daysAhead: 2000)).Id);
        var client = app.ClientFor(BookingApp.Ana);

        var all = new List<BookingResponse>();
        BookingPage page;
        var number = 1;
        do
        {
            page = (await client.GetFromJsonAsync<BookingPage>($"/v1/bookings?page={number++}", Ct))!;
            Assert.True(page.Items.Count <= 20);
            all.AddRange(page.Items);
        } while (page.HasNext);

        Assert.Equal(all.Count, all.Select(b => b.Id).Distinct().Count());
        Assert.Subset(all.Select(b => b.Id).ToHashSet(), created.ToHashSet());
        Assert.Equal(all.Select(b => b.StartsAt).OrderByDescending(s => s), all.Select(b => b.StartsAt));
        var zero = await client.GetFromJsonAsync<BookingPage>("/v1/bookings?page=0", Ct);
        Assert.Equal(1, zero!.Page);
    }

    [Fact]
    public async Task Com_a_ultima_pagina_cheia_nao_ha_proxima()
    {
        var client = app.ClientFor(BookingApp.Bruno);
        async Task<BookingPage> Get(int page) =>
            (await client.GetFromJsonAsync<BookingPage>($"/v1/bookings?page={page}", Ct))!;
        async Task<(int Number, BookingPage Page)> Last()
        {
            var number = 1;
            var page = await Get(number);
            while (page.HasNext) page = await Get(++number);
            return (number, page);
        }

        var before = (await Last()).Page.Items.Count;
        for (var i = before == 0 ? 0 : before % 20; i < 20; i++) // completa um múltiplo exato de 20
            await CreateAsync("bruno", daysAhead: 15);

        var last = await Last();
        Assert.Equal(20, last.Page.Items.Count);
        var beyond = await Get(last.Number + 1);
        Assert.Empty(beyond.Items);
        Assert.False(beyond.HasNext);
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
        Assert.Equal("cliente@nankora.test", contact!.ClientEmail);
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
    [InlineData("Cliente", "Outra Pessoa <cliente@nankora.test>", "clientEmail")]
    [InlineData("Cliente\n\nClique aqui", "cliente@nankora.test", "clientName")]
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
        // Um horário por reserva: a agenda não aceita sobreposição.
        var start = DateTimeOffset.UtcNow.AddDays(daysAhead).AddHours(137 * Interlocked.Increment(ref _slot));
        var response = await app.CreateClient().PostAsJsonAsync($"/v1/public/{slug}/bookings",
            new CreateBookingRequest("Cliente Teste", "cliente@nankora.test", start, start.AddHours(2)), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<BookingResponse>(Ct))!;
    }
}
