using Microsoft.Extensions.AI;

namespace Nankora.Assistant;

public static class AssistantChat
{
    public const string TelemetrySource = "Nankora.Assistant";

    /// <summary>
    /// Registra o modelo atrás de <see cref="IChatClient"/>, com trace, tokens e duração.
    /// O texto das perguntas e respostas nunca vai para a telemetria.
    /// </summary>
    public static IServiceCollection AddAssistantChatClient(this IServiceCollection services, Func<IServiceProvider, IChatClient> model)
    {
        services.AddChatClient(model)
            // Ferramentas: no máximo três voltas por resposta, para uma conversa não gastar a cota do dia.
            .UseFunctionInvocation(configure: invocation => invocation.MaximumIterationsPerRequest = 3)
            .UseOpenTelemetry(sourceName: TelemetrySource, configure: telemetry => telemetry.EnableSensitiveData = false);
        return services;
    }

    public static IServiceCollection AddAssistantEmbeddings(this IServiceCollection services,
        Func<IServiceProvider, IEmbeddingGenerator<string, Embedding<float>>> model)
    {
        services.AddEmbeddingGenerator(model)
            .UseOpenTelemetry(sourceName: TelemetrySource, configure: telemetry => telemetry.EnableSensitiveData = false);
        return services;
    }
}
