using System.Net;
using Nankora.Gateway;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Nankora.Tests;

public class GatewayTests
{
    [Theory]
    [InlineData("/internal/v1/bookings/00000000-0000-0000-0000-000000000000/contact", HttpStatusCode.NotFound)]
    [InlineData("/v1/bookings", HttpStatusCode.Unauthorized)]
    [InlineData("/v1/studio/price-table", HttpStatusCode.Unauthorized)]
    [InlineData("/bff/user", HttpStatusCode.Unauthorized)]
    [InlineData("/v1/admin/overview", HttpStatusCode.Unauthorized)]
    [InlineData("/v1/admin/assistant/usage", HttpStatusCode.Unauthorized)]
    [InlineData("/bff/admin/user", HttpStatusCode.Unauthorized)]
    [InlineData("/bff/admin/security", HttpStatusCode.Unauthorized)]
    public async Task Rotas_protegidas_nao_passam_sem_sessao(string path, HttpStatusCode expected)
    {
        await using var gateway = Gateway();

        var response = await gateway.CreateClient().GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task O_chat_nao_passa_sem_sessao()
    {
        await using var gateway = Gateway();

        var response = await gateway.CreateClient().PostAsync("/v1/public/ana/chat", null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Alterar_na_administracao_exige_o_cabecalho_contra_CSRF()
    {
        await using var gateway = Gateway();

        var response = await gateway.CreateClient().PostAsync("/v1/admin/pilot/approve", null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static WebApplicationFactory<GatewayMarker> Gateway() =>
        new WebApplicationFactory<GatewayMarker>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Auth:Authority", "https://keycloak.invalid/realms/nankora");
            builder.UseSetting("GATEWAY_CLIENT_SECRET", "somente-teste");
            builder.UseSetting("Auth:AdminAuthority", "https://keycloak.invalid/realms/nankora-admin");
            builder.UseSetting("ADMIN_CLIENT_SECRET", "somente-teste");
        });
}
