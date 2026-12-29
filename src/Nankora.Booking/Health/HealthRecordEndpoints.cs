using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Orders;
using Nankora.Booking.Studio;

namespace Nankora.Booking.Health;

public record HealthForm(bool Allergy, bool Diabetes, bool Keloid, bool Anticoagulant, bool Pregnancy, string? Notes,
    bool Accepted);

public record HealthView(bool Allergy, bool Diabetes, bool Keloid, bool Anticoagulant, bool Pregnancy, string? Notes,
    DateTimeOffset AcceptedAt);

/// <summary>
/// Ficha de saúde (ADR 0027): quem preenche é o cliente, quem lê é o estúdio do pedido, e cada leitura do
/// estúdio fica registrada. Nada daqui vai para log, evento, e-mail ou assistente.
/// </summary>
public static class HealthRecordEndpoints
{
    public static void MapHealthRecordEndpoints(this IEndpointRouteBuilder app)
    {
        var client = app.MapGroup("/v1/orders/{orderId:guid}/health").RequireAuthorization(OrderEndpoints.ClientPolicy);
        client.MapGet("", MineAsync);
        client.MapPut("", SaveAsync);
        client.MapDelete("", DeleteAsync);
        app.MapGet("/v1/studio/orders/{orderId:guid}/health", StudioAsync)
            .RequireAuthorization(BookingEndpoints.TattooerPolicy);
    }

    private static async Task<IResult> SaveAsync(Guid orderId, HealthForm form, ClaimsPrincipal user, BookingDbContext db,
        HealthCipher cipher, TimeProvider clock, CancellationToken ct)
    {
        if (!form.Accepted)
            return Invalid("accepted", "Marque que as respostas são verdadeiras para enviar a ficha.");
        var notes = string.IsNullOrWhiteSpace(form.Notes) ? null : form.Notes.Trim();
        if (notes is { Length: > 500 })
            return Invalid("notes", "As observações podem ter até 500 caracteres.");
        if (await OrderEndpoints.OwnedAsync(db, user, orderId, ct) is not { } tenantId)
            return Results.NotFound();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var order = await OrderEndpoints.LockAsync(db, orderId, ct);
        if (order is null)
            return Results.NotFound();
        if (order.Price is null || order.Status is OrderStatus.Rejected or OrderStatus.Declined or OrderStatus.Lapsed)
            return Results.Problem("A ficha é enviada depois que o orçamento é aprovado.",
                statusCode: StatusCodes.Status409Conflict);

        var view = new HealthView(form.Allergy, form.Diabetes, form.Keloid, form.Anticoagulant, form.Pregnancy, notes,
            clock.GetUtcNow());
        var data = cipher.Protect(orderId, JsonSerializer.SerializeToUtf8Bytes(view, JsonSerializerOptions.Web));
        var record = await db.HealthRecords.SingleOrDefaultAsync(r => r.OrderId == orderId, ct);
        if (record is null)
            db.HealthRecords.Add(new HealthRecord { OrderId = orderId, TenantId = tenantId, Data = data, AcceptedAt = view.AcceptedAt });
        else
            (record.Data, record.AcceptedAt) = (data, view.AcceptedAt);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> MineAsync(Guid orderId, ClaimsPrincipal user, BookingDbContext db,
        HealthCipher cipher, HttpContext http, CancellationToken ct)
    {
        if (await OrderEndpoints.OwnedAsync(db, user, orderId, ct) is not { } tenantId)
            return Results.NotFound();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var record = await db.HealthRecords.AsNoTracking().SingleOrDefaultAsync(r => r.OrderId == orderId, ct);
        return record is null ? Results.NotFound() : Show(record, cipher, http);
    }

    private static async Task<IResult> StudioAsync(Guid orderId, ClaimsPrincipal user, BookingDbContext db,
        HealthCipher cipher, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var record = await db.HealthRecords.AsNoTracking().SingleOrDefaultAsync(r => r.OrderId == orderId, ct);
        if (record is null)
            return Results.NotFound();
        db.HealthAccesses.Add(new HealthAccess
        {
            Id = Guid.CreateVersion7(), TenantId = tenantId, OrderId = orderId, UserId = user.FindFirstValue("sub")!,
            At = clock.GetUtcNow()
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Show(record, cipher, http);
    }

    private static async Task<IResult> DeleteAsync(Guid orderId, ClaimsPrincipal user, BookingDbContext db,
        CancellationToken ct)
    {
        if (await OrderEndpoints.OwnedAsync(db, user, orderId, ct) is not { } tenantId)
            return Results.NotFound();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var removed = await db.HealthRecords.Where(r => r.OrderId == orderId).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        return removed == 0 ? Results.NotFound() : Results.NoContent();
    }

    private static IResult Show(HealthRecord record, HealthCipher cipher, HttpContext http)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(JsonSerializer.Deserialize<HealthView>(cipher.Open(record.OrderId, record.Data), JsonSerializerOptions.Web));
    }

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
