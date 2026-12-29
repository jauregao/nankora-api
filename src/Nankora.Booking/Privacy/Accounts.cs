using System.Net;

namespace Nankora.Booking.Privacy;

public interface IAccounts
{
    /// <summary>Apaga a conta de login. Uma conta que já não existe não é erro.</summary>
    Task DeleteAsync(string userId, CancellationToken ct);
}

/// <summary>API de administração do Keycloak, com a credencial de serviço do Booking.</summary>
public class KeycloakAccounts(IHttpClientFactory clients, IConfiguration configuration) : IAccounts
{
    public const string ClientName = "keycloak-admin";

    public async Task DeleteAsync(string userId, CancellationToken ct)
    {
        var realm = configuration["Auth:Authority"]!.TrimEnd('/').Replace("/realms/", "/admin/realms/");
        using var response = await clients.CreateClient(ClientName)
            .DeleteAsync($"{realm}/users/{Uri.EscapeDataString(userId)}", ct);
        if (response.StatusCode != HttpStatusCode.NotFound)
            response.EnsureSuccessStatusCode();
    }
}
