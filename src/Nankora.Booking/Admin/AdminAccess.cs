using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Nankora.Booking.Data;

namespace Nankora.Booking.Admin;

/// <summary>
/// Quem entra na administração (ADR 0033): só um token do realm <c>nankora-admin</c>, emitido para o cliente da
/// área admin, com o papel <c>admin</c>. Esse realm não tem entrada sem o segundo fator. O token do realm dos
/// tatuadores e clientes não vale aqui, mesmo com o papel de mesmo nome.
/// </summary>
public static class AdminAccess
{
    public const string Scheme = "admin";
    public const string Policy = "admin";
    public const string ClientId = "nankora-admin";
    public const string StepUp = "urn:nankora:step-up-required";

    /// <summary>Por quanto tempo depois de entrar as ações mais sérias ficam liberadas.</summary>
    public static readonly TimeSpan RecentFor = TimeSpan.FromMinutes(5);

    public static IServiceCollection AddAdminAccess(this IServiceCollection services, IConfiguration config,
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
        services.AddAuthorizationBuilder().AddPolicy(Policy, policy => policy
            .AddAuthenticationSchemes(Scheme)
            .RequireRole("admin")
            .RequireClaim("sub")
            .RequireClaim("azp", ClientId));
        return services;
    }

    /// <summary>A entrada (senha e segundo fator) foi há pouco?</summary>
    public static bool SignedInRecently(ClaimsPrincipal user, TimeProvider clock) =>
        long.TryParse(user.FindFirstValue("auth_time"), out var seconds)
        && clock.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(seconds) <= RecentFor;

    /// <summary>Suspender e reativar pedem o segundo fator de novo: sem isso, <c>401</c> com o tipo do problema.</summary>
    public static RouteHandlerBuilder RequireRecentSignIn(this RouteHandlerBuilder route) =>
        route.AddEndpointFilter(async (context, next) =>
            SignedInRecently(context.HttpContext.User, context.HttpContext.RequestServices.GetRequiredService<TimeProvider>())
                ? await next(context)
                : Results.Problem("Confirme o segundo fator outra vez.", type: StepUp,
                    statusCode: StatusCodes.Status401Unauthorized));

    /// <summary>Acrescenta à auditoria; quem chama grava junto com o que fez.</summary>
    public static void Record(this BookingDbContext db, ClaimsPrincipal actor, TimeProvider clock, string action,
        string subject, Guid? studioId = null, string? reason = null) =>
        db.AdminAudits.Add(new AdminAudit
        {
            Id = Guid.CreateVersion7(), At = clock.GetUtcNow(), ActorId = actor.FindFirstValue("sub")!,
            Action = action, StudioId = studioId, Subject = subject, Reason = reason
        });
}

public static class AuditActions
{
    public const string SignedIn = "signed_in";
    public const string StudioSuspended = "studio_suspended";
    public const string StudioReactivated = "studio_reactivated";
    public const string PilotApproved = "pilot_approved";
    public const string PilotRevoked = "pilot_revoked";
    public const string DeadLettersReplayed = "dead_letters_replayed";

    public static readonly string[] All = [SignedIn, StudioSuspended, StudioReactivated, PilotApproved, PilotRevoked, DeadLettersReplayed];
}
