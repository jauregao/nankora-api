using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage;
using Nankora.Booking.Orders;
using Nankora.Booking.StudioFees;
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
    public string? Bio { get; set; }
    public string? City { get; set; }
    public string? Instagram { get; set; }
    public int? MinimumAge { get; set; }
    /// <summary>Quando o formulário de liberação foi enviado. Sem isso a página pública não existe.</summary>
    public DateTimeOffset? PublishedAt { get; set; }
    /// <summary>Acesso ao piloto revogado: o painel fecha e a página sai do ar, sem apagar nada (ADR 0023).</summary>
    public DateTimeOffset? SuspendedAt { get; set; }
    /// <summary>
    /// Suspensão por descumprimento dos termos, feita na área admin (ADR 0033). Enquanto preenchida,
    /// <see cref="SuspendedAt"/> também fica, e convidar de novo pelo piloto não reativa.
    /// </summary>
    public DateTimeOffset? BlockedAt { get; set; }
    /// <summary>Quando o tatuador excluiu o estúdio. A linha fica só para o endereço não ser reusado (ADR 0028).</summary>
    public DateTimeOffset? DeletedAt { get; set; }
    /// <summary>Desligado, a página e o chat não oferecem o assistente; o formulário continua (ADR 0031).</summary>
    public bool ChatEnabled { get; set; } = true;
    /// <summary>JSON de <see cref="Studio.EmailChoices"/>. Nulo é o padrão.</summary>
    public string? EmailChoices { get; set; }
    /// <summary>O último dia, no fuso do estúdio, em que o resumo da agenda saiu.</summary>
    public DateOnly? AgendaSummarySentOn { get; set; }
}

/// <summary>
/// E-mail que pediu ou recebeu acesso ao piloto (ADR 0023). Como <see cref="Tenant"/>, não tem RLS: é
/// consultado antes de existir um estúdio.
/// </summary>
public class PilotAccess
{
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string Revoked = "Revoked";

    /// <summary>Sempre em minúsculas.</summary>
    public required string Email { get; set; }
    public required string Status { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }

    public static string Normalize(string email) => email.Trim().ToLowerInvariant();
}

