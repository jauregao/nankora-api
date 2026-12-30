using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Nankora.Booking.Orders;
using Npgsql;

namespace Nankora.Tests;

/// <summary>O caminho até a reserva: pedir, aprovar e marcar. A Ana é o estúdio semeado com preços e agenda.</summary>
internal static class Scheduling
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static readonly byte[] Pdf = "%PDF-1.7 comprovante de teste"u8.ToArray();

    public static HttpClient Customer(this BookingApp app)
    {
        var id = Guid.NewGuid().ToString();
        return app.ClientWith(new Claim("sub", id), new Claim("email", $"{id}@exemplo.test"),
            new Claim("email_verified", "true", ClaimValueTypes.Boolean));
    }

    public static async Task<OrderView> OrderOf(this HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<OrderView>(Ct))!;
    }

    /// <summary>Um pedido da Ana já aprovado por R$ 600.</summary>
    public static async Task<OrderView> ApprovedOrder(this BookingApp app, HttpClient customer, int minutes = 60,
        int sessions = 1)
    {
        var form = new MultipartFormDataContent
        {
            {
                new StringContent(JsonSerializer.Serialize(new
                {
                    clientName = "Caio Nunes", idea = "Serpente no braço", bodyPart = "braco", widthCm = 10,
                    heightCm = 15, color = false, shading = false, phone = "(19) 99999-0000", birthDate = "1995-04-12"
                })), "data"
            }
        };
        var order = await (await customer.PostAsync("/v1/orders/ana", form, Ct)).OrderOf();
        return await (await app.ClientFor(BookingApp.Ana).PostAsJsonAsync($"/v1/studio/orders/{order.Id}/approve",
            new Approval(600, minutes, null, sessions), Ct)).OrderOf();
    }

    public static async Task<Availability> Availability(this HttpClient customer, Guid orderId) =>
        (await customer.GetFromJsonAsync<Availability>($"/v1/orders/{orderId}/availability", Ct))!;

    public static Task<HttpResponseMessage> Book(this HttpClient customer, Guid orderId, DateTimeOffset startsAt,
        byte[]? file = null, string? key = null) =>
        customer.Send($"/v1/orders/{orderId}/booking", file ?? Pdf, key,
            form => form.Add(new StringContent(startsAt.ToString("yyyy-MM-dd'T'HH:mm:sszzz")), "startsAt"));

    public static Task<HttpResponseMessage> Resubmit(this HttpClient customer, Guid orderId, byte[]? file = null,
        string? key = null) =>
        customer.Send($"/v1/orders/{orderId}/proof", file ?? Pdf, key);

    private static Task<HttpResponseMessage> Send(this HttpClient customer, string url, byte[] content, string? key,
        Action<MultipartFormDataContent>? fields = null)
    {
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        var form = new MultipartFormDataContent { { file, "file", "../../qualquer.pdf" } };
        fields?.Invoke(form);
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = form };
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        return customer.SendAsync(request, Ct);
    }

    /// <summary>Do pedido à reserva em análise, no primeiro horário livre.</summary>
    public static async Task<(HttpClient Customer, OrderView Order)> Reserve(this BookingApp app)
    {
        var customer = app.Customer();
        var order = await app.ApprovedOrder(customer);
        var free = (await customer.Availability(order.Id)).Days[0].Starts[0];
        return (customer, await (await customer.Book(order.Id, free)).OrderOf());
    }

    public static Task<HttpResponseMessage> Review(this BookingApp app, Guid bookingId, string action, Guid? tenant = null,
        string? text = null, string? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/bookings/{bookingId}/{action}");
        if (action == "reject")
            request.Content = JsonContent.Create(new { text });
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        return app.ClientFor(tenant ?? BookingApp.Ana).SendAsync(request, Ct);
    }

    /// <summary>Roda um comando como dono das tabelas, no tenant dado, e devolve o primeiro valor.</summary>
    public static async Task<object?> Sql(this BookingApp app, string sql, Guid? tenant = null)
    {
        _ = app.Server; // o host migra o banco ao subir
        await using var db = new NpgsqlConnection(app.OwnerConnectionString);
        await db.OpenAsync(Ct);
        await using (var scope = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{tenant ?? BookingApp.Ana}', false)", db))
            await scope.ExecuteNonQueryAsync(Ct);
        await using var command = new NpgsqlCommand(sql, db);
        return await command.ExecuteScalarAsync(Ct);
    }
}
