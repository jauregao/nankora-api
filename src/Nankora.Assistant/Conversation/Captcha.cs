using System.Net.Http.Json;

namespace Nankora.Assistant.Conversation;

public interface ICaptcha
{
    /// <summary>Chave do widget. Nulo com o CAPTCHA desligado, que é o padrão sem as duas chaves.</summary>
    string? SiteKey { get; }

    Task<bool> VerifyAsync(string? token, CancellationToken ct);
}

/// <summary>Cloudflare Turnstile. Se a verificação não responder, a mensagem é recusada.</summary>
public class Turnstile(IConfiguration config, ILogger<Turnstile> log) : ICaptcha
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    private string? Secret => config["TURNSTILE_SECRET_KEY"] is { Length: > 0 } secret ? secret : null;

    public string? SiteKey => Secret is not null && config["TURNSTILE_SITE_KEY"] is { Length: > 0 } key ? key : null;

    public async Task<bool> VerifyAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 2048)
            return false;
        try
        {
            using var response = await Http.PostAsync("https://challenges.cloudflare.com/turnstile/v0/siteverify",
                new FormUrlEncodedContent([new("secret", Secret!), new("response", token)]), ct);
            return (await response.Content.ReadFromJsonAsync<Result>(ct))?.Success == true;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("Falha ao verificar o CAPTCHA: {Error}", e.GetType().Name);
            return false;
        }
    }

    private sealed record Result(bool Success);
}
