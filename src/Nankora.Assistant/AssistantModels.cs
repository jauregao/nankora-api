using System.ClientModel;
using Google.GenAI;
using Microsoft.Extensions.AI;
using OpenAI;

namespace Nankora.Assistant;

/// <summary>Escolhe o provedor do modelo por <c>ASSISTANT_PROVIDER</c>: <c>gemini</c> (padrão) ou <c>openrouter</c>, que é pago.</summary>
public static class AssistantModels
{
    private static readonly Uri OpenRouter = new("https://openrouter.ai/api/v1");

    /// <summary>Devolve <c>null</c> se falta a chave do provedor escolhido. Nunca troca de provedor sozinho.</summary>
    public static Func<IChatClient>? Create(IConfiguration config)
    {
        var provider = config["ASSISTANT_PROVIDER"] is { Length: > 0 } chosen ? chosen.ToLowerInvariant() : "gemini";
        switch (provider)
        {
            case "gemini":
                if (config["GEMINI_API_KEY"] is not { Length: > 0 } geminiKey)
                    return null;
                var geminiModel = config["Assistant:Model"] ?? "gemini-3.5-flash-lite";
                return () => new Client(apiKey: geminiKey).AsIChatClient(geminiModel);
            case "openrouter":
                if (config["OPENROUTER_API_KEY"] is not { Length: > 0 } routerKey)
                    return null;
                var routerModel = config["Assistant:OpenRouterModel"] ?? "google/gemini-3.5-flash-lite";
                return () => new OpenAI.Chat.ChatClient(routerModel, new ApiKeyCredential(routerKey), new OpenAIClientOptions { Endpoint = OpenRouter })
                    .AsIChatClient();
            default:
                throw new InvalidOperationException($"ASSISTANT_PROVIDER desconhecido: '{provider}'. Use gemini ou openrouter.");
        }
    }
}
