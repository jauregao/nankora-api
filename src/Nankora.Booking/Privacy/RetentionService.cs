using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Orders;
using Nankora.Booking.Proofs;

namespace Nankora.Booking.Privacy;

/// <summary>Aplica os prazos de guarda uma vez por dia (ADR 0028). Rodar duas vezes não muda o resultado.</summary>
public class RetentionService(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<RetentionService> logger) : BackgroundService
{
    private static readonly TimeSpan Proof = TimeSpan.FromDays(90);
    private static readonly TimeSpan WithoutTattoo = TimeSpan.FromDays(90);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(configuration.GetValue("Retention:Interval", TimeSpan.FromDays(1)), clock);
        // A primeira volta é na partida: um serviço religado todo dia nunca esperaria o intervalo inteiro.
        do
        {
            try
            {
                await ApplyAsync(stoppingToken);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(e, "Falha ao aplicar os prazos de guarda");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task ApplyAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        List<Guid> tenants;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
            var pilotLimit = now.AddMonths(-6);
            await db.PilotAccesses.Where(a => a.Status != PilotAccess.Approved && a.RequestedAt < pilotLimit)
                .ExecuteDeleteAsync(ct);
            tenants = await db.Tenants.Where(t => t.DeletedAt == null).Select(t => t.Id).ToListAsync(ct);
        }
        foreach (var tenantId in tenants)
            await ApplyAsync(tenantId, now, ct);
    }

    private async Task ApplyAsync(Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<ProofStorage>();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);

        var keys = now.AddDays(-30);
        await db.IdempotencyKeys.Where(k => k.CreatedAt < keys).ExecuteDeleteAsync(ct);

        var bookings = await db.Bookings.ToListAsync(ct);
        var orders = await db.Orders.ToListAsync(ct);
        var byOrder = bookings.Where(b => b.OrderId is not null).ToLookup(b => b.OrderId!.Value);
        var updated = orders.ToDictionary(o => o.Id, o => o.UpdatedAt);

        foreach (var booking in bookings.Where(b => b.ProofKey is not null))
        {
            // Reserva em andamento não vence: a expiração cuida dela antes.
            if (booking.Status is BookingStatus.Reviewing or BookingStatus.Rejected)
                continue;
            var closed = !BookingStatus.IsDead(booking.Status) ? booking.EndsAt
                : booking.OrderId is { } id && updated.TryGetValue(id, out var at) ? at
                : booking.ProofDeadline;
            if (closed < now - Proof)
                await Eraser.ProofAsync(booking, storage, ct);
        }

        foreach (var order in orders)
        {
            var sessions = byOrder[order.Id].ToList();
            if (sessions.Any(b => !BookingStatus.IsDead(b.Status) && b.EndsAt > now))
                continue;
            var done = sessions.Where(b => b.Status == BookingStatus.Done).Select(b => (DateTimeOffset?)b.EndsAt).Max();

            var closed = order.Status is OrderStatus.Rejected or OrderStatus.Declined or OrderStatus.Expired
                or OrderStatus.Lapsed or OrderStatus.NoShow;
            var expired = done is { } last ? last < now.AddYears(-1) : closed && order.UpdatedAt < now - WithoutTattoo;
            if (expired && (order.Idea.Length > 0 || order.Photos.Count > 0 || order.Messages.Count > 0))
                await Eraser.ContentAsync(order, sessions, storage, ct);

            var movement = sessions.Select(b => b.EndsAt).Append(order.UpdatedAt).Max();
            if (order.ClientEmail.Length > 0 && movement < now.AddYears(-2))
            {
                await Eraser.ContentAsync(order, sessions, storage, ct);
                await Eraser.IdentityAsync(db, order, sessions, ct);
            }
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
