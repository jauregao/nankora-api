using System.Net;
using System.Net.Http.Json;
using Nankora.Booking.Studio;

namespace Nankora.Tests;

public class ShowcaseTests(BookingApp app) : IClassFixture<BookingApp>
{
    private const string Studio = "/v1/studio/showcase";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>JPEG mínimo com um trecho Exif, que não pode sair de volta.</summary>
    private static readonly byte[] Photo =
    [
        0xFF, 0xD8,
        0xFF, 0xE1, 0x00, 0x0B, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0x00, (byte)'G', (byte)'P', (byte)'S', 0x00,
        0xFF, 0xDA, 0x00, 0x02, 0x12, 0x34, 0xFF, 0xD9
    ];

    private static MultipartFormDataContent Form(byte[]? photo, params (string Name, string Value)[] fields)
    {
        var form = new MultipartFormDataContent();
        foreach (var (name, value) in fields)
            form.Add(new StringContent(value), name);
        if (photo is not null)
            form.Add(new ByteArrayContent(photo), "photo", "foto.jpg");
        return form;
    }

    private async Task<(HttpClient Client, string Slug)> PublishedAsync()
    {
        var (client, _) = await OnboardingTests.NewStudioAsync(app);
        var slug = $"vitrine-{Guid.NewGuid():N}"[..20];
        (await client.PutAsJsonAsync("/v1/studio/onboarding", new { step = 7, data = OnboardingTests.Complete(slug) }, Ct))
            .EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/v1/studio/onboarding/submit", new { confirmed = true }, Ct)).EnsureSuccessStatusCode();
        return (client, slug);
    }

    [Fact]
    public async Task Flash_e_foto_aparecem_na_pagina_sem_o_local_e_so_o_dono_altera()
    {
        var (client, slug) = await PublishedAsync();
        var (other, _) = await PublishedAsync();
        var visitor = app.CreateClient();

        var invalid = await client.PostAsync(Studio, Form("texto"u8.ToArray(), ("kind", "flash")), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PostAsync(Studio, Form(Photo, ("kind", "gallery")), Ct)).StatusCode);

        var added = await client.PostAsync(Studio,
            Form(Photo, ("kind", "flash"), ("name", "Andorinha"), ("price", "250.00"), ("sizeCm", "7")), Ct);
        var flash = (await added.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ShowcaseView>(Ct))!;
        (await client.PostAsync(Studio, Form(Photo, ("kind", "gallery"), ("authorized", "true")), Ct))
            .EnsureSuccessStatusCode();

        var shown = (await visitor.GetFromJsonAsync<Showcase>($"/v1/public/{slug}/showcase", Ct))!;
        // A declaração de uso de imagem fica gravada com a foto da galeria.
        Assert.Equal("A pessoa tatuada autorizou o uso destas fotos.", await app.Sql(
            $"SELECT authorization_text FROM showcase_items WHERE id = '{shown.Gallery.Single().Id}' AND authorized_at IS NOT NULL",
            (Guid)(await app.Sql($"SELECT id FROM tenants WHERE slug = '{slug}'"))!));
        Assert.Equal(("Andorinha", 250m, "Disponivel"),
            (shown.Flashes.Single().Name, shown.Flashes.Single().Price, shown.Flashes.Single().Status));
        var bytes = await visitor.GetByteArrayAsync($"/v1/public/{slug}/showcase/{flash.Id}/photo", Ct);
        Assert.Equal(-1, bytes.AsSpan().IndexOf("Exif"u8));

        // Outro estúdio não vê, não muda e não apaga.
        var theirs = (await other.GetFromJsonAsync<Showcase>(Studio, Ct))!;
        Assert.Empty(theirs.Flashes);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"{Studio}/{flash.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{Studio}/{flash.Id}/photo", Ct)).StatusCode);

        var changed = await client.PutAsync($"{Studio}/{flash.Id}",
            Form(null, ("name", "Andorinha"), ("price", "300.00"), ("sizeCm", "7"), ("status", "Vendido")), Ct);
        Assert.Equal("Vendido", (await changed.Content.ReadFromJsonAsync<ShowcaseView>(Ct))!.Status);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Studio}/{flash.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await visitor.GetAsync($"/v1/public/{slug}/showcase/{flash.Id}/photo", Ct)).StatusCode);
    }
}
