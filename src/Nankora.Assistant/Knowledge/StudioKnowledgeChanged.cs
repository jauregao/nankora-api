using Wolverine.Attributes;

namespace Nankora.Assistant.Knowledge;

/// <summary>Contrato em docs/events/schemas.</summary>
[MessageIdentity("StudioKnowledgeChanged")]
public record StudioKnowledgeChanged(Guid EventId, DateTimeOffset OccurredAt, Guid TenantId);

public static class StudioKnowledgeChangedHandler
{
    public static Task Handle(StudioKnowledgeChanged message, KnowledgeIndex index, CancellationToken ct) =>
        index.RefreshAsync(message.TenantId, ct);
}
