using System.Globalization;

namespace Nankora.Assistant.Knowledge;

public record StoredChunk(Chunk Chunk, float[] Embedding);

/// <summary>
/// Trechos indexados no pgvector. A busca é exata: cada estúdio tem poucas dezenas de trechos, então não há
/// índice aproximado.
/// </summary>
public class KnowledgeStore(TenantDatabase database)
{
    public async Task<IReadOnlyList<StoredChunk>> LoadAsync(Guid tenantId, CancellationToken ct)
    {
        await using var work = await database.OpenAsync(tenantId, ct);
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
        await using var work = await database.OpenAsync(tenantId, ct);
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
        await work.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<Chunk>> NearestAsync(Guid tenantId, float[] query, int limit, CancellationToken ct)
    {
        await using var work = await database.OpenAsync(tenantId, ct);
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
}
