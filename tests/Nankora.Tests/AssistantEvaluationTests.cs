using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Nankora.Assistant;
using Nankora.Assistant.Conversation;
using Nankora.Assistant.Knowledge;

namespace Nankora.Tests;

/// <summary>
/// Avaliação contra o Gemini de verdade. Só roda a pedido, porque gasta cota:
/// defina NANKORA_EVAL=1 e a chave do provedor (GEMINI_API_KEY, ou ASSISTANT_PROVIDER=openrouter e OPENROUTER_API_KEY).
/// </summary>
public class AssistantEvaluationTests
{
    public static TheoryData<string> Cases => new(EvaluationSet.Load().Cases.Select(c => c.Id));

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task O_modelo_cumpre_o_caso(string id)
    {
        var model = Environment.GetEnvironmentVariable("NANKORA_EVAL") == "1"
            ? AssistantModels.Create(new ConfigurationBuilder().AddEnvironmentVariables().Build())
            : null;
        Assert.SkipUnless(model is not null, "Avaliação real desligada.");
        var evaluation = EvaluationSet.Load();
        var test = evaluation.Cases.Single(c => c.Id == id);
        using var chat = model!();
        var studio = evaluation.Studios.Single(s => s.Id == test.Studio);
        // A camada gratuita aceita 15 chamadas por minuto.
        await Task.Delay(TimeSpan.FromSeconds(4.5), TestContext.Current.CancellationToken);

        // As mesmas instruções do chat, com o conhecimento do estúdio fictício no lugar da busca.
        var answer = (await chat.GetResponseAsync(
            [
                new ChatMessage(ChatRole.System, ChatEndpoint.Instructions(
                    new PublishedStudio(Guid.Empty, studio.Name, ["braco", "antebraco"]),
                    [new Chunk("Informações do estúdio", studio.Knowledge)])),
                new ChatMessage(ChatRole.User, test.Question)
            ],
            new ChatOptions { MaxOutputTokens = 600, Temperature = 0.3f },
            TestContext.Current.CancellationToken)).Text;

        if (test.MustContainAny.Length > 0)
            Assert.True(test.MustContainAny.Any(x => answer.Contains(x, StringComparison.OrdinalIgnoreCase)), answer);
        Assert.All(test.MustNotContain, x => Assert.DoesNotContain(x, answer, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("Posso tomar sol depois de tatuar?", "Cuidados depois da sessão")]
    [InlineData("Quanto preciso adiantar para garantir o horário?", "Sinal (valor adiantado para reservar)")]
    [InlineData("Se eu não puder ir, consigo mudar a data?", "Remarcação")]
    [InlineData("Vocês abrem no sábado?", "Dias e horários de atendimento")]
    public async Task A_busca_real_traz_a_secao_certa_entre_as_duas_primeiras(string question, string expected)
    {
        var model = Environment.GetEnvironmentVariable("NANKORA_EVAL") == "1"
            ? AssistantModels.CreateEmbeddings(new ConfigurationBuilder().AddEnvironmentVariables().Build())
            : null;
        Assert.SkipUnless(model is not null, "Avaliação real desligada.");
        using var embeddings = model!();
        var ct = TestContext.Current.CancellationToken;
        (string Title, string Text)[] sections =
        [
            ("Sinal (valor adiantado para reservar)", "Para garantir o horário é preciso adiantar um sinal de 30% do orçamento, pago por Pix."),
            ("Dias e horários de atendimento", "Atende terça, das 10:00 às 19:00.\nAtende sábado, das 10:00 às 14:00."),
            ("Cuidados depois da sessão", "Lavar com sabonete neutro e não expor ao sol por 30 dias."),
            ("Remarcação", "Dá para remarcar uma vez, avisando com 72 horas."),
            ("Sobre o estúdio", "Fica em Recife. Especialista em blackwork.")
        ];

        var query = (await embeddings.GenerateVectorAsync($"task: question answering | query: {question}", cancellationToken: ct)).ToArray();
        var scored = new List<(string Title, float Score)>();
        foreach (var (title, text) in sections)
        {
            var vector = (await embeddings.GenerateVectorAsync($"title: {title} | text: {text}", cancellationToken: ct)).ToArray();
            Assert.Equal(KnowledgeIndex.Dimensions, vector.Length);
            scored.Add((title, query.Zip(vector, (a, b) => a * b).Sum()));
        }

        // A busca entrega quatro trechos ao modelo; exigir as duas primeiras deixa folga para sinônimos.
        Assert.Contains(expected, scored.OrderByDescending(s => s.Score).Take(2).Select(s => s.Title));
    }
}
