using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nankora.Booking.Studio;

namespace Nankora.Tests;

public class OnboardingTests(BookingApp app) : IClassFixture<BookingApp>
{
    private const string Form = "/v1/studio/onboarding";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<(HttpClient Client, string Slug)> NewStudioAsync() => NewStudioAsync(app);

    internal static async Task<(HttpClient Client, string Slug)> NewStudioAsync(BookingApp app)
    {
        var name = $"novo{Guid.NewGuid():N}"[..20];
        app.Invite($"{name}@nankora.test");
        var client = app.ClientWith(
            new Claim("sub", Guid.NewGuid().ToString()),
            new Claim("roles", "tatuador"),
            new Claim("email", $"{name}@nankora.test"),
            new Claim("email_verified", "true", ClaimValueTypes.Boolean));
        (await client.PutAsync("/v1/studio/me", null, Ct)).EnsureSuccessStatusCode();
        return (client, name);
    }

    internal static JsonObject Complete(string slug) => JsonNode.Parse($$"""
        {
          "displayName": "Corvo Tattoo", "city": "Recife", "slug": "{{slug}}", "instagram": "@corvo", "minimumAge": 18,
          "prices": { "minimumPrice": 200, "pricePerCm2": 4, "colorExtraPercent": 30, "shadingExtraPercent": 20,
                      "cm2PerHour": 60, "rangePercent": 15, "bodyParts": { "antebraco": 0, "costela": 30 } },
          "deposit": { "pixKeyType": "email", "pixKey": "pix@exemplo.com", "pixName": "Marina Alves",
                       "type": "percent", "value": 30, "deadlineHours": 48 },
          "schedule": { "days": [{ "day": 2, "from": "10:00", "to": "19:00" }], "breakMinutes": 30, "noticeDays": 2, "replyDays": 3 }
        }
        """)!.AsObject();

    private static Task<HttpResponseMessage> Save(HttpClient client, JsonObject data, int step = 1) =>
        client.PutAsJsonAsync(Form, new { step, data }, Ct);

    private static Task<HttpResponseMessage> Submit(HttpClient client, bool confirmed = true) =>
        client.PostAsJsonAsync($"{Form}/submit", new { confirmed }, Ct);

