using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Nankora.Assistant;
using Nankora.Assistant.Admin;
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

// O chat exige conta: o token é o mesmo que o gateway manda ao Booking.
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.Authority = config["Auth:Authority"];
    options.Audience = "booking-api";
    options.MapInboundClaims = false;
    options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
});
builder.Services.AddAuthorization();
builder.Services.AddAdminTokens(config, builder.Environment.IsDevelopment());

// Sem chave o serviço sobe, e a pergunta responde 503.
if (AssistantModels.Create(config) is { } model)
    builder.Services.AddAssistantChatClient(_ => model());

if (AssistantModels.CreateEmbeddings(config) is { } embeddings)
    builder.Services.AddAssistantEmbeddings(_ => embeddings());
builder.Services.AddSingleton<TenantDatabase>();
builder.Services.AddSingleton<ConversationStore>();
builder.Services.AddSingleton<ICaptcha, Turnstile>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<KnowledgeStore>();
builder.Services.AddSingleton<KnowledgeIndex>();
builder.Services.AddSingleton<BookingKnowledge>();
builder.Services.AddSingleton<IStudioContentSource>(provider => provider.GetRequiredService<BookingKnowledge>());
builder.Services.AddServiceClient(BookingKnowledge.ClientName,
    new Uri(config["Booking:BaseUrl"] ?? "http://localhost:5292/"), "nankora-assistant", "ASSISTANT_CLIENT_SECRET");

builder.Services.AddHttpClient(BookingKnowledge.UserClientName,
    http => http.BaseAddress = new Uri(config["Booking:BaseUrl"] ?? "http://localhost:5292/"));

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
app.UseAuthentication();
app.UseAuthorization();
app.MapHealthChecks("/health");
app.MapConversation();
app.MapAdminUsage();
app.MapDeadLetters();

// Pergunta de teste, só em desenvolvimento e só sobre estúdios fictícios. O chat do cliente chega na IA-3.
if (app.Environment.IsDevelopment())
{
    // Trechos que a pergunta recupera. Só em desenvolvimento.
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
}

app.Run();

public sealed record SearchRequest(Guid TenantId, string Question);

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
