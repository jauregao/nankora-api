using Wolverine.Attributes;

namespace Nankora.Notification.Events;

[MessageIdentity("DailyAgendaDue")]
public record DailyAgendaDue(Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, DateOnly Date);