    private static async Task<string[]> ErrorFields(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors")
            .EnumerateObject().Select(e => e.Name).ToArray();

    [Fact]
    public async Task Comeca_com_valores_iniciais_e_volta_de_onde_parou()
    {
        var (client, slug) = await NewStudioAsync();
        var first = await client.GetFromJsonAsync<Onboarding>(Form, Ct);

        await Save(client, new JsonObject { ["displayName"] = "Pela metade" }, step: 4);
        var again = await client.GetFromJsonAsync<Onboarding>(Form, Ct);

        Assert.Equal(slug, first!.Data.Slug);
        Assert.Equal(1, first.Step);
        Assert.Null(first.UpdatedAt);
        Assert.Equal(4, again!.Step);
        Assert.Equal("Pela metade", again.Data.DisplayName);
        Assert.NotNull(again.UpdatedAt);
    }

    private static MultipartFormDataContent Image(params byte[] content) =>
        new() { { new ByteArrayContent(content), "photo", "../foto.jpg" } };

    [Fact]
    public async Task Foto_do_estudio_so_aceita_imagem_e_so_o_dono_ve()
    {
        var (client, _) = await NewStudioAsync();
        var (other, _) = await NewStudioAsync();
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xD9];

        var empty = await client.GetAsync($"{Form}/photo", Ct);
        var fake = await client.PutAsync($"{Form}/photo", Image("<svg/>"u8.ToArray()), Ct);
        var saved = await client.PutAsync($"{Form}/photo", Image(jpeg), Ct);
        var mine = await client.GetAsync($"{Form}/photo", Ct);
        var theirs = await other.GetAsync($"{Form}/photo", Ct);
        await client.DeleteAsync($"{Form}/photo", Ct);
        var removed = await client.GetAsync($"{Form}/photo", Ct);

        Assert.Equal(HttpStatusCode.NotFound, empty.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, fake.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        Assert.Equal("image/jpeg", mine.Content.Headers.ContentType!.MediaType);
        Assert.Equal(jpeg, await mine.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(HttpStatusCode.NotFound, theirs.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
    }

    [Fact]
    public async Task Incompleto_nao_libera_e_diz_o_que_falta()
    {
        var (client, slug) = await NewStudioAsync();
        var data = Complete(slug);
        data["deposit"]!["pixKey"] = null;
        await Save(client, data, 7);

        var response = await Submit(client);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(["deposit.pixKey"], await ErrorFields(response));
        Assert.False((await client.GetFromJsonAsync<MyStudio>("/v1/studio/me", Ct))!.Published);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/v1/public/{slug}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Sem_rascunho_ou_sem_conferir_nao_publica()
    {
        var (client, slug) = await NewStudioAsync();
        var empty = await Submit(client);
        await Save(client, Complete(slug), 7);

        var unchecked_ = await Submit(client, confirmed: false);

        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Contains("schedule.days", await ErrorFields(empty));
        Assert.Equal(["confirmed"], await ErrorFields(unchecked_));
    }

    [Fact]
    public async Task Configuracoes_salvam_uma_parte_sem_mexer_nas_outras()
    {
        var (client, _) = await NewStudioAsync();
        var slug = $"ajuste-{Guid.NewGuid():N}"[..20];
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync("/v1/studio/settings", Ct)).StatusCode);
        await Save(client, Complete(slug), 7);
        (await Submit(client)).EnsureSuccessStatusCode();
        var before = (await client.GetFromJsonAsync<StudioSettingsView>("/v1/studio/settings", Ct))!;
        Task<HttpResponseMessage> Put(string section, OnboardingData data) =>
            client.PutAsJsonAsync($"/v1/studio/settings/{section}", data, Ct);

        var invalid = await Put("profile", before.Data with { City = " ", WhatsApp = "123" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(["city", "whatsApp"], (await ErrorFields(invalid)).Order());

        // O cartão de perfil não troca o endereço, o Pix nem os preços, mesmo que venham no corpo.
        (await Put("profile", before.Data with
        {
            DisplayName = "Gralha", City = "Santos", WhatsApp = "(13) 90000-0000", Slug = "outro",
            Deposit = null, Prices = null
        })).EnsureSuccessStatusCode();
        (await Put("rules", before.Data with { MinimumAge = 21, Policies = new("Até 48 horas", null, null, null) }))
            .EnsureSuccessStatusCode();
        var after = (await client.GetFromJsonAsync<StudioSettingsView>("/v1/studio/settings", Ct))!;
        Assert.Equal((slug, "Santos", 21, before.Data.Deposit!.PixKey),
            (after.Slug, after.Data.City, after.Data.MinimumAge, after.Data.Deposit!.PixKey));
        Assert.Equal(before.Data.Policies?.Faq?.Count, after.Data.Policies?.Faq?.Count);
        var page = (await client.GetFromJsonAsync<PublicStudio>($"/v1/public/{slug}", Ct))!;
        Assert.Equal(("Gralha", "Santos", "(13) 90000-0000"), (page.DisplayName, page.City, page.WhatsApp));
        Assert.Equal(HttpStatusCode.NotFound, (await Put("prices", after.Data)).StatusCode);
    }

    [Fact]
    public async Task Envio_completo_publica_a_pagina_com_os_precos_uma_vez_so()
    {
        var (client, _) = await NewStudioAsync();
        var slug = $"corvo-{Guid.NewGuid():N}"[..20];
        await Save(client, Complete(slug), 7);

        var responses = await Task.WhenAll(Submit(client), Submit(client), Submit(client));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal(new MyStudio(slug, "Corvo Tattoo", true), await client.GetFromJsonAsync<MyStudio>("/v1/studio/me", Ct));
        var page = await client.GetFromJsonAsync<PublicStudio>($"/v1/public/{slug}", Ct);
        var saved = await client.GetFromJsonAsync<Onboarding>(Form, Ct);
        // A página mostra cidade, Instagram e cuidados do formulário; a chave Pix não sai.
        Assert.Equal((saved!.Data.City, saved.Data.Instagram, saved.Data.Care?.Before), (page!.City, page.Instagram, page.CareBefore));
        Assert.NotNull(page.City);
        Assert.DoesNotContain("pix@exemplo.com", await client.GetStringAsync($"/v1/public/{slug}", Ct));
        Assert.Equal(["antebraco", "costela"], page!.BodyParts);
        Assert.True((await client.GetFromJsonAsync<Onboarding>(Form, Ct))!.Submitted);
        Assert.Equal(HttpStatusCode.Conflict, (await Save(client, Complete(slug))).StatusCode);
    }

    [Theory]
    [InlineData("admin", "reserved")]
    [InlineData("ana", "taken")]
    [InlineData("Ana_1", "invalid")]
    [InlineData("-ana", "invalid")]
    [InlineData("livre-mesmo", null)]
    public async Task Endereco_diz_se_esta_livre(string value, string? reason)
    {
        var (client, _) = await NewStudioAsync();

        var check = await client.GetFromJsonAsync<SlugCheck>($"{Form}/slug?value={value}", Ct);

        Assert.Equal(reason, check!.Reason);
        Assert.Equal(reason is null, check.Available);
        Assert.Equal(reason == "taken", check.Suggestions.Count > 0);
    }

    [Theory]
    [InlineData("admin", HttpStatusCode.BadRequest)]
    [InlineData("ana", HttpStatusCode.Conflict)]
    public async Task Envio_recusa_endereco_reservado_ou_de_outro(string slug, HttpStatusCode expected)
    {
        var (client, _) = await NewStudioAsync();
        await Save(client, Complete(slug), 7);

        var response = await Submit(client);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(["slug"], await ErrorFields(response));
        Assert.False((await client.GetFromJsonAsync<MyStudio>("/v1/studio/me", Ct))!.Published);
    }

    [Theory]
    [InlineData("prices", "pricePerCm2", "0")]
    [InlineData("prices", "colorExtraPercent", "79228162514264337593543950335")]
    [InlineData("deposit", "value", "101")]
    [InlineData("deposit", "deadlineHours", "5")]
    [InlineData("schedule", "replyDays", "0")]
    [InlineData("schedule", "days", "[null]")]
    [InlineData("schedule", "days", "[{\"day\":9,\"from\":\"10:00\",\"to\":\"19:00\"}]")]
    public async Task Valor_fora_da_regra_e_recusado_no_envio(string group, string field, string value)
    {
        var (client, slug) = await NewStudioAsync();
        var data = Complete(slug);
        data[group]![field] = JsonNode.Parse(value);
        (await Save(client, data, 7)).EnsureSuccessStatusCode();

        var response = await Submit(client);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal([$"{group}.{field}"], await ErrorFields(response));
    }

    [Theory]
    [InlineData("a\\u0000b")]
    [InlineData("grande")]
    public async Task Rascunho_que_o_banco_nao_guardaria_e_recusado(string bio)
    {
        var (client, _) = await NewStudioAsync();
        var text = bio == "grande" ? new string('a', 41_000) : "a\0b";

        var response = await Save(client, new JsonObject { ["bio"] = text });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Cada_estudio_ve_so_o_proprio_rascunho_e_cliente_nao_entra()
    {
        var (first, _) = await NewStudioAsync();
        var (second, slug) = await NewStudioAsync();
        await Save(first, new JsonObject { ["city"] = "Recife" });

        var other = await second.GetFromJsonAsync<Onboarding>(Form, Ct);
        var client = await app.ClientWith(new Claim("sub", "x"), new Claim("roles", "cliente")).GetAsync(Form, Ct);

        Assert.Equal(slug, other!.Data.Slug);
        Assert.Null(other.Data.City);
        Assert.Equal(HttpStatusCode.Forbidden, client.StatusCode);
    }

    [Fact]
    public async Task Simulacao_usa_a_mesma_conta_do_orcamento()
    {
        var (client, slug) = await NewStudioAsync();

        var response = await client.PostAsJsonAsync($"{Form}/preview", Complete(slug)["prices"], Ct);
        var preview = await response.Content.ReadFromJsonAsync<PricePreview>(Ct);

        Assert.Equal(("antebraco", 510m, 690m, 150), (preview!.BodyPart, preview.MinPrice, preview.MaxPrice, preview.EstimatedMinutes));
    }
}
