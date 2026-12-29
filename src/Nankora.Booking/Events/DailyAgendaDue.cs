using Wolverine.Attributes;

namespace Nankora.Booking.Events;

/// <summary>Contrato em docs/events/schemas. Sem dados pessoais (ADR 0014).</summary>
[MessageIdentity("DailyAgendaDue")]
public record DailyAgendaDue(Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, DateOnly Date)
{
    public string Type => "DailyAgendaDue";
}