/// <summary>Rascunho do formulário de liberação, salvo como o tatuador deixou.</summary>
public class StudioOnboarding
{
    public Guid TenantId { get; set; }
    public required string Data { get; set; }
    public int Step { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>O que foi enviado no formulário: Pix, agenda, cuidados e políticas.</summary>
public class StudioSettings
{
    public Guid TenantId { get; set; }
    public required string Data { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// Qual estúdio cada usuário do Keycloak cuida. Como <see cref="Tenant"/>, não tem RLS: é por aqui que se
/// descobre o tenant de quem está logado.
/// </summary>
public class StudioMember
{
    /// <summary>A claim <c>sub</c> do token.</summary>
    public required string UserId { get; set; }
    public Guid TenantId { get; set; }
}

/// <summary>Chave de um pedido já atendido, para o reenvio devolver o mesmo resultado (ADR 0011).</summary>
public class IdempotencyKey
{
    public Guid TenantId { get; set; }
    public required string Key { get; set; }
    public required string RequestHash { get; set; }
    public Guid BookingId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// O que foi apagado a pedido, sem dado pessoal: depois de restaurar um backup, a lista é reaplicada (ADR 0028).
/// </summary>
public class Erasure
{
    public const string Client = "client";
    public const string Studio = "studio";

    public Guid Id { get; set; }
    public required string Kind { get; set; }
    /// <summary>A claim <c>sub</c> do cliente ou o id do estúdio.</summary>
    public required string SubjectId { get; set; }
    public DateTimeOffset ErasedAt { get; set; }
}

/// <summary>
/// O que foi feito na área admin (ADR 0033). Só acrescenta: o banco recusa alterar ou apagar. Não tem tenant
/// porque é da plataforma, e nenhuma rota de tatuador ou de cliente a lê.
/// </summary>
public class AdminAudit
{
    public Guid Id { get; set; }
    public DateTimeOffset At { get; set; }
    /// <summary>A claim <c>sub</c> de quem fez, no realm admin.</summary>
    public required string ActorId { get; set; }
    public required string Action { get; set; }
    public Guid? StudioId { get; set; }
    /// <summary>Sobre o quê: nome do estúdio ou e-mail mascarado.</summary>
    public required string Subject { get; set; }
    public string? Reason { get; set; }
}

/// <summary>Regras de preço de um tatuador, uma linha por tenant.</summary>
public class PriceTable
{
    public Guid TenantId { get; set; }
    public decimal PricePerCm2 { get; set; }
    public decimal MinimumPrice { get; set; }
    public decimal ColorMultiplier { get; set; }
    public decimal ShadingMultiplier { get; set; }
    public decimal Cm2PerHour { get; set; }
    public decimal RangePercent { get; set; }
    public required Dictionary<string, decimal> BodyPartMultipliers { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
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
    public string? ProofKey { get; set; }
    public string? ProofContentType { get; set; }
    public int ProofAttempts { get; set; }
    public DateTimeOffset? ProofSubmittedAt { get; set; }
    public int RemindersSent { get; set; }
    /// <summary>O pedido aprovado que virou esta reserva.</summary>
    public Guid? OrderId { get; set; }
    /// <summary>Fim da sessão mais a folga do estúdio: é até aqui que o horário fica tomado (ADR 0006).</summary>
    public DateTimeOffset BlockedUntil { get; set; }
    /// <summary>Sinal calculado na hora de marcar, para uma mudança nas configurações não alterar o combinado.</summary>
    public decimal? Deposit { get; set; }
    /// <summary>O que o tatuador escreveu ao recusar o comprovante ou ao cancelar a sessão.</summary>
    public string? RejectionNote { get; set; }
    /// <summary>Qual sessão do pedido, a partir de 1.</summary>
    public int SessionNumber { get; set; } = 1;
    /// <summary>Horário que o tatuador propôs e o cliente ainda não respondeu.</summary>
    public DateTimeOffset? ProposedStartsAt { get; set; }
    public DateTimeOffset? ProposedEndsAt { get; set; }
}

/// <summary>Período em que ninguém consegue marcar.</summary>
public class AgendaBlock
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    /// <summary>Anotação que só o tatuador vê.</summary>
    public string? Note { get; set; }
}

/// <summary>Pedido de orçamento (ADR 0024).</summary>
public class Order
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    /// <summary>A claim <c>sub</c> de quem pediu.</summary>
    public required string UserId { get; set; }
    /// <summary>Como a pessoa é chamada: o nome social, se informado.</summary>
    public required string ClientName { get; set; }
    /// <summary>Nome civil, só quando difere do de cima; serve para conferir o comprovante (ADR 0029).</summary>
    public string? LegalName { get; set; }
    public string? Phone { get; set; }
    public DateOnly? BirthDate { get; set; }
    public required string ClientEmail { get; set; }
    public required string Idea { get; set; }
    public required string BodyPart { get; set; }
    public decimal WidthCm { get; set; }
    public decimal HeightCm { get; set; }
    public bool Color { get; set; }
    public bool Shading { get; set; }
    /// <summary>A faixa que o cliente viu ao pedir: o preço aprovado fica dentro dela.</summary>
    public decimal MinPrice { get; set; }
    public decimal MaxPrice { get; set; }
    public int EstimatedMinutes { get; set; }
    public required string Status { get; set; }
    public decimal? Price { get; set; }
    public int? Minutes { get; set; }
    /// <summary>Em quantas sessões o preço combinado se divide.</summary>
    public int Sessions { get; set; } = 1;
    /// <summary>Recado da aprovação ou motivo da recusa.</summary>
    public string? Note { get; set; }
    public List<OrderPhoto> Photos { get; set; } = [];
    public List<OrderMessage> Messages { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// De quem é cada pedido e em que estúdio está. Sem RLS, como <see cref="StudioMember"/>: é por aqui que o
/// cliente acha os próprios pedidos em vários estúdios.
/// </summary>
public class ClientOrder
{
    public required string UserId { get; set; }
    public Guid OrderId { get; set; }
    public Guid TenantId { get; set; }
}

/// <summary>Um flash ou foto da galeria. A imagem fica no armazenamento, com o Id no nome.</summary>
public class ShowcaseItem
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Kind { get; set; }
    public string? Name { get; set; }
    public decimal? Price { get; set; }
    public decimal? SizeCm { get; set; }
    public string? Status { get; set; }
    public required string ContentType { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Só na galeria: quando o tatuador declarou a autorização de uso, e o texto que aceitou.</summary>
    public DateTimeOffset? AuthorizedAt { get; set; }
    public string? Authorization { get; set; }
}

/// <summary>A montagem da página pública: o rascunho e o que está no ar.</summary>
public class StudioPage
{
    public Guid TenantId { get; set; }
    public required string Draft { get; set; }
    public string? Published { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset SavedAt { get; set; }
}

public class BookingDbContext(DbContextOptions<BookingDbContext> options) : DbContext(options)
{
    public DbSet<StudioPage> StudioPages => Set<StudioPage>();
    public DbSet<ShowcaseItem> ShowcaseItems => Set<ShowcaseItem>();
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<StudioMember> StudioMembers => Set<StudioMember>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<PriceTable> PriceTables => Set<PriceTable>();
    public DbSet<IdempotencyKey> IdempotencyKeys => Set<IdempotencyKey>();
    public DbSet<StudioOnboarding> Onboardings => Set<StudioOnboarding>();
    public DbSet<StudioSettings> StudioSettings => Set<StudioSettings>();
    public DbSet<PilotAccess> PilotAccesses => Set<PilotAccess>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<ClientOrder> ClientOrders => Set<ClientOrder>();
    public DbSet<AgendaBlock> AgendaBlocks => Set<AgendaBlock>();
    public DbSet<Erasure> Erasures => Set<Erasure>();
    public DbSet<AdminAudit> AdminAudits => Set<AdminAudit>();
    public DbSet<StudioFee> StudioFees => Set<StudioFee>();
    public DbSet<StudioFeeCharge> StudioFeeCharges => Set<StudioFeeCharge>();

    /// <summary>
    /// Toma a chave para este pedido, dentro da transação dele. Falso se outro pedido já a tem; se o outro ainda
    /// está gravando, o banco espera ele terminar antes de responder. A chave vale por 24 horas.
    /// </summary>
    public async Task<bool> TryClaimKeyAsync(Guid tenantId, string key, string requestHash, Guid bookingId,
        DateTimeOffset now, CancellationToken ct)
    {
        var expired = now.AddHours(-24);
        await Database.ExecuteSqlAsync($"DELETE FROM idempotency_keys WHERE key = {key} AND created_at < {expired}", ct);
        return await Database.ExecuteSqlAsync($"""
            INSERT INTO idempotency_keys (tenant_id, key, request_hash, booking_id, created_at)
            VALUES ({tenantId}, {key}, {requestHash}, {bookingId}, {now})
            ON CONFLICT DO NOTHING
            """, ct) == 1;
    }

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
            tenant.Property(t => t.Bio).HasColumnName("bio").HasMaxLength(500);
            tenant.Property(t => t.City).HasColumnName("city").HasMaxLength(80);
            tenant.Property(t => t.Instagram).HasColumnName("instagram").HasMaxLength(30);
            tenant.Property(t => t.MinimumAge).HasColumnName("minimum_age");
            tenant.Property(t => t.PublishedAt).HasColumnName("published_at");
            tenant.Property(t => t.SuspendedAt).HasColumnName("suspended_at");
            tenant.Property(t => t.DeletedAt).HasColumnName("deleted_at");
            tenant.Property(t => t.BlockedAt).HasColumnName("blocked_at");
            tenant.Property(t => t.ChatEnabled).HasColumnName("chat_enabled");
            tenant.Property(t => t.EmailChoices).HasColumnName("email_choices").HasColumnType("jsonb");
            tenant.Property(t => t.AgendaSummarySentOn).HasColumnName("agenda_summary_sent_on");
            tenant.HasIndex(t => t.Slug).IsUnique();
        });

        model.Entity<Erasure>(erasure =>
        {
            erasure.ToTable("erasures");
            erasure.Property(e => e.Id).HasColumnName("id");
            erasure.Property(e => e.Kind).HasColumnName("kind").HasMaxLength(10);
            erasure.Property(e => e.SubjectId).HasColumnName("subject_id").HasMaxLength(64);
            erasure.Property(e => e.ErasedAt).HasColumnName("erased_at");
        });

        model.Entity<AdminAudit>(audit =>
        {
            audit.ToTable("admin_audit");
            audit.Property(a => a.Id).HasColumnName("id");
            audit.Property(a => a.At).HasColumnName("at");
            audit.Property(a => a.ActorId).HasColumnName("actor_id").HasMaxLength(64);
            audit.Property(a => a.Action).HasColumnName("action").HasMaxLength(30);
            audit.Property(a => a.StudioId).HasColumnName("studio_id");
            audit.Property(a => a.Subject).HasColumnName("subject").HasMaxLength(254);
            audit.Property(a => a.Reason).HasColumnName("reason").HasMaxLength(500);
            audit.HasIndex(a => a.At);
        });

        model.Entity<PilotAccess>(access =>
        {
            access.ToTable("pilot_access");
            access.HasKey(a => a.Email);
            access.Property(a => a.Email).HasColumnName("email").HasMaxLength(254);
            access.Property(a => a.Status).HasColumnName("status").HasMaxLength(10);
            access.Property(a => a.RequestedAt).HasColumnName("requested_at");
            access.Property(a => a.DecidedAt).HasColumnName("decided_at");
        });

        model.Entity<StudioMember>(member =>
        {
            member.ToTable("studio_members");
            member.HasKey(m => m.UserId);
            member.Property(m => m.UserId).HasColumnName("user_id").HasMaxLength(64);
            member.Property(m => m.TenantId).HasColumnName("tenant_id");
            member.HasOne<Tenant>().WithMany().HasForeignKey(m => m.TenantId);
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
            booking.Property(b => b.ProofKey).HasColumnName("proof_key").HasMaxLength(120);
            booking.Property(b => b.ProofContentType).HasColumnName("proof_content_type").HasMaxLength(40);
            booking.Property(b => b.ProofAttempts).HasColumnName("proof_attempts");
            booking.Property(b => b.ProofSubmittedAt).HasColumnName("proof_submitted_at");
            booking.Property(b => b.RemindersSent).HasColumnName("reminders_sent");
            booking.Property(b => b.OrderId).HasColumnName("order_id");
            booking.Property(b => b.BlockedUntil).HasColumnName("blocked_until");
            booking.Property(b => b.Deposit).HasColumnName("deposit").HasPrecision(10, 2);
            booking.Property(b => b.RejectionNote).HasColumnName("rejection_note").HasMaxLength(500);
            booking.HasOne<Order>().WithMany().HasForeignKey(b => b.OrderId);
            booking.Property(b => b.SessionNumber).HasColumnName("session_number").HasDefaultValue(1);
            booking.Property(b => b.ProposedStartsAt).HasColumnName("proposed_starts_at");
            booking.Property(b => b.ProposedEndsAt).HasColumnName("proposed_ends_at");
            // Cada sessão de um pedido tem no máximo uma reserva viva.
            booking.HasIndex(b => new { b.OrderId, b.SessionNumber }).IsUnique()
                .HasFilter("status NOT IN ('Expirada', 'Cancelada')");
            booking.HasOne<Tenant>().WithMany().HasForeignKey(b => b.TenantId);
            booking.HasIndex(b => new { b.TenantId, b.StartsAt });
        });

        model.Entity<PriceTable>(table =>
        {
            table.ToTable("price_tables");
            table.HasKey(t => t.TenantId);
            table.Property(t => t.TenantId).HasColumnName("tenant_id");
            table.Property(t => t.PricePerCm2).HasColumnName("price_per_cm2").HasPrecision(10, 2);
            table.Property(t => t.MinimumPrice).HasColumnName("minimum_price").HasPrecision(10, 2);
            table.Property(t => t.ColorMultiplier).HasColumnName("color_multiplier").HasPrecision(4, 2);
            table.Property(t => t.ShadingMultiplier).HasColumnName("shading_multiplier").HasPrecision(4, 2);
            table.Property(t => t.Cm2PerHour).HasColumnName("cm2_per_hour").HasPrecision(7, 2);
            table.Property(t => t.RangePercent).HasColumnName("range_percent").HasPrecision(4, 2);
            table.Property(t => t.BodyPartMultipliers).HasColumnName("body_part_multipliers").HasColumnType("jsonb")
                .HasConversion(
                    parts => JsonSerializer.Serialize(parts, JsonSerializerOptions.Default),
                    json => JsonSerializer.Deserialize<Dictionary<string, decimal>>(json, JsonSerializerOptions.Default)!,
                    new ValueComparer<Dictionary<string, decimal>>(
                        (a, b) => a!.Count == b!.Count && !a.Except(b).Any(),
                        parts => parts.Aggregate(0, (hash, part) => hash ^ part.GetHashCode()),
                        parts => new Dictionary<string, decimal>(parts)));
            table.Property(t => t.UpdatedAt).HasColumnName("updated_at");
            table.HasOne<Tenant>().WithOne().HasForeignKey<PriceTable>(t => t.TenantId);
        });

        model.Entity<IdempotencyKey>(idempotency =>
        {
            idempotency.ToTable("idempotency_keys");
            idempotency.HasKey(k => new { k.TenantId, k.Key });
            idempotency.Property(k => k.TenantId).HasColumnName("tenant_id");
            idempotency.Property(k => k.Key).HasColumnName("key").HasMaxLength(100);
            idempotency.Property(k => k.RequestHash).HasColumnName("request_hash").HasMaxLength(64);
            idempotency.Property(k => k.BookingId).HasColumnName("booking_id");
            idempotency.Property(k => k.CreatedAt).HasColumnName("created_at");
            idempotency.HasOne<Tenant>().WithMany().HasForeignKey(k => k.TenantId);
        });

        model.Entity<StudioOnboarding>(draft =>
        {
            draft.ToTable("studio_onboarding");
            draft.HasKey(d => d.TenantId);
            draft.Property(d => d.TenantId).HasColumnName("tenant_id");
            draft.Property(d => d.Data).HasColumnName("data").HasColumnType("jsonb");
            draft.Property(d => d.Step).HasColumnName("step");
            draft.Property(d => d.UpdatedAt).HasColumnName("updated_at");
            draft.HasOne<Tenant>().WithOne().HasForeignKey<StudioOnboarding>(d => d.TenantId);
        });

        model.Entity<StudioSettings>(settings =>
        {
            settings.ToTable("studio_settings");
            settings.HasKey(s => s.TenantId);
            settings.Property(s => s.TenantId).HasColumnName("tenant_id");
            settings.Property(s => s.Data).HasColumnName("data").HasColumnType("jsonb");
            settings.Property(s => s.UpdatedAt).HasColumnName("updated_at");
            settings.HasOne<Tenant>().WithOne().HasForeignKey<StudioSettings>(s => s.TenantId);
        });

        model.Entity<Order>(order =>
        {
            order.ToTable("orders");
            order.Property(o => o.Id).HasColumnName("id");
            order.Property(o => o.TenantId).HasColumnName("tenant_id");
            order.Property(o => o.UserId).HasColumnName("user_id").HasMaxLength(64);
            order.Property(o => o.ClientName).HasColumnName("client_name").HasMaxLength(120);
            order.Property(o => o.LegalName).HasColumnName("legal_name").HasMaxLength(120);
            order.Property(o => o.Phone).HasColumnName("phone").HasMaxLength(20);
            order.Property(o => o.BirthDate).HasColumnName("birth_date");
            order.Property(o => o.ClientEmail).HasColumnName("client_email").HasMaxLength(254);
            order.Property(o => o.Idea).HasColumnName("idea").HasMaxLength(1000);
            order.Property(o => o.BodyPart).HasColumnName("body_part").HasMaxLength(20);
            order.Property(o => o.WidthCm).HasColumnName("width_cm").HasPrecision(5, 1);
            order.Property(o => o.HeightCm).HasColumnName("height_cm").HasPrecision(5, 1);
            order.Property(o => o.Color).HasColumnName("color");
            order.Property(o => o.Shading).HasColumnName("shading");
            order.Property(o => o.MinPrice).HasColumnName("min_price").HasPrecision(10, 2);
            order.Property(o => o.MaxPrice).HasColumnName("max_price").HasPrecision(10, 2);
            order.Property(o => o.EstimatedMinutes).HasColumnName("estimated_minutes");
            order.Property(o => o.Status).HasColumnName("status").HasMaxLength(20);
            order.Property(o => o.Price).HasColumnName("price").HasPrecision(10, 2);
            order.Property(o => o.Minutes).HasColumnName("minutes");
            order.Property(o => o.Sessions).HasColumnName("sessions").HasDefaultValue(1);
            order.Property(o => o.Note).HasColumnName("note").HasMaxLength(500);
            order.Property(o => o.Photos).HasColumnName("photos").HasColumnType("jsonb").HasConversion(
                list => JsonSerializer.Serialize(list, JsonSerializerOptions.Default),
                json => JsonSerializer.Deserialize<List<OrderPhoto>>(json, JsonSerializerOptions.Default)!,
                ListComparer<OrderPhoto>());
            order.Property(o => o.Messages).HasColumnName("messages").HasColumnType("jsonb").HasConversion(
                list => JsonSerializer.Serialize(list, JsonSerializerOptions.Default),
                json => JsonSerializer.Deserialize<List<OrderMessage>>(json, JsonSerializerOptions.Default)!,
                ListComparer<OrderMessage>());
            order.Property(o => o.CreatedAt).HasColumnName("created_at");
            order.Property(o => o.UpdatedAt).HasColumnName("updated_at");
            order.HasOne<Tenant>().WithMany().HasForeignKey(o => o.TenantId);
            order.HasIndex(o => new { o.TenantId, o.UpdatedAt });
        });

        model.Entity<ClientOrder>(mine =>
        {
            mine.ToTable("client_orders");
            mine.HasKey(o => new { o.UserId, o.OrderId });
            mine.Property(o => o.UserId).HasColumnName("user_id").HasMaxLength(64);
            mine.Property(o => o.OrderId).HasColumnName("order_id");
            mine.Property(o => o.TenantId).HasColumnName("tenant_id");
            mine.HasOne<Order>().WithMany().HasForeignKey(o => o.OrderId);
        });

        model.Entity<AgendaBlock>(block =>
        {
            block.ToTable("agenda_blocks");
            block.Property(b => b.Id).HasColumnName("id");
            block.Property(b => b.TenantId).HasColumnName("tenant_id");
            block.Property(b => b.StartsAt).HasColumnName("starts_at");
            block.Property(b => b.EndsAt).HasColumnName("ends_at");
            block.Property(b => b.Note).HasColumnName("note").HasMaxLength(120);
            block.HasOne<Tenant>().WithMany().HasForeignKey(b => b.TenantId);
            block.HasIndex(b => new { b.TenantId, b.StartsAt });
        });

        model.Entity<ShowcaseItem>(item =>
        {
            item.ToTable("showcase_items");
            item.Property(i => i.Id).HasColumnName("id");
            item.Property(i => i.TenantId).HasColumnName("tenant_id");
            item.Property(i => i.Kind).HasColumnName("kind").HasMaxLength(10);
            item.Property(i => i.Name).HasColumnName("name").HasMaxLength(60);
            item.Property(i => i.Price).HasColumnName("price").HasPrecision(10, 2);
            item.Property(i => i.SizeCm).HasColumnName("size_cm").HasPrecision(5, 2);
            item.Property(i => i.Status).HasColumnName("status").HasMaxLength(12);
            item.Property(i => i.ContentType).HasColumnName("content_type").HasMaxLength(20);
            item.Property(i => i.CreatedAt).HasColumnName("created_at");
            item.Property(i => i.AuthorizedAt).HasColumnName("authorized_at");
            item.Property(i => i.Authorization).HasColumnName("authorization_text").HasMaxLength(200);
            item.HasOne<Tenant>().WithMany().HasForeignKey(i => i.TenantId);
            item.HasIndex(i => new { i.TenantId, i.Kind, i.CreatedAt });
        });

        model.Entity<StudioPage>(page =>
        {
            page.ToTable("studio_pages");
            page.HasKey(p => p.TenantId);
            page.Property(p => p.TenantId).HasColumnName("tenant_id");
            page.Property(p => p.Draft).HasColumnName("draft").HasColumnType("jsonb");
            page.Property(p => p.Published).HasColumnName("published").HasColumnType("jsonb");
            page.Property(p => p.PublishedAt).HasColumnName("published_at");
            page.Property(p => p.SavedAt).HasColumnName("saved_at");
            page.HasOne<Tenant>().WithOne().HasForeignKey<StudioPage>(p => p.TenantId);
        });

        model.MapStudioFees();

        // As tabelas do outbox ficam no schema do Wolverine e são criadas por ele, não pelas migrações.
        model.MapWolverineEnvelopeStorage("wolverine");
    }

    private static ValueComparer<List<T>> ListComparer<T>() =>
        new((a, b) => a!.SequenceEqual(b!), list => list.Count, list => list.ToList());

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

public static class TenantQueries
{
    /// <summary>Estúdios com a página no ar: publicada e sem acesso revogado.</summary>
    public static IQueryable<Tenant> Online(this IQueryable<Tenant> tenants) =>
        tenants.Where(t => t.PublishedAt != null && t.SuspendedAt == null);
}

/// <summary>Usado só pelo <c>dotnet ef</c> para gerar migrações.</summary>
public class BookingDbContextDesignFactory : IDesignTimeDbContextFactory<BookingDbContext>
{
    public BookingDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<BookingDbContext>().UseNpgsql("Host=localhost;Database=design").Options);
}
