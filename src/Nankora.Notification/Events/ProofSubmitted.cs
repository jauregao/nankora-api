using Wolverine.Attributes;

namespace Nankora.Notification.Events;

/// <summary>Cópia do contrato do lado do consumidor (ADR 0005).</summary>
[MessageIdentity("ProofSubmitted")]
public record ProofSubmitted(Guid EventId, Guid TenantId, Guid BookingId);
