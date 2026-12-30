using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Events;
using Nankora.Booking.Orders;
using Nankora.Booking.Studio;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace Nankora.Booking.Expiration;

/// <summary>
/// Tarefas com prazo: libera o horário de quem não enviou o comprovante e lembra o tatuador de quem enviou e
/// ainda espera resposta (ADR 0015 e 0035).
/// </summary>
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

    /// <summary>Lembretes no começo; vencido o prazo de conferência, passam a ser diários (ADR 0035).</summary>
    public const int EarlyReminders = 3;

    public async Task ExpireDueAsync(CancellationToken ct)
    {
        List<Guid> tenants;
        await using (var scope = scopes.CreateAsyncScope())
            tenants = await scope.ServiceProvider.GetRequiredService<BookingDbContext>()
                .Tenants.Select(t => t.Id).ToListAsync(ct);

        // Um tenant por transação: o Row-Level Security vale também para as tarefas agendadas (ADR 0003).
        foreach (var tenantId in tenants)
        {
            await ExpireAsync(tenantId, ct);
            await ExpireUnansweredAsync(tenantId, ct);
            await LapseAsync(tenantId, ct);
            await RemindAsync(tenantId, ct);
        }
        await SummarizeAsync(ct);
    }

    /// <summary>De manhã, a agenda do dia para quem ligou o resumo. Depois do meio-dia já não sai.</summary>
    private async Task SummarizeAsync(CancellationToken ct)
    {
        var from = configuration.GetValue("Notifications:AgendaSummaryHour", 7);
        List<Tenant> chosen;
        await using (var scope = scopes.CreateAsyncScope())
            chosen = await scope.ServiceProvider.GetRequiredService<BookingDbContext>()
                .Tenants.AsNoTracking().Online().Where(t => t.EmailChoices != null).ToListAsync(ct);

        foreach (var tenant in chosen.Where(t => EmailChoices.Of(t.EmailChoices).AgendaSummary))
        {
            var now = clock.GetUtcNow();
            var local = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(now, tenant.TimeZone);
            var today = DateOnly.FromDateTime(local.DateTime);
            if (local.Hour < from || local.Hour >= 12 || tenant.AgendaSummarySentOn == today)
                continue;

            await using var scope = scopes.CreateAsyncScope();
            var outbox = scope.ServiceProvider.GetRequiredService<IDbContextOutbox<BookingDbContext>>();
            var db = outbox.DbContext;
            await using var transaction = await db.BeginTenantTransactionAsync(tenant.Id, ct);
            // Dia sem sessão não fica marcado: uma confirmada ainda de manhã entra no resumo.
            if ((await AgendaSummary.SessionsAsync(db, tenant, today, ct)).Count == 0)
                continue;
            // Só uma réplica marca o dia, e só ela publica.
            var mine = await db.Tenants
                .Where(t => t.Id == tenant.Id && (t.AgendaSummarySentOn == null || t.AgendaSummarySentOn < today))
                .ExecuteUpdateAsync(set => set.SetProperty(t => t.AgendaSummarySentOn, today), ct);
            if (mine == 0)
                continue;
            await outbox.PublishAsync(new DailyAgendaDue(Guid.CreateVersion7(), now, tenant.Id, today),
                new DeliveryOptions { PartitionKey = tenant.Id.ToString() });
            await outbox.SaveChangesAndFlushMessagesAsync(ct);
        }
    }

    private async Task RemindAsync(Guid tenantId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<IDbContextOutbox<BookingDbContext>>();
        var db = outbox.DbContext;
        var now = clock.GetUtcNow();
        var every = configuration.GetValue("Bookings:ReminderInterval", TimeSpan.FromHours(4));
        var window = configuration.GetValue("Bookings:ReviewWindow", TimeSpan.FromHours(72));
        var day = TimeSpan.FromDays(1);

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        // Os primeiros vencem em (enviados + 1) intervalos depois do envio do comprovante. Os diários começam no
        // fim do prazo, ou um dia antes da sessão. O horário nunca é liberado aqui: quem decide é o tatuador.
        var waiting = await db.Bookings.FromSql($"""
            SELECT * FROM bookings WHERE status = 'EmAnalise' AND starts_at > {now} AND (
                (reminders_sent < {EarlyReminders} AND proof_submitted_at + (reminders_sent + 1) * {every} <= {now})
                OR (reminders_sent >= {EarlyReminders} AND LEAST(proof_submitted_at + {window}, starts_at - {day})
                    + (reminders_sent - {EarlyReminders}) * {day} <= {now}))
            ORDER BY proof_submitted_at LIMIT 100 FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);
        if (waiting.Count == 0)
            return;

        foreach (var booking in waiting)
        {
            var late = booking.ProofSubmittedAt!.Value + window;
            if (late > booking.StartsAt - day)
                late = booking.StartsAt - day;
            // Depois de um tempo parado, sai um lembrete diário só, e não todos os que ficaram para trás.
            booking.RemindersSent = booking.RemindersSent < EarlyReminders
                ? booking.RemindersSent + 1
                : EarlyReminders + 1 + (int)((now - late) / day);
            await outbox.PublishAsync(
                new ProofReviewReminderDue(Guid.CreateVersion7(), now, tenantId, booking.Id,
                    booking.ProofSubmittedAt!.Value, booking.RemindersSent),
                new DeliveryOptions { PartitionKey = booking.Id.ToString() });
        }
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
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
            booking.Status = BookingStatus.Expired;
            // O horário é liberado e o cliente pode escolher outro.
            if (booking.OrderId is { } orderId && await OrderEndpoints.LockAsync(db, orderId, ct) is { } order)
            {
                order.Status = await Sessions.StatusOfAsync(db, order, booking, ct);
                order.UpdatedAt = now;
            }
        }
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
    }

    /// <summary>Pedido que o tatuador não respondeu no prazo informado no formulário.</summary>
    private async Task ExpireUnansweredAsync(Guid tenantId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<IDbContextOutbox<BookingDbContext>>();
        var db = outbox.DbContext;
        var now = clock.GetUtcNow();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var before = now - TimeSpan.FromDays(await Sessions.ReplyDaysAsync(db, ct));
        var due = await db.Orders.FromSql($"""
            SELECT * FROM orders WHERE status = {OrderStatus.Sent} AND updated_at <= {before}
            ORDER BY updated_at LIMIT 100 FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);
        if (due.Count == 0)
            return;

        foreach (var order in due)
        {
            order.Status = OrderStatus.Expired;
            order.UpdatedAt = now;
            await outbox.PublishAsync(
                new OrderChanged(Guid.CreateVersion7(), now, tenantId, order.Id, OrderChanged.Expired),
                new DeliveryOptions { PartitionKey = order.Id.ToString() });
        }
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
    }

    /// <summary>Pedido aprovado que o cliente não marcou a tempo.</summary>
    private async Task LapseAsync(Guid tenantId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
        var now = clock.GetUtcNow();
        var before = now - OrderStatus.BookingWindow;

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        // Quem está marcando agora tem o pedido travado e não é pego no meio.
        await db.Database.ExecuteSqlAsync($"""
            UPDATE orders SET status = {OrderStatus.Lapsed}, updated_at = {now} WHERE id IN (
                SELECT id FROM orders o WHERE status = {OrderStatus.Approved} AND updated_at <= {before}
                AND NOT EXISTS (SELECT 1 FROM bookings b WHERE b.order_id = o.id AND b.status IN ('Concluida', 'Falta'))
                LIMIT 100 FOR UPDATE SKIP LOCKED)
            """, ct);
        await transaction.CommitAsync(ct);
    }
}
