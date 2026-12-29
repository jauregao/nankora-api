using Wolverine.Attributes;

namespace Nankora.Assistant.Knowledge;

/// <summary>Contrato em docs/events/schemas.</summary>
[MessageIdentity("StudioDeleted")]
public record StudioDeleted(Guid EventId, DateTimeOffset OccurredAt, Guid TenantId);

public static class StudioDeletedHandler
{
    /// <summary>Base de conhecimento e conversas do estúdio. Apagar de novo não muda nada.</summary>
    public static async Task Handle(StudioDeleted message, TenantDatabase database, CancellationToken ct)
    {
        await using var work = await database.OpenAsync(message.TenantId, ct);
        await using var command = work.Command("DELETE FROM knowledge_chunks; DELETE FROM conversations;");
        await command.ExecuteNonQueryAsync(ct);
        await work.CommitAsync(ct);
    }
}
