using Wolverine.Attributes;

namespace Nankora.Booking.Events;

/// <summary>Contrato em docs/events/schemas. Sem dados pessoais (ADR 0014). <c>Kind</c>: <c>before</c> ou <c>due</c>.</summary>
[MessageIdentity("StudioFeeReminderDue")]
public record StudioFeeReminderDue(Guid EventId, DateTimeOffset OccurredAt, Guid TenantId, Guid ChargeId, string Kind)
{
    public string Type => "StudioFeeReminderDue";
}
