using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Studio;

namespace Nankora.Booking.Admin;

/// <summary>Situação de um estúdio para a administração. Não há situação de cobrança: ela fica para o MVP 2.</summary>
public static class StudioStatuses
{
    public const string Online = "online";
    public const string Draft = "draft";
    public const string Suspended = "suspended";
    /// <summary>Convite do piloto revogado.</summary>
    public const string Revoked = "revoked";

    public static readonly string[] All = [Online, Draft, Suspended, Revoked];

    public static string Of(Tenant t) =>
        t.BlockedAt is not null ? Suspended
        : t.SuspendedAt is not null ? Revoked
        : t.PublishedAt is not null ? Online : Draft;
}

public record AdminStudioItem(Guid Id, string Name, string? Owner, string Slug, string Status, DateTimeOffset? Since);

public record AdminStudioList(IReadOnlyList<AdminStudioItem> Items, Dictionary<string, int> Counts, int Page,
    bool HasNext, int Total);

public record AdminStudioName(Guid Id, string Name);

public record AdminTimelineEntry(string Kind, DateTimeOffset At, string? Reason);

public record AdminStudioDetail(Guid Id, string Name, string? Owner, string Email, string Slug, string? City,
    string Status, DateTimeOffset? PublishedAt, DateTimeOffset? BlockedAt, IReadOnlyList<AdminTimelineEntry> Timeline);

public record AdminOverview(Dictionary<string, int> Studios, int PilotPending,
    IReadOnlyList<DeadLetterQueue> DeadLetters, DateTimeOffset At);

public record SuspendRequest(string? Reason, string? Confirm);

public record ReactivateRequest(string? Reason);

/// <summary>
/// Tatuadores vistos pela administração. Só a conta e o estúdio: nada de pedidos, reservas, conversas ou
/// clientes. O Row-Level Security continua ligado; o que está em tabela com tenant é lido um estúdio por vez.
/// </summary>
public static class StudioAdminEndpoints
{
    public const int PageSize = 20;

