using System.Text.Json;
using Json.Schema;

namespace Cogito.Supervisor.Protocol.Tests;

/// <summary>The written protocol (ADR-0010), as the build copies it beside the tests: its schemas, samples and vectors.</summary>
internal static class Protocol
{
    private static readonly string Root = Path.Join(AppContext.BaseDirectory, "protocol");

    private static readonly Lazy<IReadOnlyDictionary<string, JsonSchema>> Schemas = new(() =>
        Directory.GetFiles(Path.Join(Root, "schemas"), "*.schema.json").ToDictionary(
            path => Path.GetFileName(path)[..^".schema.json".Length],
            path => JsonSchema.FromText(File.ReadAllText(path), new BuildOptions { SchemaRegistry = new SchemaRegistry() })));

    private static readonly EvaluationOptions Evaluation = new() { OutputFormat = OutputFormat.List, RequireFormatValidation = true };

    /// <summary>The schemas' names: <c>work-report</c> for <c>work-report.schema.json</c>.</summary>
    public static IEnumerable<string> SchemaNames() => Schemas.Value.Keys.Order(StringComparer.Ordinal);

    public static string Sample(string name) => File.ReadAllText(Path.Join(Root, "samples", name + ".json"));

    public static bool HasSample(string name) => File.Exists(Path.Join(Root, "samples", name + ".json"));

    public static JsonElement Vector(string name)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Join(Root, "vectors", name + ".json")));
        return document.RootElement.Clone();
    }

    /// <summary>What <paramref name="json"/> breaks of the schema <paramref name="name"/>, each with where; none when it is valid.</summary>
    public static IReadOnlyList<string> Errors(string name, string json)
    {
        using var document = JsonDocument.Parse(json);
        var results = Schemas.Value[name].Evaluate(document.RootElement, Evaluation);
        if (results.IsValid)
        {
            return [];
        }

        return
        [
            .. (results.Details ?? [results])
                .Where(detail => detail.Errors is { Count: > 0 })
                .SelectMany(detail => detail.Errors!.Select(error => $"{detail.InstanceLocation}: {error.Value}")),
        ];
    }
}
