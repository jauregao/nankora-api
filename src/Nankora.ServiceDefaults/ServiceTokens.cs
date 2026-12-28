using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Nankora.ServiceDefaults;

/// <summary>Autentica o serviço no Keycloak (client credentials) e reaproveita o token até perto de vencer.</summary>
public class ServiceTokens(IHttpClientFactory clients, IConfiguration configuration, TimeProvider clock,
    string clientId, string secretKey)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _token;
    private DateTimeOffset _expiresAt;

    public async Task<string> GetAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_token is not null && clock.GetUtcNow() < _expiresAt)
                return _token;

            using var response = await clients.CreateClient().PostAsync(
                $"{configuration["Auth:Authority"]}/protocol/openid-connect/token",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials",
                    ["client_id"] = clientId,
                    ["client_secret"] = configuration[secretKey]!
                }), ct);
            response.EnsureSuccessStatusCode();

            var token = await response.Content.ReadFromJsonAsync<TokenResponse>(ct)
                ?? throw new InvalidOperationException("O Keycloak não devolveu token.");
            _token = token.AccessToken;
            _expiresAt = clock.GetUtcNow().AddSeconds(token.ExpiresIn - 30);
            return _token;
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}

public class ServiceTokenHandler(ServiceTokens tokens) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokens.GetAsync(ct));
        return await base.SendAsync(request, ct);
    }
}

public static class ServiceTokenRegistration
{
    /// <summary>Cliente HTTP para chamar outro serviço com o token deste.</summary>
    public static IHttpClientBuilder AddServiceClient(this IServiceCollection services, string name, Uri baseAddress,
        string clientId, string secretKey)
    {
        services.AddSingleton(provider => new ServiceTokens(provider.GetRequiredService<IHttpClientFactory>(),
            provider.GetRequiredService<IConfiguration>(), TimeProvider.System, clientId, secretKey));
        services.AddTransient<ServiceTokenHandler>();
        return services.AddHttpClient(name, http => http.BaseAddress = baseAddress)
            .AddHttpMessageHandler<ServiceTokenHandler>();
    }
}
