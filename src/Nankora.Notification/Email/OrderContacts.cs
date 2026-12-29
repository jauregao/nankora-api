using System.Net.Http.Json;

namespace Nankora.Notification.Email;

public record OrderContact(string ClientName, string ClientEmail, string TattooerName, string TattooerEmail,
    string ClientLink, string PanelLink, decimal? Price, IReadOnlyList<string>? Muted = null);

public interface IOrderContacts
{
    Task<OrderContact> GetAsync(Guid tenantId, Guid orderId, CancellationToken ct);
}

/// <summary>Busca o contato na hora de enviar, para ele não passar pelo Kafka (ADR 0014).</summary>
public class HttpOrderContacts(IHttpClientFactory clients) : IOrderContacts
{
    public async Task<OrderContact> GetAsync(Guid tenantId, Guid orderId, CancellationToken ct) =>
        await clients.CreateClient(HttpBookingContacts.ClientName)
            .GetFromJsonAsync<OrderContact>($"internal/v1/orders/{orderId}/contact?tenantId={tenantId}", ct)
        ?? throw new InvalidOperationException($"Resposta vazia ao buscar o contato do pedido {orderId}.");
}
