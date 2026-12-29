using Wolverine.Attributes;

namespace Nankora.Booking.Events;

/// <summary>Contrato em docs/events/schemas. Sem dados pessoais (ADR 0014).</summary>
[MessageIdentity("OrderChanged")]
public record OrderChanged(Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, Guid OrderId, string Change)
{
    public const string Submitted = "submitted";
    public const string InfoRequested = "info_requested";
    public const string Answered = "answered";
    public const string Approved = "approved";
    public const string Rejected = "rejected";

    public string Type => "OrderChanged";
}
