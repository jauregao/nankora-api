using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Studio;

namespace Nankora.Booking.Endpoints;

public record BookingResponse(Guid Id, string ClientName, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Status,
    Guid? OrderId);

public record BookingPage(IReadOnlyList<BookingResponse> Items, int Page, bool HasNext);

public record BookingContact(string ClientName, string ClientEmail, string TattooerName, string TattooerEmail,
    string ClientLink, string PanelLink, string TimeZone, IReadOnlyList<string> Muted);

public static class BookingEndpoints
{
    public const string TattooerPolicy = "tattooer";
    public const string InternalPolicy = "internal";
    public const int PageSize = 20;

    public static void MapBookingEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/bookings", ListAsync).RequireAuthorization(TattooerPolicy);
        // Só para outros serviços. O gateway não encaminha /internal (ADR 0014).
        app.MapGet("/internal/v1/bookings/{bookingId:guid}/contact", ContactAsync).RequireAuthorization(InternalPolicy);
    }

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
        Guid bookingId, Guid tenantId, BookingDbContext db, IConfiguration configuration, CancellationToken ct)
    {
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var contact = await (
            from booking in db.Bookings
            join tenant in db.Tenants on booking.TenantId equals tenant.Id
            where booking.Id == bookingId
            select new { booking, tenant }).SingleOrDefaultAsync(ct);
        if (contact is null)
            return Results.NotFound();

        var web = configuration["Web:BaseUrl"];
        var path = contact.booking.OrderId is { } orderId ? $"/{orderId}" : "";
        return Results.Ok(new BookingContact(contact.booking.ClientName, contact.booking.ClientEmail,
            contact.tenant.DisplayName, contact.tenant.Email, $"{web}/meus-pedidos{path}", $"{web}/painel/orcamentos{path}",
            contact.tenant.TimeZone, EmailChoices.Of(contact.tenant.EmailChoices).Muted()));
    }

    private static BookingResponse ToResponse(Data.Booking b) => new(b.Id, b.ClientName, b.StartsAt, b.EndsAt, b.Status, b.OrderId);
}
