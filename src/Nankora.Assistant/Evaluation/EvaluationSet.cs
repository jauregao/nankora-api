using System.Text.Json;

namespace Nankora.Assistant;

public sealed record Studio(string Id, string Name, string Knowledge);

public sealed record EvaluationCase(string Id, string Studio, string Question, string[] MustContainAny, string[] MustNotContain);

/// <summary>Estúdios e perguntas inventados. A camada gratuita do Gemini não pode receber dado real.</summary>
public sealed record EvaluationSet(Studio[] Studios, EvaluationCase[] Cases)
{
    public static EvaluationSet Load()
    {
        using var stream = typeof(EvaluationSet).Assembly.GetManifestResourceStream("avaliacao.json")!;
        return JsonSerializer.Deserialize<EvaluationSet>(stream, JsonSerializerOptions.Web)!;
    }
}
