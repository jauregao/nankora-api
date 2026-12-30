using System.Globalization;
using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Nankora.Gateway;
using Yarp.ReverseProxy.Forwarder;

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

    [Fact]
    public async Task O_limite_e_por_visitante_atras_de_um_proxy_conhecido()
    {
        await using var gateway = FromAddress();
        var client = gateway.CreateClient();

        for (var call = 0; call < 30; call++)
            Assert.NotEqual(HttpStatusCode.TooManyRequests, await Public(client, "127.0.0.1", "203.0.113.1"));

        Assert.Equal(HttpStatusCode.TooManyRequests, await Public(client, "127.0.0.1", "203.0.113.1"));
        Assert.NotEqual(HttpStatusCode.TooManyRequests, await Public(client, "127.0.0.1", "203.0.113.2"));
    }

    [Fact]
    public async Task Quem_nao_e_proxy_nao_escolhe_o_proprio_IP()
    {
        await using var gateway = FromAddress();
        var client = gateway.CreateClient();

        for (var call = 0; call < 30; call++)
            await Public(client, "198.51.100.7", $"203.0.113.{call}");

        Assert.Equal(HttpStatusCode.TooManyRequests, await Public(client, "198.51.100.7", "203.0.113.200"));
    }

    [Theory]
    [InlineData(3600, HttpStatusCode.OK, HttpStatusCode.OK, 0)]
    [InlineData(10, HttpStatusCode.OK, HttpStatusCode.OK, 1)]
    [InlineData(-600, HttpStatusCode.OK, HttpStatusCode.OK, 1)]
    [InlineData(-600, HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized, 1)]
    [InlineData(-600, HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK, 1)]
    public async Task O_token_perto_do_fim_e_renovado(int secondsLeft, HttpStatusCode keycloak,
        HttpStatusCode expected, int calls)
    {
        var token = new TokenEndpoint(keycloak);
        await using var gateway = Gateway().WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
            {
                options.ConfigurationManager = new Microsoft.IdentityModel.Protocols.StaticConfigurationManager<
                    OpenIdConnectConfiguration>(new() { TokenEndpoint = "https://keycloak.invalid/token" });
                options.Backchannel = new HttpClient(token);
            })));
        var client = gateway.CreateClient();
        var cookies = gateway.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var properties = new AuthenticationProperties
        {
            IssuedUtc = DateTimeOffset.UtcNow, ExpiresUtc = DateTimeOffset.UtcNow.AddHours(5)
        };
        properties.StoreTokens(
        [
            new() { Name = "access_token", Value = "antigo" },
            new() { Name = "refresh_token", Value = "renovavel" },
            new() { Name = "expires_at", Value = DateTimeOffset.UtcNow.AddSeconds(secondsLeft).ToString("o", CultureInfo.InvariantCulture) }
        ]);
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("preferred_username", "ana")], "teste",
            "preferred_username", "roles"));
        var ticket = new AuthenticationTicket(user, properties, CookieAuthenticationDefaults.AuthenticationScheme);
        var request = new HttpRequestMessage(HttpMethod.Get, "/bff/user");
        request.Headers.Add("Cookie", $"nankora.session={cookies.TicketDataFormat.Protect(ticket)}");

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(calls, token.Calls);
        // Cookie novo só quando renovou; apagado quando o Keycloak encerrou a sessão.
        var renewed = calls == 1 && keycloak != HttpStatusCode.ServiceUnavailable;
        Assert.Equal(renewed, response.Headers.Contains("Set-Cookie"));
    }

    private sealed class TokenEndpoint(HttpStatusCode status) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent("""{"access_token":"novo","refresh_token":"outro","expires_in":900}""")
            });
        }
    }

    [Fact]
    public async Task Em_producao_o_cookie_e_seguro_e_o_proxy_diz_que_e_HTTPS()
    {
        await using var gateway = FromAddress().WithWebHostBuilder(builder => builder.UseEnvironment("Production"));
        var client = gateway.CreateClient(new() { BaseAddress = new Uri("http://nankora.example") });
        var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Add("Test-Connection", "127.0.0.1");
        request.Headers.Add("X-Forwarded-Proto", "https");

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.True(response.Headers.Contains("Strict-Transport-Security"));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        var cookies = gateway.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>();
        Assert.Equal(CookieSecurePolicy.Always,
            cookies.Get(CookieAuthenticationDefaults.AuthenticationScheme).Cookie.SecurePolicy);
        Assert.Equal(CookieSecurePolicy.Always, cookies.Get(AdminSession.Cookie).Cookie.SecurePolicy);
    }

    [Fact]
    public async Task Com_as_chaves_guardadas_outra_copia_le_o_mesmo_cookie()
    {
        var keys = Directory.CreateTempSubdirectory("nankora-chaves-");
        WebApplicationFactory<GatewayMarker> Copy() =>
            Gateway().WithWebHostBuilder(builder => builder.UseSetting("DataProtection:KeysPath", keys.FullName));
        static IDataProtector Protector(WebApplicationFactory<GatewayMarker> gateway) =>
            gateway.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("teste");

        await using var first = Copy();
        var sealedValue = Protector(first).Protect("sessão");
        await using var second = Copy();

        Assert.Equal("sessão", Protector(second).Unprotect(sealedValue));
        keys.Delete(recursive: true);
    }

    private static async Task<HttpStatusCode> Public(HttpClient client, string connection, string forwardedFor)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/v1/public/ana");
        request.Headers.Add("Test-Connection", connection);
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return (await client.SendAsync(request, TestContext.Current.CancellationToken)).StatusCode;
    }

    /// <summary>O servidor de teste não tem IP de conexão: cada chamada diz de onde veio.</summary>
    private static WebApplicationFactory<GatewayMarker> FromAddress() =>
        Gateway().WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IStartupFilter, ConnectionAddress>();
            services.AddSingleton<IForwarderHttpClientFactory, FakeBooking>();
        }));

    /// <summary>Responde na hora: o que se mede é o limite, e uma conexão recusada demora segundos no Windows.</summary>
    private sealed class FakeBooking : HttpMessageHandler, IForwarderHttpClientFactory
    {
        public HttpMessageInvoker CreateClient(ForwarderHttpClientContext context) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }

    private sealed class ConnectionAddress : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, proceed) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(context.Request.Headers["Test-Connection"].ToString());
                await proceed();
            });
            next(app);
        };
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
