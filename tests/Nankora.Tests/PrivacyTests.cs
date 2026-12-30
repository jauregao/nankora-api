using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Nankora.Booking.Proofs;
using Nankora.Booking.Orders;
using Nankora.Booking.Privacy;

namespace Nankora.Tests;

/// <summary>Exportar, apagar e prazos de guarda (ADR 0028).</summary>
public class PrivacyTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MultipartFormDataContent Form(string? socialName = null) => new()
    {
        {
            new StringContent(JsonSerializer.Serialize(new
            {
                clientName = "Carlos Nunes", socialName, idea = "Serpente", bodyPart = "braco", widthCm = 10,
                heightCm = 15, color = false, shading = false, phone = "(19) 99999-0000", birthDate = "1995-04-12"
            })), "data"
        }
    };

    private static async Task<(List<string> Files, string Data)> Unzip(HttpClient client, string url)
    {
        var response = await client.GetAsync(url, Ct);
        response.EnsureSuccessStatusCode();
        using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync(Ct));
        using var reader = new StreamReader(zip.GetEntry("dados.json")!.Open());
        return (zip.Entries.Select(e => e.FullName).ToList(), await reader.ReadToEndAsync(Ct));
    }

    private async Task<OrderView> BookedAsync(HttpClient customer, HttpClient studio, string? socialName = null)
    {
        var order = await (await customer.PostAsync("/v1/orders/ana", Form(socialName), Ct)).OrderOf();
        await (await studio.PostAsJsonAsync($"/v1/studio/orders/{order.Id}/approve", new Approval(600, 60, null), Ct)).OrderOf();
        var free = (await customer.Availability(order.Id)).Days[0].Starts[0];
        return await (await customer.Book(order.Id, free)).OrderOf();
    }

    [Fact]
    public async Task O_cliente_baixa_tudo_e_o_estudio_nao_recebe_o_nome_civil()
    {
        var customer = app.Customer();
        var studio = app.ClientFor(BookingApp.Ana);
        var order = await BookedAsync(customer, studio, "Carla");

        var mine = await Unzip(customer, "/v1/client/data");
        Assert.Contains("Carlos Nunes", mine.Data);
        Assert.Contains(mine.Files, f => f.StartsWith($"pedidos/{order.Id}/comprovante"));

        var theirs = await Unzip(studio, "/v1/studio/data");
        Assert.Contains("Carla", theirs.Data);
        Assert.DoesNotContain("Carlos Nunes", theirs.Data);
        Assert.DoesNotContain(theirs.Files, f => f.StartsWith($"pedidos/{order.Id}/comprovante"));
    }

    [Fact]
    public async Task O_cliente_so_apaga_sem_compromisso_em_aberto()
    {
        var accounts = new FakeAccounts();
        using var host = app.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IAccounts>(accounts)));
        _ = host.Server;
        var customer = app.Customer();
        var booked = await BookedAsync(customer, app.ClientFor(BookingApp.Ana));
        var erasing = host.CreateClient();
        erasing.DefaultRequestHeaders.Authorization = customer.DefaultRequestHeaders.Authorization;

        var url = "/v1/client/data/erase";
        Assert.Equal(HttpStatusCode.BadRequest, (await erasing.PostAsJsonAsync(url, new EraseRequest("sim"), Ct)).StatusCode);
        // Comprovante em análise.
        Assert.Equal(HttpStatusCode.Conflict, (await erasing.PostAsJsonAsync(url, new EraseRequest("APAGAR"), Ct)).StatusCode);
        Assert.Empty(accounts.Deleted);

        (await customer.PostAsJsonAsync($"/v1/orders/{booked.Id}/cancel", new SessionRef(booked.Booking!.Id), Ct)).EnsureSuccessStatusCode();
        (await erasing.PostAsJsonAsync(url, new EraseRequest("APAGAR"), Ct)).EnsureSuccessStatusCode();

        Assert.Single(accounts.Deleted);
        Assert.Empty((await customer.GetFromJsonAsync<List<OrderView>>("/v1/orders", Ct))!);
        var seen = (await app.ClientFor(BookingApp.Ana).GetFromJsonAsync<OrderView>($"/v1/studio/orders/{booked.Id}", Ct))!;
        Assert.Equal((Eraser.Name, "", "", null, null, 0, 600m),
            (seen.ClientName, seen.ClientEmail, seen.Idea, seen.Phone, seen.BirthDate, seen.Photos, seen.Price));
    }

    [Fact]
    public async Task Vencido_o_prazo_o_texto_sai_primeiro_e_quem_pediu_depois()
    {
        var customer = app.Customer();
        var studio = app.ClientFor(BookingApp.Ana);
        var order = await (await customer.PostAsync("/v1/orders/ana", Form(), Ct)).OrderOf();
        await (await studio.PostAsJsonAsync($"/v1/studio/orders/{order.Id}/reject", new TextRequest("Não faço esse estilo"), Ct)).OrderOf();
        var retention = app.Services.GetRequiredService<RetentionService>();
        var url = $"/v1/studio/orders/{order.Id}";

        await retention.ApplyAsync(Ct);
        Assert.Equal("Serpente", (await studio.GetFromJsonAsync<OrderView>(url, Ct))!.Idea);

        await Age(order.Id, "91 days");
        await retention.ApplyAsync(Ct);
        var seen = (await studio.GetFromJsonAsync<OrderView>(url, Ct))!;
        Assert.Equal(("", null, "Carlos Nunes"), (seen.Idea, seen.Note, seen.ClientName));

        await Age(order.Id, "3 years");
        await retention.ApplyAsync(Ct);
        await retention.ApplyAsync(Ct);
        seen = (await studio.GetFromJsonAsync<OrderView>(url, Ct))!;
        Assert.Equal((Eraser.Name, "", null), (seen.ClientName, seen.ClientEmail, seen.Phone));
        Assert.Empty((await customer.GetFromJsonAsync<List<OrderView>>("/v1/orders", Ct))!);
    }

    private Task Age(Guid orderId, string interval) =>
        app.Sql($"UPDATE orders SET updated_at = now() - interval '{interval}' WHERE id = '{orderId}'");

    private sealed class FakeAccounts : IAccounts
    {
        public List<string> Deleted { get; } = [];

        public Task DeleteAsync(string userId, CancellationToken ct)
        {
            Deleted.Add(userId);
            return Task.CompletedTask;
        }
    }
}

