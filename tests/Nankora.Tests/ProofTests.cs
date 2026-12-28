using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Expiration;
using Npgsql;
using Nankora.Booking.Proofs;

namespace Nankora.Tests;

public class ProofTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static int _day;

    private static readonly byte[] Pdf = "%PDF-1.7 comprovante de teste"u8.ToArray();

    /// <summary>Cria uma reserva e pega o link como o Notification pegaria.</summary>
    private async Task<(Guid Id, string Token)> Book()
    {
        var start = new DateTimeOffset(2096, 1, 1, 14, 0, 0, TimeSpan.Zero).AddDays(Interlocked.Increment(ref _day));
        var response = await app.CreateClient().PostAsJsonAsync("/v1/public/ana/bookings",
            new CreateBookingRequest("Cliente Teste", "cliente@nankora.test", start, start.AddHours(2)), Ct);
        var id = (await response.Content.ReadFromJsonAsync<BookingResponse>(Ct))!.Id;
        var contact = await app.ClientWith(new Claim("roles", "booking-internal")).GetFromJsonAsync<BookingContact>(
            $"/internal/v1/bookings/{id}/contact?tenantId={BookingApp.Ana}", Ct);
        return (id, contact!.ProofLink.Split('#')[1]);
    }

    private Task<HttpResponseMessage> Send(string token, byte[] content, string? key = null)
    {
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/public/proof")
        {
            Content = new MultipartFormDataContent { { file, "file", "../../qualquer.pdf" } }
        };
        request.Headers.Add("X-Booking-Token", token);
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        return app.CreateClient().SendAsync(request, Ct);
    }

    [Fact]
    public async Task Enviado_o_comprovante_a_reserva_vai_para_analise_e_so_o_dono_baixa_o_arquivo()
    {
        var (id, token) = await Book();

        Assert.Equal(HttpStatusCode.OK, (await Send(token, Pdf)).StatusCode);

        var download = await app.ClientFor(BookingApp.Ana).GetAsync($"/v1/bookings/{id}/proof", Ct);
        Assert.Equal(Pdf, await download.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("nosniff", download.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(HttpStatusCode.NotFound, (await app.ClientFor(BookingApp.Bruno).GetAsync($"/v1/bookings/{id}/proof", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync($"/v1/bookings/{id}/proof", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(token, Pdf)).StatusCode); // já está em análise
    }

    private Task<HttpResponseMessage> Review(Guid id, string action, Guid? tenant = null, string? reason = null, string? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/bookings/{id}/{action}");
        if (action == "reject")
            request.Content = JsonContent.Create(new { reasonCode = reason });
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        return app.ClientFor(tenant ?? BookingApp.Ana).SendAsync(request, Ct);
    }

    private async Task<string> StatusOf(string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/v1/public/proof");
        request.Headers.Add("X-Booking-Token", token);
        var response = await app.CreateClient().SendAsync(request, Ct);
        return (await response.Content.ReadFromJsonAsync<ProofStatus>(Ct))!.Status;
    }

    [Fact]
    public async Task Recusada_aceita_outro_comprovante_e_aprovada_nao_muda_mais()
    {
        var (id, token) = await Book();
        Assert.Equal(HttpStatusCode.Conflict, (await Review(id, "approve")).StatusCode); // ainda sem comprovante
        await Send(token, Pdf);

        Assert.Equal(HttpStatusCode.OK, (await Review(id, "reject", reason: "unreadable")).StatusCode);
        Assert.Equal("Recusada", await StatusOf(token));
        Assert.Equal(HttpStatusCode.OK, (await Send(token, Pdf)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Review(id, "approve")).StatusCode);

        Assert.Equal("Confirmada", await StatusOf(token));
        Assert.Equal(HttpStatusCode.Conflict, (await Review(id, "reject", reason: "other")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(token, Pdf)).StatusCode);
    }

    [Fact]
    public async Task So_o_dono_decide_com_motivo_conhecido_e_o_reenvio_da_chave_nao_repete()
    {
        var (id, token) = await Book();
        await Send(token, Pdf);
        var key = Guid.NewGuid().ToString();

        Assert.Equal(HttpStatusCode.NotFound, (await Review(id, "approve", BookingApp.Bruno)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Review(id, "reject", reason: "porque sim")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Review(id, "approve", key: key)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Review(id, "approve", key: key)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Review(id, "reject", reason: "other", key: key)).StatusCode);
    }

    [Fact]
    public async Task Parado_em_analise_o_tatuador_e_lembrado_ate_tres_vezes()
    {
        var (id, token) = await Book();
        await Send(token, Pdf);
        var service = app.Services.GetRequiredService<ExpirationService>();
        async Task<(int Sent, string Status)> Run(int hoursAgo)
        {
            await using var db = new NpgsqlConnection(app.OwnerConnectionString);
            await db.OpenAsync(Ct);
            await using (var age = new NpgsqlCommand(
                $"SELECT set_config('app.tenant_id', '{BookingApp.Ana}', false); UPDATE bookings SET proof_submitted_at = now() - interval '{hoursAgo} hours' WHERE id = '{id}'", db))
                await age.ExecuteNonQueryAsync(Ct);
            await service.ExpireDueAsync(Ct);
            await using var read = new NpgsqlCommand($"SELECT reminders_sent, status FROM bookings WHERE id = '{id}'", db);
            await using var row = await read.ExecuteReaderAsync(Ct);
            await row.ReadAsync(Ct);
            return (row.GetInt32(0), row.GetString(1));
        }

        Assert.Equal((0, "EmAnalise"), await Run(hoursAgo: 3)); // o primeiro lembrete sai com 4 horas
        Assert.Equal((1, "EmAnalise"), await Run(hoursAgo: 5));
        Assert.Equal((1, "EmAnalise"), await Run(hoursAgo: 5));
        await Run(hoursAgo: 100);
        await Run(hoursAgo: 100);
        Assert.Equal((3, "EmAnalise"), await Run(hoursAgo: 100));
    }

    [Fact]
    public async Task O_painel_filtra_pela_situacao()
    {
        var (waiting, _) = await Book();
        var (sent, token) = await Book();
        await Send(token, Pdf);

        var page = await app.ClientFor(BookingApp.Ana).GetFromJsonAsync<BookingPage>("/v1/bookings?status=EmAnalise", Ct);

        Assert.Contains(page!.Items, b => b.Id == sent);
        Assert.DoesNotContain(page.Items, b => b.Id == waiting);
        Assert.All(page.Items, b => Assert.Equal("EmAnalise", b.Status));
    }

    [Fact]
    public async Task O_reenvio_com_a_mesma_chave_responde_como_da_primeira_vez()
    {
        var (_, token) = await Book();
        var key = Guid.NewGuid().ToString();

        Assert.Equal(HttpStatusCode.OK, (await Send(token, Pdf, key)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(token, Pdf, key)).StatusCode);
    }

    [Fact]
    public async Task Token_adulterado_de_outra_reserva_ou_vencido_nao_abre_nada()
    {
        var (_, token) = await Book();
        var (_, other) = await Book();
        var links = app.Services.GetRequiredService<ProofLinks>();
        var mixed = $"{token.Split('.')[0]}.{other.Split('.')[1]}";
        var expired = links.Create(BookingApp.Ana, Guid.NewGuid(), DateTimeOffset.UtcNow.AddMinutes(-1));

        foreach (var bad in new[] { "", "abc", "a.b", token + "x", mixed, expired })
            Assert.Equal(HttpStatusCode.NotFound, (await Send(bad, Pdf)).StatusCode);
    }

    [Fact]
    public async Task So_imagem_e_pdf_de_ate_5_MB_entram()
    {
        var (_, token) = await Book();
        var tooBig = new byte[ProofEndpoints.MaxBytes + 1];
        Pdf.CopyTo(tooBig, 0);

        Assert.Equal(HttpStatusCode.BadRequest, (await Send(token, "<html><script>"u8.ToArray())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(token, [])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(token, tooBig)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(token, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0])).StatusCode);
    }
}
