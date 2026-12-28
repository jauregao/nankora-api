using Microsoft.Extensions.Configuration;
using Nankora.Assistant;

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

        var answer = (await StudioAnswerer.AskAsync(chat, evaluation.Studios.Single(s => s.Id == test.Studio), test.Question, TestContext.Current.CancellationToken)).Text;

        if (test.MustContainAny.Length > 0)
            Assert.True(test.MustContainAny.Any(x => answer.Contains(x, StringComparison.OrdinalIgnoreCase)), answer);
        Assert.All(test.MustNotContain, x => Assert.DoesNotContain(x, answer, StringComparison.OrdinalIgnoreCase));
    }
}
