using System.Text.Json;
using Json.Schema;

namespace Cogito.Supervisor.EndToEnd.StandIn;

/// <summary>The bodies of <c>protocol/</c> (ADR-0010), as the build copies its schemas beside the suite: what a body breaks of its schema.</summary>
internal static class SchemaCheck
{
    private static readonly string Folder = Path.Join(AppContext.BaseDirectory, "protocol", "schemas");

    private static readonly Lazy<IReadOnlyDictionary<string, JsonSchema>> Schemas = new(() =>
        Directory.GetFiles(Folder, "*.schema.json").ToDictionary(
            path => Path.GetFileName(path)[..^".schema.json".Length],
            path => JsonSchema.FromText(File.ReadAllText(path), new BuildOptions { SchemaRegistry = new SchemaRegistry() })));

    private static readonly EvaluationOptions Evaluation = new() { OutputFormat = OutputFormat.List, RequireFormatValidation = true };

    /// <summary>What <paramref name="body"/> breaks of the schema <paramref name="name"/>, each with where; none when it is valid.</summary>
    public static IReadOnlyList<string> Errors(string name, ReadOnlySpan<byte> body)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body.ToArray());
        }
        catch (JsonException exception)
        {
            return [$"it is not JSON: {exception.Message}"];
        }

        using (document)
        {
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
}
