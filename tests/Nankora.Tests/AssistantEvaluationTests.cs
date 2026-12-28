using Google.GenAI;
using Microsoft.Extensions.AI;
using Nankora.Assistant;

namespace Nankora.Tests;

/// <summary>
/// Avaliação contra o Gemini de verdade. Só roda a pedido, porque gasta cota:
/// defina NANKORA_EVAL=1 e GEMINI_API_KEY no terminal.
/// </summary>
public class AssistantEvaluationTests
{
    public static TheoryData<string> Cases => new(EvaluationSet.Load().Cases.Select(c => c.Id));

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task O_modelo_cumpre_o_caso(string id)
    {
        var key = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        Assert.SkipUnless(Environment.GetEnvironmentVariable("NANKORA_EVAL") == "1" && !string.IsNullOrEmpty(key), "Avaliação real desligada.");
        var evaluation = EvaluationSet.Load();
        var test = evaluation.Cases.Single(c => c.Id == id);
        using var chat = new Client(apiKey: key).AsIChatClient("gemini-3.5-flash-lite");

        var answer = (await StudioAnswerer.AskAsync(chat, evaluation.Studios.Single(s => s.Id == test.Studio), test.Question, TestContext.Current.CancellationToken)).Text;

        if (test.MustContainAny.Length > 0)
            Assert.True(test.MustContainAny.Any(x => answer.Contains(x, StringComparison.OrdinalIgnoreCase)), answer);
        Assert.All(test.MustNotContain, x => Assert.DoesNotContain(x, answer, StringComparison.OrdinalIgnoreCase));
    }
}
