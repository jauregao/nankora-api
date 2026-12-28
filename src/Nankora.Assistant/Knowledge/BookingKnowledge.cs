using System.Net;
using System.Net.Http.Json;

namespace Nankora.Assistant.Knowledge;

public record KnowledgeSection(string Title, string Text);

public record StudioContent(string StudioName, IReadOnlyList<KnowledgeSection> Sections);

public record PublishedStudio(Guid TenantId, string DisplayName, IReadOnlyList<string> BodyParts);

public record EstimateRequest(decimal WidthCm, decimal HeightCm, string BodyPart, bool Color, bool Shading);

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

    public async Task<PublishedStudio?> FindAsync(string slug, CancellationToken ct)
    {
        using var response = await clients.CreateClient(ClientName)
            .GetAsync($"internal/v1/studios/by-slug/{Uri.EscapeDataString(slug)}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<PublishedStudio>(ct);
    }

    /// <summary>Só a duração: o preço sai do tatuador, no orçamento. <c>null</c> se o pedido não é aceito.</summary>
    public async Task<int?> EstimateMinutesAsync(string slug, EstimateRequest request, CancellationToken ct)
    {
        using var response = await clients.CreateClient(ClientName)
            .PostAsJsonAsync($"v1/public/{Uri.EscapeDataString(slug)}/quotes", request, ct);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
            return null;
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Estimate>(ct))!.EstimatedMinutes;
    }

    private sealed record Estimate(int EstimatedMinutes);
}
