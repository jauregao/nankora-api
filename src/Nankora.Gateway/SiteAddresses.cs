using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Nankora.Gateway;

/// <summary>
/// O site principal (<c>App:Domain</c>) e a página de cada estúdio (<c>&lt;slug&gt;.</c>) são o mesmo site para
/// a sessão do cliente (ADR 0037). Sem a configuração, tudo fica preso ao endereço de quem chamou.
/// </summary>
public sealed partial class SiteAddresses(string? domain)
{
    private readonly string? domain = string.IsNullOrWhiteSpace(domain) ? null : domain.Trim().ToLowerInvariant();

    /// <summary>
    /// Para onde o login pode voltar: um caminho do próprio endereço, ou o endereço completo do site principal
    /// ou de um estúdio, com o mesmo protocolo e porta do pedido. Fora disso, <c>null</c>: o login não vira
    /// um redirecionamento aberto.
    /// </summary>
    public string? Return(HttpRequest request, string? url)
    {
        if (url is null || url.Any(c => char.IsControl(c) || c == '\\'))
            return null;
        if (url.StartsWith('/'))
            return url.StartsWith("//", StringComparison.Ordinal) ? null : url;

        if (!url.StartsWith($"{request.Scheme}://", StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(url, UriKind.Absolute, out var target)
            || target.UserInfo.Length > 0
            || !Belongs(target.Host)
            || target.Port != (request.Host.Port ?? (request.IsHttps ? 443 : 80)))
            return null;
        return target.AbsoluteUri;
    }

    public bool Belongs(string host) =>
        domain is not null
        && (host.Equals(domain, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith($".{domain}", StringComparison.OrdinalIgnoreCase)
            && Slug().IsMatch(host[..^(domain.Length + 1)]));

    /// <summary>O domínio do cookie, ou <c>null</c> para ele valer só no endereço que respondeu.</summary>
    public string? CookieDomain(HostString host) => Belongs(host.Host) ? domain : null;

    [GeneratedRegex("^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$", RegexOptions.IgnoreCase)]
    private static partial Regex Slug();
}

/// <summary>O cookie da sessão, que vale em todos os endereços do site.</summary>
public sealed class SiteCookie(SiteAddresses site) : CookieBuilder
{
    public override CookieOptions Build(HttpContext context, DateTimeOffset expiresFrom)
    {
        var options = base.Build(context, expiresFrom);
        options.Domain = site.CookieDomain(context.Request.Host);
        return options;
    }
}
