using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Orders;
using Nankora.Booking.Proofs;

namespace Nankora.Booking.Studio;

/// <summary>Um flash ou uma foto da galeria. Nome, preço, tamanho e situação são só dos flashes.</summary>
public record ShowcaseView(Guid Id, string Kind, string? Name, decimal? Price, decimal? SizeCm, string? Status);

public record Showcase(IReadOnlyList<ShowcaseView> Flashes, IReadOnlyList<ShowcaseView> Gallery);

public class ShowcaseForm
{
    public IFormFile? Photo { get; set; }
    public string? Kind { get; set; }
    public string? Name { get; set; }
    public string? Price { get; set; }
    public string? SizeCm { get; set; }
    public string? Status { get; set; }
    /// <summary>Só na galeria: a pessoa tatuada autorizou o uso da foto.</summary>
    public bool Authorized { get; set; }
}

/// <summary>Flashes e galeria que o estúdio mostra na página. As fotos saem sem local e aparelho.</summary>
public static class ShowcaseEndpoints
{
    public const string Flash = "flash";
    public const string Gallery = "gallery";
    private const int MaxPhotoBytes = 5 * 1024 * 1024;
    private const int MaxFlashes = 60;
    private const int MaxGallery = 30;
    /// <summary>A declaração que a tela pede; o que foi aceito fica gravado com a foto.</summary>
    public const string AuthorizationText = "A pessoa tatuada autorizou o uso destas fotos.";
    private static readonly string[] Statuses = ["Disponivel", "Reservado", "Vendido"];

    public static void MapShowcaseEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/public/{slug}/showcase", PublicListAsync).AllowAnonymous();
        app.MapGet("/v1/public/{slug}/showcase/{id:guid}/photo", PublicPhotoAsync).AllowAnonymous();

