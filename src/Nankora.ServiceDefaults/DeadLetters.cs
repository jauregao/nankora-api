using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wolverine.Persistence.Durability;
using Wolverine.Persistence.Durability.DeadLetterManagement;

namespace Nankora.ServiceDefaults;

/// <summary>Mensagens na fila morta, ou quantas voltaram para a fila. Nunca o conteúdo delas.</summary>
public record DeadLetterCount(int Messages);

/// <summary>
/// Ver e reprocessar a fila morta de um serviço (ADR 0033). A rota é interna: o gateway não a expõe, e quem chama é o
/// Booking, com o token de quem está na área admin.
/// </summary>
public static class DeadLetters
{
    public const string Path = "/internal/v1/dead-letters";

    public static void MapDeadLetters(this IEndpointRouteBuilder app)
    {
        app.MapGet(Path, async (IServiceProvider services, CancellationToken ct) =>
                services.GetService<IMessageStore>() is { } store
                    ? Results.Ok(new DeadLetterCount(await store.CountDeadLettersAsync(ct)))
                    : Results.StatusCode(StatusCodes.Status503ServiceUnavailable))
            .RequireAuthorization(AdminTokens.Scheme);

        app.MapPost(Path + "/replay", async (IServiceProvider services, CancellationToken ct) =>
                services.GetService<IMessageStore>() is { } store
                    ? Results.Ok(new DeadLetterCount(await store.ReplayDeadLettersAsync(ct)))
                    : Results.StatusCode(StatusCodes.Status503ServiceUnavailable))
            .RequireAuthorization(AdminTokens.Scheme);
    }

    /// <summary>As que ainda esperam alguém: as já marcadas para reprocessar não contam.</summary>
    public static async Task<int> CountDeadLettersAsync(this IMessageStore store, CancellationToken ct) =>
        (await store.DeadLetters.QueryAsync(new DeadLetterEnvelopeQuery { Replayable = false, PageSize = 1 }, ct))
            .TotalCount;

    /// <summary>Marca todas para reprocessar; o Wolverine as devolve à fila em alguns segundos.</summary>
    public static async Task<int> ReplayDeadLettersAsync(this IMessageStore store, CancellationToken ct)
    {
        var waiting = await store.CountDeadLettersAsync(ct);
        if (waiting > 0)
            await store.DeadLetters.ReplayAsync(new DeadLetterEnvelopeQuery { Replayable = false, PageSize = waiting }, ct);
        return waiting;
    }
}
