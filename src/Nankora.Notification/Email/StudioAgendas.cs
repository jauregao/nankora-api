using System.Net;
using System.Net.Http.Json;

namespace Nankora.Notification.Email;

public record AgendaEntry(DateTimeOffset StartsAt, string ClientName);

public record StudioAgenda(string TattooerEmail, string PanelLink, string TimeZone, bool Wanted,
    IReadOnlyList<AgendaEntry> Sessions);

public interface IStudioAgendas
{
    /// <summary><c>null</c> se o estúdio saiu do ar.</summary>
    Task<StudioAgenda?> GetAsync(Guid tenantId, DateOnly date, CancellationToken ct);
}

/// <summary>Busca a agenda na hora de enviar, para ela não passar pelo Kafka (ADR 0014).</summary>
public class HttpStudioAgendas(IHttpClientFactory clients) : IStudioAgendas
{
    public async Task<StudioAgenda?> GetAsync(Guid tenantId, DateOnly date, CancellationToken ct)
    {
        using var response = await clients.CreateClient(HttpBookingContacts.ClientName)
            .GetAsync($"internal/v1/studios/{tenantId}/agenda?date={date:yyyy-MM-dd}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<StudioAgenda>(ct);
    }
}
