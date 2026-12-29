using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Orders;

namespace Nankora.Booking.Studio;

public record PageSection(string Id, bool Visible);

public record PageColors(string Background, string Text, string Accent);

/// <summary>Como a página pública é montada: quais seções, em que ordem, capa, fonte e cores.</summary>
public record PageConfig(IReadOnlyList<PageSection> Sections, string Cover, string Font, PageColors Colors);

/// <summary>`Published` é o que está no ar; sem publicação, a página usa o padrão.</summary>
public record PageState(PageConfig Draft, PageConfig Published, DateTimeOffset? PublishedAt, DateTimeOffset? SavedAt);

/// <summary>Minha página: o tatuador mexe no rascunho e só o que publica aparece para o público.</summary>
public static partial class PageEndpoints
{
    private static readonly string[] SectionIds = ["capa", "sobre", "flashes", "galeria", "perguntas", "politicas", "contato"];
    private static readonly string[] Covers = ["texto", "foto", "dividida"];
    private static readonly string[] Fonts = ["gotica", "classica", "limpa"];

    public static readonly PageConfig Default = new([.. SectionIds.Select(id => new PageSection(id, true))],
        "texto", "gotica", new PageColors("#0b0a0a", "#e8e1d3", "#e10600"));

    [GeneratedRegex("^#[0-9a-f]{6}$", RegexOptions.IgnoreCase)]
    private static partial Regex Color();

    public static void MapPageEndpoints(this IEndpointRouteBuilder app)
    {
        var studio = app.MapGroup("/v1/studio/page").RequireAuthorization(BookingEndpoints.TattooerPolicy);
        studio.MapGet("", GetAsync);
        studio.MapPut("", PutAsync);
        studio.MapPost("/publish", PublishAsync);
    }

    /// <summary>Exige a transação do estúdio.</summary>
    public static async Task<PageConfig> PublishedOfAsync(BookingDbContext db, CancellationToken ct) =>
        Read(await db.StudioPages.AsNoTracking().Select(p => p.Published).SingleOrDefaultAsync(ct)) ?? Default;

    private static PageConfig? Read(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<PageConfig>(json, JsonSerializerOptions.Web);

    private static async Task<PageState> StateAsync(BookingDbContext db, CancellationToken ct)
    {
        var page = await db.StudioPages.AsNoTracking().SingleOrDefaultAsync(ct);
        var published = Read(page?.Published) ?? Default;
        return new PageState(Read(page?.Draft) ?? published, published, page?.PublishedAt, page?.SavedAt);
    }

    private static async Task<IResult> GetAsync(ClaimsPrincipal user, BookingDbContext db, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        return Results.Ok(await StateAsync(db, ct));
    }

    private static async Task<IResult> PutAsync(PageConfig config, ClaimsPrincipal user, BookingDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();

        var errors = new Dictionary<string, string[]>();
        if (config.Sections is not { Count: > 0 } sections || sections.Count != SectionIds.Length
            || sections.Any(s => s is null) || sections.Select(s => s.Id).Order().SequenceEqual(SectionIds.Order()) is false)
            errors["sections"] = ["As seções da página não conferem."];
        if (!Covers.Contains(config.Cover))
            errors["cover"] = ["Escolha o estilo da capa."];
        if (!Fonts.Contains(config.Font))
            errors["font"] = ["Escolha a fonte."];
        // Só hexadecimal: o valor vai para o estilo da página pública.
        if (config.Colors is not { } colors
            || new[] { colors.Background, colors.Text, colors.Accent }.Any(c => c is null || !Color().IsMatch(c)))
            errors["colors"] = ["Informe as cores no formato #rrggbb."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var json = JsonSerializer.Serialize(config, JsonSerializerOptions.Web);
        var now = clock.GetUtcNow();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO studio_pages (tenant_id, draft, saved_at) VALUES ({tenantId}, {json}::jsonb, {now})
            ON CONFLICT (tenant_id) DO UPDATE SET draft = excluded.draft, saved_at = excluded.saved_at
            """, ct);
        var state = await StateAsync(db, ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(state);
    }

    private static async Task<IResult> PublishAsync(ClaimsPrincipal user, BookingDbContext db, TimeProvider clock,
        CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var now = clock.GetUtcNow();
        await db.StudioPages.ExecuteUpdateAsync(set => set
            .SetProperty(p => p.Published, p => p.Draft)
            .SetProperty(p => p.PublishedAt, now), ct);
        var state = await StateAsync(db, ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(state);
    }
}
