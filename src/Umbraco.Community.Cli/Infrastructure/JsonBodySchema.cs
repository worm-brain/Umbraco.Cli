using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;
using Umbraco.Community.Cli.Client;

namespace Umbraco.Community.Cli.Infrastructure;

/// <summary>
/// Generates the JSON Schema for a command's <c>--json-body</c> request type (#61) so an agent
/// can learn the exact shape of the body to send. The schema is derived from the request record
/// itself via .NET's <see cref="JsonSchemaExporter"/>, so it can never drift from the type the
/// command actually deserializes — and it honours the records' <c>[JsonPropertyName]</c>
/// attributes (the wire field names), matching how bodies are parsed.
/// </summary>
public static class JsonBodySchema
{
    // Bodies are deserialized with default options (the records carry [JsonPropertyName]), so the
    // schema is exported with the same options to keep the field names identical.
    private static readonly JsonSerializerOptions BodyOptions = JsonSerializerOptions.Default;

    // Treat the root as non-nullable: the command rejects a literal `null` body, so the schema
    // must not advertise `"type": ["object", "null"]` (that would let a `null` body pass a
    // validator yet fail the command).
    // Every record is closed (additionalProperties: false): a key the record does not define fails
    // the command (ADR 0011, ADR 0012), and the schema says so. A free-form value (object,
    // JsonNode) stays open, as it has no properties.
    private static readonly JsonSchemaExporterOptions ExporterOptions = new()
    {
        TreatNullObliviousAsNonNullable = true,
        TransformSchemaNode = (context, node) =>
        {
            if (
                context.TypeInfo.Kind == JsonTypeInfoKind.Object
                && node is JsonObject schema
                && schema.ContainsKey("properties")
            )
                schema["additionalProperties"] = false;
            return node;
        },
    };

    private static readonly JsonSerializerOptions IndentedOptions = new() { WriteIndented = true };

    /// <summary>
    /// What <c>get</c> prints for the item each typed request writes (ADR 0012). Its output, edited,
    /// must stay a valid body, so the request's schema also accepts each key this shape has at a
    /// position where the request has none. One table, read by both <c>--schema</c> and the key
    /// check, so the two cannot disagree.
    /// </summary>
    internal static readonly Dictionary<Type, Type> ReadShapes = new()
    {
        [typeof(CreateContentRequest)] = typeof(ContentItemResponse),
        [typeof(UpdateContentRequest)] = typeof(ContentItemResponse),
        // Blueprint get and scaffold print the API's document shape, whose keys content get's
        // shape covers position by position.
        [typeof(CreateDocumentBlueprintRequest)] = typeof(ContentItemResponse),
        [typeof(UpdateDocumentBlueprintRequest)] = typeof(ContentItemResponse),
        [typeof(UpdateMediaRequest)] = typeof(MediaItemResponse),
    };

    /// <summary>
    /// Top-level read-shape keys a request reads into one of its own, rather than ignoring them:
    /// <c>content create</c> takes the Management API's <c>documentType</c> as its
    /// <c>contentType</c> (#241). Described as such, and not marked read-only.
    /// </summary>
    private static readonly Dictionary<(Type Request, string Key), string> ReadAs = new()
    {
        [(typeof(CreateContentRequest), "documentType")] = "contentType",
    };

    /// <summary>
    /// The requests that update an existing item. A top-level read-only key in one must match the
    /// item (#491, ADR 0017), and its schema says so.
    /// </summary>
    private static readonly HashSet<Type> Updates =
    [
        typeof(UpdateContentRequest),
        typeof(UpdateMediaRequest),
        typeof(UpdateDocumentBlueprintRequest),
    ];

    /// <summary>
    /// Whether a top-level read-only key of an update body is compared with the item. <c>urls</c>
    /// is not: it is no part of the item, and comparing it would take a request of its own. Nor is
    /// <c>updateDate</c>: every save moves it, so a saved body could be applied only once.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns>True when its value must match.</returns>
    internal static bool IsCompared(string key) => key is not ("urls" or "updateDate");

    /// <summary>
    /// Builds the JSON Schema node for <typeparamref name="TBody"/>.
    /// </summary>
    /// <typeparam name="TBody">The <c>--json-body</c> request type.</typeparam>
    /// <returns>The schema as a <see cref="JsonNode"/>.</returns>
    public static JsonNode For<TBody>() => For(typeof(TBody));

    /// <summary>
    /// Builds the JSON Schema node for a <c>--json-body</c> request type: what <c>--schema</c>
    /// prints and what the body's keys are checked against. For a typed request that has a read
    /// shape (content, media, blueprints), every key that shape adds is included at its own
    /// position, marked <c>"readOnly": true</c>: accepted, so <c>get</c> output can be sent back,
    /// and not written. Such a schema has its <c>$ref</c>s inlined, so the merged parts resolve,
    /// and allows a top-level <c>$schema</c>, so a body can point an editor at it (#489).
    /// </summary>
    /// <param name="type">The request type.</param>
    /// <returns>The schema as a <see cref="JsonNode"/>.</returns>
    public static JsonNode For(Type type)
    {
        var schema = Export(type);
        if (!ReadShapes.TryGetValue(type, out var readShape))
            return schema;

        // An exported document is never null, so neither is its inlined copy.
        var merged = Inline(schema, schema, [])!;
        var read = Export(readShape);
        AddReadShapeKeys(merged, Inline(read, read, [])!, type, topLevel: true);
        merged["properties"]!["$schema"] = new JsonObject
        {
            ["type"] = "string",
            ["description"] = "The JSON Schema an editor checks this file against. Not sent.",
        };
        return merged;
    }

