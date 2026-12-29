using System.Net.Http.Headers;
using System.Net.Http.Json;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;

namespace Nankora.Booking.Admin;

/// <summary><c>Up</c> nulo: não há como verificar daqui.</summary>
public record ServiceStatus(string Name, bool? Up);

public record DeadLetterQueue(string Name, int? Messages);

public record AssistantUse(string Studio, int Messages);

public record SystemStatus(DateTimeOffset At, IReadOnlyList<ServiceStatus> Services,
    IReadOnlyList<DeadLetterQueue> DeadLetters, IReadOnlyList<AssistantUse>? AssistantUse);

public record StudioUsage(Guid TenantId, int Messages);

/// <summary>Como o sistema está. Só contagens: nem o conteúdo das mensagens presas nem o das conversas.</summary>
public static class SystemEndpoints
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    public static void MapSystemEndpoints(this IEndpointRouteBuilder app) =>
        app.MapGet("/v1/admin/system", GetAsync).RequireAuthorization(AdminAccess.Policy);

    private static async Task<IResult> GetAsync(HttpRequest request, BookingDbContext db, IConfiguration config,
        IHttpClientFactory clients, TimeProvider clock, CancellationToken ct)
    {
        var gateway = IsUpAsync(clients, config["Admin:Services:Gateway"], ct);
        var assistant = IsUpAsync(clients, config["Admin:Services:Assistant"], ct);
        var keycloak = IsUpAsync(clients,
            config["Auth:AdminAuthority"] is { } authority ? $"{authority}/.well-known/openid-configuration" : null, ct);
        var kafka = Task.Run(() => KafkaIsUp(config["Kafka:BootstrapServers"]!), ct);

        var services = new List<ServiceStatus>
        {
            new("Gateway", await gateway),
            new("Booking", true),
            new("Assistant", await assistant),
            // O Notification não tem HTTP: não há o que perguntar.
            new("Notification", null),
            new("Keycloak", await keycloak),
            new("Kafka", await kafka),
            new("PostgreSQL", await db.Database.CanConnectAsync(ct))
        };

        return Results.Ok(new SystemStatus(clock.GetUtcNow(), services,
            [new("Booking", await DeadLettersAsync(db, ct)), new("Notification", null), new("Assistant", null)],
            await AssistantUseAsync(request, db, config, clients, ct)));
    }

    private static async Task<bool?> IsUpAsync(IHttpClientFactory clients, string? url, CancellationToken ct)
    {
        if (url is null)
            return null;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Patience);
            using var response = await clients.CreateClient().GetAsync(url, limit.Token);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private static bool KafkaIsUp(string servers)
    {
        try
        {
            using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = servers }).Build();
            return admin.GetMetadata(Patience).Brokers.Count > 0;
        }
        catch (KafkaException)
        {
            return false;
        }
    }

    internal static async Task<int?> DeadLettersAsync(BookingDbContext db, CancellationToken ct)
    {
        try
        {
            return await db.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM wolverine.wolverine_dead_letters")
                .SingleAsync(ct);
        }
        catch (Npgsql.PostgresException e) when (e.SqlState == Npgsql.PostgresErrorCodes.UndefinedTable)
        {
            return null;
        }
    }

    /// <summary>Quem responde é o Assistant, com o mesmo token; os nomes são daqui. Nulo se ele não responder.</summary>
    private static async Task<IReadOnlyList<AssistantUse>?> AssistantUseAsync(HttpRequest request, BookingDbContext db,
        IConfiguration config, IHttpClientFactory clients, CancellationToken ct)
    {
        if (config["Admin:AssistantBaseUrl"] is not { } address
            || !AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var token))
            return null;

        List<StudioUsage>? usage;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Patience);
            using var message = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(address), "v1/admin/assistant/usage"));
            message.Headers.Authorization = token;
            using var response = await clients.CreateClient().SendAsync(message, limit.Token);
            if (!response.IsSuccessStatusCode)
                return null;
            usage = await response.Content.ReadFromJsonAsync<List<StudioUsage>>(limit.Token);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }

        var ids = usage!.Select(u => u.TenantId).ToList();
        var names = await db.Tenants.AsNoTracking().Where(t => ids.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => t.DisplayName, ct);
        return usage!.OrderByDescending(u => u.Messages)
            .Where(u => names.ContainsKey(u.TenantId))
            .Select(u => new AssistantUse(names[u.TenantId], u.Messages)).ToList();
    }
}
