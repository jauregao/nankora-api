using System.Net;
using System.Net.Http.Json;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Nankora.Booking.Expiration;
using Nankora.Booking.Orders;

namespace Nankora.Tests;

public class ExpirationTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task Expire() => app.Services.GetRequiredService<ExpirationService>().ExpireDueAsync(Ct);

    private async Task<string> StatusOf(Guid booking) =>
        (string)(await app.Sql($"SELECT status FROM bookings WHERE id = '{booking}'"))!;

    private async Task<OrderView> Mine(HttpClient customer, Guid order) =>
        (await customer.GetFromJsonAsync<OrderView>($"/v1/orders/{order}", Ct))!;

    [Fact]
    public async Task Sem_novo_comprovante_o_horario_e_liberado_o_pedido_volta_e_o_evento_sai_no_contrato()
    {
        var (customer, order) = await app.Reserve();
        var id = order.Booking!.Id;
        await app.Review(id, "reject", text: "Ilegível.");
        await app.Sql($"UPDATE bookings SET proof_deadline = now() - interval '1 minute' WHERE id = '{id}'");

        await Expire();

        Assert.Equal("Expirada", await StatusOf(id));
        var back = await Mine(customer, order.Id);
        Assert.Equal(("Aprovado", null), (back.Status, back.Booking));
        Assert.True(back.Released);
        // O mesmo horário volta a ser oferecido, e o pedido pode marcar de novo.
        Assert.False((await (await customer.Book(order.Id, order.Booking.StartsAt)).OrderOf()).Released);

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
    public async Task Em_analise_nao_expira()
    {
        var (_, order) = await app.Reserve();
        await app.Sql($"UPDATE bookings SET proof_deadline = now() - interval '1 minute' WHERE id = '{order.Booking!.Id}'");

        await Expire();

        Assert.Equal("EmAnalise", await StatusOf(order.Booking.Id));
    }

    [Fact]
    public async Task Aprovado_que_nao_marcou_em_7_dias_vence()
    {
        var late = app.Customer();
        var recent = app.Customer();
        var old = await app.ApprovedOrder(late);
        var fresh = await app.ApprovedOrder(recent);
        Assert.InRange(old.BookBy!.Value - DateTimeOffset.UtcNow, TimeSpan.FromDays(6.9), TimeSpan.FromDays(7));
        await app.Sql($"UPDATE orders SET updated_at = now() - interval '8 days' WHERE id = '{old.Id}'");

        await Expire();

        Assert.Equal("Vencido", (await Mine(late, old.Id)).Status);
        Assert.Equal("Aprovado", (await Mine(recent, fresh.Id)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await late.GetAsync($"/v1/orders/{old.Id}/availability", Ct)).StatusCode);
    }
}
