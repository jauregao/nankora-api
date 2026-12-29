using System.Net.Http.Json;

namespace Nankora.Notification.Email;

/// <summary><c>Open</c> é falso quando não há mais o que lembrar: paga, desligada ou sem valor.</summary>
public record StudioFeeContact(string TattooerName, string TattooerEmail, string Place, decimal Amount, DateOnly DueOn,
    bool Open, string PanelLink);

public interface IStudioFeeContacts
{
    Task<StudioFeeContact> GetAsync(Guid tenantId, Guid chargeId, CancellationToken ct);
}

/// <summary>Busca o contato e a situação na hora de enviar (ADRs 0014 e 0030).</summary>
public class HttpStudioFeeContacts(IHttpClientFactory clients) : IStudioFeeContacts
{
    public async Task<StudioFeeContact> GetAsync(Guid tenantId, Guid chargeId, CancellationToken ct) =>
        await clients.CreateClient(HttpBookingContacts.ClientName)
            .GetFromJsonAsync<StudioFeeContact>($"internal/v1/studio-fee/charges/{chargeId}/contact?tenantId={tenantId}", ct)
        ?? throw new InvalidOperationException($"Resposta vazia ao buscar a cobrança {chargeId}.");
}
