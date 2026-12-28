using System.Net;
using System.Net.Http.Json;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Expiration;
using Npgsql;

namespace Nankora.Tests;

public class ExpirationTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<HttpResponseMessage> Book(int day)
    {
        var start = new DateTimeOffset(2095, 1, 1, 14, 0, 0, TimeSpan.Zero).AddDays(day);
        return app.CreateClient().PostAsJsonAsync("/v1/public/ana/bookings",
            new CreateBookingRequest("Cliente Teste", "cliente@nankora.test", start, start.AddHours(2)), Ct);
    }

    private async Task<Guid> Create(int day)
    {
        var response = await Book(day);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<BookingResponse>(Ct))!.Id;
    }

    /// <summary>Roda um comando como dono das tabelas, no tenant da Ana.</summary>
    private async Task<object?> Sql(string sql)
    {
        await using var db = new NpgsqlConnection(app.OwnerConnectionString);
        await db.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{BookingApp.Ana}', false); {sql}", db);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        return await reader.NextResultAsync(Ct) && await reader.ReadAsync(Ct) ? reader.GetValue(0) : null;
    }

    private Task Expire() => app.Services.GetRequiredService<ExpirationService>().ExpireDueAsync(Ct);

    private Task Overdue(Guid id) => Sql($"UPDATE bookings SET proof_deadline = now() - interval '1 minute' WHERE id = '{id}'");

    private async Task<string> StatusOf(Guid id) => (string)(await Sql($"SELECT status FROM bookings WHERE id = '{id}'"))!;

    [Fact]
    public async Task Passado_o_prazo_o_horario_volta_a_ficar_livre_e_o_evento_sai_no_contrato()
    {
        var id = await Create(1);
        Assert.Equal(HttpStatusCode.Conflict, (await Book(1)).StatusCode);
        await Overdue(id);

        await Expire();

        Assert.Equal("Expirada", await StatusOf(id));
        await Create(1);

        using var consumer = new ConsumerBuilder<string, string>(new ConsumerConfig
        {
            BootstrapServers = app.KafkaServers,
            GroupId = Guid.NewGuid().ToString(),
            AutoOffsetReset = AutoOffsetReset.Earliest
        }).Build();
        consumer.Subscribe("booking.events");
        var deadline = DateTime.UtcNow.AddSeconds(60);
        string? expired = null;
        while (expired is null && DateTime.UtcNow < deadline)
        {
            var next = consumer.Consume(TimeSpan.FromSeconds(1));
            if (next?.Message.Key == id.ToString() && next.Message.Value.Contains("BookingExpired"))
                expired = next.Message.Value;
        }
        Assert.NotNull(expired);
        Contract.AssertValid("BookingExpired", expired);
    }

    [Fact]
    public async Task So_expira_quem_esta_esperando_comprovante_e_passou_do_prazo()
    {
        var onTime = await Create(2);
        var underReview = await Create(3);
        await Overdue(underReview);
        await Sql($"UPDATE bookings SET status = 'EmAnalise' WHERE id = '{underReview}'");

        await Expire();

        Assert.Equal("AguardandoComprovante", await StatusOf(onTime));
        Assert.Equal("EmAnalise", await StatusOf(underReview));
    }
}
