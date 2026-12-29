using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;

namespace Nankora.Booking.Admin;

public record AuditEntry(DateTimeOffset At, bool ByYou, string Action, Guid? StudioId, string Subject, string? Reason);

public record AuditPage(IReadOnlyList<AuditEntry> Items, int Page, bool HasNext);

/// <summary>A auditoria da administração. Só leitura: não há rota que altere ou apague.</summary>
public static class AuditEndpoints
{
    public const int PageSize = 50;

    public static void MapAuditEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/v1/admin").RequireAuthorization(AdminAccess.Policy);
        admin.MapPost("/session", SessionAsync);
        admin.MapGet("/audit", ListAsync);
        admin.MapGet("/audit.csv", CsvAsync);
    }

    /// <summary>O front chama ao abrir a área: registra a entrada uma vez, pela hora do login no token.</summary>
    private static async Task<IResult> SessionAsync(ClaimsPrincipal user, BookingDbContext db, TimeProvider clock,
        CancellationToken ct)
    {
        if (long.TryParse(user.FindFirstValue("auth_time"), out var seconds))
        {
            var signedIn = DateTimeOffset.FromUnixTimeSeconds(seconds);
            var actor = user.FindFirstValue("sub")!;
            if (!await db.AdminAudits.AnyAsync(
                    a => a.ActorId == actor && a.Action == AuditActions.SignedIn && a.At >= signedIn, ct))
            {
                db.Record(user, clock, AuditActions.SignedIn, "Área admin");
                await db.SaveChangesAsync(ct);
            }
        }
        return Results.NoContent();
    }

    private static IQueryable<AdminAudit> Filtered(BookingDbContext db, TimeProvider clock, int? days, string? action,
        Guid? studio)
    {
        var since = clock.GetUtcNow().AddDays(-Math.Clamp(days ?? 30, 1, 3650));
        return db.AdminAudits.AsNoTracking()
            .Where(a => a.At >= since)
            .Where(a => action == null || a.Action == action)
            .Where(a => studio == null || a.StudioId == studio)
            .OrderByDescending(a => a.At).ThenByDescending(a => a.Id);
    }

    private static async Task<IResult> ListAsync(int? days, string? action, Guid? studio, int? page,
        ClaimsPrincipal user, BookingDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var number = Math.Clamp(page ?? 1, 1, 100_000);
        var rows = await Filtered(db, clock, days, action, studio)
            .Skip((number - 1) * PageSize).Take(PageSize + 1).ToListAsync(ct);
        var me = user.FindFirstValue("sub");
        return Results.Ok(new AuditPage(rows.Take(PageSize)
            .Select(a => new AuditEntry(a.At, a.ActorId == me, a.Action, a.StudioId, a.Subject, a.Reason)).ToList(),
            number, rows.Count > PageSize));
    }

    private static async Task<IResult> CsvAsync(int? days, string? action, Guid? studio, BookingDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        var csv = new StringBuilder("quando;quem;acao;sobre;motivo\r\n");
        foreach (var a in await Filtered(db, clock, days, action, studio).Take(10_000).ToListAsync(ct))
            csv.AppendJoin(';', a.At.ToString("o", CultureInfo.InvariantCulture), Cell(a.ActorId), a.Action,
                Cell(a.Subject), Cell(a.Reason)).Append("\r\n");
        // Com BOM, para a planilha reconhecer os acentos.
        return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray(),
            "text/csv; charset=utf-8", "auditoria.csv");
    }

    /// <summary>Entre aspas, e sem deixar um texto virar fórmula na planilha.</summary>
    internal static string Cell(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        if (text[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            text = "'" + text;
        return $"\"{text.Replace("\"", "\"\"")}\"";
    }
}
