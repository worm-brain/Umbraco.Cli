using System.Text.Json.Nodes;

namespace Umbraco.Community.Cli.Tests;

/// <summary>Builds sample bodies from the Management API components in <c>spec/management.json</c>.</summary>
internal static class SpecInstance
{
    /// <summary>The spec's <c>components.schemas</c>.</summary>
    /// <returns>The component schemas by name.</returns>
    public static JsonObject Components() =>
        JsonNode.Parse(
            File.ReadAllText(Path.Combine(TestPaths.RepoRoot(), "spec", "management.json"))
        )!["components"]!["schemas"]!.AsObject();

    /// <summary>
    /// Builds a JSON value with every property a spec component defines, recursively: each object
    /// gets all its keys, each array one item, each scalar a string.
    /// </summary>
    public static JsonNode? Of(JsonObject schemas, JsonNode schema)
    {
        var reference =
            schema["$ref"]?.GetValue<string>()
            ?? schema["oneOf"]
                ?.AsArray()
                .Select(o => o!["$ref"]?.GetValue<string>())
                .FirstOrDefault(r => r is not null)
            ?? schema["allOf"]
                ?.AsArray()
                .Select(o => o!["$ref"]?.GetValue<string>())
                .FirstOrDefault(r => r is not null);
        if (reference is not null)
            return Of(schemas, schemas[reference.Split('/')[^1]]!);
        if (schema["properties"] is JsonObject properties)
            return new JsonObject(
                properties.Select(p => KeyValuePair.Create(p.Key, Of(schemas, p.Value!)))
            );
        if (schema["type"]?.GetValue<string>() == "array")
            return new JsonArray(Of(schemas, schema["items"]!));
        return "x";
    }
}
