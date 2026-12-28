using Wolverine.Attributes;

namespace Nankora.Notification.Events;

/// <summary>Cópia do contrato do lado do consumidor (ADR 0005).</summary>
[MessageIdentity("ProofRejected")]
public record ProofRejected(Guid EventId, Guid TenantId, Guid BookingId, string ReasonCode, DateTimeOffset ResubmitUntil);
