using System.Net.Http.Json;

namespace Nankora.Notification.Email;

public record BookingContact(string ClientName, string ClientEmail, string TattooerName, string TattooerEmail,
    string ClientLink, string PanelLink, string TimeZone, IReadOnlyList<string>? Muted = null);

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
