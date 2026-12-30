using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Nankora.Gateway;

/// <summary>
/// A sessão da administração (ADR 0033): outro realm, outro cookie (<c>SameSite=Strict</c>) e só ele vale em
/// <c>/v1/admin</c>. Cai depois de 15 minutos parada e, de qualquer jeito, em 8 horas.
/// </summary>
public static class AdminSession
{
    public const string Cookie = "admin-cookie";
    public const string Oidc = "admin-oidc";
    public const string Policy = "admin-session";
    public static readonly TimeSpan Idle = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan Maximum = TimeSpan.FromHours(8);
    private const string StartedAt = "admin.started";

    public static void AddAdminSession(this AuthenticationBuilder authentication, IConfiguration config,
        bool development)
    {
        authentication
            .AddCookie(Cookie, options =>
            {
                options.Cookie.Name = "nankora.admin";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.ExpireTimeSpan = Idle;
                options.SlidingExpiration = true;
                options.Events.OnRedirectToLogin = context => Status(context.Response, StatusCodes.Status401Unauthorized);
                options.Events.OnRedirectToAccessDenied = context => Status(context.Response, StatusCodes.Status403Forbidden);
                options.Events.OnValidatePrincipal = RenewAsync;
            })
            .AddOpenIdConnect(Oidc, options =>
            {
                options.SignInScheme = Cookie;
                options.SignOutScheme = Cookie;
                options.Authority = config["Auth:AdminAuthority"];
                options.ClientId = "nankora-admin";
                options.ClientSecret = config["ADMIN_CLIENT_SECRET"];
                options.CallbackPath = "/signin-oidc-admin";
                options.SignedOutCallbackPath = "/signout-callback-oidc-admin";
                options.RemoteSignOutPath = "/signout-oidc-admin";
                options.ResponseType = "code";
                options.ResponseMode = "query";
                options.UsePkce = true;
                options.SaveTokens = true;
                options.MapInboundClaims = false;
                options.TokenValidationParameters.NameClaimType = "preferred_username";
                options.RequireHttpsMetadata = !development;
                options.CorrelationCookie.SameSite = SameSiteMode.Lax;
                options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.NonceCookie.SameSite = SameSiteMode.Lax;
                options.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.Events.OnRedirectToIdentityProvider = context =>
                {
                    // Para as ações que pedem o segundo fator de novo: o login anterior não vale.
                    if (context.Properties.Items.ContainsKey("again"))
                        context.ProtocolMessage.MaxAge = "0";
                    if (context.Properties.Items.TryGetValue("action", out var action))
                        context.ProtocolMessage.SetParameter("kc_action", action);
                    return Task.CompletedTask;
                };
                options.Events.OnTicketReceived = context =>
                {
                    context.Properties!.Items[StartedAt] =
                        context.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow().ToString("o");
                    // Sessão do cookie, não do token: quem renova o token é RenewAsync.
                    context.Properties.IsPersistent = false;
                    context.Properties.ExpiresUtc = null;
                    return Task.CompletedTask;
                };
            });
    }

    /// <summary>Encerra a sessão velha demais e troca o token de acesso, que dura 5 minutos, quando vai vencer.</summary>
    private static async Task RenewAsync(CookieValidatePrincipalContext context)
    {
        var services = context.HttpContext.RequestServices;
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var tokens = context.Properties.GetTokens().ToDictionary(t => t.Name, t => t.Value);

        if (!context.Properties.Items.TryGetValue(StartedAt, out var started)
            || now - DateTimeOffset.Parse(started!, CultureInfo.InvariantCulture) > Maximum
            || !tokens.TryGetValue("expires_at", out var expires))
        {
            await EndAsync(context);
            return;
        }
        if (DateTimeOffset.Parse(expires, CultureInfo.InvariantCulture) - now > TimeSpan.FromSeconds(30))
            return;

        var options = services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(Oidc);
        var configuration = await options.ConfigurationManager!.GetConfigurationAsync(context.HttpContext.RequestAborted);
        using var response = await options.Backchannel.PostAsync(configuration.TokenEndpoint,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = tokens.GetValueOrDefault("refresh_token") ?? "",
                ["client_id"] = options.ClientId!,
                ["client_secret"] = options.ClientSecret!
            }), context.HttpContext.RequestAborted);
        // O Keycloak recusa quando a sessão dele acabou ou a conta foi desligada.
        if (!response.IsSuccessStatusCode)
        {
            await EndAsync(context);
            return;
        }

        var fresh = new OpenIdConnectMessage(await response.Content.ReadAsStringAsync(context.HttpContext.RequestAborted));
        tokens["access_token"] = fresh.AccessToken;
        tokens["refresh_token"] = fresh.RefreshToken;
        tokens["expires_at"] = now.AddSeconds(int.Parse(fresh.ExpiresIn, CultureInfo.InvariantCulture))
            .ToString("o", CultureInfo.InvariantCulture);
        context.Properties.StoreTokens(tokens.Select(t => new AuthenticationToken { Name = t.Key, Value = t.Value }));
        context.ShouldRenew = true;
    }

    private static async Task EndAsync(CookieValidatePrincipalContext context)
    {
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(Cookie);
    }

    private static Task Status(HttpResponse response, int status)
    {
        response.StatusCode = status;
        return Task.CompletedTask;
    }

    public static void MapAdminSession(this WebApplication app, Func<string?, bool> isLocalPath)
    {
        app.MapGet("/bff/admin/login", (string? returnUrl, bool? again, string? action) =>
        {
            var properties = new AuthenticationProperties { RedirectUri = isLocalPath(returnUrl) ? returnUrl : "/admin" };
            if (again == true)
                properties.Items["again"] = "1";
            // Mexer no segundo fator sempre pede o login de novo.
            if (AdminSecurity.Action(action) is { } allowed)
            {
                properties.Items["action"] = allowed;
                properties.Items["again"] = "1";
            }
            return Results.Challenge(properties, [Oidc]);
        });

        app.MapGet("/bff/admin/user", (ClaimsPrincipal user) => Results.Ok(new
        {
            name = user.FindFirstValue("name") ?? user.FindFirstValue("preferred_username"),
            email = user.FindFirstValue("email"),
            logoutUrl = $"/bff/admin/logout?sid={user.FindFirstValue("sid")}"
        })).RequireAuthorization(Policy);

        app.MapGet("/bff/admin/logout", (ClaimsPrincipal user, string? sid) =>
            sid is not null && sid == user.FindFirstValue("sid")
                ? Results.SignOut(new AuthenticationProperties { RedirectUri = "/admin" }, [Cookie, Oidc])
                : Results.BadRequest()).RequireAuthorization(Policy);
    }
}
