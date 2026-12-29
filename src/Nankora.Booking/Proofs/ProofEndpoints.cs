using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Studio;

namespace Nankora.Booking.Proofs;

public static class ProofEndpoints
{
    public const int MaxBytes = 5 * 1024 * 1024;

    public static void MapProofEndpoints(this IEndpointRouteBuilder app) =>
        app.MapGet("/v1/bookings/{bookingId:guid}/proof", DownloadAsync).RequireAuthorization(BookingEndpoints.TattooerPolicy);

    private static async Task<IResult> DownloadAsync(
        Guid bookingId, ClaimsPrincipal user, BookingDbContext db, ProofStorage storage, HttpContext http, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var booking = await db.Bookings.AsNoTracking().SingleOrDefaultAsync(b => b.Id == bookingId, ct);
        return booking?.ProofKey is null ? Results.NotFound() : await FileAsync(booking, storage, http, ct);
    }

    internal static async Task<IResult> FileAsync(Data.Booking booking, ProofStorage storage, HttpContext http,
        CancellationToken ct)
    {
        // Arquivo de um desconhecido: sempre como download, sem o navegador adivinhar o tipo.
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.CacheControl = "private, no-store";
        var extension = booking.ProofContentType switch { "application/pdf" => "pdf", "image/png" => "png", _ => "jpg" };
        return Results.File(await storage.OpenAsync(booking.ProofKey!, ct), booking.ProofContentType,
            $"comprovante.{extension}");
    }

    internal static string? TypeOf(ReadOnlySpan<byte> content) =>
        content.StartsWith("%PDF-"u8) ? "application/pdf"
        : content.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png"
        : content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
        : null;
}
