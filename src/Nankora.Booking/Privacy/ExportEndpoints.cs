using System.IO.Compression;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Orders;
using Nankora.Booking.Proofs;

namespace Nankora.Booking.Privacy;

/// <summary>Um .zip com um JSON e os arquivos, baixado por quem está logado (ADR 0028).</summary>
public static class ExportEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static void MapExportEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/client/data", ClientAsync).RequireAuthorization(OrderEndpoints.ClientPolicy);
        app.MapGet("/v1/studio/data", StudioAsync).RequireAuthorization(BookingEndpoints.TattooerPolicy);
    }

    private static async Task<IResult> ClientAsync(ClaimsPrincipal user, BookingDbContext db, ProofStorage storage,
        TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        var userId = user.FindFirstValue("sub")!;
        var tenantIds = await db.ClientOrders.Where(c => c.UserId == userId).Select(c => c.TenantId).Distinct().ToListAsync(ct);
        var files = new List<(string Key, string Name)>();
        var orders = new List<object>();
        foreach (var tenantId in tenantIds)
        {
            await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
            var studio = await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId)
                .Select(t => new { t.Slug, t.DisplayName }).SingleAsync(ct);
            var mine = await db.Orders.AsNoTracking().Where(o => o.UserId == userId).OrderBy(o => o.CreatedAt).ToListAsync(ct);
            var bookings = await BookingsAsync(db, mine, ct);
            foreach (var order in mine)
            {
                var sessions = bookings[order.Id].ToList();
                orders.Add(Describe(order, sessions, studio.DisplayName, order.LegalName));
                await CollectAsync(storage, files, order, sessions, proofs: true, ct);
            }
        }
        return await ZipAsync(http, storage, "meus-dados", new { exportedAt = clock.GetUtcNow(), orders }, files, ct);
    }

    private static async Task<IResult> StudioAsync(ClaimsPrincipal user, BookingDbContext db, ProofStorage storage,
        TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        // Sem StudioOfAsync: quem teve o acesso ao piloto suspenso continua podendo levar os próprios dados.
        if (await DeletionEndpoints.StudioOfMemberAsync(db, user, ct) is not { } tenantId)
            return Results.Forbid();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        var settings = await db.StudioSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        var draft = await db.Onboardings.AsNoTracking().SingleOrDefaultAsync(ct);
        var prices = await db.PriceTables.AsNoTracking().SingleOrDefaultAsync(ct);
        var page = await db.StudioPages.AsNoTracking().SingleOrDefaultAsync(ct);
        var showcase = await db.ShowcaseItems.AsNoTracking().OrderBy(i => i.CreatedAt).ToListAsync(ct);
        var blocks = await db.AgendaBlocks.AsNoTracking().OrderBy(b => b.StartsAt).ToListAsync(ct);
        var received = await db.Orders.AsNoTracking().OrderBy(o => o.CreatedAt).ToListAsync(ct);
        var bookings = await BookingsAsync(db, received, ct);
        var fee = await db.StudioFees.AsNoTracking().SingleOrDefaultAsync(ct);
        var feeCharges = await db.StudioFeeCharges.AsNoTracking().OrderBy(c => c.PeriodFrom).ToListAsync(ct);

        var files = new List<(string Key, string Name)>();
        foreach (var key in await storage.ListAsync($"{tenantId}/estudio/", ct))
            files.Add((key, "estudio/foto"));
        files.AddRange(showcase.Select(i => ($"{tenantId}/vitrine/{i.Id}", $"vitrine/{i.Id}")));
        var orders = new List<object>();
        foreach (var order in received)
        {
            var sessions = bookings[order.Id].ToList();
            orders.Add(Describe(order, sessions, tenant.DisplayName, legalName: null));
            // O comprovante mostra o nome civil: de quem usa nome social, ele não vai (ADR 0029).
            await CollectAsync(storage, files, order, sessions, proofs: order.LegalName is null, ct);
        }

        var data = new
        {
            exportedAt = clock.GetUtcNow(),
            studio = new
            {
                tenant.Slug, tenant.DisplayName, tenant.Email, tenant.City, tenant.Bio, tenant.Instagram,
                tenant.MinimumAge, tenant.TimeZone, tenant.PublishedAt, tenant.ChatEnabled,
                emails = Studio.EmailChoices.Of(tenant.EmailChoices)
            },
            settings = Parse(settings?.Data),
            draft = Parse(draft?.Data),
            prices,
            page = new { draft = Parse(page?.Draft), published = Parse(page?.Published) },
            showcase,
            agendaBlocks = blocks,
            studioFee = fee,
            studioFeeCharges = feeCharges,
            orders
        };
        return await ZipAsync(http, storage, "estudio", data, files, ct);
    }

    private static object Describe(Order o, IReadOnlyList<Data.Booking> sessions, string studio, string? legalName) => new
    {
        o.Id, studio, o.ClientName, legalName, o.ClientEmail, o.Phone, o.BirthDate, o.Idea, o.BodyPart, o.WidthCm,
        o.HeightCm, o.Color, o.Shading, o.MinPrice, o.MaxPrice, o.Status, o.Price, o.Minutes, o.Note, o.Messages,
        o.CreatedAt, o.UpdatedAt,
        sessions = sessions.Select(b => new
        {
            b.SessionNumber, b.StartsAt, b.EndsAt, b.Status, b.Deposit, b.ProofSubmittedAt, b.RejectionNote
        })
    };

    private static JsonElement? Parse(string? json) => json is null ? null : JsonSerializer.Deserialize<JsonElement>(json);

    private static async Task<ILookup<Guid, Data.Booking>> BookingsAsync(BookingDbContext db, List<Order> orders,
        CancellationToken ct)
    {
        var ids = orders.Select(o => (Guid?)o.Id).ToList();
        var bookings = await db.Bookings.AsNoTracking().Where(b => ids.Contains(b.OrderId)).OrderBy(b => b.StartsAt)
            .ToListAsync(ct);
        return bookings.ToLookup(b => b.OrderId!.Value);
    }

    private static async Task CollectAsync(ProofStorage storage, List<(string, string)> files, Order order,
        IEnumerable<Data.Booking> sessions, bool proofs, CancellationToken ct)
    {
        for (var i = 0; i < order.Photos.Count; i++)
            files.Add((order.Photos[i].Key, $"pedidos/{order.Id}/foto-{i + 1}{Extension(order.Photos[i].ContentType)}"));
        if (!proofs)
            return;
        foreach (var booking in sessions.Where(b => b.ProofKey is not null))
            files.Add((booking.ProofKey!,
                $"pedidos/{order.Id}/comprovante-sessao-{booking.SessionNumber}-{booking.Id.ToString("N")[^4..]}{Extension(booking.ProofContentType)}"));
    }

    private static string Extension(string? contentType) => contentType switch
    {
        "image/jpeg" => ".jpg",
        "image/png" => ".png",
        "application/pdf" => ".pdf",
        _ => ""
    };

    /// <summary>Montado num arquivo temporário, que some ao fim da resposta.</summary>
    private static async Task<IResult> ZipAsync(HttpContext http, ProofStorage storage, string name, object data,
        List<(string Key, string Name)> files, CancellationToken ct)
    {
        var buffer = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920,
            FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        try
        {
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                await using (var entry = zip.CreateEntry("dados.json").Open())
                    await JsonSerializer.SerializeAsync(entry, data, Json, ct);
                foreach (var (key, path) in files)
                {
                    // O arquivo pode já ter vencido o prazo.
                    if (await storage.FindAsync(key, ct) is not { } found)
                        continue;
                    await using var content = found.Content;
                    var type = path.Contains('.') ? "" : Extension(found.ContentType);
                    await using var entry = zip.CreateEntry(path + type).Open();
                    await content.CopyToAsync(entry, ct);
                }
            }
        }
        catch
        {
            await buffer.DisposeAsync();
            throw;
        }
        buffer.Position = 0;
        http.Response.Headers.CacheControl = "no-store";
        return Results.Stream(buffer, "application/zip", $"nankora-{name}.zip");
    }
}
