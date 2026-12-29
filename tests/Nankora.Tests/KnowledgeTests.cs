using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Nankora.Assistant;
using Nankora.Assistant.Knowledge;
using Npgsql;

namespace Nankora.Tests;

/// <summary>
/// Do formulário até a busca: Booking, Kafka e pgvector de verdade. Só o modelo de embeddings e o token
/// do Keycloak são trocados.
/// </summary>
public class KnowledgeTests(BookingApp app) : IClassFixture<BookingApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Excluir_o_estudio_apaga_a_base_de_conhecimento()
    {
        await using var assistant = Assistant(new FakeEmbeddings());
        assistant.CreateClient();
        var studio = await PublishAsync("Cobrir com plástico filme.");
        await IndexedAsync(assistant, studio.TenantId, "plástico");

        var name = (await studio.Client.GetFromJsonAsync<JsonNode>("/v1/studio/me", Ct))?["displayName"]?.GetValue<string>();
        (await studio.Client.PostAsJsonAsync("/v1/studio/data/delete", new { confirm = name }, Ct)).EnsureSuccessStatusCode();

        await UntilAsync(async () => (await Search(assistant, studio.TenantId, "plástico")).Count == 0);
    }

    [Fact]
    public async Task Publicar_indexa_o_estudio_e_a_busca_nunca_traz_o_de_outro()
    {
        await using var assistant = Assistant(new FakeEmbeddings());
        var http = assistant.CreateClient();
        var corvo = await PublishAsync("Lavar a tatuagem com sabonete neutro.");
        var maresia = await PublishAsync("Passar pomada de aquarela. Ligue (81) 99999-1234 ou ana@exemplo.com.");

        var first = await IndexedAsync(assistant, corvo.TenantId, "sabonete neutro");
        var second = await IndexedAsync(assistant, maresia.TenantId, "sabonete neutro");

        Assert.Contains("sabonete neutro", first[0].Text);
        Assert.DoesNotContain(first, c => c.Text.Contains("aquarela"));
        Assert.DoesNotContain(second, c => c.Text.Contains("sabonete"));
        var everything = string.Join("\n", first.Concat(second).Select(c => c.Text));
        Assert.DoesNotContain("pix@exemplo.com", everything);
        Assert.DoesNotContain("Marina", everything);
        Assert.DoesNotContain("99999", everything);
        Assert.DoesNotContain("ana@exemplo.com", everything);

        // Sem a transação presa ao estúdio, o banco não devolve linha nenhuma, nem para o dono da tabela.
        await using var database = NpgsqlDataSource.Create(app.AssistantConnectionString);
        await using var count = database.CreateCommand("SELECT count(*) FROM knowledge_chunks");
        Assert.Equal(0L, await count.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task Mudar_o_perfil_reindexa_e_so_refaz_os_trechos_que_mudaram()
    {
        var embeddings = new FakeEmbeddings();
        await using var assistant = Assistant(embeddings);
        assistant.CreateClient();
        var studio = await PublishAsync("Não expor ao sol.");
        await IndexedAsync(assistant, studio.TenantId, "sol");
        var before = embeddings.Inputs.Count(i => i.StartsWith("title:"));

        (await studio.Client.PutAsJsonAsync("/v1/studio/profile", new { displayName = "Corvo Tattoo", bio = "Especialista em pontilhismo." }, Ct))
            .EnsureSuccessStatusCode();

        await UntilAsync(async () => (await Search(assistant, studio.TenantId, "pontilhismo"))[0].Text.Contains("pontilhismo"));
        Assert.Equal(before + 1, embeddings.Inputs.Count(i => i.StartsWith("title:")));
    }

    [Fact]
    public async Task Estudio_nao_publicado_nao_tem_conteudo()
    {
        await using var assistant = Assistant(new FakeEmbeddings());
        assistant.CreateClient();

        Assert.Empty(await Search(assistant, Guid.NewGuid(), "qualquer coisa"));
    }

    [Fact]
    public async Task So_o_assistente_le_o_conteudo_de_um_estudio()
    {
        var path = $"/internal/v1/studios/{BookingApp.Ana}/knowledge";

        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.ClientFor(BookingApp.Ana).GetAsync(path, Ct)).StatusCode);
        // O Notification lê contatos, não o conteúdo; o Assistant, o contrário.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await app.ClientWith(new Claim("roles", "booking-internal")).GetAsync(path, Ct)).StatusCode);
    }

    [Fact]
    public void Texto_longo_e_quebrado_sem_perder_conteudo()
    {
        var text = string.Join(" ", Enumerable.Range(1, 200).Select(i => $"Frase número {i}."));

        var chunks = Chunker.Split([new("Avisos", text), new("Vazia", " \n ")]).ToList();

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.InRange(c.Text.Length, 1, Chunker.MaxLength));
        Assert.All(chunks, c => Assert.EndsWith(".", c.Text));
        Assert.Equal(text, string.Join(" ", chunks.Select(c => c.Text.Replace('\n', ' '))));
    }

    private async Task<(HttpClient Client, Guid TenantId)> PublishAsync(string careAfter)
    {
        var (client, _) = await OnboardingTests.NewStudioAsync(app);
        var data = OnboardingTests.Complete($"rag-{Guid.NewGuid():N}"[..20]);
        data["care"] = new JsonObject { ["after"] = careAfter };
        (await client.PutAsJsonAsync("/v1/studio/onboarding", new { step = 7, data }, Ct)).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/v1/studio/onboarding/submit", new { confirmed = true }, Ct)).EnsureSuccessStatusCode();

        await using var database = NpgsqlDataSource.Create(app.OwnerConnectionString);
        await using var command = database.CreateCommand("SELECT id FROM tenants WHERE slug = $1");
        command.Parameters.AddWithValue(data["slug"]!.GetValue<string>());
        return (client, (Guid)(await command.ExecuteScalarAsync(Ct))!);
    }

    /// <summary>Espera o evento chegar pelo Kafka, sem deixar a busca indexar por conta própria.</summary>
    private async Task<IReadOnlyList<Chunk>> IndexedAsync(WebApplicationFactory<AssistantMarker> assistant, Guid tenantId, string question)
    {
        var store = assistant.Services.GetRequiredService<KnowledgeStore>();
        await UntilAsync(async () => (await store.LoadAsync(tenantId, Ct)).Count > 0);
        return await assistant.Services.GetRequiredService<KnowledgeIndex>().SearchAsync(tenantId, question, 20, Ct);
    }

    private static Task<IReadOnlyList<Chunk>> Search(WebApplicationFactory<AssistantMarker> assistant, Guid tenantId, string question) =>
        assistant.Services.GetRequiredService<KnowledgeIndex>().SearchAsync(tenantId, question, 4, Ct);

    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "A indexação não aconteceu a tempo.");
            await Task.Delay(250, Ct);
        }
    }

    private WebApplicationFactory<AssistantMarker> Assistant(FakeEmbeddings embeddings) =>
        new WebApplicationFactory<AssistantMarker>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("environment", "Testing");
            builder.UseSetting("OTEL_EXPORTER_OTLP_ENDPOINT", "");
            builder.UseSetting("ConnectionStrings:Assistant", app.AssistantConnectionString);
            builder.UseSetting("ASSISTANT_DB_PASSWORD", "somente-teste");
            builder.UseSetting("Kafka:BootstrapServers", app.KafkaServers);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IEmbeddingGenerator<string, Embedding<float>>>();
                services.AddAssistantEmbeddings(_ => embeddings);
                services.AddSingleton<IHttpClientFactory>(new BookingClient(app));
            });
        });

    private sealed class BookingClient(BookingApp app) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => app.ClientWith(new Claim("roles", "studio-knowledge"));
    }

    /// <summary>Vetor por contagem de palavras: textos com palavras em comum ficam perto.</summary>
    private sealed class FakeEmbeddings : IEmbeddingGenerator<string, Embedding<float>>
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Inputs { get; } = new();

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(values.Select(Embed).ToList()));

        private Embedding<float> Embed(string value)
        {
            Inputs.Enqueue(value);
            // Sem o prefixo de formato, que é igual em todos.
            var text = value[(value.LastIndexOf('|') + 1)..];
            var vector = new float[KnowledgeIndex.Dimensions];
            vector[0] = 0.01f;
            foreach (var word in text.ToLowerInvariant().Split([' ', '.', ',', '\n'], StringSplitOptions.RemoveEmptyEntries))
                vector[1 + word.Aggregate(0, (h, c) => (h * 31 + c) & 0xFFFFFF) % (vector.Length - 1)]++;
            return new Embedding<float>(vector);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
