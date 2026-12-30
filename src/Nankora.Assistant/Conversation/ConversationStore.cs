using System.Text.Json;

namespace Nankora.Assistant.Conversation;

/// <summary>Conversa já guardada: de quem é e o que foi dito. Sem conta, é de antes de ela ser registrada.</summary>
public record StoredConversation(string? AccountId, List<ChatTurn> Turns);

public record SavedConversation(Guid Id, DateTimeOffset UpdatedAt, List<ChatTurn> Turns, OrderSummary? Summary);

/// <summary>Conversas que o tatuador pode ler, por 30 dias, e a contagem de mensagens do dia.</summary>
public class ConversationStore(TenantDatabase database, IConfiguration config, TimeProvider clock)
{
    private const int RetentionDays = 30;

    /// <summary>
    /// Conta a mensagem da conta e diz se ainda cabe no teto dela. Vem antes da contagem do estúdio, para uma
    /// conta que passou do limite não gastar a cota dele.
    /// </summary>
    public async Task<bool> TryCountAccountAsync(string accountId, CancellationToken ct)
    {
        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        await using var work = await database.OpenAsync(Guid.Empty, ct);
        // Só o dia de hoje interessa: o resto sai, e com ele o identificador da conta.
        await using (var old = work.Command("DELETE FROM chat_account_usage WHERE day < $1", day))
            await old.ExecuteNonQueryAsync(ct);
        await using var command = work.Command("""
            INSERT INTO chat_account_usage (day, account_id, messages) VALUES ($1, $2, 1)
            ON CONFLICT (day, account_id) DO UPDATE SET messages = chat_account_usage.messages + 1
            RETURNING messages
            """, day, accountId);
        var messages = (int)(await command.ExecuteScalarAsync(ct))!;
        await work.CommitAsync(ct);
        return messages <= config.GetValue("Assistant:DailyLimitPerAccount", 40);
    }

    /// <summary>Conta a mensagem e diz se ainda cabe no teto do estúdio e no geral.</summary>
    public async Task<bool> TryCountAsync(Guid tenantId, CancellationToken ct)
    {
        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        await using var work = await database.OpenAsync(tenantId, ct);
        await using var command = work.Command("""
            WITH mine AS (
                INSERT INTO chat_usage (day, tenant_id, messages) VALUES ($1, $2, 1)
                ON CONFLICT (day, tenant_id) DO UPDATE SET messages = chat_usage.messages + 1
                RETURNING messages)
            SELECT mine.messages,
                   mine.messages + coalesce((SELECT sum(messages) FROM chat_usage WHERE day = $1 AND tenant_id <> $2), 0)
            FROM mine
            """, day, tenantId);
        int studio;
        long total;
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            await reader.ReadAsync(ct);
            studio = reader.GetInt32(0);
            total = reader.GetInt64(1);
        }
        await work.CommitAsync(ct);
        return studio <= config.GetValue("Assistant:DailyLimitPerStudio", 200)
            && total <= config.GetValue("Assistant:DailyLimit", 1000);
    }

    public async Task<StoredConversation?> FindAsync(Guid tenantId, Guid id, CancellationToken ct)
    {
        await using var work = await database.OpenAsync(tenantId, ct);
        await using var command = work.Command(
            "SELECT account_id, turns::text FROM conversations WHERE id = $1 AND updated_at >= $2",
            id, clock.GetUtcNow().AddDays(-RetentionDays));
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new(reader.IsDBNull(0) ? null : reader.GetString(0),
                JsonSerializer.Deserialize<List<ChatTurn>>(reader.GetString(1), JsonSerializerOptions.Web)!)
            : null;
    }

    public async Task SaveAsync(Guid tenantId, Guid id, string accountId, List<ChatTurn> turns, OrderSummary? summary,
        CancellationToken ct)
    {
        await using var work = await database.OpenAsync(tenantId, ct);
        await DeleteExpiredAsync(work, ct);
        await using var command = work.Command("""
            INSERT INTO conversations (tenant_id, id, started_at, updated_at, turns, summary, account_id)
            VALUES ($1, $2, $3, $3, $4::jsonb, $5::jsonb, $6)
            ON CONFLICT (tenant_id, id) DO UPDATE SET updated_at = excluded.updated_at, turns = excluded.turns,
                summary = coalesce(excluded.summary, conversations.summary), account_id = excluded.account_id
            """,
            tenantId, id, clock.GetUtcNow(), JsonSerializer.Serialize(turns, JsonSerializerOptions.Web),
            summary is null ? DBNull.Value : JsonSerializer.Serialize(summary, JsonSerializerOptions.Web),
            accountId);
        await command.ExecuteNonQueryAsync(ct);
        await work.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<SavedConversation>> ListAsync(Guid tenantId, CancellationToken ct)
    {
        await using var work = await database.OpenAsync(tenantId, ct);
        await DeleteExpiredAsync(work, ct);
        await using var command = work.Command(
            "SELECT id, updated_at, turns::text, summary::text FROM conversations ORDER BY updated_at DESC LIMIT 50");
        var conversations = new List<SavedConversation>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
                conversations.Add(new(reader.GetGuid(0), reader.GetFieldValue<DateTimeOffset>(1),
                    JsonSerializer.Deserialize<List<ChatTurn>>(reader.GetString(2), JsonSerializerOptions.Web)!,
                    reader.IsDBNull(3) ? null : JsonSerializer.Deserialize<OrderSummary>(reader.GetString(3), JsonSerializerOptions.Web)));
        }
        await work.CommitAsync(ct);
        return conversations;
    }

    private async Task DeleteExpiredAsync(TenantWork work, CancellationToken ct)
    {
        await using var command = work.Command("DELETE FROM conversations WHERE updated_at < $1",
            clock.GetUtcNow().AddDays(-RetentionDays));
        await command.ExecuteNonQueryAsync(ct);
    }
}
