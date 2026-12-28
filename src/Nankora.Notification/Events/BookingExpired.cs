using Wolverine.Attributes;

namespace Nankora.Notification.Events;

/// <summary>Cópia do contrato do lado do consumidor (ADR 0005).</summary>
[MessageIdentity("BookingExpired")]
public record BookingExpired(Guid EventId, Guid TenantId, Guid BookingId);
