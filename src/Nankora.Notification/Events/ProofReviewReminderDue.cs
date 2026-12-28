using Wolverine.Attributes;

namespace Nankora.Notification.Events;

/// <summary>Cópia do contrato do lado do consumidor (ADR 0005).</summary>
[MessageIdentity("ProofReviewReminderDue")]
public record ProofReviewReminderDue(Guid EventId, Guid TenantId, Guid BookingId, DateTimeOffset WaitingSince, int ReminderNumber);
