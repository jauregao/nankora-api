using Wolverine.Attributes;

namespace Nankora.Notification.Events;

/// <summary>Cópia do contrato do lado do consumidor (ADR 0005).</summary>
[MessageIdentity("OrderChanged")]
public record OrderChanged(Guid EventId, Guid TenantId, Guid OrderId, string Change);
