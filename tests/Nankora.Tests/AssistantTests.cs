using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Nankora.Assistant;
using Testcontainers.PostgreSql;

namespace Nankora.Tests;

public class AssistantTests
{
    private const string Ask = "/v1/dev/assistant/ask";

    [Fact]
    public async Task Pergunta_responde_e_aparece_no_trace_com_tokens_e_sem_o_texto()
    {
        var spans = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == AssistantChat.TelemetrySource,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Add
        };
        ActivitySource.AddActivityListener(listener);
        var model = new FakeModel("O mínimo é R$ 250.");
        await using var app = App(model);

        var response = await app.CreateClient().PostAsJsonAsync(Ask, new { studioId = "corvo", question = "pergunta-sigilosa" }, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadFromJsonAsync<AskResponse>(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("O mínimo é R$ 250.", body!.Answer);
        Assert.Equal(12, body.InputTokens);
        var trace = spans.Where(s => s.TraceId.ToString() == body.TraceId).ToList();
        var span = Assert.Single(trace, s => s.DisplayName.StartsWith("chat"));
        Assert.Equal("12", span.GetTagItem("gen_ai.usage.input_tokens")?.ToString());
        Assert.DoesNotContain(trace.SelectMany(s => s.TagObjects), tag => tag.Value?.ToString()?.Contains("pergunta-sigilosa") == true);
        Assert.All(trace, s => Assert.Empty(s.Events));
    }

    [Fact]
    public async Task O_modelo_recebe_so_o_conhecimento_do_estudio_perguntado()
    {
        var model = new FakeModel("ok");
        await using var app = App(model);

        await app.CreateClient().PostAsJsonAsync(Ask, new { studioId = "corvo", question = "Qual o sinal?" }, TestContext.Current.CancellationToken);

        var instructions = model.Messages.Single(m => m.Role == ChatRole.System).Text;
        Assert.Contains("R$ 80", instructions);
        Assert.DoesNotContain("R$ 150", instructions);
    }

    [Theory]
    [InlineData("corvo", "", HttpStatusCode.BadRequest)]
    [InlineData("nao-existe", "Oi", HttpStatusCode.NotFound)]
    public async Task Entrada_invalida_nao_chega_ao_modelo(string studio, string question, HttpStatusCode expected)
    {
        var model = new FakeModel("ok");
        await using var app = App(model);

        var response = await app.CreateClient().PostAsJsonAsync(Ask, new { studioId = studio, question }, TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
        Assert.Empty(model.Messages);
    }

    [Fact]
    public async Task Pergunta_grande_demais_e_recusada()
    {
        await using var app = App(new FakeModel("ok"));

        var response = await app.CreateClient().PostAsJsonAsync(Ask, new { studioId = "corvo", question = new string('a', 501) }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sem_chave_ou_com_o_provedor_fora_responde_503_sem_repetir_o_erro(bool hasModel)
    {
        await using var app = App(hasModel ? new FakeModel(null) : null);

        var response = await app.CreateClient().PostAsJsonAsync(Ask, new { studioId = "corvo", question = "Oi" }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("detalhe-do-provedor", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_rota_de_teste_nao_existe_fora_do_desenvolvimento()
    {
        await using var app = App(new FakeModel("ok"), "Production");

        var response = await app.CreateClient().PostAsJsonAsync(Ask, new { studioId = "corvo", question = "Oi" }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Saude_confere_o_banco_proprio_com_pgvector()
    {
        await using var postgres = new PostgreSqlBuilder("pgvector/pgvector:1.0.0-pg18")
            .WithEnvironment("BOOKING_OWNER_PASSWORD", "somente-teste")
            .WithEnvironment("BOOKING_APP_PASSWORD", "somente-teste")
            .WithEnvironment("NOTIFICATION_DB_PASSWORD", "somente-teste")
            .WithEnvironment("ASSISTANT_DB_PASSWORD", "somente-teste")
            .WithResourceMapping(DotNet.Testcontainers.Builders.FilePath.Of(Repository.File("infra/postgres/init.sh")),
                DotNet.Testcontainers.Builders.DirectoryPath.Of("/docker-entrypoint-initdb.d/"))
            .Build();
        await postgres.StartAsync(TestContext.Current.CancellationToken);
        var connection = $"Host={postgres.Hostname};Port={postgres.GetMappedPublicPort(5432)};Database=nankora_assistant;Username=assistant_app;Password=somente-teste";
        await using var app = App(null).WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Assistant", connection);
            builder.UseSetting("ASSISTANT_DB_PASSWORD", "somente-teste");
        });

        var response = await app.CreateClient().GetAsync("/health", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(null, "gemini-3.5-flash-lite", "generativelanguage")]
    [InlineData("openrouter", "google/gemini-3.5-flash-lite", "openrouter.ai")]
    public void O_provedor_e_escolhido_pela_configuracao(string? provider, string model, string host)
    {
        using var chat = AssistantModels.Create(Config(("ASSISTANT_PROVIDER", provider), ("GEMINI_API_KEY", "teste"), ("OPENROUTER_API_KEY", "teste")))!();

        var metadata = (ChatClientMetadata)chat.GetService(typeof(ChatClientMetadata))!;

        Assert.Equal(model, metadata.DefaultModelId);
        Assert.Contains(host, metadata.ProviderUri!.Host);
    }

    [Fact]
    public void Sem_a_chave_do_provedor_escolhido_nao_usa_a_do_outro() =>
        Assert.Null(AssistantModels.Create(Config(("ASSISTANT_PROVIDER", "openrouter"), ("GEMINI_API_KEY", "teste"))));

    [Fact]
    public void Provedor_desconhecido_impede_o_servico_de_subir() =>
        Assert.Throws<InvalidOperationException>(() => AssistantModels.Create(Config(("ASSISTANT_PROVIDER", "outro"))));

    private static IConfiguration Config(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => v.Value)).Build();

    [Fact]
    public void O_conjunto_de_avaliacao_so_usa_estudios_ficticios_que_existem()
    {
        var evaluation = EvaluationSet.Load();

        Assert.All(evaluation.Studios, s => Assert.Contains("fictício", s.Name));
        Assert.All(evaluation.Cases, c => Assert.Contains(evaluation.Studios, s => s.Id == c.Studio));
        Assert.Equal(evaluation.Cases.Length, evaluation.Cases.Select(c => c.Id).Distinct().Count());
    }

    private static WebApplicationFactory<AssistantMarker> App(FakeModel? model, string environment = "Development") =>
        new WebApplicationFactory<AssistantMarker>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("environment", environment);
            builder.UseSetting("OTEL_EXPORTER_OTLP_ENDPOINT", "");
            builder.UseSetting("Kafka:BootstrapServers", "");
            // Nunca usa a chave do .env local: o modelo é sempre trocado aqui.
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IChatClient>();
                if (model is not null)
                    services.AddAssistantChatClient(_ => model);
            });
        });

    /// <summary>Sem resposta, faz o papel do provedor fora do ar.</summary>
    private sealed class FakeModel(string? answer) : IChatClient
    {
        public List<ChatMessage> Messages { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Messages.AddRange(messages);
            return answer is null
                ? throw new HttpRequestException("detalhe-do-provedor")
                : Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer))
                {
                    Usage = new UsageDetails { InputTokenCount = 12, OutputTokenCount = 7 }
                });
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
