using Wolverine.Attributes;

namespace Nankora.Notification.Events;

/// <summary>Cópia do contrato do lado do consumidor (ADR 0005).</summary>
[MessageIdentity("StudioFeeReminderDue")]
public record StudioFeeReminderDue(Guid EventId, Guid TenantId, Guid ChargeId, string Kind);
