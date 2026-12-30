using Microsoft.EntityFrameworkCore;

namespace Nankora.Booking.StudioFees;

/// <summary>A taxa que o tatuador paga ao estúdio onde trabalha, só para controle próprio (ADR 0030).</summary>
public class StudioFee
{
    public Guid TenantId { get; set; }
    public bool Enabled { get; set; }
    public required string Place { get; set; }
    public required string Model { get; set; }
    /// <summary>Reais por dia ou por mês, ou a porcentagem de cada sessão.</summary>
    public decimal Value { get; set; }
    public required string Cycle { get; set; }
    /// <summary>Na semana e na quinzena, o dia da semana (0 é domingo); no mês, o dia do mês.</summary>
    public int DueDay { get; set; }
    public bool Reminder { get; set; }
    public int ReminderDays { get; set; }
    /// <summary>O primeiro dia que ainda não entrou em nenhuma cobrança fechada.</summary>
    public DateOnly ChargeFrom { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// Um período que terminou, com o modelo e o valor que valiam nele. Em aberto, o total acompanha as sessões
/// realizadas; marcado como pago, fica congelado.
/// </summary>
public class StudioFeeCharge
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public DateOnly PeriodFrom { get; set; }
    public DateOnly PeriodTo { get; set; }
    public DateOnly DueOn { get; set; }
    public required string Place { get; set; }
    public required string Model { get; set; }
    public decimal Value { get; set; }
    public DateOnly? PaidOn { get; set; }
    public decimal? PaidAmount { get; set; }
    /// <summary>No modelo por dia, quantos dias foram pagos, se o tatuador corrigiu a conta.</summary>
    public int? PaidDays { get; set; }
    /// <summary>O valor digitado pelo tatuador; substitui o calculado.</summary>
    public decimal? CustomAmount { get; set; }
    /// <summary>Quantas sessões o período tinha no pagamento: as que entrarem depois só são avisadas.</summary>
    public int? PaidSessions { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset? RemindedBeforeAt { get; set; }
    public DateTimeOffset? RemindedDueAt { get; set; }
}

public static class StudioFeeModel
{
    public static void MapStudioFees(this ModelBuilder model)
    {
        model.Entity<StudioFee>(fee =>
        {
            fee.ToTable("studio_fees");
            fee.HasKey(f => f.TenantId);
            fee.Property(f => f.TenantId).HasColumnName("tenant_id");
            fee.Property(f => f.Enabled).HasColumnName("enabled");
            fee.Property(f => f.Place).HasColumnName("place").HasMaxLength(80);
            fee.Property(f => f.Model).HasColumnName("model").HasMaxLength(10);
            fee.Property(f => f.Value).HasColumnName("value").HasPrecision(10, 2);
            fee.Property(f => f.Cycle).HasColumnName("cycle").HasMaxLength(10);
            fee.Property(f => f.DueDay).HasColumnName("due_day");
            fee.Property(f => f.Reminder).HasColumnName("reminder");
            fee.Property(f => f.ReminderDays).HasColumnName("reminder_days");
            fee.Property(f => f.ChargeFrom).HasColumnName("charge_from");
            fee.Property(f => f.UpdatedAt).HasColumnName("updated_at");
            fee.HasOne<Data.Tenant>().WithOne().HasForeignKey<StudioFee>(f => f.TenantId);
        });

        model.Entity<StudioFeeCharge>(charge =>
        {
            charge.ToTable("studio_fee_charges");
            charge.Property(c => c.Id).HasColumnName("id");
            charge.Property(c => c.TenantId).HasColumnName("tenant_id");
            charge.Property(c => c.PeriodFrom).HasColumnName("period_from");
            charge.Property(c => c.PeriodTo).HasColumnName("period_to");
            charge.Property(c => c.DueOn).HasColumnName("due_on");
            charge.Property(c => c.Place).HasColumnName("place").HasMaxLength(80);
            charge.Property(c => c.Model).HasColumnName("model").HasMaxLength(10);
            charge.Property(c => c.Value).HasColumnName("value").HasPrecision(10, 2);
            charge.Property(c => c.PaidOn).HasColumnName("paid_on");
            charge.Property(c => c.PaidAmount).HasColumnName("paid_amount").HasPrecision(12, 2);
            charge.Property(c => c.PaidDays).HasColumnName("paid_days");
            charge.Property(c => c.CustomAmount).HasColumnName("custom_amount").HasPrecision(12, 2);
            charge.Property(c => c.PaidSessions).HasColumnName("paid_sessions");
            charge.Property(c => c.Note).HasColumnName("note").HasMaxLength(200);
            charge.Property(c => c.RemindedBeforeAt).HasColumnName("reminded_before_at");
            charge.Property(c => c.RemindedDueAt).HasColumnName("reminded_due_at");
            charge.HasOne<Data.Tenant>().WithMany().HasForeignKey(c => c.TenantId);
            // Um período entra numa cobrança só.
            charge.HasIndex(c => new { c.TenantId, c.PeriodFrom }).IsUnique();
        });
    }
}
