using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Events;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace Nankora.Booking.StudioFees;

/// <summary>
/// Fecha os períodos da taxa e pede o lembrete N dias antes e no dia do vencimento, uma vez cada. Passado o
/// vencimento, não avisa mais (ADR 0030).
/// </summary>
public class FeeReminderService(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<FeeReminderService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(configuration.GetValue("StudioFee:Interval", TimeSpan.FromMinutes(5)), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await ApplyAsync(stoppingToken);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(e, "Falha ao lembrar da taxa do estúdio");
            }
        }
    }

    public async Task ApplyAsync(CancellationToken ct)
    {
        List<Guid> tenants;
        await using (var scope = scopes.CreateAsyncScope())
            tenants = await scope.ServiceProvider.GetRequiredService<BookingDbContext>().Tenants
                .Where(t => t.DeletedAt == null && t.SuspendedAt == null).Select(t => t.Id).ToListAsync(ct);
        foreach (var tenantId in tenants)
            await ApplyAsync(tenantId, ct);
    }

    private async Task ApplyAsync(Guid tenantId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<IDbContextOutbox<BookingDbContext>>();
        var db = outbox.DbContext;
        var now = clock.GetUtcNow();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var zone = await Orders.SessionEndpoints.ZoneAsync(db, tenantId, ct);
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var today = DateOnly.FromDateTime(local.DateTime);
        var fee = await FeeLedger.CloseDueAsync(db, today, ct);

        // Ninguém recebe o lembrete de madrugada.
        if (fee is { Enabled: true, Reminder: true } && local.Hour >= configuration.GetValue("StudioFee:ReminderHour", 9))
        {
            var last = today.AddDays(fee.ReminderDays);
            var open = await db.StudioFeeCharges
                .Where(c => c.PaidOn == null && c.DueOn >= today && c.DueOn <= last).ToListAsync(ct);
            var due = (await FeeLedger.ViewsAsync(db, zone, open, ct)).Select(v => v.Id).ToHashSet();
            foreach (var charge in open.Where(c => due.Contains(c.Id)))
            {
                var onTheDay = charge.DueOn == today;
                if ((onTheDay ? charge.RemindedDueAt : charge.RemindedBeforeAt) is not null)
                    continue;
                if (onTheDay)
                    charge.RemindedDueAt = now;
                else
                    charge.RemindedBeforeAt = now;
                await outbox.PublishAsync(
                    new StudioFeeReminderDue(Guid.CreateVersion7(), now, tenantId, charge.Id, onTheDay ? "due" : "before"),
                    new DeliveryOptions { PartitionKey = charge.Id.ToString() });
            }
        }
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
    }
}
