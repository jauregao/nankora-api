using System.Text.Json.Nodes;
using Json.Schema;

namespace Nankora.Tests;

public class ContractTests
{
    public static TheoryData<string> Events => new(
        Directory.GetFiles(Repository.File("docs/events/examples"), "*.json").Select(Path.GetFileNameWithoutExtension)!);

    [Theory]
    [MemberData(nameof(Events))]
    public void Exemplo_respeita_o_schema(string eventName) =>
        Contract.AssertValid(eventName, File.ReadAllText(Repository.File($"docs/events/examples/{eventName}.json")));
}

public static class Contract
{
    public static void AssertValid(string eventName, string json)
    {
        var schema = JsonSchema.FromText(File.ReadAllText(Repository.File($"docs/events/schemas/{eventName}.schema.json")));
        var result = schema.Evaluate(JsonNode.Parse(json),
            new EvaluationOptions { RequireFormatValidation = true, OutputFormat = OutputFormat.List });
        Assert.True(result.IsValid, $"{eventName} fora do contrato: {json}");
    }
}

public static class Repository
{
    private static readonly string Root = FindRoot(new DirectoryInfo(AppContext.BaseDirectory));

    public static string File(string relativePath) => Path.Combine(Root, relativePath);

    private static string FindRoot(DirectoryInfo directory) =>
        System.IO.File.Exists(Path.Combine(directory.FullName, "Nankora.slnx"))
            ? directory.FullName
            : FindRoot(directory.Parent ?? throw new InvalidOperationException("Raiz do repositório não encontrada."));
}
