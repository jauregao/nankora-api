using Wolverine;
using Wolverine.Attributes;
using Wolverine.EntityFrameworkCore;
using Nankora.Booking.Data;

namespace Nankora.Booking.Events;

/// <summary>Contrato em docs/events/schemas. Só diz qual estúdio mudou; o conteúdo é buscado pela API.</summary>
[MessageIdentity("StudioKnowledgeChanged")]
public record StudioKnowledgeChanged(Guid EventId, DateTimeOffset OccurredAt, Guid TenantId)
{
    public string Type => "StudioKnowledgeChanged";
}

public static class StudioKnowledgeChangedPublishing
{
    /// <summary>Vai para o outbox na transação aberta. A chave por estúdio mantém as mudanças em ordem.</summary>
    public static ValueTask PublishKnowledgeChangedAsync(this IDbContextOutbox<BookingDbContext> outbox, Guid tenantId,
        DateTimeOffset now) =>
        outbox.PublishAsync(new StudioKnowledgeChanged(Guid.CreateVersion7(), now, tenantId),
            new DeliveryOptions { PartitionKey = tenantId.ToString() });
}
