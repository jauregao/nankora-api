using Nankora.Booking.Studio;
using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Nankora.Booking.Data;
using Nankora.Booking.Events;
using Nankora.Booking.Proofs;
using Microsoft.EntityFrameworkCore;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace Nankora.Booking.Endpoints;

public record CreateBookingRequest(
    string? ClientName,
    string? ClientEmail,
    [property: JsonConverter(typeof(RequireOffsetConverter))] DateTimeOffset StartsAt,
    [property: JsonConverter(typeof(RequireOffsetConverter))] DateTimeOffset EndsAt);

public record BookingResponse(Guid Id, string ClientName, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Status);

public record BookingPage(IReadOnlyList<BookingResponse> Items, int Page, bool HasNext);

public record BookingContact(string ClientName, string ClientEmail, string TattooerName, string TattooerEmail, string ProofLink, string TimeZone);

public static class BookingEndpoints
{
    public const string TattooerPolicy = "tattooer";
    public const string InternalPolicy = "internal";
    public const int PageSize = 20;

    public static void MapBookingEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/public/{slug}/bookings", CreateAsync).AllowAnonymous();
        app.MapGet("/v1/bookings", ListAsync).RequireAuthorization(TattooerPolicy);
        // Só para outros serviços. O gateway não encaminha /internal (ADR 0014).
        app.MapGet("/internal/v1/bookings/{bookingId:guid}/contact", ContactAsync).RequireAuthorization(InternalPolicy);
    }

    private static async Task<IResult> CreateAsync(
        string slug,
        CreateBookingRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        IDbContextOutbox<BookingDbContext> outbox,
        TimeProvider clock,
        IConfiguration configuration,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var errors = Validate(request, now);
        if (idempotencyKey is { Length: 0 or > 100 })
            errors["Idempotency-Key"] = ["A chave pode ter de 1 a 100 caracteres."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var db = outbox.DbContext;
        var tenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(t => t.Slug == slug && t.PublishedAt != null, ct);
        if (tenant is null)
            return Results.NotFound();

        var booking = new Data.Booking
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenant.Id,
            ClientName = request.ClientName!.Trim(),
            ClientEmail = request.ClientEmail!.Trim(),
            StartsAt = request.StartsAt.ToUniversalTime(),
            EndsAt = request.EndsAt.ToUniversalTime(),
            Status = "AguardandoComprovante",
            ProofDeadline = now + configuration.GetValue("Bookings:ProofDeadline", TimeSpan.FromHours(2)),
            CreatedAt = now
        };

        await using var transaction = await db.BeginTenantTransactionAsync(tenant.Id, ct);
        if (idempotencyKey is not null)
        {
            var hash = HashOf(booking);
            if (!await db.TryClaimKeyAsync(tenant.Id, idempotencyKey, hash, booking.Id, now, ct))
            {
                var first = await db.IdempotencyKeys.AsNoTracking().SingleAsync(k => k.Key == idempotencyKey, ct);
                if (first.RequestHash != hash)
                    return Results.Problem("Esta Idempotency-Key já foi usada com outros dados.",
                        statusCode: StatusCodes.Status422UnprocessableEntity);
                var original = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == first.BookingId, ct);
                return Results.Created($"/v1/bookings/{original.Id}", ToResponse(original));
            }
        }
        db.Bookings.Add(booking);

        // O evento vai para o outbox na mesma transação da reserva; o envio ao Kafka acontece depois do commit.
        await outbox.PublishAsync(
            new BookingRequested(Guid.CreateVersion7(), now, tenant.Id, booking.Id,
                booking.StartsAt, booking.EndsAt, tenant.TimeZone, booking.ProofDeadline),
            new DeliveryOptions { PartitionKey = booking.Id.ToString() });
        try
        {
            await outbox.SaveChangesAndFlushMessagesAsync(ct);
        }
        catch (Exception e) when (IsTakenSlot(e))
        {
            // A garantia é a exclusion constraint (ADR 0006): o banco recusa, e a transação inteira é desfeita.
            return Results.Problem("Esse horário não está mais disponível.", statusCode: StatusCodes.Status409Conflict);
        }

        return Results.Created($"/v1/bookings/{booking.Id}", ToResponse(booking));
    }

    private static bool IsTakenSlot(Exception? e)
    {
        // Sob disputa, o PostgreSQL pode acusar deadlock em vez de violação: quem perde é este pedido.
        for (; e is not null; e = e.InnerException)
            if (e is PostgresException { SqlState: PostgresErrorCodes.ExclusionViolation or PostgresErrorCodes.DeadlockDetected })
                return true;
        return false;
    }

    private static string HashOf(Data.Booking b) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new object[] { b.ClientName, b.ClientEmail, b.StartsAt, b.EndsAt })));

    private static async Task<IResult> ListAsync(int? page, string? status, ClaimsPrincipal user, BookingDbContext db, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        // Sem WHERE por tenant de propósito: quem filtra é o Row-Level Security.
        // Datas mais à frente primeiro. O Id desempata: sem ele, horários iguais podem repetir ou sumir entre páginas.
        var number = Math.Clamp(page ?? 1, 1, 100_000);
        var bookings = await db.Bookings.AsNoTracking()
            .Where(b => status == null || b.Status == status)
            .OrderByDescending(b => b.StartsAt).ThenByDescending(b => b.Id)
            .Skip((number - 1) * PageSize).Take(PageSize + 1) // um a mais só para saber se há próxima
            .ToListAsync(ct);
        return Results.Ok(new BookingPage(bookings.Take(PageSize).Select(ToResponse).ToList(), number, bookings.Count > PageSize));
    }

    private static async Task<IResult> ContactAsync(
        Guid bookingId, Guid tenantId, BookingDbContext db, ProofLinks links, IConfiguration configuration, CancellationToken ct)
    {
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var contact = await (
            from booking in db.Bookings
            join tenant in db.Tenants on booking.TenantId equals tenant.Id
            where booking.Id == bookingId
            select new { booking, tenant }).SingleOrDefaultAsync(ct);
        if (contact is null)
            return Results.NotFound();

        // O link vale para esta reserva, até a hora da sessão. O token vai depois do #, que o navegador não envia.
        var token = links.Create(tenantId, bookingId, contact.booking.StartsAt);
        return Results.Ok(new BookingContact(contact.booking.ClientName, contact.booking.ClientEmail,
            contact.tenant.DisplayName, contact.tenant.Email, $"{configuration["Web:BaseUrl"]}/comprovante#{token}", contact.tenant.TimeZone));
    }

    private static Dictionary<string, string[]> Validate(CreateBookingRequest request, DateTimeOffset now)
    {
        var errors = new Dictionary<string, string[]>();
        // O nome entra no corpo do e-mail: sem quebras de linha, ninguém escreve parágrafos em nome da plataforma.
        if (string.IsNullOrWhiteSpace(request.ClientName) || request.ClientName.Length > 120
            || request.ClientName.Trim().Any(char.IsControl))
            errors["clientName"] = ["Informe o nome, com até 120 caracteres, em uma linha."];
        // Só o endereço: "Nome <a@b>" também é aceito pelo MailAddress.
        if (request.ClientEmail is not { Length: <= 254 } email
            || !MailAddress.TryCreate(email.Trim(), out var address) || address.Address != email.Trim())
            errors["clientEmail"] = ["Informe um e-mail válido."];
        const string noOffset = "Informe o horário com o fuso, como 2027-06-15T14:00:00-03:00.";
        if (request.StartsAt == default)
            errors["startsAt"] = [noOffset];
        else if (request.StartsAt <= now)
            errors["startsAt"] = ["O horário precisa estar no futuro."];
        if (request.EndsAt == default)
            errors["endsAt"] = [noOffset];
        else if (request.EndsAt <= request.StartsAt || request.EndsAt - request.StartsAt > TimeSpan.FromHours(12))
            errors["endsAt"] = ["O fim precisa ser depois do início, em até 12 horas."];
        return errors;
    }

    private static BookingResponse ToResponse(Data.Booking b) => new(b.Id, b.ClientName, b.StartsAt, b.EndsAt, b.Status);
}
