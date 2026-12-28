using System.Globalization;
using Npgsql;

namespace Nankora.Assistant.Knowledge;

public record StoredChunk(Chunk Chunk, float[] Embedding);

/// <summary>
/// Trechos indexados no pgvector. Toda leitura e escrita acontece numa transação presa ao estúdio, e o
/// Row-Level Security (forçado, porque o usuário é dono da tabela) barra o resto.
/// A busca é exata: cada estúdio tem poucas dezenas de trechos, então não há índice aproximado.
/// </summary>
public class KnowledgeStore(NpgsqlDataSource database)
{
    private const string Schema = """
        SELECT pg_advisory_xact_lock(hashtext('knowledge_schema'));
        CREATE TABLE IF NOT EXISTS knowledge_chunks (
            tenant_id uuid NOT NULL,
            position int NOT NULL,
            title text NOT NULL,
            content text NOT NULL,
            embedding vector(768) NOT NULL,
            updated_at timestamptz NOT NULL DEFAULT now(),
            PRIMARY KEY (tenant_id, position));
        ALTER TABLE knowledge_chunks ENABLE ROW LEVEL SECURITY;
        ALTER TABLE knowledge_chunks FORCE ROW LEVEL SECURITY;
        DROP POLICY IF EXISTS tenant_isolation ON knowledge_chunks;
        CREATE POLICY tenant_isolation ON knowledge_chunks
            USING (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid);
        """;

    private volatile bool _ready;

    public async Task<IReadOnlyList<StoredChunk>> LoadAsync(Guid tenantId, CancellationToken ct)
    {
        await using var work = await OpenAsync(tenantId, ct);
        await using var command = work.Command("SELECT title, content, embedding::text FROM knowledge_chunks ORDER BY position");
        await using var reader = await command.ExecuteReaderAsync(ct);
        var chunks = new List<StoredChunk>();
        while (await reader.ReadAsync(ct))
            chunks.Add(new(new(reader.GetString(0), reader.GetString(1)),
                reader.GetString(2).Trim('[', ']').Split(',').Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray()));
        return chunks;
    }

    public async Task ReplaceAsync(Guid tenantId, IReadOnlyList<StoredChunk> chunks, CancellationToken ct)
    {
        await using var work = await OpenAsync(tenantId, ct);
        // Duas indexações do mesmo estúdio ao mesmo tempo não se misturam.
        await using (var guard = work.Command("SELECT pg_advisory_xact_lock(hashtext($1))", tenantId.ToString()))
            await guard.ExecuteNonQueryAsync(ct);
        await using (var delete = work.Command("DELETE FROM knowledge_chunks"))
            await delete.ExecuteNonQueryAsync(ct);
        for (var i = 0; i < chunks.Count; i++)
        {
            await using var insert = work.Command(
                "INSERT INTO knowledge_chunks (tenant_id, position, title, content, embedding) VALUES ($1, $2, $3, $4, $5::vector)",
                tenantId, i, chunks[i].Chunk.Title, chunks[i].Chunk.Text, Literal(chunks[i].Embedding));
            await insert.ExecuteNonQueryAsync(ct);
        }
        await work.Transaction.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<Chunk>> NearestAsync(Guid tenantId, float[] query, int limit, CancellationToken ct)
    {
        await using var work = await OpenAsync(tenantId, ct);
        await using var command = work.Command(
            "SELECT title, content FROM knowledge_chunks ORDER BY embedding <=> $1::vector LIMIT $2", Literal(query), limit);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var chunks = new List<Chunk>();
        while (await reader.ReadAsync(ct))
            chunks.Add(new(reader.GetString(0), reader.GetString(1)));
        return chunks;
    }

    private static string Literal(float[] vector) =>
        "[" + string.Join(',', vector.Select(v => v.ToString("R", CultureInfo.InvariantCulture))) + "]";

    private async Task<TenantWork> OpenAsync(Guid tenantId, CancellationToken ct)
    {
        await EnsureSchemaAsync(ct);
        var connection = await database.OpenConnectionAsync(ct);
        var transaction = await connection.BeginTransactionAsync(ct);
        var work = new TenantWork(connection, transaction);
        await using var scope = work.Command("SELECT set_config('app.tenant_id', $1, true)", tenantId.ToString());
        await scope.ExecuteNonQueryAsync(ct);
        return work;
    }

    private async Task EnsureSchemaAsync(CancellationToken ct)
    {
        if (_ready)
            return;
        await using var connection = await database.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var command = new NpgsqlCommand(Schema, connection, transaction);
        await command.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
        _ready = true;
    }

    private sealed record TenantWork(NpgsqlConnection Connection, NpgsqlTransaction Transaction) : IAsyncDisposable
    {
        public NpgsqlCommand Command(string sql, params object[] values)
        {
            var command = new NpgsqlCommand(sql, Connection, Transaction);
            foreach (var value in values)
                command.Parameters.Add(new NpgsqlParameter { Value = value });
            return command;
        }

        public async ValueTask DisposeAsync()
        {
            await Transaction.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }
}
