using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Agenda;
using Nankora.Booking.Data;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Events;
using Nankora.Booking.Proofs;
using Nankora.Booking.Studio;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace Nankora.Booking.Orders;

/// <summary>Para onde o cliente manda o sinal. Só sai para quem tem um pedido aprovado naquele estúdio.</summary>
public record DepositInfo(decimal Amount, string PixKeyType, string PixKey, string PixName);

public record Availability(int Minutes, string TimeZone, DepositInfo Deposit, IReadOnlyList<FreeDay> Days);

/// <summary>Marcar o horário de um pedido aprovado, já com o comprovante do sinal (ADR 0026).</summary>
public static class ScheduleEndpoints
{
    private static readonly string[] Instants = ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss'Z'"];

    public static void MapScheduleEndpoints(this IEndpointRouteBuilder app)
    {
        var client = app.MapGroup("/v1/orders/{orderId:guid}").RequireAuthorization(OrderEndpoints.ClientPolicy);
        var limit = new RequestSizeLimitAttribute(ProofEndpoints.MaxBytes + 64 * 1024);
        client.MapGet("/availability", AvailabilityAsync);
        client.MapPost("/booking", BookAsync).WithMetadata(limit);
        client.MapPost("/proof", ResubmitAsync).WithMetadata(limit);
        client.MapGet("/proof", ProofAsync);
    }

    private static async Task<IResult> AvailabilityAsync(Guid orderId, ClaimsPrincipal user, BookingDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        if (await OrderEndpoints.OwnedAsync(db, user, orderId, ct) is not { } tenantId)
            return Results.NotFound();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
            return Results.NotFound();
        if (order.Status != OrderStatus.Approved)
            return Conflict("Este pedido não está esperando a escolha do horário.");
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        if (tenant.SuspendedAt is not null || await AgendaOfAsync(db, ct) is not { } agenda)
            return NoAgenda();

        var now = clock.GetUtcNow();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(tenant.TimeZone);
        var (first, last) = FreeSlots.Window(agenda.Schedule, zone, now);
        var days = FreeSlots.Between(agenda.Schedule, zone, order.Minutes!.Value, now, await BusyAsync(db, now, ct), first, last);
        return Results.Ok(new Availability(order.Minutes.Value, tenant.TimeZone, DepositOf(agenda.Deposit, order.Price!.Value), days));
    }

    private static async Task<IResult> BookAsync(Guid orderId, HttpRequest http,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, ClaimsPrincipal user,
        IDbContextOutbox<BookingDbContext> outbox, ProofStorage storage, TimeProvider clock, CancellationToken ct)
    {
        if (idempotencyKey is { Length: 0 or > 100 })
            return Invalid("Idempotency-Key", "A chave pode ter de 1 a 100 caracteres.");
        if (await OrderEndpoints.ReadFormAsync(http, ct) is not { } form
            || !DateTimeOffset.TryParseExact(form["startsAt"], Instants, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var startsAt))
            return Invalid("startsAt", "Escolha um dos horários livres.");
        if (await ReadProofAsync(form.Files["file"], ct) is not { } proof)
            return InvalidFile();

        var db = outbox.DbContext;
        if (await OrderEndpoints.OwnedAsync(db, user, orderId, ct) is not { } tenantId)
            return Results.NotFound();

        var now = clock.GetUtcNow();
        startsAt = startsAt.ToUniversalTime();
        var bookingId = Guid.CreateVersion7();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        // A trava no pedido faz dois envios do mesmo cliente marcarem um de cada vez.
        var order = await OrderEndpoints.LockAsync(db, orderId, ct);
        if (order is null)
            return Results.NotFound();
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);

        if (idempotencyKey is not null
            && await RepeatedAsync(db, tenantId, idempotencyKey, $"book:{orderId}:{startsAt:O}", proof.Content, bookingId,
                now, ct) is { } repeated)
            return repeated ? await ViewAsync(db, order, tenant, ct) : ReusedKey();

        if (order.Status != OrderStatus.Approved)
            return Conflict("Este pedido não está esperando a escolha do horário.");
        if (tenant.SuspendedAt is not null || await AgendaOfAsync(db, ct) is not { } agenda)
            return NoAgenda();

        var zone = TimeZoneInfo.FindSystemTimeZoneById(tenant.TimeZone);
        if (!FreeSlots.Offers(agenda.Schedule, zone, order.Minutes!.Value, now, await BusyAsync(db, now, ct), startsAt))
            return SlotTaken();

