using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nankora.Assistant;
using Testcontainers.PostgreSql;

namespace Nankora.Tests;

public class AssistantTests
{
    [Fact]
    public async Task A_rota_de_teste_nao_existe_fora_do_desenvolvimento()
    {
        await using var app = App("Production");

        var response = await app.CreateClient().PostAsJsonAsync("/v1/dev/assistant/search",
            new { tenantId = Guid.NewGuid(), question = "Oi" }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task O_consumo_por_estudio_pede_o_token_da_administracao()
    {
        await using var app = App().WithWebHostBuilder(builder => builder.UseSetting("GEMINI_API_KEY", "teste"));

        var response = await app.CreateClient().GetAsync("/v1/admin/assistant/usage", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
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
        await using var app = App().WithWebHostBuilder(builder =>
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

    private static WebApplicationFactory<AssistantMarker> App(string environment = "Development") =>
        new WebApplicationFactory<AssistantMarker>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("environment", environment);
            builder.UseSetting("OTEL_EXPORTER_OTLP_ENDPOINT", "");
            builder.UseSetting("Kafka:BootstrapServers", "");
        });
}
