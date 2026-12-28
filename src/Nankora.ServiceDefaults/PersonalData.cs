using System.Text.RegularExpressions;

namespace Nankora.ServiceDefaults;

/// <summary>Apaga o que tem formato de e-mail, telefone ou documento antes de o texto ir para o modelo.</summary>
public static partial class PersonalData
{
    public static string Redact(string text) => Numbers().Replace(Emails().Replace(text, "[removido]"), "[removido]");

    [GeneratedRegex(@"[^\s@]+@[^\s@]+\.[^\s@]+")]
    private static partial Regex Emails();

    // Oito dígitos ou mais, com a pontuação de telefone e documento no meio.
    [GeneratedRegex(@"\+?\(?\d(?:[ .()/-]{0,2}\d){7,}")]
    private static partial Regex Numbers();
}
