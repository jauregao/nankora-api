using System.Net;
using System.Net.Http.Json;

namespace Nankora.Assistant.Knowledge;

public record KnowledgeSection(string Title, string Text);

public record StudioContent(string StudioName, IReadOnlyList<KnowledgeSection> Sections);

public interface IStudioContentSource
{
    /// <summary><c>null</c> se o estúdio não existe ou ainda não foi publicado.</summary>
    Task<StudioContent?> GetAsync(Guid tenantId, CancellationToken ct);
}

public class BookingKnowledge(IHttpClientFactory clients) : IStudioContentSource
{
    public const string ClientName = "booking";

    public async Task<StudioContent?> GetAsync(Guid tenantId, CancellationToken ct)
    {
        using var response = await clients.CreateClient(ClientName).GetAsync($"internal/v1/studios/{tenantId}/knowledge", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<StudioContent>(ct);
    }
}
