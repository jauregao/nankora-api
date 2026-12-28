using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Nankora.Notification.Email;

public record BookingContact(string ClientName, string ClientEmail, string TattooerName, string TattooerEmail, string ProofLink, string TimeZone);

public interface IBookingContacts
{
    Task<BookingContact> GetAsync(Guid tenantId, Guid bookingId, CancellationToken ct);
}

/// <summary>Busca o contato na hora de enviar, para ele não passar pelo Kafka (ADR 0014).</summary>
public class HttpBookingContacts(IHttpClientFactory clients) : IBookingContacts
{
    public const string ClientName = "booking";

    public async Task<BookingContact> GetAsync(Guid tenantId, Guid bookingId, CancellationToken ct) =>
        await clients.CreateClient(ClientName)
            .GetFromJsonAsync<BookingContact>($"internal/v1/bookings/{bookingId}/contact?tenantId={tenantId}", ct)
        ?? throw new InvalidOperationException($"Resposta vazia ao buscar o contato da reserva {bookingId}.");
}

/// <summary>Autentica o serviço no Keycloak (client credentials) e reaproveita o token até perto de vencer.</summary>
public class ServiceTokenHandler(ServiceTokens tokens) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokens.GetAsync(ct));
        return await base.SendAsync(request, ct);
    }
}

public class ServiceTokens(IHttpClientFactory clients, IConfiguration configuration, TimeProvider clock)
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
                    ["client_id"] = "nankora-notification",
                    ["client_secret"] = configuration["NOTIFICATION_CLIENT_SECRET"]!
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
