using System.Net;
using System.Net.Http.Json;

namespace Nankora.Assistant.Knowledge;

public record KnowledgeSection(string Title, string Text);

public record StudioContent(string StudioName, IReadOnlyList<KnowledgeSection> Sections);

public record PublishedStudio(Guid TenantId, string DisplayName, IReadOnlyList<string> BodyParts, bool Chat = true);

public record EstimateRequest(decimal WidthCm, decimal HeightCm, string BodyPart, bool Color, bool Shading);

public interface IStudioContentSource
{
    /// <summary><c>null</c> se o estúdio não existe ou ainda não foi publicado.</summary>
    Task<StudioContent?> GetAsync(Guid tenantId, CancellationToken ct);
}

public class BookingKnowledge(IHttpClientFactory clients) : IStudioContentSource
{
    public const string ClientName = "booking";
    public const string UserClientName = "booking-user";

    /// <summary>
    /// De quem é o token. Quem valida é o Booking: o pedido segue com a credencial do próprio tatuador.
    /// </summary>
    public async Task<(HttpStatusCode Status, string? Slug)> StudioOfAsync(string authorization, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "v1/studio/me");
        request.Headers.TryAddWithoutValidation("Authorization", authorization);
        using var response = await clients.CreateClient(UserClientName).SendAsync(request, ct);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return (response.StatusCode, null);
        response.EnsureSuccessStatusCode();
        return (response.StatusCode, (await response.Content.ReadFromJsonAsync<MyStudio>(ct))!.Slug);
    }

    private sealed record MyStudio(string Slug);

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
