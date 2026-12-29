using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;

namespace Nankora.Booking.Studio;

public static class CurrentStudio
{
    /// <summary>O estúdio de quem está logado, ou nulo se o usuário não cuida de nenhum.</summary>
    public static async Task<Guid?> StudioOfAsync(this BookingDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
        user.FindFirstValue("sub") is { } userId
            ? await db.StudioMembers
                .Where(m => m.UserId == userId && !db.Tenants.Any(t => t.Id == m.TenantId && t.SuspendedAt != null))
                .Select(m => (Guid?)m.TenantId).SingleOrDefaultAsync(ct)
            : null;
}
