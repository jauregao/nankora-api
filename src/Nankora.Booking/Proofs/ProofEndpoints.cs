using Nankora.Booking.Studio;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Events;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace Nankora.Booking.Proofs;

public record ProofStatus(string TattooerName, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Status, DateTimeOffset ProofDeadline);

public static class ProofEndpoints
{
    public const int MaxBytes = 5 * 1024 * 1024;
    public const string TokenHeader = "X-Booking-Token";

    public static void MapProofEndpoints(this IEndpointRouteBuilder app)
    {
        // O token vai num cabeçalho: na URL ele ficaria nos logs e nos traces.
        app.MapGet("/v1/public/proof", StatusAsync).AllowAnonymous();
        app.MapPost("/v1/public/proof", SubmitAsync).AllowAnonymous().DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(MaxBytes + 64 * 1024));
        app.MapGet("/v1/bookings/{bookingId:guid}/proof", DownloadAsync).RequireAuthorization(BookingEndpoints.TattooerPolicy);
    }

    private static async Task<IResult> StatusAsync(
        [FromHeader(Name = TokenHeader)] string? token, ProofLinks links, BookingDbContext db, CancellationToken ct)
    {
        if (links.Read(token) is not { } proof)
            return Results.NotFound();

        await using var transaction = await db.BeginTenantTransactionAsync(proof.TenantId, ct);
        var status = await (
            from booking in db.Bookings
            join tenant in db.Tenants on booking.TenantId equals tenant.Id
            where booking.Id == proof.BookingId
            select new ProofStatus(tenant.DisplayName, booking.StartsAt, booking.EndsAt, booking.Status, booking.ProofDeadline))
            .SingleOrDefaultAsync(ct);
        return status is null ? Results.NotFound() : Results.Ok(status);
    }

    private static async Task<IResult> SubmitAsync(
        [FromHeader(Name = TokenHeader)] string? token,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        IFormFile? file,
        ProofLinks links,
        ProofStorage storage,
        IDbContextOutbox<BookingDbContext> outbox,
        TimeProvider clock,
        CancellationToken ct)
    {
        if (links.Read(token) is not { } proof)
            return Results.NotFound();
        if (idempotencyKey is { Length: 0 or > 100 })
            return Invalid("Idempotency-Key", "A chave pode ter de 1 a 100 caracteres.");
        if (file is null || file.Length is 0 or > MaxBytes)
            return Invalid("file", "Envie um arquivo de até 5 MB.");

        using var content = new MemoryStream();
        await file.CopyToAsync(content, ct);
        // O tipo vem do conteúdo, não do nome nem do que o navegador declarou.
        if (TypeOf(content.GetBuffer().AsSpan(0, (int)content.Length)) is not { } contentType)
            return Invalid("file", "Envie uma imagem (JPEG ou PNG) ou um PDF.");

        var db = outbox.DbContext;
        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginTenantTransactionAsync(proof.TenantId, ct);
        // Trava a reserva: a expiração e um segundo envio esperam este terminar.
        var booking = await db.Bookings
            .FromSql($"SELECT * FROM bookings WHERE id = {proof.BookingId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (booking is null)
            return Results.NotFound();

        if (idempotencyKey is not null)
        {
            var hash = Convert.ToHexString(SHA256.HashData([.. booking.Id.ToByteArray(), .. content.ToArray()]));
            if (!await db.TryClaimKeyAsync(proof.TenantId, idempotencyKey, hash, booking.Id, now, ct))
            {
                var first = await db.IdempotencyKeys.AsNoTracking().SingleAsync(k => k.Key == idempotencyKey, ct);
                return first.RequestHash == hash
                    ? Results.Ok(new { status = booking.Status })
                    : Results.Problem("Esta Idempotency-Key já foi usada com outros dados.",
                        statusCode: StatusCodes.Status422UnprocessableEntity);
            }
        }

        if (booking.Status is not ("AguardandoComprovante" or "Recusada") || booking.ProofDeadline <= now)
            return Results.Problem("Esta reserva não está mais esperando comprovante.",
                statusCode: StatusCodes.Status409Conflict);

        // Nome aleatório: o do cliente não é usado. Se o banco falhar depois, sobra um arquivo sem reserva.
        var key = $"{proof.TenantId}/{booking.Id}/{Guid.NewGuid():N}";
        content.Position = 0;
        await storage.SaveAsync(key, content, contentType, ct);

        booking.ProofKey = key;
        booking.ProofContentType = contentType;
        booking.ProofAttempts++;
        booking.ProofSubmittedAt = now;
        booking.RemindersSent = 0;
        booking.Status = "EmAnalise";
        await outbox.PublishAsync(
            new ProofSubmitted(Guid.CreateVersion7(), now, proof.TenantId, booking.Id, booking.ProofAttempts),
            new DeliveryOptions { PartitionKey = booking.Id.ToString() });
        await outbox.SaveChangesAndFlushMessagesAsync(ct);

        return Results.Ok(new { status = booking.Status });
    }

    private static async Task<IResult> DownloadAsync(
        Guid bookingId, ClaimsPrincipal user, BookingDbContext db, ProofStorage storage, HttpContext http, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var booking = await db.Bookings.AsNoTracking().SingleOrDefaultAsync(b => b.Id == bookingId, ct);
        if (booking?.ProofKey is not { } key)
            return Results.NotFound();

        // Arquivo de um desconhecido: sempre como download, sem o navegador adivinhar o tipo.
        http.Response.Headers.XContentTypeOptions = "nosniff";
        var extension = booking.ProofContentType switch { "application/pdf" => "pdf", "image/png" => "png", _ => "jpg" };
        return Results.File(await storage.OpenAsync(key, ct), booking.ProofContentType, $"comprovante.{extension}");
    }

    private static string? TypeOf(ReadOnlySpan<byte> content) =>
        content.StartsWith("%PDF-"u8) ? "application/pdf"
        : content.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png"
        : content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
        : null;

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