/// <summary>Em um banco só dele: o teste apaga o estúdio da Ana.</summary>
public class StudioDeletionTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Excluir_o_estudio_apaga_tudo_dele_e_espera_as_sessoes_confirmadas()
    {
        var (customer, order) = await app.Reserve();
        (await app.Review(order.Booking!.Id, "approve")).EnsureSuccessStatusCode();
        var studio = app.ClientFor(BookingApp.Ana);
        var url = "/v1/studio/data/delete";
        var name = order.StudioName;

        Assert.Equal(HttpStatusCode.BadRequest, (await studio.PostAsJsonAsync(url, new EraseRequest("outro"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await studio.PostAsJsonAsync(url, new EraseRequest(name), Ct)).StatusCode);

        (await customer.PostAsJsonAsync($"/v1/orders/{order.Id}/cancel", new SessionRef(order.Booking!.Id), Ct)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, (await studio.PostAsJsonAsync(url, new EraseRequest(name), Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await app.CreateClient().GetAsync("/v1/public/ana", Ct)).StatusCode);
        Assert.Empty((await customer.GetFromJsonAsync<List<OrderView>>("/v1/orders", Ct))!);
        Assert.Equal(HttpStatusCode.Forbidden, (await studio.GetAsync("/v1/studio/orders", Ct)).StatusCode);
        Assert.Empty(await app.Services.GetRequiredService<ProofStorage>().ListAsync($"{BookingApp.Ana}/", Ct));
    }
}