    public static void MapStudioAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/v1/admin").RequireAuthorization(AdminAccess.Policy);
        admin.MapGet("/overview", OverviewAsync);
        admin.MapGet("/studios", ListAsync);
        // Para o filtro por estúdio da auditoria.
        admin.MapGet("/studios/names", async (BookingDbContext db, CancellationToken ct) =>
            await Existing(db).OrderBy(t => t.DisplayName).Select(t => new AdminStudioName(t.Id, t.DisplayName)).ToListAsync(ct));
        admin.MapGet("/studios/{id:guid}", DetailAsync);
        admin.MapPost("/studios/{id:guid}/suspend", SuspendAsync).RequireRecentSignIn();
        admin.MapPost("/studios/{id:guid}/unsuspend", ReactivateAsync).RequireRecentSignIn();
    }

    private static IQueryable<Tenant> Existing(BookingDbContext db) =>
        db.Tenants.AsNoTracking().Where(t => t.DeletedAt == null);

    private static Dictionary<string, int> Count(IEnumerable<Tenant> tenants)
    {
        var counts = StudioStatuses.All.ToDictionary(s => s, _ => 0);
        foreach (var tenant in tenants)
            counts[StudioStatuses.Of(tenant)]++;
        return counts;
    }

    private static async Task<IResult> OverviewAsync(HttpRequest request, BookingDbContext db, IConfiguration config,
        IHttpClientFactory clients, TimeProvider clock, CancellationToken ct) =>
        Results.Ok(new AdminOverview(Count(await Existing(db).ToListAsync(ct)),
            await db.PilotAccesses.CountAsync(a => a.Status == PilotAccess.Pending, ct),
            await SystemEndpoints.QueuesAsync(request, db, config, clients, ct), clock.GetUtcNow()));

    /// <summary>Só o nome de quem tatua; o resto das configurações (chave Pix, políticas) não sai daqui.</summary>
    private static async Task<string?> OwnerNameAsync(BookingDbContext db, Guid tenantId, CancellationToken ct)
    {
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        return await db.Database.SqlQuery<string?>(
            $"SELECT data->>'ownerName' AS \"Value\" FROM studio_settings").SingleOrDefaultAsync(ct);
    }

    private static DateTimeOffset? Since(Tenant t) => t.BlockedAt ?? t.SuspendedAt ?? t.PublishedAt;

    private static async Task<IResult> ListAsync(string? status, string? q, int? page, BookingDbContext db,
        CancellationToken ct)
    {
        if (status is not null && !StudioStatuses.All.Contains(status))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["Situação desconhecida."] });

        var all = await Existing(db).OrderBy(t => t.DisplayName).ThenBy(t => t.Id).ToListAsync(ct);
        var owners = new Dictionary<Guid, string?>();
        async Task<string?> Owner(Guid id) =>
            owners.TryGetValue(id, out var known) ? known : owners[id] = await OwnerNameAsync(db, id, ct);

        var matches = all.Where(t => status is null || StudioStatuses.Of(t) == status).ToList();
        if (q?.Trim() is { Length: > 0 } term)
        {
            bool Has(string? text) => text?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
            var found = new List<Tenant>();
            // ponytail: o nome de quem tatua está numa tabela com RLS, então a busca o lê estúdio por estúdio.
            // Serve ao tamanho do piloto; com milhares, copiar o nome para `tenants`.
            foreach (var t in matches)
                if (Has(t.DisplayName) || Has(t.Email) || Has(t.Slug) || Has(await Owner(t.Id)))
                    found.Add(t);
            matches = found;
        }

        var number = Math.Clamp(page ?? 1, 1, 100_000);
        var items = new List<AdminStudioItem>();
        foreach (var t in matches.Skip((number - 1) * PageSize).Take(PageSize))
            items.Add(new AdminStudioItem(t.Id, t.DisplayName, await Owner(t.Id), t.Slug, StudioStatuses.Of(t), Since(t)));

        return Results.Ok(new AdminStudioList(items, Count(all), number, matches.Count > number * PageSize, matches.Count));
    }

    private static async Task<IResult> DetailAsync(Guid id, BookingDbContext db, CancellationToken ct)
    {
        if (await Existing(db).SingleOrDefaultAsync(t => t.Id == id, ct) is not { } tenant)
            return Results.NotFound();

        var history = await db.AdminAudits.AsNoTracking().Where(a => a.StudioId == id)
            .OrderByDescending(a => a.At).Take(50).ToListAsync(ct);
        var timeline = history.Select(a => new AdminTimelineEntry(a.Action, a.At, a.Reason)).ToList();
        if (tenant.PublishedAt is { } published)
            timeline.Add(new AdminTimelineEntry("published", published, null));

        return Results.Ok(new AdminStudioDetail(tenant.Id, tenant.DisplayName, await OwnerNameAsync(db, id, ct),
            tenant.Email, tenant.Slug, tenant.City, StudioStatuses.Of(tenant), tenant.PublishedAt, tenant.BlockedAt,
            timeline.OrderByDescending(e => e.At).ToList()));
    }

    private static async Task<IResult> SuspendAsync(Guid id, SuspendRequest request, ClaimsPrincipal user,
        BookingDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (Reason(request.Reason) is not { } reason)
            return InvalidReason();

        await using var transaction = await db.BeginTenantTransactionAsync(id, ct);
        var tenant = await db.Tenants.SingleOrDefaultAsync(t => t.Id == id && t.DeletedAt == null, ct);
        if (tenant is null)
            return Results.NotFound();
        if (!string.Equals(request.Confirm?.Trim(), tenant.Slug, StringComparison.OrdinalIgnoreCase))
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["confirm"] = [$"Digite {tenant.Slug} para confirmar."]
            });
        if (tenant.BlockedAt is not null)
            return Changed("O estúdio já está suspenso.");

        var now = clock.GetUtcNow();
        tenant.BlockedAt = now;
        tenant.SuspendedAt ??= now;
        db.Record(user, clock, AuditActions.StudioSuspended, tenant.DisplayName, id, reason);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ReactivateAsync(Guid id, ReactivateRequest request, ClaimsPrincipal user,
        BookingDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (Reason(request.Reason) is not { } reason)
            return InvalidReason();

        await using var transaction = await db.BeginTenantTransactionAsync(id, ct);
        var tenant = await db.Tenants.SingleOrDefaultAsync(t => t.Id == id && t.DeletedAt == null, ct);
        if (tenant is null)
            return Results.NotFound();
        if (tenant.BlockedAt is null)
            return Changed("O estúdio não está suspenso.");

        tenant.BlockedAt = null;
        // Quem teve o convite do piloto revogado continua sem acesso, só sem a suspensão.
        var email = PilotAccess.Normalize(tenant.Email);
        if (!await db.PilotAccesses.AnyAsync(a => a.Email == email && a.Status == PilotAccess.Revoked, ct))
            tenant.SuspendedAt = null;
        db.Record(user, clock, AuditActions.StudioReactivated, tenant.DisplayName, id, reason);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static string? Reason(string? text) =>
        text?.Trim() is { Length: > 0 and <= 500 } reason ? reason : null;

    private static IResult InvalidReason() => Results.ValidationProblem(new Dictionary<string, string[]>
    {
        ["reason"] = ["Escreva o motivo, com até 500 caracteres."]
    });

    private static IResult Changed(string message) => Results.Problem(message, statusCode: StatusCodes.Status409Conflict);
}
