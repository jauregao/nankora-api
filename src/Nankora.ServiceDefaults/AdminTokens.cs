using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Nankora.ServiceDefaults;

/// <summary>
/// O token da área admin, para os serviços que respondem ao Booking: realm <c>nankora-admin</c>, cliente da área
/// admin e papel <c>admin</c> (ADR 0033).
/// </summary>
public static class AdminTokens
{
    public const string Scheme = "admin";

    public static IServiceCollection AddAdminTokens(this IServiceCollection services, IConfiguration config,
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
}
