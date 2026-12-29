using Npgsql;

namespace Nankora.Assistant.Admin;

public record StudioUsage(Guid TenantId, int Messages);

/// <summary>
/// Quantas mensagens cada estúdio gastou no mês, para a área admin (ADR 0033). A contagem não tem conteúdo; as
/// conversas continuam presas ao estúdio pelo Row-Level Security.
/// </summary>
public static class UsageEndpoint
{
    public const string Scheme = "admin";

    public static void MapAdminUsage(this IEndpointRouteBuilder app) =>
        app.MapGet("/v1/admin/assistant/usage", GetAsync).RequireAuthorization(Scheme);

    public static IServiceCollection AddAdminUsage(this IServiceCollection services, IConfiguration config,
        bool development)
    {
        services.AddAuthentication().AddJwtBearer(Scheme, options =>
        {
            options.Authority = config["Auth:AdminAuthority"];
            options.Audience = "booking-api";
            options.MapInboundClaims = false;
            options.TokenValidationParameters.RoleClaimType = "roles";
            options.RequireHttpsMetadata = !development;
        });
        services.AddAuthorizationBuilder().AddPolicy(Scheme, policy => policy
            .AddAuthenticationSchemes(Scheme).RequireRole("admin").RequireClaim("azp", "nankora-admin"));
        return services;
    }

    private static async Task<IReadOnlyList<StudioUsage>> GetAsync(TenantDatabase database, TimeProvider clock,
        CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        await using var work = await database.OpenAsync(Guid.Empty, ct);
        await using var command = work.Command(
            "SELECT tenant_id, sum(messages)::int FROM chat_usage WHERE day >= $1 GROUP BY tenant_id",
            new DateOnly(today.Year, today.Month, 1));
        var usage = new List<StudioUsage>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct))
                usage.Add(new(reader.GetGuid(0), reader.GetInt32(1)));
        await work.CommitAsync(ct);
        return usage;
    }
}
