using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Events;
using Nankora.Booking.Proofs;
using Nankora.Booking.Studio;
using Wolverine;
using Wolverine.EntityFrameworkCore;

namespace Nankora.Booking.Orders;

/// <summary>
/// Pedido de orçamento (ADR 0024): o cliente, na própria conta, manda a ideia e as referências; o tatuador
/// aprova o preço dentro da faixa mostrada, pergunta ou recusa. Nada do que é escrito vai para log.
/// </summary>
public static class OrderEndpoints
{
    /// <summary>Qualquer conta com o e-mail confirmado. Cada rota confere se o pedido é dela.</summary>
    public const string ClientPolicy = "client";
    public const int MaxPhotos = 3;
    public const int MaxPhotoBytes = 5 * 1024 * 1024;
    /// <summary>Pedidos sem resposta final por cliente em um estúdio.</summary>
    public const int MaxOpen = 5;
    private const int MaxQuestions = 10;
    private const int MaxRequestBytes = MaxPhotos * MaxPhotoBytes + 64 * 1024;

    public static void MapOrderEndpoints(this IEndpointRouteBuilder app)
    {
        var client = app.MapGroup("/v1/orders").RequireAuthorization(ClientPolicy);
        client.MapPost("/{slug}", CreateAsync).WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes));
        client.MapGet("", MineAsync);
        client.MapGet("/{orderId:guid}", MyOrderAsync);
        client.MapPost("/{orderId:guid}/reply", ReplyAsync).WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes));
        client.MapGet("/{orderId:guid}/photos/{index:int}", MyPhotoAsync);

        var studio = app.MapGroup("/v1/studio/orders").RequireAuthorization(BookingEndpoints.TattooerPolicy);
        studio.MapGet("", ListAsync);
        studio.MapGet("/{orderId:guid}", StudioOrderAsync);
        studio.MapGet("/{orderId:guid}/photos/{index:int}", StudioPhotoAsync);
        studio.MapPost("/{orderId:guid}/approve", ApproveAsync);
        studio.MapPost("/{orderId:guid}/ask", (Guid orderId, TextRequest request, ClaimsPrincipal user,
                IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock, CancellationToken ct) =>
            !IsText(request.Text, 500)
                ? Task.FromResult(Invalid("text", "Escreva a pergunta, com até 500 caracteres."))
                : DecideAsync(orderId, user, outbox, clock, OrderChanged.InfoRequested, order =>
                {
                    if (order.Messages.Count(m => m.From == "studio") >= MaxQuestions)
                        return Conflict("Este pedido já teve perguntas demais. Aprove ou recuse.");
                    order.Messages = [.. order.Messages, new("studio", request.Text!.Trim(), clock.GetUtcNow())];
                    order.Status = OrderStatus.InfoRequested;
                    return null;
                }, ct));
        studio.MapPost("/{orderId:guid}/reject", (Guid orderId, TextRequest request, ClaimsPrincipal user,
                IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock, CancellationToken ct) =>
            !IsText(request.Text, 500)
                ? Task.FromResult(Invalid("text", "Escreva o motivo, com até 500 caracteres."))
                : DecideAsync(orderId, user, outbox, clock, OrderChanged.Rejected, order =>
                {
                    order.Note = request.Text!.Trim();
                    order.Status = OrderStatus.Rejected;
                    return null;
                }, ct));

        // Só para outros serviços. O gateway não encaminha /internal (ADR 0014).
        app.MapGet("/internal/v1/orders/{orderId:guid}/contact", ContactAsync)
            .RequireAuthorization(BookingEndpoints.InternalPolicy);
    }

    private static async Task<IResult> CreateAsync(
        string slug, HttpRequest http, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        ClaimsPrincipal user, IDbContextOutbox<BookingDbContext> outbox, ProofStorage storage, TimeProvider clock,
        CancellationToken ct)
    {
        if (idempotencyKey is { Length: 0 or > 100 })
            return Invalid("Idempotency-Key", "A chave pode ter de 1 a 100 caracteres.");
        if (await ReadFormAsync(http, ct) is not { } form || Parse(form["data"]) is not { } data)
            return Invalid("data", "Envie o pedido no formato esperado.");

        var userId = user.FindFirstValue("sub")!;
        var email = user.FindFirstValue("email")!;
        var errors = Validate(data);
        var (photos, photoError) = await ReadPhotosAsync(form.Files, MaxPhotos, ct);
        if (photoError is not null)
            errors["photos"] = [photoError];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var db = outbox.DbContext;
        var tenant = await db.Tenants.AsNoTracking().Online().SingleOrDefaultAsync(t => t.Slug == slug, ct);
        if (tenant is null)
            return Results.NotFound();

        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(now, tenant.TimeZone).DateTime);
        var minimumAge = tenant.MinimumAge ?? 18;
        if (data.BirthDate!.Value.AddYears(minimumAge) > today)
            return Invalid("birthDate", $"Este estúdio atende a partir de {minimumAge} anos.");

        var legalName = data.ClientName!.Trim();
        var socialName = string.IsNullOrWhiteSpace(data.SocialName) ? null : data.SocialName.Trim();
        await using var transaction = await db.BeginTenantTransactionAsync(tenant.Id, ct);
        var table = await db.PriceTables.AsNoTracking().SingleOrDefaultAsync(ct);
        if (table is null || !table.BodyPartMultipliers.ContainsKey(data.BodyPart!))
            return Invalid("bodyPart", "Este tatuador não atende essa parte do corpo.");
        var quote = QuoteCalculator.Calculate(table,
            new QuoteInput(data.WidthCm, data.HeightCm, data.BodyPart!, data.Color, data.Shading));

        var order = new Order
        {
            Id = Guid.CreateVersion7(), TenantId = tenant.Id, UserId = userId,
            ClientName = socialName ?? legalName, LegalName = socialName is null || socialName == legalName ? null : legalName,
            Phone = data.Phone!.Trim(), BirthDate = data.BirthDate, ClientEmail = email, Idea = data.Idea!.Trim(),
            BodyPart = data.BodyPart!, WidthCm = data.WidthCm, HeightCm = data.HeightCm, Color = data.Color,
            Shading = data.Shading, MinPrice = quote.MinPrice, MaxPrice = quote.MaxPrice,
            EstimatedMinutes = quote.EstimatedMinutes, Status = OrderStatus.Sent, CreatedAt = now, UpdatedAt = now
        };

        // Um pedido de cada vez por cliente: sem a trava, envios simultâneos passariam do limite.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({userId}, 0))", ct);
        if (idempotencyKey is not null)
        {
            var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new object[] { userId, data, photos.Select(p => Convert.ToHexString(SHA256.HashData(p.Content))) })));
            if (!await db.TryClaimKeyAsync(tenant.Id, idempotencyKey, hash, order.Id, now, ct))
            {
                var first = await db.IdempotencyKeys.AsNoTracking().SingleAsync(k => k.Key == idempotencyKey, ct);
                if (first.RequestHash != hash)
                    return Results.Problem("Esta Idempotency-Key já foi usada com outros dados.",
                        statusCode: StatusCodes.Status422UnprocessableEntity);
                var original = await db.Orders.AsNoTracking().SingleAsync(o => o.Id == first.BookingId, ct);
                return Results.Created($"/v1/orders/{original.Id}", View(original, tenant, forClient: true));
            }
        }
        if (await db.Orders.CountAsync(o => o.UserId == userId
                && (o.Status == OrderStatus.Sent || o.Status == OrderStatus.InfoRequested), ct) >= MaxOpen)
            return Conflict("Você já tem pedidos esperando resposta neste estúdio.");

        order.Photos = await SaveAsync(storage, tenant.Id, order.Id, photos, ct);
        db.Orders.Add(order);
        db.ClientOrders.Add(new ClientOrder { UserId = userId, OrderId = order.Id, TenantId = tenant.Id });
        await PublishAsync(outbox, order, OrderChanged.Submitted, now);
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return Results.Created($"/v1/orders/{order.Id}", View(order, tenant, forClient: true));
    }

    private static async Task<IResult> ReplyAsync(Guid orderId, HttpRequest http, ClaimsPrincipal user,
        IDbContextOutbox<BookingDbContext> outbox, ProofStorage storage, TimeProvider clock, CancellationToken ct)
    {
        if (await ReadFormAsync(http, ct) is not { } form || !IsText(form["text"], 500))
            return Invalid("text", "Escreva a resposta, com até 500 caracteres.");
        var db = outbox.DbContext;
        if (await OwnedAsync(db, user, orderId, ct) is not { } tenantId)
            return Results.NotFound();

        var (photos, photoError) = await ReadPhotosAsync(form.Files, MaxPhotos, ct);
        if (photoError is not null)
            return Invalid("photos", photoError);

        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var order = await LockAsync(db, orderId, ct);
        if (order is null)
            return Results.NotFound();
        if (order.Status != OrderStatus.InfoRequested)
            return Conflict("Este pedido não está esperando resposta.");
        if (order.Photos.Count + photos.Count > MaxPhotos)
            return Invalid("photos", $"O pedido aceita até {MaxPhotos} fotos no total.");

        order.Photos = [.. order.Photos, .. await SaveAsync(storage, tenantId, orderId, photos, ct)];
        order.Messages = [.. order.Messages, new("client", form["text"].ToString().Trim(), now)];
        order.Status = OrderStatus.Sent;
        order.UpdatedAt = now;
        await PublishAsync(outbox, order, OrderChanged.Answered, now);
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        return Results.Ok(View(order, tenant, forClient: true));
    }

    private static async Task<IResult> ApproveAsync(Guid orderId, Approval approval, ClaimsPrincipal user,
        IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock, CancellationToken ct)
    {
        if (approval.Minutes is < 30 or > 720 || approval.Minutes % 30 != 0)
            return Invalid("minutes", "A duração vai de 30 minutos a 12 horas, de meia em meia hora.");
        if (approval.Sessions is < 1 or > OrderStatus.MaxSessions)
            return Invalid("sessions", $"O pedido pode ter de 1 a {OrderStatus.MaxSessions} sessões.");
        if (!string.IsNullOrWhiteSpace(approval.Message) && !IsText(approval.Message, 500))
            return Invalid("message", "O recado pode ter até 500 caracteres.");

        return await DecideAsync(orderId, user, outbox, clock, OrderChanged.Approved, order =>
        {
            // O cliente pediu vendo a faixa: o valor combinado não sai dela.
            if (approval.Price < order.MinPrice || approval.Price > order.MaxPrice
                || decimal.Round(approval.Price, 2) != approval.Price)
                return Invalid("price", FormattableString.Invariant(
                    $"O valor fica entre {order.MinPrice} e {order.MaxPrice}, a faixa que o cliente viu."));
            order.Price = approval.Price;
            order.Minutes = approval.Minutes;
            order.Sessions = approval.Sessions ?? 1;
            order.Note = string.IsNullOrWhiteSpace(approval.Message) ? null : approval.Message.Trim();
            order.Status = OrderStatus.Approved;
            return null;
        }, ct);
    }

    /// <summary>Resposta do tatuador. Só vale para pedido que espera por ele ou pelo cliente.</summary>
    private static async Task<IResult> DecideAsync(Guid orderId, ClaimsPrincipal user,
        IDbContextOutbox<BookingDbContext> outbox, TimeProvider clock, string change, Func<Order, IResult?> apply,
        CancellationToken ct)
    {
        var db = outbox.DbContext;
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        // O RLS já esconde o pedido de outro estúdio. A trava faz duas respostas decidirem uma de cada vez.
        var order = await LockAsync(db, orderId, ct);
        if (order is null)
            return Results.NotFound();
        // Recusar vale também enquanto se espera o cliente; aprovar e perguntar, não.
        if (order.Status != OrderStatus.Sent
            && !(change == OrderChanged.Rejected && order.Status == OrderStatus.InfoRequested))
            return Conflict("Este pedido já mudou de situação.");
        if (apply(order) is { } refused)
            return refused;

        order.UpdatedAt = clock.GetUtcNow();
        await PublishAsync(outbox, order, change, order.UpdatedAt);
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        return Results.Ok(View(order, tenant));
    }

    private static async Task<IResult> MineAsync(ClaimsPrincipal user, BookingDbContext db, CancellationToken ct)
    {
        var userId = user.FindFirstValue("sub")!;
        var mine = await db.ClientOrders.AsNoTracking().Where(o => o.UserId == userId)
            .OrderByDescending(o => o.OrderId).Take(100).ToListAsync(ct);
        var orders = new List<OrderView>();
        // Um estúdio por transação: o Row-Level Security continua valendo para o cliente (ADR 0003).
        foreach (var studio in mine.GroupBy(o => o.TenantId))
        {
            await using var transaction = await db.BeginTenantTransactionAsync(studio.Key, ct);
            var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == studio.Key, ct);
            var ids = studio.Select(o => o.OrderId).ToList();
            var found = await db.Orders.AsNoTracking().Where(o => ids.Contains(o.Id) && o.UserId == userId).ToListAsync(ct);
            var bookings = (await db.Bookings.AsNoTracking()
                    .Where(b => b.OrderId != null && ids.Contains(b.OrderId.Value))
                    .ToListAsync(ct))
                .ToLookup(b => b.OrderId!.Value);
            orders.AddRange(found.Select(o => View(o, tenant, [.. bookings[o.Id]], forClient: true)));
        }
        return Results.Ok(orders.OrderByDescending(o => o.UpdatedAt));
    }

    private static async Task<IResult> MyOrderAsync(Guid orderId, ClaimsPrincipal user, BookingDbContext db,
        CancellationToken ct) =>
        await OwnedAsync(db, user, orderId, ct) is { } tenantId
            ? await OneAsync(db, tenantId, orderId, forClient: true, ct)
            : Results.NotFound();

    private static async Task<IResult> StudioOrderAsync(Guid orderId, ClaimsPrincipal user, BookingDbContext db,
        CancellationToken ct) =>
        await db.StudioOfAsync(user, ct) is { } tenantId
            ? await OneAsync(db, tenantId, orderId, forClient: false, ct)
            : Results.Forbid();

    private static async Task<IResult> OneAsync(BookingDbContext db, Guid tenantId, Guid orderId, bool forClient,
        CancellationToken ct)
    {
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
            return Results.NotFound();
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        return Results.Ok(await FullViewAsync(db, order, tenant, ct, forClient));
    }

    private static async Task<IResult> ListAsync(int? page, string? status, ClaimsPrincipal user, BookingDbContext db,
        CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var number = Math.Clamp(page ?? 1, 1, 100_000);
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        var counts = await db.Orders.GroupBy(o => o.Status).ToDictionaryAsync(g => g.Key, g => g.Count(), ct);
        // Uma ou várias situações, separadas por vírgula.
        var statuses = status?.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var orders = await db.Orders.AsNoTracking()
            .Where(o => statuses == null || statuses.Contains(o.Status))
            .OrderByDescending(o => o.UpdatedAt).ThenByDescending(o => o.Id)
            .Skip((number - 1) * BookingEndpoints.PageSize).Take(BookingEndpoints.PageSize + 1)
            .ToListAsync(ct);
        var ids = orders.Select(o => o.Id).ToList();
        var bookings = (await db.Bookings.AsNoTracking()
                .Where(b => b.OrderId != null && ids.Contains(b.OrderId.Value))
                .ToListAsync(ct))
            .ToLookup(b => b.OrderId!.Value);
        return Results.Ok(new OrderPage(
            orders.Take(BookingEndpoints.PageSize).Select(o => View(o, tenant, [.. bookings[o.Id]])).ToList(),
            number, orders.Count > BookingEndpoints.PageSize, counts));
    }

    private static async Task<IResult> MyPhotoAsync(Guid orderId, int index, ClaimsPrincipal user, BookingDbContext db,
        ProofStorage storage, HttpContext http, CancellationToken ct) =>
        await OwnedAsync(db, user, orderId, ct) is { } tenantId
            ? await PhotoAsync(db, tenantId, orderId, index, storage, http, ct)
            : Results.NotFound();

    private static async Task<IResult> StudioPhotoAsync(Guid orderId, int index, ClaimsPrincipal user, BookingDbContext db,
        ProofStorage storage, HttpContext http, CancellationToken ct) =>
        await db.StudioOfAsync(user, ct) is { } tenantId
            ? await PhotoAsync(db, tenantId, orderId, index, storage, http, ct)
            : Results.Forbid();

    private static async Task<IResult> PhotoAsync(BookingDbContext db, Guid tenantId, Guid orderId, int index,
        ProofStorage storage, HttpContext http, CancellationToken ct)
    {
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null || index < 0 || index >= order.Photos.Count)
            return Results.NotFound();

        var photo = order.Photos[index];
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.CacheControl = "private, no-store";
        return Results.Stream(await storage.OpenAsync(photo.Key, ct), photo.ContentType);
    }

    private static async Task<IResult> ContactAsync(Guid orderId, Guid tenantId, BookingDbContext db,
        IConfiguration configuration, CancellationToken ct)
    {
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
            return Results.NotFound();
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        var web = configuration["Web:BaseUrl"];
        return Results.Ok(new OrderContact(order.ClientName, order.ClientEmail, tenant.DisplayName, tenant.Email,
            $"{web}/meus-pedidos/{order.Id}", $"{web}/painel/orcamentos/{order.Id}", order.Price,
            Studio.EmailChoices.Of(tenant.EmailChoices).Muted()));
    }

    /// <summary>O estúdio do pedido, só se ele for de quem está logado.</summary>
    internal static async Task<Guid?> OwnedAsync(BookingDbContext db, ClaimsPrincipal user, Guid orderId, CancellationToken ct)
    {
        var userId = user.FindFirstValue("sub")!;
        return await db.ClientOrders.Where(o => o.UserId == userId && o.OrderId == orderId)
            .Select(o => (Guid?)o.TenantId).SingleOrDefaultAsync(ct);
    }

    internal static Task<Order?> LockAsync(BookingDbContext db, Guid orderId, CancellationToken ct) =>
        db.Orders.FromSql($"SELECT * FROM orders WHERE id = {orderId} FOR UPDATE").SingleOrDefaultAsync(ct);

    private static ValueTask PublishAsync(IDbContextOutbox<BookingDbContext> outbox, Order order, string change,
        DateTimeOffset now) =>
        outbox.PublishAsync(new OrderChanged(Guid.CreateVersion7(), now, order.TenantId, order.Id, change),
            new DeliveryOptions { PartitionKey = order.Id.ToString() });

    /// <summary>
    /// O pedido com as sessões. Depois de gravar, a transação já fechou: abre outra, ou o
    /// Row-Level Security esconderia tudo.
    /// </summary>
    internal static async Task<OrderView> FullViewAsync(BookingDbContext db, Order order, Tenant tenant, CancellationToken ct,
        bool forClient = false)
    {
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.BeginTenantTransactionAsync(order.TenantId, ct)
            : null;
        return View(order, tenant, await db.Bookings.AsNoTracking().Where(b => b.OrderId == order.Id).ToListAsync(ct),
            forClient);
    }

    internal static OrderView View(Order o, Tenant tenant, IReadOnlyList<Data.Booking>? bookings = null, bool forClient = false)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(tenant.TimeZone);
        DateTimeOffset Local(DateTimeOffset moment) => TimeZoneInfo.ConvertTime(moment, zone);
        return new(o.Id, tenant.Slug, tenant.DisplayName, o.ClientName, o.ClientEmail, o.Idea, o.BodyPart, o.WidthCm,
            o.HeightCm, o.Color, o.Shading, o.MinPrice, o.MaxPrice, o.EstimatedMinutes, o.Status, o.Price, o.Minutes,
            o.Note, o.Photos.Count, o.Messages, o.CreatedAt, o.UpdatedAt,
            // O prazo para marcar conta de quando o pedido ficou aprovado, ou voltou a ficar.
            o.Status == OrderStatus.Approved ? Local(o.UpdatedAt + OrderStatus.BookingWindow) : null,
            Sessions.Current(bookings) is { } current ? Booked(current) : null, o.Sessions,
            [.. (bookings ?? []).Where(b => b.Status != BookingStatus.Expired).OrderBy(b => b.StartsAt).Select(Booked)],
            // O prazo do comprovante passou e nada foi marcado depois: o cliente precisa saber por que voltou.
            o.Status == OrderStatus.Approved && bookings?.MaxBy(b => b.CreatedAt)?.Status == BookingStatus.Expired,
            o.Phone, o.BirthDate,
            // O estúdio só vê o nome civil para conferir o comprovante (ADR 0029).
            forClient || bookings?.Any(b => b.Status == BookingStatus.Reviewing) == true ? o.LegalName : null);

        OrderBooking Booked(Data.Booking b) => new(b.Id, b.Status, Local(b.StartsAt), Local(b.EndsAt), b.Deposit,
            Local(b.ProofDeadline), b.RejectionNote, b.SessionNumber,
            b.ProposedStartsAt is { } from ? Local(from) : null, b.ProposedEndsAt is { } to ? Local(to) : null);
    }

    internal static async Task<IFormCollection?> ReadFormAsync(HttpRequest http, CancellationToken ct)
    {
        if (!http.HasFormContentType)
            return null;
        try
        {
            return await http.ReadFormAsync(ct);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static OrderData? Parse(string? json)
    {
        try
        {
            return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<OrderData>(json, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Dictionary<string, string[]> Validate(OrderData data)
    {
        var errors = new Dictionary<string, string[]>();
        // O nome entra no corpo do e-mail: uma linha só.
        if (!IsText(data.ClientName, 120) || data.ClientName!.Trim().Any(char.IsControl))
            errors["clientName"] = ["Informe o seu nome, com até 120 caracteres."];
        if (!string.IsNullOrWhiteSpace(data.SocialName)
            && (data.SocialName.Length > 120 || data.SocialName.Trim().Any(char.IsControl)))
            errors["socialName"] = ["O nome social pode ter até 120 caracteres."];
        var phone = data.Phone?.Trim();
        if (phone is null || phone.Length > 20 || phone.Count(char.IsAsciiDigit) is < 10 or > 13
            || !phone.All(c => char.IsAsciiDigit(c) || c is ' ' or '-' or '(' or ')' or '+'))
            errors["phone"] = ["Informe o número com DDD."];
        if (data.BirthDate is not { Year: >= 1900 })
            errors["birthDate"] = ["Informe a data de nascimento."];
        if (!IsText(data.Idea, 1000))
            errors["idea"] = ["Conte a ideia, com até 1000 caracteres."];
        if (data.BodyPart is null || !QuoteCalculator.BodyParts.Contains(data.BodyPart))
            errors["bodyPart"] = ["Escolha a parte do corpo."];
        if (data.WidthCm is < 1 or > 100 || decimal.Round(data.WidthCm, 1) != data.WidthCm)
            errors["widthCm"] = ["Informe a largura, de 1 a 100 cm."];
        if (data.HeightCm is < 1 or > 100 || decimal.Round(data.HeightCm, 1) != data.HeightCm)
            errors["heightCm"] = ["Informe a altura, de 1 a 100 cm."];
        return errors;
    }

    private static bool IsText(string? text, int max) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= max
        && !text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'));

    private static async Task<(List<(byte[] Content, string ContentType)>, string?)> ReadPhotosAsync(
        IFormFileCollection files, int max, CancellationToken ct)
    {
        var photos = new List<(byte[], string)>();
        if (files.Count > max)
            return (photos, $"Envie até {max} fotos.");
        foreach (var file in files)
        {
            if (file.Length is 0 or > MaxPhotoBytes)
                return (photos, "Cada foto pode ter até 5 MB.");
            using var content = new MemoryStream();
            await file.CopyToAsync(content, ct);
            // O tipo vem do conteúdo, não do nome; e o que se guarda já vai sem local e aparelho.
            if (PhotoSanitizer.Clean(content.GetBuffer().AsSpan(0, (int)content.Length)) is not { } photo)
                return (photos, "Envie fotos em JPG ou PNG.");
            photos.Add(photo);
        }
        return (photos, null);
    }

    private static async Task<List<OrderPhoto>> SaveAsync(ProofStorage storage, Guid tenantId, Guid orderId,
        List<(byte[] Content, string ContentType)> photos, CancellationToken ct)
    {
        var saved = new List<OrderPhoto>();
        foreach (var (content, contentType) in photos)
        {
            // Nome aleatório: o do cliente não é usado. Se o banco falhar depois, sobra um arquivo sem pedido.
            var key = $"{tenantId}/pedidos/{orderId}/{Guid.NewGuid():N}";
            using var stream = new MemoryStream(content);
            await storage.SaveAsync(key, stream, contentType, ct);
            saved.Add(new OrderPhoto(key, contentType));
        }
        return saved;
    }

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static IResult Conflict(string message) =>
        Results.Problem(message, statusCode: StatusCodes.Status409Conflict);
}
