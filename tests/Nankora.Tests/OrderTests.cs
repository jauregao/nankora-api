using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Nankora.Booking.Orders;

namespace Nankora.Tests;

/// <summary>Pedido de orçamento (ADR 0024). A Ana é o único estúdio semeado com preços.</summary>
public class OrderTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // 10 x 15 cm no braço, sem cor nem sombra, na tabela da Ana: R$ 510 a R$ 690, 150 minutos.
    private static object Data(string idea = "Serpente no braço", bool adult = true, decimal width = 10) => new
    {
        clientName = "Caio Nunes", idea, bodyPart = "braco", widthCm = width, heightCm = 15,
        color = false, shading = false, phone = "(19) 99999-0000", birthDate = adult ? "1995-04-12" : "2015-04-12"
    };

    private HttpClient Client(string? id = null, bool verified = true)
    {
        id ??= Guid.NewGuid().ToString();
        return app.ClientWith(new Claim("sub", id), new Claim("email", $"{id}@exemplo.test"),
            new Claim("email_verified", verified ? "true" : "false", ClaimValueTypes.Boolean));
    }

    // Um JPEG mínimo com EXIF: SOI, APP1, SOS com um byte de dados e EOI, e lixo depois do fim.
    private static readonly byte[] Jpeg =
    [
        0xFF, 0xD8, 0xFF, 0xE1, 0x00, 0x0C, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0, (byte)'G', (byte)'P', (byte)'S', (byte)'!',
        0xFF, 0xDA, 0x00, 0x02, 0x12, 0xFF, 0x00, 0x34, 0xFF, 0xD9, (byte)'G', (byte)'P', (byte)'S'
    ];

    private static MultipartFormDataContent Form(object? data = null, string? text = null, params byte[][] photos)
    {
        var form = new MultipartFormDataContent();
        if (data is not null)
            form.Add(new StringContent(JsonSerializer.Serialize(data)), "data");
        if (text is not null)
            form.Add(new StringContent(text), "text");
        foreach (var photo in photos)
            form.Add(new ByteArrayContent(photo), "photos", "foto.jpg");
        return form;
    }

    private static async Task<OrderView> OrderOf(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<OrderView>(Ct))!;
    }

    private static async Task<OrderView> NewOrder(HttpClient client, params byte[][] photos) =>
        await OrderOf(await client.PostAsync("/v1/orders/ana", Form(Data(), photos: photos), Ct));

    [Fact]
    public async Task Pede_com_foto_e_o_estudio_aprova_dentro_da_faixa()
    {
        var client = Client();
        var order = await NewOrder(client, Jpeg);
        Assert.Equal(("Enviado", 510m, 690m, 150, 1), (order.Status, order.MinPrice, order.MaxPrice, order.EstimatedMinutes, order.Photos));

        var studio = app.ClientFor(BookingApp.Ana);
        var photo = await studio.GetByteArrayAsync($"/v1/studio/orders/{order.Id}/photos/0", Ct);
        Assert.DoesNotContain("GPS", System.Text.Encoding.Latin1.GetString(photo));
        Assert.Equal([0xFF, 0xD9], photo[^2..]);

        var tooHigh = await studio.PostAsJsonAsync($"/v1/studio/orders/{order.Id}/approve", new Approval(691, 150, null), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, tooHigh.StatusCode);
        var approved = await OrderOf(await studio.PostAsJsonAsync($"/v1/studio/orders/{order.Id}/approve",
            new Approval(600, 180, "Curti a ideia."), Ct));
        Assert.Equal(("Aprovado", 600m, 180, "Curti a ideia."), (approved.Status, approved.Price, approved.Minutes, approved.Note));

        var mine = await client.GetFromJsonAsync<List<OrderView>>("/v1/orders", Ct);
        Assert.Equal((order.Id, "Aprovado"), (Assert.Single(mine!).Id, mine![0].Status));
        var again = await studio.PostAsJsonAsync($"/v1/studio/orders/{order.Id}/reject", new TextRequest("Mudei"), Ct);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Pergunta_resposta_e_recusa()
    {
        var client = Client();
        var order = await NewOrder(client);
        var studio = app.ClientFor(BookingApp.Ana);

        var early = await client.PostAsync($"/v1/orders/{order.Id}/reply", Form(text: "Oi"), Ct);
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        var asked = await OrderOf(await studio.PostAsJsonAsync($"/v1/studio/orders/{order.Id}/ask", new TextRequest("Tem cicatriz?"), Ct));
        Assert.Equal("InfoPedida", asked.Status);
        var answered = await OrderOf(await client.PostAsync($"/v1/orders/{order.Id}/reply", Form(text: "Não tenho.", photos: Jpeg), Ct));
        Assert.Equal(("Enviado", 1, 2), (answered.Status, answered.Photos, answered.Messages.Count));
        var rejected = await OrderOf(await studio.PostAsJsonAsync($"/v1/studio/orders/{order.Id}/reject", new TextRequest("Não faço esse estilo."), Ct));
        Assert.Equal(("Recusado", "Não faço esse estilo."), (rejected.Status, rejected.Note));
    }

    [Fact]
    public async Task Um_cliente_nao_ve_o_pedido_do_outro_e_um_estudio_nao_ve_o_do_outro()
    {
        var order = await NewOrder(Client(), Jpeg);
        var other = Client();
        var bruno = app.ClientFor(BookingApp.Bruno);

        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/v1/orders/{order.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/v1/orders/{order.Id}/photos/0", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync($"/v1/orders/{order.Id}/reply", Form(text: "x"), Ct)).StatusCode);
        Assert.Empty((await other.GetFromJsonAsync<List<OrderView>>("/v1/orders", Ct))!);
        Assert.Equal(HttpStatusCode.NotFound, (await bruno.GetAsync($"/v1/studio/orders/{order.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bruno.GetAsync($"/v1/studio/orders/{order.Id}/photos/0", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await bruno.PostAsJsonAsync($"/v1/studio/orders/{order.Id}/approve", new Approval(600, 150, null), Ct)).StatusCode);
        Assert.Empty((await bruno.GetFromJsonAsync<OrderPage>("/v1/studio/orders", Ct))!.Items);
    }

    [Fact]
    public async Task Sem_conta_ou_sem_email_confirmado_nao_pede()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().PostAsync("/v1/orders/ana", Form(Data()), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(verified: false).PostAsync("/v1/orders/ana", Form(Data()), Ct)).StatusCode);
    }

    [Fact]
    public async Task Recusa_dados_e_arquivos_invalidos()
    {
        var client = Client();
        var cases = new[]
        {
            Form(Data(adult: false)), Form(Data(width: 101)), Form(Data(idea: " ")),
            Form(Data(), photos: "nao é imagem"u8.ToArray()), Form(Data(), photos: [Jpeg, Jpeg, Jpeg, Jpeg]),
            Form(Data(), photos: [[0xFF, 0xD8, 0xFF, 0xE1, 0xFF, 0xFF]]), Form()
        };
        foreach (var form in cases)
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/v1/orders/ana", form, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/v1/orders/ninguem", Form(Data()), Ct)).StatusCode);
    }

    [Fact]
    public async Task Reenvio_com_a_mesma_chave_nao_duplica_e_ha_limite_de_pedidos_abertos()
    {
        var client = Client();
        var key = Guid.NewGuid().ToString();
        async Task<HttpResponseMessage> Send(string idea, string? idempotency)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/v1/orders/ana") { Content = Form(Data(idea)) };
            if (idempotency is not null)
                request.Headers.Add("Idempotency-Key", idempotency);
            return await client.SendAsync(request, Ct);
        }

        var first = await OrderOf(await Send("Uma", key));
        Assert.Equal(first.Id, (await OrderOf(await Send("Uma", key))).Id);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Send("Outra", key)).StatusCode);

        var rest = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Send($"Ideia {i}", null)));
        Assert.Equal(OrderEndpoints.MaxOpen - 1, rest.Count(r => r.StatusCode == HttpStatusCode.Created));
    }
}
