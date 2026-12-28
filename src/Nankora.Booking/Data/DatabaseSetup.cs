using Microsoft.EntityFrameworkCore;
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

        if (!seedDevelopmentTenants || await db.Tenants.AnyAsync())
            return;

        // Os ids são os mesmos do atributo tenant_id dos usuários de teste no realm do Keycloak.
        db.Tenants.AddRange(
            new Tenant { Id = Guid.Parse("0f8b6c1e-3a52-4d7e-9b0a-5c2f1e7d4a10"), Slug = "ana", DisplayName = "Ana Tattoo", Email = "ana@nankora.test", TimeZone = "America/Sao_Paulo" },
            new Tenant { Id = Guid.Parse("5b2e9a77-1c04-4f0e-8a6d-3d9c2e4b7f21"), Slug = "bruno", DisplayName = "Bruno Ink", Email = "bruno@nankora.test", TimeZone = "America/Sao_Paulo" });
        await db.SaveChangesAsync();
    }
}
