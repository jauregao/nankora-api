using Wolverine.Attributes;

namespace Nankora.Booking.Events;

/// <summary>Contrato em docs/events/schemas. Sem dados pessoais (ADR 0014).</summary>
[MessageIdentity("ProofSubmitted")]
public record ProofSubmitted(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid BookingId,
    int Attempt)
{
    public string Type => "ProofSubmitted";
}
