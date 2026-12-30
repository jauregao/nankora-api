using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Expiration;
using Nankora.Booking.Orders;
using Nankora.Booking.Proofs;

namespace Nankora.Tests;

/// <summary>O comprovante do sinal: conferir, recusar, reenviar (ADR 0007 e 0015).</summary>
public class ProofTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly byte[] Pdf = Scheduling.Pdf;

    private async Task<OrderView> Mine(HttpClient customer, Guid order) =>
        (await customer.GetFromJsonAsync<OrderView>($"/v1/orders/{order}", Ct))!;

    [Fact]
    public async Task So_o_dono_do_pedido_e_o_estudio_baixam_o_arquivo()
    {
        var (customer, order) = await app.Reserve();
        var id = order.Booking!.Id;

        var download = await app.ClientFor(BookingApp.Ana).GetAsync($"/v1/bookings/{id}/proof", Ct);
        Assert.Equal(Pdf, await download.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("nosniff", download.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(Pdf, await customer.GetByteArrayAsync($"/v1/orders/{order.Id}/proof", Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await app.Customer().GetAsync($"/v1/orders/{order.Id}/proof", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.ClientFor(BookingApp.Bruno).GetAsync($"/v1/bookings/{id}/proof", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync($"/v1/bookings/{id}/proof", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Customer().Resubmit(order.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await customer.Resubmit(order.Id)).StatusCode); // já está em análise
    }

    [Fact]
    public async Task Recusado_aceita_outro_e_confirmado_nao_muda_mais()
    {
        var (customer, order) = await app.Reserve();
        var id = order.Booking!.Id;

        Assert.Equal(HttpStatusCode.OK, (await app.Review(id, "reject", text: "O valor é R$ 22,50.")).StatusCode);
        var refused = await Mine(customer, order.Id);
        Assert.Equal(("ComprovanteRecusado", "Recusada", "O valor é R$ 22,50."),
            (refused.Status, refused.Booking!.Status, refused.Booking.RejectionNote));

        var again = await (await customer.Resubmit(order.Id)).OrderOf();
        Assert.Equal(("EmAnalise", "EmAnalise", null), (again.Status, again.Booking!.Status, again.Booking.RejectionNote));
        Assert.Equal(HttpStatusCode.OK, (await app.Review(id, "approve")).StatusCode);

        Assert.Equal("Confirmada", (await Mine(customer, order.Id)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await app.Review(id, "reject", text: "Mudei.")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await customer.Resubmit(order.Id)).StatusCode);
    }

    [Fact]
    public async Task So_o_dono_decide_dizendo_o_motivo_e_o_reenvio_da_chave_nao_repete()
    {
        var (_, order) = await app.Reserve();
        var id = order.Booking!.Id;
        var key = Guid.NewGuid().ToString();

        Assert.Equal(HttpStatusCode.NotFound, (await app.Review(id, "approve", BookingApp.Bruno)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Review(id, "reject", text: " ")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Review(id, "reject", text: new string('x', 501))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.Review(id, "approve", key: key)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await app.Review(id, "approve", key: key)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await app.Review(id, "reject", text: "Outro.", key: key)).StatusCode);
    }

    [Fact]
    public async Task Parado_em_analise_o_tatuador_e_lembrado_e_o_horario_nao_e_liberado()
    {
        var (_, order) = await app.Reserve();
        var id = order.Booking!.Id;
        var service = app.Services.GetRequiredService<ExpirationService>();
        async Task<(int Sent, string Status)> Run(int hoursAgo)
        {
            await app.Sql($"UPDATE bookings SET proof_submitted_at = now() - interval '{hoursAgo} hours' WHERE id = '{id}'");
            await service.ExpireDueAsync(Ct);
            return ((int)(await app.Sql($"SELECT reminders_sent FROM bookings WHERE id = '{id}'"))!,
                (string)(await app.Sql($"SELECT status FROM bookings WHERE id = '{id}'"))!);
        }

        Assert.Equal((0, "EmAnalise"), await Run(hoursAgo: 3)); // o primeiro lembrete sai com 4 horas
        Assert.Equal((1, "EmAnalise"), await Run(hoursAgo: 5));
        Assert.Equal((1, "EmAnalise"), await Run(hoursAgo: 5));
        await app.Sql($"UPDATE bookings SET starts_at = now() + interval '30 days', ends_at = now() + interval '30 days 1 hour', blocked_until = now() + interval '30 days 1 hour' WHERE id = '{id}'");
        await Run(hoursAgo: 20);
        await Run(hoursAgo: 20);
        Assert.Equal((3, "EmAnalise"), await Run(hoursAgo: 71)); // os três primeiros; o prazo ainda não venceu
        Assert.Equal((4, "EmAnalise"), await Run(hoursAgo: 73));
        Assert.Equal((4, "EmAnalise"), await Run(hoursAgo: 73));
        Assert.Equal((5, "EmAnalise"), await Run(hoursAgo: 97));
        Assert.Equal((11, "EmAnalise"), await Run(hoursAgo: 240)); // parado por dias, sai um só
    }

    [Fact]
    public async Task O_painel_filtra_pela_situacao()
    {
        var (_, confirmed) = await app.Reserve();
        await app.Review(confirmed.Booking!.Id, "approve");
        var (_, waiting) = await app.Reserve();

        var page = await app.ClientFor(BookingApp.Ana).GetFromJsonAsync<BookingPage>("/v1/bookings?status=EmAnalise", Ct);

        Assert.Contains(page!.Items, b => b.Id == waiting.Booking!.Id && b.OrderId == waiting.Id);
        Assert.All(page.Items, b => Assert.Equal("EmAnalise", b.Status));
    }

    [Fact]
    public async Task O_reenvio_do_comprovante_com_a_mesma_chave_responde_como_da_primeira_vez()
    {
        var (customer, order) = await app.Reserve();
        await app.Review(order.Booking!.Id, "reject", text: "Ilegível.");
        var key = Guid.NewGuid().ToString();

        Assert.Equal(HttpStatusCode.OK, (await customer.Resubmit(order.Id, key: key)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await customer.Resubmit(order.Id, key: key)).StatusCode);
    }

    [Fact]
    public async Task So_imagem_e_pdf_de_ate_5_MB_entram()
    {
        var (customer, order) = await app.Reserve();
        await app.Review(order.Booking!.Id, "reject", text: "Ilegível.");
        var tooBig = new byte[ProofEndpoints.MaxBytes + 1];
        Pdf.CopyTo(tooBig, 0);

        Assert.Equal(HttpStatusCode.BadRequest, (await customer.Resubmit(order.Id, "<html><script>"u8.ToArray())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await customer.Resubmit(order.Id, [])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await customer.Resubmit(order.Id, tooBig)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await customer.Resubmit(order.Id, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0])).StatusCode);
    }
}
