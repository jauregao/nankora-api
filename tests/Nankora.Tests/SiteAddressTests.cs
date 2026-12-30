using Microsoft.AspNetCore.Http;
using Nankora.Gateway;

namespace Nankora.Tests;

public class SiteAddressTests
{
    private static readonly SiteAddresses Site = new("nankora.app");

    [Theory]
    [InlineData("/meus-pedidos", "/meus-pedidos")]
    [InlineData("https://nankora.app/painel", "https://nankora.app/painel")]
    [InlineData("https://ana.nankora.app/meus-pedidos", "https://ana.nankora.app/meus-pedidos")]
    [InlineData("https://ANA.Nankora.App/pedir/ana", "https://ana.nankora.app/pedir/ana")]
    public void Volta_para_o_proprio_site(string url, string expected) =>
        Assert.Equal(expected, Site.Return(Request(), url));

    [Theory]
    [InlineData(null)]
    [InlineData("meus-pedidos")]
    [InlineData("//evil.com")]
    [InlineData("/\\evil.com")]
    [InlineData("https://evil.com/")]
    [InlineData("https://nankora.app.evil.com/")]
    [InlineData("https://evilnankora.app/")]
    [InlineData("https://a.ana.nankora.app/")]
    [InlineData("https://ana.nankora.app@evil.com/")]
    [InlineData("https://evil.com@ana.nankora.app/")]
    [InlineData("https://evil.com\\@ana.nankora.app/")]
    [InlineData("http://ana.nankora.app/")]
    [InlineData("https://ana.nankora.app:8443/")]
    [InlineData("https://ana.nankora.app/\r\nSet-Cookie: x")]
    [InlineData("javascript:alert(1)")]
    public void Recusa_o_que_sai_do_site(string? url) => Assert.Null(Site.Return(Request(), url));

    [Fact]
    public void Sem_dominio_configurado_so_aceita_caminho()
    {
        var site = new SiteAddresses(null);

        Assert.Equal("/painel", site.Return(Request(), "/painel"));
        Assert.Null(site.Return(Request(), "https://nankora.app/painel"));
        Assert.Null(site.CookieDomain(new HostString("nankora.app")));
    }

    [Theory]
    [InlineData("nankora.app", "nankora.app")]
    [InlineData("ana.nankora.app", "nankora.app")]
    // Chamado por outro nome (o gateway direto, na rede interna), o cookie fica preso a ele.
    [InlineData("localhost", null)]
    [InlineData("outro.app", null)]
    public void O_cookie_so_leva_o_dominio_quando_o_endereco_e_do_site(string host, string? expected) =>
        Assert.Equal(expected, Site.CookieDomain(new HostString(host)));

    private static HttpRequest Request()
    {
        var request = new DefaultHttpContext().Request;
        request.Scheme = "https";
        request.Host = new HostString("nankora.app");
        return request;
    }
}
