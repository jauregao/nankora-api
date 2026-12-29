using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Nankora.Booking.Admin;
using Nankora.Booking.Studio;

namespace Nankora.Tests;

public class PilotTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NewEmail() => $"{Guid.NewGuid():N}"[..16] + "@nankora.test";

    private HttpClient Tattooer(string email) => app.ClientWith(
        new Claim("sub", Guid.NewGuid().ToString()),
        new Claim("roles", "tatuador"),
        new Claim("email", email),
        new Claim("email_verified", "true", ClaimValueTypes.Boolean));

    private HttpClient Admin() => app.Admin();

    private async Task<PilotEntry> EntryAsync(string email) =>
        (await Admin().GetFromJsonAsync<List<PilotEntry>>("/v1/admin/pilot", Ct))!.Single(e => e.Email == email);

    private async Task DecideAsync(string action, string email) => Assert.Equal(HttpStatusCode.NoContent,
        (await Admin().PostAsJsonAsync($"/v1/admin/pilot/{action}", new PilotEmail(email), Ct)).StatusCode);

    [Fact]
    public async Task Sem_convite_nao_cria_estudio_e_o_pedido_fica_pendente()
    {
        var email = NewEmail();
        var client = Tattooer(email.ToUpperInvariant());

        var first = await client.PutAsync("/v1/studio/me", null, Ct);
        var again = await client.PutAsync("/v1/studio/me", null, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, first.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, again.StatusCode);
        var problem = await first.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(CreateStudio.PilotClosed, problem.GetProperty("type").GetString());
        var entry = await EntryAsync(email);
        Assert.Equal("Pending", entry.Status);
        Assert.Empty(entry.Studios);
    }

    [Fact]
    public async Task Aprovado_cria_o_estudio_e_revogado_perde_painel_e_pagina_ate_ser_aprovado_de_novo()
    {
        var email = NewEmail();
        var client = Tattooer(email);
        await DecideAsync("approve", email);
        var created = await client.PutAsync("/v1/studio/me", null, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var slug = (await created.Content.ReadFromJsonAsync<MyStudio>(Ct))!.Slug;

        await DecideAsync("revoke", email);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/v1/studio/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsync("/v1/studio/me", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/v1/bookings", Ct)).StatusCode);
        Assert.Equal("Revoked", (await EntryAsync(email)).Status);
        Assert.Equal(slug, Assert.Single((await EntryAsync(email)).Studios).Slug);

        await DecideAsync("approve", email);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/v1/studio/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Revogar_tira_a_pagina_publica_do_ar()
    {
        // A Ana dos dados de teste já está publicada.
        var anonymous = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/v1/public/ana", Ct)).StatusCode);

        await DecideAsync("revoke", "ana@nankora.test");
        var revoked = await anonymous.GetAsync("/v1/public/ana", Ct);
        await DecideAsync("approve", "ana@nankora.test");

        Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/v1/public/ana", Ct)).StatusCode);
    }

    [Fact]
    public async Task So_admin_administra_o_piloto()
    {
        var tattooer = Tattooer(NewEmail());

        // O token do realm dos tatuadores não vale na administração: é como não ter sessão.
        Assert.Equal(HttpStatusCode.Unauthorized, (await tattooer.GetAsync("/v1/admin/pilot", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await tattooer.PostAsJsonAsync("/v1/admin/pilot/approve", new PilotEmail(NewEmail()), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync("/v1/admin/pilot", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Admin().PostAsJsonAsync("/v1/admin/pilot/approve", new PilotEmail("sem-arroba"), Ct)).StatusCode);
    }
}
