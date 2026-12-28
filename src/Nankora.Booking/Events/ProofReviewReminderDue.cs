using Wolverine.Attributes;

namespace Nankora.Booking.Events;

/// <summary>Contrato em docs/events/schemas. Sem dados pessoais (ADR 0014).</summary>
[MessageIdentity("ProofReviewReminderDue")]
public record ProofReviewReminderDue(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid TenantId,
    Guid BookingId,
    DateTimeOffset WaitingSince,
    int ReminderNumber)
{
    public string Type => "ProofReviewReminderDue";
}
