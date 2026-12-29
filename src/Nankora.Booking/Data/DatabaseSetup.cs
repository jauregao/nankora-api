using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Studio;
using Npgsql;

namespace Nankora.Booking.Data;

public static class DatabaseSetup
{
    /// <summary>Junta a senha, que vem do ambiente, à string de conexão, que fica no appsettings.</summary>
    public static string ConnectionString(this IConfiguration configuration, string name, string passwordKey)
    {
        var builder = new NpgsqlConnectionStringBuilder(configuration.GetConnectionString(name)
            ?? throw new InvalidOperationException($"Falta a string de conexão '{name}'."));
        if (configuration[passwordKey] is { Length: > 0 } password)
            builder.Password = password;
        return builder.ConnectionString;
    }

    /// <summary>Aplica as migrações com o usuário dono das tabelas, que a API não usa para atender requisições.</summary>
    public static async Task MigrateAsync(string ownerConnectionString, bool seedDevelopmentTenants)
    {
        var options = new DbContextOptionsBuilder<BookingDbContext>().UseNpgsql(ownerConnectionString).Options;
        await using var db = new BookingDbContext(options);
        await db.Database.MigrateAsync();

        if (!seedDevelopmentTenants)
            return;

        var ana = Guid.Parse("0f8b6c1e-3a52-4d7e-9b0a-5c2f1e7d4a10");
        if (!await db.Tenants.AnyAsync())
        {
            db.Tenants.AddRange(
                new Tenant { Id = ana, Slug = "ana", DisplayName = "Ana Tattoo", Email = "ana@nankora.test", TimeZone = "America/Sao_Paulo", PublishedAt = DateTimeOffset.UtcNow },
                new Tenant { Id = Guid.Parse("5b2e9a77-1c04-4f0e-8a6d-3d9c2e4b7f21"), Slug = "bruno", DisplayName = "Bruno Ink", Email = "bruno@nankora.test", TimeZone = "America/Sao_Paulo", PublishedAt = DateTimeOffset.UtcNow });
            db.PilotAccesses.AddRange(new[] { "ana@nankora.test", "bruno@nankora.test" }.Select(email => new PilotAccess
            {
                Email = email, Status = PilotAccess.Approved,
                RequestedAt = DateTimeOffset.UtcNow, DecidedAt = DateTimeOffset.UtcNow
            }));
            await db.SaveChangesAsync();
        }

        // Os ids são os mesmos dos usuários de teste no realm do Keycloak.
        if (!await db.StudioMembers.AnyAsync())
        {
            db.StudioMembers.AddRange(
                new StudioMember { UserId = "a1000000-0000-4000-8000-000000000001", TenantId = ana },
                new StudioMember { UserId = "a1000000-0000-4000-8000-000000000002", TenantId = Guid.Parse("5b2e9a77-1c04-4f0e-8a6d-3d9c2e4b7f21") });
            await db.SaveChangesAsync();
        }

        // A agenda e o sinal da Ana, para o cliente conseguir marcar no desenvolvimento.
        var settings = JsonSerializer.Serialize(new OnboardingData("Ana Tattoo", "Campinas", "ana", null, null, 18, null,
            new DraftDeposit("email", "ana@nankora.test", "Ana Souza", "percent", 30, 48),
            new DraftSchedule(Enumerable.Range(1, 6).Select(day => new DraftDay(day, "10:00", "19:00")).ToList(),
                "12:00", "13:00", 30, 1, 3),
            null, null), JsonSerializerOptions.Web);
        await using (var seeding = await db.BeginTenantTransactionAsync(ana, default))
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO studio_settings (tenant_id, data, updated_at) VALUES ({ana}, {settings}::jsonb, now())
                ON CONFLICT DO NOTHING
                """);
            await seeding.CommitAsync();
        }

        // Só a Ana começa com preços; o Bruno serve para ver a página de quem ainda não publicou.
        await using var transaction = await db.BeginTenantTransactionAsync(ana, default);
        if (!await db.PriceTables.AnyAsync())
        {
            db.PriceTables.Add(new PriceTable
            {
                TenantId = ana, PricePerCm2 = 4, MinimumPrice = 200, ColorMultiplier = 1.3m, ShadingMultiplier = 1.2m,
                Cm2PerHour = 60, RangePercent = 15, UpdatedAt = DateTimeOffset.UtcNow,
                BodyPartMultipliers = new() { ["antebraco"] = 1, ["braco"] = 1, ["perna"] = 1, ["costas"] = 1.1m, ["costela"] = 1.4m }
            });
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
    }
}
