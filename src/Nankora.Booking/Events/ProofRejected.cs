using Wolverine.Attributes;

namespace Nankora.Booking.Events;

/// <summary>Contrato em docs/events/schemas. Sem dados pessoais (ADR 0014).</summary>
[MessageIdentity("ProofRejected")]
public record ProofRejected(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid BookingId,
    string ReasonCode,
    DateTimeOffset ResubmitUntil)
{
    public string Type => "ProofRejected";
}