        var endsAt = startsAt.AddMinutes(order.Minutes.Value);
        var booking = new Data.Booking
        {
            Id = bookingId, TenantId = tenantId, OrderId = orderId, ClientName = order.ClientName,
            ClientEmail = order.ClientEmail, StartsAt = startsAt, EndsAt = endsAt,
            BlockedUntil = endsAt.AddMinutes(agenda.Schedule.BreakMinutes ?? 0),
            Deposit = DepositOf(agenda.Deposit, order.Price!.Value).Amount, Status = BookingStatus.Reviewing,
            ProofDeadline = now, CreatedAt = now
        };
        await AttachAsync(booking, proof, storage, now, ct);
        db.Bookings.Add(booking);
        order.Status = OrderStatus.Reviewing;
        order.UpdatedAt = now;
        await PublishSubmittedAsync(outbox, booking, now);
        try
        {
            await outbox.SaveChangesAndFlushMessagesAsync(ct);
        }
        catch (Exception e) when (IsTakenSlot(e))
        {
            // A garantia é a exclusion constraint (ADR 0006): o banco recusa, e a transação inteira é desfeita.
            return SlotTaken();
        }
        return Results.Ok(OrderEndpoints.View(order, tenant, booking));
    }

    /// <summary>Outro comprovante para o mesmo horário, depois de uma recusa (ADR 0015).</summary>
    private static async Task<IResult> ResubmitAsync(Guid orderId, HttpRequest http,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, ClaimsPrincipal user,
        IDbContextOutbox<BookingDbContext> outbox, ProofStorage storage, TimeProvider clock, CancellationToken ct)
    {
        if (idempotencyKey is { Length: 0 or > 100 })
            return Invalid("Idempotency-Key", "A chave pode ter de 1 a 100 caracteres.");
        if (await OrderEndpoints.ReadFormAsync(http, ct) is not { } form
            || await ReadProofAsync(form.Files["file"], ct) is not { } proof)
            return InvalidFile();

        var db = outbox.DbContext;
        if (await OrderEndpoints.OwnedAsync(db, user, orderId, ct) is not { } tenantId)
            return Results.NotFound();

        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        // Sempre a reserva antes do pedido, como na expiração e na conferência: sem isso elas podem se travar.
        var booking = await db.Bookings
            .FromSql($"SELECT * FROM bookings WHERE order_id = {orderId} AND status <> 'Expirada' FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        var order = await OrderEndpoints.LockAsync(db, orderId, ct);
        if (order is null)
            return Results.NotFound();
        if (booking is null)
            return Conflict("Este pedido não está esperando comprovante.");
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);

        if (idempotencyKey is not null
            && await RepeatedAsync(db, tenantId, idempotencyKey, $"proof:{orderId}", proof.Content, booking.Id, now, ct)
                is { } repeated)
            return repeated ? Results.Ok(OrderEndpoints.View(order, tenant, booking)) : ReusedKey();

        if (booking.Status != BookingStatus.Rejected || booking.ProofDeadline <= now)
            return Conflict("Este pedido não está esperando comprovante.");

        await AttachAsync(booking, proof, storage, now, ct);
        booking.Status = BookingStatus.Reviewing;
        booking.RejectionNote = null;
        order.Status = OrderStatus.Reviewing;
        order.UpdatedAt = now;
        await PublishSubmittedAsync(outbox, booking, now);
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return Results.Ok(OrderEndpoints.View(order, tenant, booking));
    }

    private static async Task<IResult> ProofAsync(Guid orderId, ClaimsPrincipal user, BookingDbContext db,
        ProofStorage storage, HttpContext http, CancellationToken ct)
    {
        if (await OrderEndpoints.OwnedAsync(db, user, orderId, ct) is not { } tenantId)
            return Results.NotFound();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var booking = await LatestAsync(db, orderId, ct);
        return booking?.ProofKey is null ? Results.NotFound() : await ProofEndpoints.FileAsync(booking, storage, http, ct);
    }

    /// <summary>A reserva que vale para o pedido: a viva, se houver.</summary>
    internal static Task<Data.Booking?> LatestAsync(BookingDbContext db, Guid orderId, CancellationToken ct) =>
        db.Bookings.AsNoTracking()
            .Where(b => b.OrderId == orderId && b.Status != BookingStatus.Expired)
            .SingleOrDefaultAsync(ct);

    private static async Task<IResult> ViewAsync(BookingDbContext db, Order order, Tenant tenant, CancellationToken ct) =>
        Results.Ok(OrderEndpoints.View(order, tenant, await LatestAsync(db, order.Id, ct)));

    private static async Task<(DraftSchedule Schedule, DraftDeposit Deposit)?> AgendaOfAsync(BookingDbContext db,
        CancellationToken ct)
    {
        var json = await db.StudioSettings.AsNoTracking().Select(s => s.Data).SingleOrDefaultAsync(ct);
        var data = json is null ? null : JsonSerializer.Deserialize<OnboardingData>(json, JsonSerializerOptions.Web);
        return data is { Schedule: { } schedule, Deposit: { Value: not null } deposit } ? (schedule, deposit) : null;
    }

    private static DepositInfo DepositOf(DraftDeposit deposit, decimal price)
    {
        var amount = deposit.Type == "percent"
            ? Math.Round(price * deposit.Value!.Value / 100, 2, MidpointRounding.AwayFromZero)
            : Math.Min(deposit.Value!.Value, price);
        return new(amount, deposit.PixKeyType!, deposit.PixKey!.Trim(), deposit.PixName!.Trim());
    }

    /// <summary>Os horários tomados no estúdio da transação.</summary>
    private static async Task<List<Busy>> BusyAsync(BookingDbContext db, DateTimeOffset now, CancellationToken ct) =>
        await db.Bookings.AsNoTracking()
            .Where(b => b.Status != BookingStatus.Expired && b.BlockedUntil > now)
            .Select(b => new Busy(b.StartsAt, b.BlockedUntil))
            .ToListAsync(ct);

    /// <summary>Nulo se a chave é nova; senão, se o pedido repetido é o mesmo da primeira vez.</summary>
    private static async Task<bool?> RepeatedAsync(BookingDbContext db, Guid tenantId, string key, string what,
        byte[] content, Guid bookingId, DateTimeOffset now, CancellationToken ct)
    {
        var hash = Convert.ToHexString(SHA256.HashData([.. Encoding.UTF8.GetBytes(what), .. SHA256.HashData(content)]));
        if (await db.TryClaimKeyAsync(tenantId, key, hash, bookingId, now, ct))
            return null;
        var first = await db.IdempotencyKeys.AsNoTracking().SingleAsync(k => k.Key == key, ct);
        return first.RequestHash == hash;
    }

    private static async Task<(byte[] Content, string ContentType)?> ReadProofAsync(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length is 0 or > ProofEndpoints.MaxBytes)
            return null;
        using var content = new MemoryStream();
        await file.CopyToAsync(content, ct);
        var bytes = content.ToArray();
        // O tipo vem do conteúdo, não do nome nem do que o navegador declarou.
        return ProofEndpoints.TypeOf(bytes) is { } type ? (bytes, type) : null;
    }

    private static async Task AttachAsync(Data.Booking booking, (byte[] Content, string ContentType) proof,
        ProofStorage storage, DateTimeOffset now, CancellationToken ct)
    {
        // Nome aleatório: o do cliente não é usado. Se o banco falhar depois, sobra um arquivo sem reserva.
        var key = $"{booking.TenantId}/{booking.Id}/{Guid.NewGuid():N}";
        using var content = new MemoryStream(proof.Content);
        await storage.SaveAsync(key, content, proof.ContentType, ct);

        booking.ProofKey = key;
        booking.ProofContentType = proof.ContentType;
        booking.ProofAttempts++;
        booking.ProofSubmittedAt = now;
        booking.RemindersSent = 0;
    }

    private static ValueTask PublishSubmittedAsync(IDbContextOutbox<BookingDbContext> outbox, Data.Booking booking,
        DateTimeOffset now) =>
        outbox.PublishAsync(
            new ProofSubmitted(Guid.CreateVersion7(), now, booking.TenantId, booking.Id, booking.ProofAttempts),
            new DeliveryOptions { PartitionKey = booking.Id.ToString() });

    private static bool IsTakenSlot(Exception? e)
    {
        // Sob disputa, o PostgreSQL pode acusar deadlock em vez de violação: quem perde é este pedido.
        for (; e is not null; e = e.InnerException)
            if (e is Npgsql.PostgresException
                { SqlState: Npgsql.PostgresErrorCodes.ExclusionViolation or Npgsql.PostgresErrorCodes.DeadlockDetected })
                return true;
        return false;
    }

    private static IResult Conflict(string message) => Results.Problem(message, statusCode: StatusCodes.Status409Conflict);

    private static IResult SlotTaken() => Conflict("Esse horário não está mais disponível. Escolha outro.");

    private static IResult NoAgenda() => Conflict("O estúdio não está marcando horários pelo site agora.");

    private static IResult ReusedKey() => Results.Problem("Esta Idempotency-Key já foi usada com outros dados.",
        statusCode: StatusCodes.Status422UnprocessableEntity);

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static IResult InvalidFile() => Invalid("file", "Envie uma imagem (JPEG ou PNG) ou um PDF de até 5 MB.");
}
