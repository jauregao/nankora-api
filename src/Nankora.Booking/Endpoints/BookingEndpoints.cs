using System.Net.Mail;
using System.Security.Claims;
using Nankora.Booking.Data;
using Nankora.Booking.Events;
using Microsoft.EntityFrameworkCore;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace Nankora.Booking.Endpoints;

public record CreateBookingRequest(string? ClientName, string? ClientEmail, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

public record BookingResponse(Guid Id, string ClientName, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Status);

public record BookingPage(IReadOnlyList<BookingResponse> Items, int Page, bool HasNext);

public record BookingContact(string ClientName, string ClientEmail, string TattooerName, string TattooerEmail);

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
        IDbContextOutbox<BookingDbContext> outbox,
        TimeProvider clock,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var errors = Validate(request, now);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var db = outbox.DbContext;
        var tenant = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(t => t.Slug == slug, ct);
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
            ProofDeadline = now.AddHours(2),
            CreatedAt = now
        };

        await using var transaction = await db.BeginTenantTransactionAsync(tenant.Id, ct);
        db.Bookings.Add(booking);

        // O evento vai para o outbox na mesma transação da reserva; o envio ao Kafka acontece depois do commit.
        await outbox.PublishAsync(
            new BookingRequested(Guid.CreateVersion7(), now, tenant.Id, booking.Id,
                booking.StartsAt, booking.EndsAt, tenant.TimeZone, booking.ProofDeadline),
            new DeliveryOptions { PartitionKey = booking.Id.ToString() });
        await outbox.SaveChangesAndFlushMessagesAsync(ct);

        return Results.Created($"/v1/bookings/{booking.Id}", ToResponse(booking));
    }

    private static async Task<IResult> ListAsync(int? page, ClaimsPrincipal user, BookingDbContext db, CancellationToken ct)
    {
        if (!Guid.TryParse(user.FindFirstValue("tenant_id"), out var tenantId))
            return Results.Forbid();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        // Sem WHERE por tenant de propósito: quem filtra é o Row-Level Security.
        // Datas mais à frente primeiro. O Id desempata: sem ele, horários iguais podem repetir ou sumir entre páginas.
        var number = Math.Clamp(page ?? 1, 1, 100_000);
        var bookings = await db.Bookings.AsNoTracking()
            .OrderByDescending(b => b.StartsAt).ThenByDescending(b => b.Id)
            .Skip((number - 1) * PageSize).Take(PageSize + 1) // um a mais só para saber se há próxima
            .ToListAsync(ct);
        return Results.Ok(new BookingPage(bookings.Take(PageSize).Select(ToResponse).ToList(), number, bookings.Count > PageSize));
    }

    private static async Task<IResult> ContactAsync(Guid bookingId, Guid tenantId, BookingDbContext db, CancellationToken ct)
    {
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var contact = await (
            from booking in db.Bookings
            join tenant in db.Tenants on booking.TenantId equals tenant.Id
            where booking.Id == bookingId
            select new BookingContact(booking.ClientName, booking.ClientEmail, tenant.DisplayName, tenant.Email))
            .SingleOrDefaultAsync(ct);
        return contact is null ? Results.NotFound() : Results.Ok(contact);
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
        if (request.StartsAt <= now)
            errors["startsAt"] = ["O horário precisa estar no futuro."];
        if (request.EndsAt <= request.StartsAt || request.EndsAt - request.StartsAt > TimeSpan.FromHours(12))
            errors["endsAt"] = ["O fim precisa ser depois do início, em até 12 horas."];
        return errors;
    }

    private static BookingResponse ToResponse(Data.Booking b) => new(b.Id, b.ClientName, b.StartsAt, b.EndsAt, b.Status);
}
