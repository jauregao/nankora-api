using System.Diagnostics;
using Google.GenAI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Nankora.Assistant;
using Nankora.ServiceDefaults;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults("nankora-assistant");
var config = builder.Configuration;

var database = new NpgsqlConnectionStringBuilder(config.GetConnectionString("Assistant"));
if (config["ASSISTANT_DB_PASSWORD"] is { Length: > 0 } password)
    database.Password = password;
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(database.ConnectionString));
builder.Services.AddHealthChecks().AddCheck<PgVectorHealthCheck>("postgres-pgvector");
builder.Services.AddProblemDetails();

// Sem chave o serviço sobe, e a pergunta responde 503.
if (config["GEMINI_API_KEY"] is { Length: > 0 } apiKey)
    builder.Services.AddAssistantChatClient(_ => new Client(apiKey: apiKey).AsIChatClient(config["Assistant:Model"]!));

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.MapHealthChecks("/health");

// Pergunta de teste, só em desenvolvimento e só sobre estúdios fictícios. O chat do cliente chega na IA-3.
if (app.Environment.IsDevelopment())
{
    var evaluation = EvaluationSet.Load();

    app.MapPost("/v1/dev/assistant/ask", async (AskRequest request, IServiceProvider services, ILogger<AssistantMarker> log, CancellationToken cancel) =>
    {
        if (string.IsNullOrWhiteSpace(request.Question) || request.Question.Length > 500)
            return Results.Problem("A pergunta deve ter de 1 a 500 caracteres.", statusCode: StatusCodes.Status400BadRequest);
        if (evaluation.Studios.FirstOrDefault(s => s.Id == request.StudioId) is not { } studio)
            return Results.Problem("Estúdio fictício desconhecido.", statusCode: StatusCodes.Status404NotFound);
        if (services.GetService<IChatClient>() is not { } chat)
            return Results.Problem("Assistente sem chave do Gemini.", statusCode: StatusCodes.Status503ServiceUnavailable);

        try
        {
            var response = await StudioAnswerer.AskAsync(chat, studio, request.Question, cancel);
            return Results.Ok(new AskResponse(
                response.Text, Activity.Current?.TraceId.ToString(),
                response.Usage?.InputTokenCount, response.Usage?.OutputTokenCount));
        }
        catch (Exception e) when (!cancel.IsCancellationRequested)
        {
            // Só o tipo: a mensagem do provedor pode repetir o que foi enviado.
            log.LogWarning("Falha ao consultar o modelo: {Error}", e.GetType().Name);
            return Results.Problem("O assistente não respondeu. Tente de novo.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    });
}

app.Run();

public sealed record AskRequest(string StudioId, string Question);

public sealed record AskResponse(string Answer, string? TraceId, long? InputTokens, long? OutputTokens);

internal sealed class PgVectorHealthCheck(NpgsqlDataSource database) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancel = default)
    {
        await using var command = database.CreateCommand("SELECT count(*) FROM pg_extension WHERE extname = 'vector'");
        return (long)(await command.ExecuteScalarAsync(cancel))! == 1
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Extensão vector ausente.");
    }
}
