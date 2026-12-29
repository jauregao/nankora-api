using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Nankora.Booking.Studio;

namespace Nankora.Tests;

public class CreateStudioTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient NewUser(string email, bool verified = true)
    {
        app.Invite(email);
        return app.ClientWith(
        new Claim("sub", Guid.NewGuid().ToString()),
        new Claim("email", email),
        new Claim("email_verified", verified ? "true" : "false", ClaimValueTypes.Boolean));
    }

    private static string Unique(string prefix) => $"{prefix}{Guid.NewGuid():N}"[..20];

    [Fact]
    public async Task Primeiro_acesso_cria_o_estudio_uma_unica_vez()
    {
        var name = Unique("maria");
        var client = NewUser($"{name}@nankora.test");

        var first = await client.PutAsync("/v1/studio/me", null, Ct);
        var again = await client.PutAsync("/v1/studio/me", null, Ct);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var created = await first.Content.ReadFromJsonAsync<MyStudio>(Ct);
        Assert.Equal(name, created!.Slug);
        Assert.Equal(created, await again.Content.ReadFromJsonAsync<MyStudio>(Ct));
        Assert.False(created.Published);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/v1/public/{name}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Pedidos_simultaneos_criam_um_estudio_so()
    {
        var client = NewUser($"{Unique("junto")}@nankora.test");

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => client.PutAsync("/v1/studio/me", null, Ct)));

        Assert.All(responses, r => Assert.True(r.IsSuccessStatusCode, r.StatusCode.ToString()));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        var studios = await Task.WhenAll(responses.Select(r => r.Content.ReadFromJsonAsync<MyStudio>(Ct)));
        Assert.Single(studios.Distinct());
    }

    [Fact]
    public async Task Sem_email_confirmado_nao_cria()
    {
        var unverified = await NewUser($"{Unique("novo")}@nankora.test", verified: false).PutAsync("/v1/studio/me", null, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, unverified.StatusCode);
    }

    [Fact]
    public async Task Conta_sem_estudio_nao_entra_no_painel_ate_criar()
    {
        var client = NewUser($"{Unique("cliente")}@nankora.test");

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/v1/studio/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/v1/bookings", Ct)).StatusCode);
    }

    [Fact]
    public async Task Mesmo_email_de_outro_estudio_cria_um_novo_e_nao_entrega_o_existente()
    {
        var response = await NewUser("ana@nankora.test").PutAsync("/v1/studio/me", null, Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var studio = await response.Content.ReadFromJsonAsync<MyStudio>(Ct);
        Assert.StartsWith("ana-", studio!.Slug);
    }

    [Theory]
    [InlineData("João.Silva+tattoo@x.com", "joao-silva-tattoo")]
    [InlineData("__@x.com", "estudio")]
    [InlineData("a@x.com", "estudio-a")]
    public void Slug_vem_do_email(string email, string slug) => Assert.Equal(slug, CreateStudio.SlugFrom(email));
}
