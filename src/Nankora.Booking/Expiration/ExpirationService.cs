using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Events;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace Nankora.Booking.Expiration;

/// <summary>Libera o horário das reservas que passaram do prazo sem comprovante.</summary>
public class ExpirationService(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<ExpirationService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = configuration.GetValue("Bookings:ExpirationInterval", TimeSpan.FromSeconds(30));
        using var timer = new PeriodicTimer(interval, clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await ExpireDueAsync(stoppingToken);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                // Banco fora do ar não pode derrubar o serviço: a próxima volta tenta de novo.
                logger.LogError(e, "Falha ao expirar reservas");
            }
        }
    }

    public async Task ExpireDueAsync(CancellationToken ct)
    {
        List<Guid> tenants;
        await using (var scope = scopes.CreateAsyncScope())
            tenants = await scope.ServiceProvider.GetRequiredService<BookingDbContext>()
                .Tenants.Select(t => t.Id).ToListAsync(ct);

        // Um tenant por transação: o Row-Level Security vale também para as tarefas agendadas (ADR 0003).
        foreach (var tenantId in tenants)
            await ExpireAsync(tenantId, ct);
    }

    private async Task ExpireAsync(Guid tenantId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<IDbContextOutbox<BookingDbContext>>();
        var db = outbox.DbContext;
        var now = clock.GetUtcNow();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        // FOR UPDATE: duas réplicas, ou um envio de comprovante na mesma hora, não mexem na mesma linha.
        var due = await db.Bookings.FromSql($"""
            SELECT * FROM bookings WHERE status IN ('AguardandoComprovante', 'Recusada') AND proof_deadline <= {now}
            ORDER BY proof_deadline LIMIT 100 FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);
        if (due.Count == 0)
            return;

        foreach (var booking in due)
        {
            await outbox.PublishAsync(
                new BookingExpired(Guid.CreateVersion7(), now, tenantId, booking.Id, booking.Status),
                new DeliveryOptions { PartitionKey = booking.Id.ToString() });
            booking.Status = "Expirada";
        }
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
    }
}
