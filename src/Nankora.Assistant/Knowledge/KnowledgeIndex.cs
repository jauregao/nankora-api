using Microsoft.Extensions.AI;

namespace Nankora.Assistant.Knowledge;

/// <summary>Indexa o conteúdo de um estúdio e busca os trechos mais próximos de uma pergunta.</summary>
public class KnowledgeIndex(IStudioContentSource source, KnowledgeStore store,
    IEmbeddingGenerator<string, Embedding<float>> embeddings, ILogger<KnowledgeIndex> log)
{
    public const int Dimensions = 768;

    public async Task RefreshAsync(Guid tenantId, CancellationToken ct)
    {
        var content = await source.GetAsync(tenantId, ct);
        var chunks = content is null ? [] : Chunker.Split(content.Sections).ToList();
        // O que não mudou reaproveita o vetor: economiza cota.
        var known = (await store.LoadAsync(tenantId, ct)).ToDictionary(c => c.Chunk, c => c.Embedding);
        var stored = new List<StoredChunk>(chunks.Count);
        foreach (var chunk in chunks)
            // Formato de documento do gemini-embedding-2. Um por chamada: em lote o modelo devolve um vetor só.
            stored.Add(new(chunk, known.TryGetValue(chunk, out var vector)
                ? vector
                : await EmbedAsync($"title: {chunk.Title} | text: {chunk.Text}", ct)));
        await store.ReplaceAsync(tenantId, stored, ct);
        log.LogInformation("Estúdio {TenantId} indexado em {Chunks} trechos", tenantId, stored.Count);
    }

    public async Task<IReadOnlyList<Chunk>> SearchAsync(Guid tenantId, string question, int limit, CancellationToken ct)
    {
        var query = await EmbedAsync($"task: question answering | query: {question}", ct);
        var found = await store.NearestAsync(tenantId, query, limit, ct);
        if (found.Count > 0)
            return found;

        // Estúdio publicado antes de o assistente existir, ou evento que ainda não chegou.
        await RefreshAsync(tenantId, ct);
        return await store.NearestAsync(tenantId, query, limit, ct);
    }

    private async Task<float[]> EmbedAsync(string text, CancellationToken ct) =>
        (await embeddings.GenerateVectorAsync(text, cancellationToken: ct)).ToArray();
}
