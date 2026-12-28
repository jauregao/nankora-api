using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage;
using Wolverine.EntityFrameworkCore;

namespace Nankora.Booking.Data;

/// <summary>Tatuador. É a única tabela sem tenant: serve para descobrir o tenant pelo slug.</summary>
public class Tenant
{
    public Guid Id { get; set; }
    public required string Slug { get; set; }
    public required string DisplayName { get; set; }
    public required string Email { get; set; }
    public required string TimeZone { get; set; }
}

public class Booking
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string ClientName { get; set; }
    public required string ClientEmail { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public required string Status { get; set; }
    public DateTimeOffset ProofDeadline { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class BookingDbContext(DbContextOptions<BookingDbContext> options) : DbContext(options)
{
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<Booking> Bookings => Set<Booking>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Tenant>(tenant =>
        {
            tenant.ToTable("tenants");
            tenant.Property(t => t.Id).HasColumnName("id");
            tenant.Property(t => t.Slug).HasColumnName("slug").HasMaxLength(60);
            tenant.Property(t => t.DisplayName).HasColumnName("display_name").HasMaxLength(120);
            tenant.Property(t => t.Email).HasColumnName("email").HasMaxLength(254);
            tenant.Property(t => t.TimeZone).HasColumnName("time_zone").HasMaxLength(60);
            tenant.HasIndex(t => t.Slug).IsUnique();
        });

        model.Entity<Booking>(booking =>
        {
            booking.ToTable("bookings");
            booking.Property(b => b.Id).HasColumnName("id");
            booking.Property(b => b.TenantId).HasColumnName("tenant_id");
            booking.Property(b => b.ClientName).HasColumnName("client_name").HasMaxLength(120);
            booking.Property(b => b.ClientEmail).HasColumnName("client_email").HasMaxLength(254);
            booking.Property(b => b.StartsAt).HasColumnName("starts_at");
            booking.Property(b => b.EndsAt).HasColumnName("ends_at");
            booking.Property(b => b.Status).HasColumnName("status").HasMaxLength(40);
            booking.Property(b => b.ProofDeadline).HasColumnName("proof_deadline");
            booking.Property(b => b.CreatedAt).HasColumnName("created_at");
            booking.HasOne<Tenant>().WithMany().HasForeignKey(b => b.TenantId);
            booking.HasIndex(b => new { b.TenantId, b.StartsAt });
        });

        // As tabelas do outbox ficam no schema do Wolverine e são criadas por ele, não pelas migrações.
        model.MapWolverineEnvelopeStorage("wolverine");
    }

    /// <summary>
    /// Abre uma transação com o tenant definido. Sem isso o Row-Level Security não mostra nem aceita linhas.
    /// </summary>
    public async Task<IDbContextTransaction> BeginTenantTransactionAsync(Guid tenantId, CancellationToken ct)
    {
        var transaction = await Database.BeginTransactionAsync(ct);
        await Database.ExecuteSqlAsync($"SELECT set_config('app.tenant_id', {tenantId.ToString()}, true)", ct);
        return transaction;
    }
}

/// <summary>Usado só pelo <c>dotnet ef</c> para gerar migrações.</summary>
public class BookingDbContextDesignFactory : IDesignTimeDbContextFactory<BookingDbContext>
{
    public BookingDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<BookingDbContext>().UseNpgsql("Host=localhost;Database=design").Options);
}
