using Wolverine.Attributes;

namespace Nankora.Booking.Events;

/// <summary>Contrato em docs/events/schemas. Só o id: quem guarda algo do estúdio apaga o seu (ADR 0028).</summary>
[MessageIdentity("StudioDeleted")]
public record StudioDeleted(Guid EventId, DateTimeOffset OccurredAt, Guid TenantId)
{
    public string Type => "StudioDeleted";
}