        var studio = app.MapGroup("/v1/studio/showcase").RequireAuthorization(BookingEndpoints.TattooerPolicy);
        studio.MapGet("", ListAsync);
        // Sem antiforgery do ASP.NET: o gateway já exige o cabeçalho X-CSRF em quem tem sessão.
        studio.MapPost("", AddAsync).DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(MaxPhotoBytes + 64 * 1024));
        studio.MapPut("/{id:guid}", ChangeAsync).DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(MaxPhotoBytes + 64 * 1024));
        studio.MapDelete("/{id:guid}", RemoveAsync);
        studio.MapGet("/{id:guid}/photo", PhotoAsync);
    }

    private static string Key(Guid tenantId, Guid id) => $"{tenantId}/vitrine/{id}";

    private static async Task<IResult> ListAsync(ClaimsPrincipal user, BookingDbContext db, CancellationToken ct) =>
        await db.StudioOfAsync(user, ct) is { } tenantId ? Results.Ok(await OfAsync(db, tenantId, ct)) : Results.Forbid();

    private static async Task<IResult> PublicListAsync(string slug, BookingDbContext db, CancellationToken ct) =>
        await PublishedAsync(db, slug, ct) is { } tenantId
            ? Results.Ok(await OfAsync(db, tenantId, ct))
            : Results.NotFound();

    private static async Task<IResult> PublicPhotoAsync(string slug, Guid id, BookingDbContext db, ProofStorage storage,
        HttpContext http, CancellationToken ct) =>
        await PublishedAsync(db, slug, ct) is { } tenantId
            ? await SendAsync(db, storage, http, tenantId, id, "public, max-age=3600", ct)
            : Results.NotFound();

    private static async Task<IResult> PhotoAsync(Guid id, ClaimsPrincipal user, BookingDbContext db, ProofStorage storage,
        HttpContext http, CancellationToken ct) =>
        await db.StudioOfAsync(user, ct) is { } tenantId
            ? await SendAsync(db, storage, http, tenantId, id, "private, max-age=3600", ct)
            : Results.Forbid();

    private static async Task<IResult> AddAsync([FromForm] ShowcaseForm form, ClaimsPrincipal user, BookingDbContext db,
        ProofStorage storage, TimeProvider clock, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        var errors = new Dictionary<string, string[]>();
        if (form.Kind is not (Flash or Gallery))
            errors["kind"] = ["Escolha flash ou galeria."];
        var item = new ShowcaseItem
        {
            Id = Guid.CreateVersion7(), TenantId = tenantId, Kind = form.Kind ?? "", ContentType = "",
            CreatedAt = clock.GetUtcNow()
        };
        if (item.Kind == Gallery && !form.Authorized)
            errors["authorized"] = ["Confirme que a pessoa tatuada autorizou o uso da foto."];
        Fill(item, form, errors);
        var photo = await PhotoOfAsync(form.Photo, errors, ct);
        if (photo is null && !errors.ContainsKey("photo"))
            errors["photo"] = ["Escolha uma imagem."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);
        item.ContentType = photo!.Value.ContentType;
        if (item.Kind == Gallery)
        {
            item.AuthorizedAt = item.CreatedAt;
            item.Authorization = AuthorizationText;
        }

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        // Dois envios ao mesmo tempo não passam do limite.
        await Sessions.LockAgendaAsync(db, tenantId, ct);
        var max = item.Kind == Flash ? MaxFlashes : MaxGallery;
        if (await db.ShowcaseItems.CountAsync(i => i.Kind == item.Kind, ct) >= max)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["photo"] = [$"O limite é de {max}."] });

        using (var stream = new MemoryStream(photo.Value.Content))
            await storage.SaveAsync(Key(tenantId, item.Id), stream, item.ContentType, ct);
        db.ShowcaseItems.Add(item);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(View(item));
    }

    private static async Task<IResult> ChangeAsync(Guid id, [FromForm] ShowcaseForm form, ClaimsPrincipal user,
        BookingDbContext db, ProofStorage storage, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var item = await db.ShowcaseItems.SingleOrDefaultAsync(i => i.Id == id && i.Kind == Flash, ct);
        if (item is null)
            return Results.NotFound();
        var errors = new Dictionary<string, string[]>();
        Fill(item, form, errors);
        var photo = await PhotoOfAsync(form.Photo, errors, ct);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);
        if (photo is { } clean)
        {
            item.ContentType = clean.ContentType;
            using var stream = new MemoryStream(clean.Content);
            await storage.SaveAsync(Key(tenantId, id), stream, clean.ContentType, ct);
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(View(item));
    }

    private static async Task<IResult> RemoveAsync(Guid id, ClaimsPrincipal user, BookingDbContext db, ProofStorage storage,
        CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        if (await db.ShowcaseItems.Where(i => i.Id == id).ExecuteDeleteAsync(ct) == 0)
            return Results.NotFound();
        await transaction.CommitAsync(ct);
        await storage.DeleteAsync(Key(tenantId, id), ct);
        return Results.NoContent();
    }

    private static async Task<Guid?> PublishedAsync(BookingDbContext db, string slug, CancellationToken ct) =>
        await db.Tenants.AsNoTracking().Online().Where(t => t.Slug == slug).Select(t => (Guid?)t.Id).SingleOrDefaultAsync(ct);

    private static async Task<Showcase> OfAsync(BookingDbContext db, Guid tenantId, CancellationToken ct)
    {
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var items = await db.ShowcaseItems.AsNoTracking().OrderByDescending(i => i.CreatedAt).ToListAsync(ct);
        return new Showcase([.. items.Where(i => i.Kind == Flash).Select(View)],
            [.. items.Where(i => i.Kind == Gallery).Select(View)]);
    }

    private static async Task<IResult> SendAsync(BookingDbContext db, ProofStorage storage, HttpContext http, Guid tenantId,
        Guid id, string cache, CancellationToken ct)
    {
        await using (await db.BeginTenantTransactionAsync(tenantId, ct))
            if (!await db.ShowcaseItems.AnyAsync(i => i.Id == id, ct))
                return Results.NotFound();
        if (await storage.FindAsync(Key(tenantId, id), ct) is not { } photo)
            return Results.NotFound();
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.CacheControl = cache;
        return Results.Stream(photo.Content, photo.ContentType);
    }

    private static ShowcaseView View(ShowcaseItem i) => new(i.Id, i.Kind, i.Name, i.Price, i.SizeCm, i.Status);

    private static void Fill(ShowcaseItem item, ShowcaseForm form, Dictionary<string, string[]> errors)
    {
        if (item.Kind != Flash)
            return;
        var name = form.Name?.Trim();
        if (name is not { Length: > 0 and <= 60 } || name.Any(char.IsControl))
            errors["name"] = ["Dê um nome com até 60 caracteres."];
        item.Name = name;
        item.Price = Number(form.Price, 100_000);
        if (item.Price is null)
            errors["price"] = ["Informe o preço."];
        item.SizeCm = Number(form.SizeCm, 200);
        if (item.SizeCm is null)
            errors["sizeCm"] = ["Informe o tamanho em centímetros."];
        item.Status = form.Status ?? Statuses[0];
        if (!Statuses.Contains(item.Status))
            errors["status"] = ["Escolha a situação."];
    }

    private static decimal? Number(string? text, decimal max) =>
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            && value > 0 && value <= max ? Math.Round(value, 2) : null;

    private static async Task<(byte[] Content, string ContentType)?> PhotoOfAsync(IFormFile? file,
        Dictionary<string, string[]> errors, CancellationToken ct)
    {
        if (file is null)
            return null;
        if (file.Length is 0 or > MaxPhotoBytes)
        {
            errors["photo"] = ["A imagem pode ter até 5 MB."];
            return null;
        }
        using var content = new MemoryStream();
        await file.CopyToAsync(content, ct);
        // O tipo vem do conteúdo; local e aparelho saem antes de guardar.
        var clean = PhotoSanitizer.Clean(content.GetBuffer().AsSpan(0, (int)content.Length));
        if (clean is null)
            errors["photo"] = ["Envie uma imagem em JPG ou PNG."];
        return clean;
    }
}