    /// <summary>Exports a type's schema with the CLI's options (every record closed).</summary>
    /// <param name="type">The type.</param>
    /// <returns>The schema document.</returns>
    private static JsonNode Export(Type type) =>
        JsonSchemaExporter.GetJsonSchemaAsNode(BodyOptions, type, ExporterOptions);

    /// <summary>
    /// Adds to <paramref name="target"/> each key <paramref name="read"/> defines where
    /// <paramref name="target"/> does not, at the same position, recursing where both define one.
    /// </summary>
    /// <param name="target">The request's schema at this position (inlined); changed in place.</param>
    /// <param name="read">The read shape's schema at the same position (inlined).</param>
    /// <param name="request">The request type, for <see cref="ReadAs"/>.</param>
    /// <param name="topLevel">Whether this is the body's root.</param>
    private static void AddReadShapeKeys(
        JsonNode target,
        JsonNode read,
        Type request,
        bool topLevel
    )
    {
        // A free-form value (a boolean schema) has no keys to add to.
        if (target is not JsonObject to || read is not JsonObject from)
            return;

        if (to["properties"] is JsonObject properties && from["properties"] is JsonObject extra)
            foreach (var (key, schema) in extra)
            {
                if (schema is null)
                    continue;
                if (properties[key] is { } existing)
                    AddReadShapeKeys(existing, schema, request, topLevel: false);
                else
                    properties[key] =
                        topLevel && ReadAs.TryGetValue((request, key), out var into)
                            ? Describe(
                                schema.DeepClone(),
                                $"Read as {into} when the body has no {into}: the name "
                                    + "Umbraco's own document shape uses for it.",
                                readOnly: false
                            )
                            : Describe(
                                schema.DeepClone(),
                                topLevel && Updates.Contains(request) && IsCompared(key)
                                    ? "Read-only: accepted so that get output can be sent back as "
                                        + "a body. It must match the current value; a different one "
                                        + "fails the command."
                                    : "Read-only: accepted so that get output can be sent back as "
                                        + "a body, and ignored.",
                                readOnly: true
                            );
            }

        if (to["items"] is { } items && from["items"] is { } readItems)
            AddReadShapeKeys(items, readItems, request, topLevel: false);
    }

    /// <summary>
    /// Annotates a read-shape key's schema. Its <c>required</c> lists are dropped at every depth:
    /// the value is not written, so no part of it is needed.
    /// </summary>
    /// <param name="schema">A copy of the key's schema.</param>
    /// <param name="description">What the CLI does with the key.</param>
    /// <param name="readOnly">Whether to mark it <c>"readOnly": true</c>.</param>
    /// <returns>The annotated schema.</returns>
    private static JsonNode Describe(JsonNode schema, string description, bool readOnly)
    {
        if (schema is not JsonObject obj)
            return schema;
        DropRequired(obj);
        if (readOnly)
            obj["readOnly"] = true;
        obj["description"] = description;
        return obj;
    }

    /// <summary>Removes every <c>required</c> list in a schema, at any depth.</summary>
    /// <param name="schema">The schema; changed in place.</param>
    internal static void DropRequired(JsonNode? schema)
    {
        switch (schema)
        {
            case JsonObject obj:
                // The keyword is always an array; an object here is the schema of a property that
                // happens to be called "required".
                if (obj["required"] is JsonArray)
                    obj.Remove("required");
                foreach (var (_, child) in obj)
                    DropRequired(child);
                break;
            case JsonArray array:
                foreach (var child in array)
                    DropRequired(child);
                break;
        }
    }

    /// <summary>
    /// Copies a schema with each <c>$ref</c> replaced by what it points at in
    /// <paramref name="document"/>, so a part moved into another document still means the same.
    /// A reference back into itself (a recursive type) becomes <c>true</c>, an open schema.
    /// </summary>
    /// <param name="schema">The schema to copy.</param>
    /// <param name="document">The document its references resolve in.</param>
    /// <param name="open">The references being expanded above this point.</param>
    /// <returns>The copy, with no <c>$ref</c>.</returns>
    private static JsonNode? Inline(JsonNode? schema, JsonNode document, HashSet<string> open)
    {
        switch (schema)
        {
            case JsonObject obj when obj["$ref"] is JsonValue reference:
                var pointer = reference.GetValue<string>();
                if (!open.Add(pointer))
                    return true;
                var target = Inline(JsonBodyKeys.Pointer(document, pointer), document, open);
                open.Remove(pointer);
                // Keywords beside the $ref (a description, say) are kept on the copy.
                if (target is JsonObject resolved)
                    foreach (var (key, value) in obj)
                        if (key != "$ref" && !resolved.ContainsKey(key))
                            resolved[key] = Inline(value, document, open);
                return target;
            case JsonObject obj:
                return new JsonObject(
                    obj.Select(p => KeyValuePair.Create(p.Key, Inline(p.Value, document, open)))
                );
            case JsonArray array:
                return new JsonArray([.. array.Select(item => Inline(item, document, open))]);
            default:
                return schema?.DeepClone();
        }
    }

    /// <summary>
    /// Prints the JSON Schema for <typeparamref name="TBody"/> to stdout as an indented JSON
    /// Schema document (not wrapped in the CLI envelope — a schema is itself a standard document
    /// an agent can feed straight to a validator).
    /// </summary>
    /// <typeparam name="TBody">The <c>--json-body</c> request type.</typeparam>
    public static void Print<TBody>() =>
        Console.WriteLine(For<TBody>().ToJsonString(IndentedOptions));
}
