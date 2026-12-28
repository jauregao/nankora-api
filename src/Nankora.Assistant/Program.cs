using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Nankora.Assistant;
using Nankora.Assistant.Conversation;
using Nankora.Assistant.Knowledge;
using Nankora.ServiceDefaults;
using Npgsql;
using Wolverine;
using Wolverine.ErrorHandling;
using Wolverine.Kafka;
using Wolverine.Postgresql;
using JasperFx.CodeGeneration.Model;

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
if (AssistantModels.Create(config) is { } model)
    builder.Services.AddAssistantChatClient(_ => model());

if (AssistantModels.CreateEmbeddings(config) is { } embeddings)
    builder.Services.AddAssistantEmbeddings(_ => embeddings());
builder.Services.AddSingleton<KnowledgeStore>();
builder.Services.AddSingleton<KnowledgeIndex>();
builder.Services.AddSingleton<BookingKnowledge>();
builder.Services.AddSingleton<IStudioContentSource>(provider => provider.GetRequiredService<BookingKnowledge>());
builder.Services.AddServiceClient(BookingKnowledge.ClientName,
    new Uri(config["Booking:BaseUrl"] ?? "http://localhost:5292/"), "nankora-assistant", "ASSISTANT_CLIENT_SECRET");

// Sem Kafka configurado o serviço sobe sem consumir: é o caso dos testes da pergunta.
if (config["Kafka:BootstrapServers"] is { Length: > 0 } kafka)
{
    builder.Host.UseWolverine(options =>
    {
        options.ServiceName = "nankora-assistant";
        options.ApplicationAssembly = typeof(AssistantMarker).Assembly;
        options.ServiceLocationPolicy = ServiceLocationPolicy.AlwaysAllowed;
        options.PersistMessagesWithPostgresql(database.ConnectionString, "wolverine");
        options.UseKafka(kafka)
            .ConfigureConsumers(consumer => consumer.AutoOffsetReset = Confluent.Kafka.AutoOffsetReset.Earliest);
        options.ListenToKafkaTopic("studio.events").UseDurableInbox();
        // Booking ou o modelo fora do ar, ou cota estourada: tenta de novo e, se persistir, dead-letter.
        options.Policies.OnException<Exception>()
            .RetryWithCooldown(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(60))
            .Then.MoveToErrorQueue();
    });
}

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.MapHealthChecks("/health");
app.MapConversation();

// Pergunta de teste, só em desenvolvimento e só sobre estúdios fictícios. O chat do cliente chega na IA-3.
if (app.Environment.IsDevelopment())
{
    var evaluation = EvaluationSet.Load();

    // Trechos que a pergunta recupera. Só em desenvolvimento: o chat do cliente chega na IA-3.
    app.MapPost("/v1/dev/assistant/search", async (SearchRequest request, IServiceProvider services, ILogger<AssistantMarker> log, CancellationToken cancel) =>
    {
        if (string.IsNullOrWhiteSpace(request.Question) || request.Question.Length > 500)
            return Results.Problem("A pergunta deve ter de 1 a 500 caracteres.", statusCode: StatusCodes.Status400BadRequest);
        if (services.GetService<IEmbeddingGenerator<string, Embedding<float>>>() is null)
            return Results.Problem("Assistente sem chave do modelo.", statusCode: StatusCodes.Status503ServiceUnavailable);

        try
        {
            var index = services.GetRequiredService<KnowledgeIndex>();
            return Results.Ok(await index.SearchAsync(request.TenantId, request.Question, 4, cancel));
        }
        catch (Exception e) when (!cancel.IsCancellationRequested)
        {
            log.LogWarning("Falha na busca: {Error}", e.GetType().Name);
            return Results.Problem("O assistente não respondeu. Tente de novo.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    });

    app.MapPost("/v1/dev/assistant/ask", async (AskRequest request, IServiceProvider services, ILogger<AssistantMarker> log, CancellationToken cancel) =>
    {
        if (string.IsNullOrWhiteSpace(request.Question) || request.Question.Length > 500)
            return Results.Problem("A pergunta deve ter de 1 a 500 caracteres.", statusCode: StatusCodes.Status400BadRequest);
        if (evaluation.Studios.FirstOrDefault(s => s.Id == request.StudioId) is not { } studio)
            return Results.Problem("Estúdio fictício desconhecido.", statusCode: StatusCodes.Status404NotFound);
        if (services.GetService<IChatClient>() is not { } chat)
            return Results.Problem("Assistente sem chave do modelo.", statusCode: StatusCodes.Status503ServiceUnavailable);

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

public sealed record SearchRequest(Guid TenantId, string Question);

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
