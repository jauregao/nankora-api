using System.Net.Http.Headers;
using System.Net.Http.Json;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.ServiceDefaults;
using Wolverine.Persistence.Durability;

namespace Nankora.Booking.Admin;

/// <summary><c>Up</c> nulo: não há como verificar daqui.</summary>
public record ServiceStatus(string Name, bool? Up);

public record DeadLetterQueue(string Name, int? Messages, DateTimeOffset? Oldest = null, string? Reason = null);

public record AssistantUse(string Studio, int Messages);

public record SystemStatus(DateTimeOffset At, IReadOnlyList<ServiceStatus> Services,
    IReadOnlyList<DeadLetterQueue> DeadLetters, IReadOnlyList<AssistantUse>? AssistantUse);

public record StudioUsage(Guid TenantId, int Messages);

/// <summary>Como o sistema está. Só contagens: nem o conteúdo das mensagens presas nem o das conversas.</summary>
public static class SystemEndpoints
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    /// <summary>Os outros serviços com fila: o nome e a chave do endereço na configuração.</summary>
    private static readonly (string Name, string Setting)[] Others =
        [("Notification", "Admin:NotificationBaseUrl"), ("Assistant", "Admin:AssistantBaseUrl")];

    public static void MapSystemEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/admin/system", GetAsync).RequireAuthorization(AdminAccess.Policy);
        app.MapPost("/v1/admin/system/dead-letters/{queue}/replay", ReplayAsync).RequireAuthorization(AdminAccess.Policy);
    }

    /// <summary>A fila morta de cada serviço. Nulo: não deu para perguntar.</summary>
    internal static async Task<IReadOnlyList<DeadLetterQueue>> QueuesAsync(HttpRequest request, BookingDbContext db,
        IConfiguration config, IHttpClientFactory clients, CancellationToken ct)
    {
        var others = Others.Select(async other => Queue(other.Name,
            await CallAsync<DeadLetterCount>(request, config[other.Setting], HttpMethod.Get, DeadLetters.Path, clients, ct)))
            .ToList();
        return [Queue("Booking", await SummarizeAsync(db, ct)), .. await Task.WhenAll(others)];
    }

    private static DeadLetterQueue Queue(string name, DeadLetterCount? count) =>
        new(name, count?.Messages, count?.Oldest, count?.Reason);

    private static async Task<IResult> ReplayAsync(string queue, HttpRequest request, BookingDbContext db,
        IMessageStore store, IConfiguration config, IHttpClientFactory clients, TimeProvider clock, CancellationToken ct)
    {
        DeadLetterCount? replayed;
        if (queue == "Booking")
            replayed = new(await store.ReplayDeadLettersAsync(ct));
        else if (Others.FirstOrDefault(o => o.Name == queue) is { Name: not null } other)
            replayed = await CallAsync<DeadLetterCount>(request, config[other.Setting], HttpMethod.Post,
                DeadLetters.Path + "/replay", clients, ct);
        else
            return Results.NotFound();

        if (replayed is null)
            return Results.Problem($"O {queue} não respondeu. Tente de novo.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        if (replayed.Messages > 0)
        {
            db.Record(request.HttpContext.User, clock, AuditActions.DeadLettersReplayed,
                $"{queue}: {replayed.Messages}");
            await db.SaveChangesAsync(ct);
        }
        return Results.Ok(replayed);
    }

    /// <summary>Chama outro serviço com o token de quem está na área admin. Nulo se ele não responder.</summary>
    private static async Task<T?> CallAsync<T>(HttpRequest request, string? address, HttpMethod method, string path,
        IHttpClientFactory clients, CancellationToken ct) where T : class
    {
        if (address is null || !AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var token))
            return null;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Patience);
            using var message = new HttpRequestMessage(method, new Uri(new Uri(address), path));
            message.Headers.Authorization = token;
            using var response = await clients.CreateClient().SendAsync(message, limit.Token);
            return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<T>(limit.Token) : null;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task<IResult> GetAsync(HttpRequest request, BookingDbContext db, IConfiguration config,
        IHttpClientFactory clients, TimeProvider clock, CancellationToken ct)
    {
        var gateway = IsUpAsync(clients, config["Admin:Services:Gateway"], ct);
        var assistant = IsUpAsync(clients, config["Admin:Services:Assistant"], ct);
        var keycloak = IsUpAsync(clients,
            config["Auth:AdminAuthority"] is { } authority ? $"{authority}/.well-known/openid-configuration" : null, ct);
        var notification = IsUpAsync(clients,
            config["Admin:NotificationBaseUrl"] is { } address ? $"{address}health" : null, ct);
        var kafka = Task.Run(() => KafkaIsUp(config["Kafka:BootstrapServers"]!), ct);

        var services = new List<ServiceStatus>
        {
            new("Gateway", await gateway),
            new("Booking", true),
            new("Assistant", await assistant),
            new("Notification", await notification),
            new("Keycloak", await keycloak),
            new("Kafka", await kafka),
            new("PostgreSQL", await db.Database.CanConnectAsync(ct))
        };

        return Results.Ok(new SystemStatus(clock.GetUtcNow(), services,
            await QueuesAsync(request, db, config, clients, ct),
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

    private static async Task<DeadLetterCount?> SummarizeAsync(BookingDbContext db, CancellationToken ct)
    {
        try
        {
            var row = await db.Database
                .SqlQuery<DeadLetterRow>($"""
                    SELECT count(*)::int AS "Messages", min(sent_at) AS "Oldest",
                           mode() WITHIN GROUP (ORDER BY exception_type) AS "Reason"
                    FROM wolverine.wolverine_dead_letters WHERE replayable IS NOT TRUE
                    """)
                .SingleAsync(ct);
            return new(row.Messages, row.Oldest, row.Reason);
        }
        catch (Npgsql.PostgresException e) when (e.SqlState == Npgsql.PostgresErrorCodes.UndefinedTable)
        {
            return null;
        }
    }

    private record DeadLetterRow(int Messages, DateTimeOffset? Oldest, string? Reason);

    /// <summary>Quem responde é o Assistant, com o mesmo token; os nomes são daqui. Nulo se ele não responder.</summary>
    private static async Task<IReadOnlyList<AssistantUse>?> AssistantUseAsync(HttpRequest request, BookingDbContext db,
        IConfiguration config, IHttpClientFactory clients, CancellationToken ct)
    {
        var usage = await CallAsync<List<StudioUsage>>(request, config["Admin:AssistantBaseUrl"], HttpMethod.Get,
            "v1/admin/assistant/usage", clients, ct);
        if (usage is null)
            return null;

        var ids = usage.Select(u => u.TenantId).ToList();
        var names = await db.Tenants.AsNoTracking().Where(t => ids.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => t.DisplayName, ct);
        return usage.OrderByDescending(u => u.Messages)
            .Where(u => names.ContainsKey(u.TenantId))
            .Select(u => new AssistantUse(names[u.TenantId], u.Messages)).ToList();
    }
}
