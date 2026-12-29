using Nankora.Booking.Studio;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Events;
using Nankora.Booking.Orders;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace Nankora.Booking.Proofs;

public record RejectRequest(string? Text);

/// <summary>O tatuador confere o dinheiro no próprio banco e aprova ou recusa o comprovante (ADR 0007).</summary>
public static class ReviewEndpoints
{
    public static void MapReviewEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/bookings/{bookingId:guid}/approve", (
                Guid bookingId, [FromHeader(Name = "Idempotency-Key")] string? key, ClaimsPrincipal user,
                IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock, IConfiguration configuration, CancellationToken ct) =>
            ReviewAsync(bookingId, null, key, user, outbox, clock, configuration, ct))
            .RequireAuthorization(BookingEndpoints.TattooerPolicy);

        app.MapPost("/v1/bookings/{bookingId:guid}/reject", (
                Guid bookingId, RejectRequest request, [FromHeader(Name = "Idempotency-Key")] string? key, ClaimsPrincipal user,
                IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock, IConfiguration configuration, CancellationToken ct) =>
            request.Text?.Trim() is not { Length: > 0 and <= 500 } text
                    || text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))
                ? Task.FromResult(Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["text"] = ["Diga o que está errado, com até 500 caracteres."]
                }))
                : ReviewAsync(bookingId, text, key, user, outbox, clock, configuration, ct))
            .RequireAuthorization(BookingEndpoints.TattooerPolicy);
    }

    /// <summary>Sem motivo é aprovação; com motivo, recusa.</summary>
    private static async Task<IResult> ReviewAsync(
        Guid bookingId, string? reason, string? idempotencyKey, ClaimsPrincipal user,
        IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock, IConfiguration configuration, CancellationToken ct)
    {
        if (await outbox.DbContext.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();
        if (idempotencyKey is { Length: 0 or > 100 })
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["Idempotency-Key"] = ["A chave pode ter de 1 a 100 caracteres."]
            });

        var db = outbox.DbContext;
        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        // O RLS já esconde a reserva de outro tatuador. A trava faz dois cliques decidirem um de cada vez.
        var booking = await db.Bookings
            .FromSql($"SELECT * FROM bookings WHERE id = {bookingId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (booking is null)
            return Results.NotFound();

        if (idempotencyKey is not null)
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"review:{bookingId}:{reason}")));
            if (!await db.TryClaimKeyAsync(tenantId, idempotencyKey, hash, bookingId, now, ct))
            {
                var first = await db.IdempotencyKeys.AsNoTracking().SingleAsync(k => k.Key == idempotencyKey, ct);
                return first.RequestHash == hash
                    ? Results.Ok(new { status = booking.Status })
                    : Results.Problem("Esta Idempotency-Key já foi usada com outros dados.",
                        statusCode: StatusCodes.Status422UnprocessableEntity);
            }
        }

        if (booking.Status != BookingStatus.Reviewing)
            return Results.Problem("Esta reserva não tem comprovante esperando validação.",
                statusCode: StatusCodes.Status409Conflict);

        // O pedido acompanha a reserva, que já está travada (a mesma ordem da expiração).
        if (booking.OrderId is { } orderId && await OrderEndpoints.LockAsync(db, orderId, ct) is { } order)
        {
            order.Status = reason is null ? OrderStatus.Confirmed : OrderStatus.ProofRejected;
            order.UpdatedAt = now;
        }

        var options = new DeliveryOptions { PartitionKey = bookingId.ToString() };
        if (reason is null)
        {
            var timeZone = await db.Tenants.Where(t => t.Id == tenantId).Select(t => t.TimeZone).SingleAsync(ct);
            booking.Status = BookingStatus.Confirmed;
            await outbox.PublishAsync(new BookingConfirmed(Guid.CreateVersion7(), now, tenantId, bookingId,
                booking.StartsAt, booking.EndsAt, timeZone), options);
        }
        else
        {
            // O horário segue bloqueado até o fim do novo prazo (ADR 0015), que não passa do início da sessão.
            var until = now + configuration.GetValue("Bookings:ResubmitWindow", TimeSpan.FromHours(24));
            booking.ProofDeadline = until < booking.StartsAt ? until : booking.StartsAt;
            booking.Status = BookingStatus.Rejected;
            booking.RejectionNote = reason;
            // O texto do tatuador não vai no evento (ADR 0014): o cliente lê no pedido, com login.
            await outbox.PublishAsync(new ProofRejected(Guid.CreateVersion7(), now, tenantId, bookingId,
                "other", booking.ProofDeadline), options);
        }
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return Results.Ok(new { status = booking.Status });
    }
}
