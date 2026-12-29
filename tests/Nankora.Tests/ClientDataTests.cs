using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Nankora.Booking.Orders;

namespace Nankora.Tests;

/// <summary>O que se guarda do cliente (ADR 0029).</summary>
public class ClientDataTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MultipartFormDataContent Form(string? socialName = null, string phone = "(19) 99999-0000",
        string? birthDate = "1995-04-12") => new()
    {
        {
            new StringContent(JsonSerializer.Serialize(new
            {
                clientName = "Carlos Nunes", socialName, idea = "Serpente", bodyPart = "braco", widthCm = 10,
                heightCm = 15, color = false, shading = false, phone, birthDate
            })), "data"
        }
    };

    [Fact]
    public async Task Com_nome_social_o_estudio_so_ve_o_civil_para_conferir_o_comprovante()
    {
        var customer = app.Customer();
        var studio = app.ClientFor(BookingApp.Ana);
        var order = await (await customer.PostAsync("/v1/orders/ana", Form("Carla"), Ct)).OrderOf();
        Assert.Equal(("Carla", "Carlos Nunes"), (order.ClientName, order.LegalName));

        var url = $"/v1/studio/orders/{order.Id}";
        var seen = (await studio.GetFromJsonAsync<OrderView>(url, Ct))!;
        Assert.Equal(("Carla", null, "(19) 99999-0000", new DateOnly(1995, 4, 12)),
            (seen.ClientName, seen.LegalName, seen.Phone, seen.BirthDate));

        var approved = await (await studio.PostAsJsonAsync($"{url}/approve", new Approval(600, 60, null), Ct)).OrderOf();
        Assert.Null(approved.LegalName);
        var free = (await customer.Availability(order.Id)).Days[0].Starts[0];
        await (await customer.Book(order.Id, free)).OrderOf();

        Assert.Equal("Carlos Nunes", (await studio.GetFromJsonAsync<OrderView>(url, Ct))!.LegalName);
    }

    [Fact]
    public async Task Sem_contato_data_de_nascimento_ou_idade_minima_nao_pede()
    {
        var customer = app.Customer();
        var minor = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-17).ToString("yyyy-MM-dd");
        foreach (var form in new[] { Form(phone: "123"), Form(birthDate: null), Form(birthDate: minor), Form(socialName: new string('a', 121)) })
            Assert.Equal(HttpStatusCode.BadRequest, (await customer.PostAsync("/v1/orders/ana", form, Ct)).StatusCode);
    }
}
