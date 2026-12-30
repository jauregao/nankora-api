using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Npgsql;

namespace Nankora.Booking.Studio;

/// <summary>
/// Primeiro acesso do tatuador: cria o estúdio e o vínculo com o usuário (ADR 0016). Nunca liga a um estúdio
/// que já existe, nem pelo e-mail: isso entregaria a conta de outra pessoa a quem conseguisse o mesmo endereço.
/// </summary>
public static class CreateStudio
{
    /// <summary>Endereços que o produto usa ou pode vir a usar como subdomínio.</summary>
    internal static readonly HashSet<string> Reserved =
        ["www", "app", "api", "auth", "admin", "painel", "login", "register", "mail", "suporte", "ajuda", "nankora", "status",
            // "send" é do registro de e-mail no DNS, que ganha do curinga.
            "send", "contato"];

    public const string PilotClosed = "pilot_closed";

    public static async Task<IResult> PutMeAsync(ClaimsPrincipal user, BookingDbContext db,
        ILoggerFactory loggers, TimeProvider clock, CancellationToken ct)
    {
        if (await ExistingAsync(db, user, ct) is { } existing)
            return Results.Ok(existing);

        if (user.FindFirstValue("sub") is not { } userId
            || user.FindFirstValue("email") is not { Length: > 0 and <= 254 } email
            || !string.Equals(user.FindFirstValue("email_verified"), "true", StringComparison.OrdinalIgnoreCase))
            return Results.Forbid();

        // Suspenso não cria um segundo estúdio, mesmo com outro e-mail convidado. Só a suspensão recusa: um
        // vínculo sem ela é de um pedido simultâneo do mesmo usuário, que o índice único resolve abaixo.
        var suspended = await db.StudioMembers.AnyAsync(
            m => m.UserId == userId && db.Tenants.Any(t => t.Id == m.TenantId && t.SuspendedAt != null), ct);
        if (suspended || !await AllowedAsync(db, email, clock, ct))
            return Results.Problem("O piloto é só por convite. Seu pedido de acesso ficou registrado.",
                type: PilotClosed, statusCode: StatusCodes.Status403Forbidden);

        var name = DisplayName(user.FindFirstValue("name"), email);
        var slug = SlugFrom(email);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var candidate = attempt == 0 && !Reserved.Contains(slug)
                ? slug
                : $"{slug}-{Guid.NewGuid().ToString("N")[..6]}";
            var tenant = new Tenant
            {
                Id = Guid.CreateVersion7(), Slug = candidate, DisplayName = name, Email = email,
                TimeZone = "America/Sao_Paulo"
            };
            try
            {
                // O banco só aceita o estúdio novo se ele for o tenant da transação.
                await using var transaction = await db.BeginTenantTransactionAsync(tenant.Id, ct);
                db.AddRange(tenant, new StudioMember { UserId = userId, TenantId = tenant.Id });
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                loggers.CreateLogger(nameof(CreateStudio)).LogInformation("Estúdio {TenantId} criado", tenant.Id);
                return Results.Created("/v1/studio/me", new MyStudio(tenant.Slug, tenant.DisplayName, false));
            }
            catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                db.ChangeTracker.Clear();
                // Ou o mesmo usuário pediu duas vezes ao mesmo tempo, ou o endereço já é de outro.
                if (await ExistingAsync(db, user, ct) is { } other)
                    return Results.Ok(other);
            }
        }
        return Results.Problem("Não foi possível criar o estúdio agora.", statusCode: StatusCodes.Status409Conflict);
    }

    /// <summary>Parte antes do @, só com o que cabe num subdomínio.</summary>
    public static string SlugFrom(string email)
    {
        var slug = new StringBuilder();
        foreach (var c in email.Split('@')[0].Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
                slug.Append(c);
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark
                     && slug.Length > 0 && slug[^1] != '-')
                slug.Append('-');
        }
        var text = slug.ToString().Trim('-');
        if (text.Length > 40)
            text = text[..40].Trim('-');
        return text.Length >= 3 ? text : $"estudio-{text}".Trim('-');
    }

    private static async Task<MyStudio?> ExistingAsync(BookingDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
        await db.StudioOfAsync(user, ct) is { } tenantId
            ? await db.Tenants.Where(t => t.Id == tenantId).Select(t => new MyStudio(t.Slug, t.DisplayName, t.PublishedAt != null)).SingleAsync(ct)
            : null;

    /// <summary>Só e-mail aprovado cria estúdio. O de quem não foi convidado fica pendente, para aprovar depois.</summary>
    private static async Task<bool> AllowedAsync(BookingDbContext db, string email, TimeProvider clock, CancellationToken ct)
    {
        var key = PilotAccess.Normalize(email);
        var now = clock.GetUtcNow();
        var requested = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO pilot_access (email, status, requested_at) VALUES ({key}, {PilotAccess.Pending}, {now})
            ON CONFLICT DO NOTHING
            """, ct);
        if (requested == 1)
            StudioEndpoints.PilotRequests.Add(1);
        return requested == 0
               && await db.PilotAccesses.AnyAsync(a => a.Email == key && a.Status == PilotAccess.Approved, ct);
    }

    private static string DisplayName(string? name, string email)
    {
        var clean = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (clean.Length == 0)
            clean = email.Split('@')[0];
        return clean.Length > 120 ? clean[..120] : clean;
    }
}
