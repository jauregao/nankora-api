using Wolverine.Attributes;

namespace Nankora.Notification.Events;

/// <summary>
/// Cópia do contrato do lado do consumidor, só com o que o e-mail usa. Os serviços não compartilham
/// código: o que os une é o schema em docs/events (ADR 0005).
/// </summary>
[MessageIdentity("BookingRequested")]
public record BookingRequested(
    Guid EventId,
    Guid TenantId,
    Guid BookingId,
    DateTimeOffset StartsAt,
    string TimeZone,
    DateTimeOffset ProofDeadline);
