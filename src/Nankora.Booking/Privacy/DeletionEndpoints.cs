using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Events;
using Nankora.Booking.Orders;
using Nankora.Booking.Proofs;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace Nankora.Booking.Privacy;

public record EraseRequest(string? Confirm);

/// <summary>O cliente apaga os próprios dados; o tatuador exclui o estúdio (ADR 0028). Não tem volta.</summary>
public static class DeletionEndpoints
{
    public const string ConfirmWord = "APAGAR";
    public const string DeletedStudioName = "Estúdio excluído";

    public static void MapDeletionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/client/data/erase", EraseClientAsync).RequireAuthorization(OrderEndpoints.ClientPolicy);
        app.MapPost("/v1/studio/data/delete", DeleteStudioAsync).RequireAuthorization(BookingEndpoints.TattooerPolicy);
    }

    /// <summary>O estúdio do usuário, inclusive suspenso.</summary>
    internal static async Task<Guid?> StudioOfMemberAsync(BookingDbContext db, ClaimsPrincipal user, CancellationToken ct)
    {
        var userId = user.FindFirstValue("sub");
        return await db.StudioMembers.Where(m => m.UserId == userId).Select(m => (Guid?)m.TenantId).SingleOrDefaultAsync(ct);
    }

    private static async Task<IResult> EraseClientAsync(EraseRequest request, ClaimsPrincipal user, BookingDbContext db,
        ProofStorage storage, IAccounts accounts, TimeProvider clock, ILoggerFactory loggers, CancellationToken ct)
    {
        if (request.Confirm?.Trim() != ConfirmWord)
            return Invalid($"Digite {ConfirmWord} para confirmar.");

        var userId = user.FindFirstValue("sub")!;
        var now = clock.GetUtcNow();
        var tenantIds = await db.ClientOrders.Where(c => c.UserId == userId).Select(c => c.TenantId).Distinct().ToListAsync(ct);

        // Confere todos os estúdios antes de apagar o primeiro.
        foreach (var tenantId in tenantIds)
        {
            await using var check = await db.BeginTenantTransactionAsync(tenantId, ct);
            if (await db.Bookings.AnyAsync(b => db.Orders.Any(o => o.Id == b.OrderId && o.UserId == userId)
                    && (b.Status == BookingStatus.Reviewing || b.Status == BookingStatus.Confirmed && b.StartsAt > now), ct))
                return Blocked("Você tem sessão marcada ou comprovante em análise. Cancele antes de apagar.");
        }

        // Fica registrado antes: se algo falhar no meio, a lista já cobre o que foi apagado.
        db.Erasures.Add(new Erasure { Id = Guid.CreateVersion7(), Kind = Erasure.Client, SubjectId = userId, ErasedAt = now });
        await db.SaveChangesAsync(ct);

        foreach (var tenantId in tenantIds)
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
            var orders = await db.Orders.FromSql($"SELECT * FROM orders WHERE user_id = {userId} FOR UPDATE").ToListAsync(ct);
            foreach (var order in orders)
            {
                var bookings = await db.Bookings.Where(b => b.OrderId == order.Id).ToListAsync(ct);
                // O que ainda estava em aberto termina aqui, e o horário é liberado.
                foreach (var booking in bookings.Where(b => b.Status == BookingStatus.Rejected))
                    booking.Status = BookingStatus.Canceled;
                if (order.Status is OrderStatus.Sent or OrderStatus.InfoRequested or OrderStatus.Approved
                    or OrderStatus.ProofRejected or OrderStatus.Confirmed)
                {
                    order.Status = bookings.Any(b => b.Status == BookingStatus.Done) ? OrderStatus.Done : OrderStatus.Declined;
                    order.UpdatedAt = now;
                }
                foreach (var booking in bookings)
                    await Eraser.ProofAsync(booking, storage, ct);
                await Eraser.ContentAsync(order, bookings, storage, ct);
                await Eraser.IdentityAsync(db, order, bookings, ct);
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        // A mesma conta pode cuidar de um estúdio: aí o login continua.
        var keepsAccount = await db.StudioMembers.AnyAsync(m => m.UserId == userId, ct);
        if (!keepsAccount)
        {
            try
            {
                await accounts.DeleteAsync(userId, ct);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                loggers.CreateLogger(nameof(DeletionEndpoints)).LogError("Falha ao apagar a conta: {Error}", e.GetType().Name);
                return Results.Problem("Os pedidos foram apagados, mas a conta não. Tente de novo.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }
        return Results.Ok(new { accountDeleted = !keepsAccount });
    }

    private static async Task<IResult> DeleteStudioAsync(EraseRequest request, ClaimsPrincipal user,
        IDbContextOutbox<BookingDbContext> outbox, ProofStorage storage, TimeProvider clock, CancellationToken ct)
    {
        var db = outbox.DbContext;
        if (await StudioOfMemberAsync(db, user, ct) is not { } tenantId)
            return Results.Forbid();

        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        // Ninguém marca enquanto o estúdio sai.
        await Sessions.LockAgendaAsync(db, tenantId, ct);
        var tenant = await db.Tenants.SingleAsync(t => t.Id == tenantId, ct);
        if (!string.Equals(request.Confirm?.Trim(), tenant.DisplayName.Trim(), StringComparison.OrdinalIgnoreCase))
            return Invalid("Digite o nome do estúdio para confirmar.");
        if (await db.Bookings.AnyAsync(b => b.Status == BookingStatus.Confirmed && b.StartsAt > now, ct))
            return Blocked("Há sessões confirmadas. Cancele antes, para os clientes serem avisados.");

        // Os arquivos saem antes de confirmar: se o banco falhar, o pedido é repetido.
        await storage.DeleteAllAsync($"{tenantId}/", ct);
        await db.IdempotencyKeys.ExecuteDeleteAsync(ct);
        await db.Bookings.ExecuteDeleteAsync(ct);
        await db.ClientOrders.Where(c => c.TenantId == tenantId).ExecuteDeleteAsync(ct);
        await db.Orders.ExecuteDeleteAsync(ct);
        await db.AgendaBlocks.ExecuteDeleteAsync(ct);
        await db.StudioFeeCharges.ExecuteDeleteAsync(ct);
        await db.StudioFees.ExecuteDeleteAsync(ct);
        await db.ShowcaseItems.ExecuteDeleteAsync(ct);
        await db.StudioPages.ExecuteDeleteAsync(ct);
        await db.PriceTables.ExecuteDeleteAsync(ct);
        await db.StudioSettings.ExecuteDeleteAsync(ct);
        await db.Onboardings.ExecuteDeleteAsync(ct);
        await db.StudioMembers.Where(m => m.TenantId == tenantId).ExecuteDeleteAsync(ct);

        // A linha fica, sem dados, para o endereço não ser usado por outra pessoa.
        tenant.DisplayName = DeletedStudioName;
        tenant.Email = "";
        tenant.City = tenant.Bio = tenant.Instagram = null;
        tenant.MinimumAge = null;
        tenant.PublishedAt = null;
        tenant.DeletedAt = now;
        tenant.ChatEnabled = true;
        tenant.EmailChoices = null;
        tenant.AgendaSummarySentOn = null;
        db.Erasures.Add(new Erasure
        {
            Id = Guid.CreateVersion7(), Kind = Erasure.Studio, SubjectId = tenantId.ToString(), ErasedAt = now
        });
        await outbox.PublishAsync(new StudioDeleted(Guid.CreateVersion7(), now, tenantId),
            new DeliveryOptions { PartitionKey = tenantId.ToString() });
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return Results.NoContent();
    }

    private static IResult Invalid(string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["confirm"] = [message] });

    private static IResult Blocked(string message) => Results.Problem(message, statusCode: StatusCodes.Status409Conflict);
}
