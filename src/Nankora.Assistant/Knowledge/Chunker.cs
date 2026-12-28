namespace Nankora.Assistant.Knowledge;

public record Chunk(string Title, string Text);

/// <summary>
/// Cada seção vira um trecho; a que passa do limite é quebrada em linhas, depois em frases, depois em palavras.
/// </summary>
public static class Chunker
{
    public const int MaxLength = 800;

    public static IEnumerable<Chunk> Split(IEnumerable<KnowledgeSection> sections) =>
        sections.SelectMany(s => Pack(Pieces(s.Text)).Select(text => new Chunk(s.Title, text)));

    private static IEnumerable<string> Pieces(string text)
    {
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var rest = line;
            while (rest.Length > MaxLength)
            {
                var sentence = rest.LastIndexOf(". ", MaxLength - 1, StringComparison.Ordinal);
                var space = rest.LastIndexOf(' ', MaxLength - 1);
                var cut = sentence > 0 ? sentence + 1 : space > 0 ? space : MaxLength;
                yield return rest[..cut].Trim();
                rest = rest[cut..].Trim();
            }
            if (rest.Length > 0)
                yield return rest;
        }
    }

    private static IEnumerable<string> Pack(IEnumerable<string> pieces)
    {
        var current = "";
        foreach (var piece in pieces)
        {
            if (current.Length > 0 && current.Length + piece.Length + 1 > MaxLength)
            {
                yield return current;
                current = "";
            }
            current = current.Length == 0 ? piece : $"{current}\n{piece}";
        }
        if (current.Length > 0)
            yield return current;
    }
}
