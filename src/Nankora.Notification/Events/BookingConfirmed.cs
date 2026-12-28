using Wolverine.Attributes;

namespace Nankora.Notification.Events;

/// <summary>Cópia do contrato do lado do consumidor (ADR 0005).</summary>
[MessageIdentity("BookingConfirmed")]
public record BookingConfirmed(Guid EventId, Guid TenantId, Guid BookingId, DateTimeOffset StartsAt, string TimeZone);
