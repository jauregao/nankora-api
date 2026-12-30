using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;

namespace Nankora.Gateway;

/// <summary>
/// O token do Keycloak vale 15 minutos. Perto do fim, o gateway pede outro com o refresh token; a sessão só
/// cai quando o Keycloak não renova mais (saída, 30 minutos sem uso ou o teto de 10 horas).
/// </summary>
public static class SessionRenewal
{
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(1);

    public static async Task RenewAsync(CookieValidatePrincipalContext context)
    {
        var services = context.HttpContext.RequestServices;
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var properties = context.Properties;
        if (!DateTimeOffset.TryParse(properties.GetTokenValue("expires_at"), CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var expiresAt)
            || expiresAt - now > Margin
            || properties.GetTokenValue("refresh_token") is not { } refreshToken)
            return;

        var options = services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>()
            .Get(OpenIdConnectDefaults.AuthenticationScheme);
        try
        {
            var ct = context.HttpContext.RequestAborted;
            var configuration = await options.ConfigurationManager!.GetConfigurationAsync(ct);
            using var response = await options.Backchannel.PostAsync(configuration.TokenEndpoint,
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = refreshToken,
                    ["client_id"] = options.ClientId!,
                    ["client_secret"] = options.ClientSecret!
                }), ct);

            // 400 é o Keycloak dizendo que a sessão acabou.
            if (response.StatusCode == System.Net.HttpStatusCode.BadRequest)
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return;
            }
            response.EnsureSuccessStatusCode();

            using var tokens = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var json = tokens.RootElement;
            properties.UpdateTokenValue("access_token", json.GetProperty("access_token").GetString()!);
            properties.UpdateTokenValue("refresh_token", json.GetProperty("refresh_token").GetString()!);
            if (json.TryGetProperty("id_token", out var id))
                properties.UpdateTokenValue("id_token", id.GetString()!);
            properties.UpdateTokenValue("expires_at",
                now.AddSeconds(json.GetProperty("expires_in").GetInt32()).ToString("o", CultureInfo.InvariantCulture));
            context.ShouldRenew = true;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException
            or InvalidOperationException)
        {
            // Keycloak fora do ar não desloga: a próxima chamada tenta de novo.
            services.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(SessionRenewal))
                .LogWarning(e, "Não deu para renovar a sessão");
        }
    }
}
