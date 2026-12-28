using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Nankora.Booking.Endpoints;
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
