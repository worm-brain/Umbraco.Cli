using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Umbraco.Community.Cli.Commands;

namespace Umbraco.Community.Cli.Infrastructure;

/// <summary>
/// Finds the keys in a <c>--json-body</c> that its JSON Schema does not define, at any depth, so a
/// misspelt key or a wrong nested shape fails the command instead of being silently dropped.
/// Every <c>--json-body</c> that is checked goes through here: the schema nouns' Management API
/// bodies (<see cref="ApiBodySchema"/>, ADR 0011) and the typed content, media and blueprint bodies
/// (<see cref="JsonBodyModel"/>, ADR 0012).
/// <para>
/// A body is checked against one or more schema documents at once, and a key is unknown only
/// where none of them defines it. That is how the output of <c>get</c> stays a valid body: its
/// shape is passed alongside the request's, so the read-only keys it carries are accepted where
/// <c>get</c> prints them and nowhere else. Only keys are checked, never values.
/// </para>
/// </summary>
public static class JsonBodyKeys
{
    /// <summary>
    /// Finds every key in <paramref name="body"/> that none of <paramref name="schemas"/> defines
    /// at its position. An object is checked only where every schema describing it is closed
    /// (<c>additionalProperties: false</c>); below an open or free-form schema (a property value
    /// typed as any JSON) nothing is reported.
    /// </summary>
    /// <param name="body">The <c>--json-body</c>.</param>
    /// <param name="schemas">
    /// Whole JSON Schema documents. A <c>$ref</c> is resolved as a JSON Pointer within the document
    /// it appears in (<c>#/$defs/X</c>, <c>#/properties/values/items</c>). The structure keywords
    /// followed are <c>$ref</c>, <c>oneOf</c> (one model, optionally or-null), <c>properties</c>,
    /// <c>additionalProperties</c> and <c>items</c>, which is all the CLI's schemas use.
    /// </param>
    /// <returns>
    /// The JSON path of each unknown key in document order (<c>$.allowedTemplates[0].template</c>),
    /// or an empty list when every key is known.
    /// </returns>
    public static IReadOnlyList<string> FindUnknown(JsonNode body, params JsonNode[] schemas)
    {
        var unknown = new List<string>();
        Walk(body, [.. schemas.Select(s => new Candidate(s, s))], "$", unknown);
        return unknown;
    }

    /// <summary>
    /// A closed schema document that defines exactly the keys <paramref name="value"/> has, at the
    /// positions it has them, for <see cref="FindUnknown"/>. Passed beside a request schema, it
    /// accepts a key the live server returned for the item being updated, so a body read from a
    /// newer Umbraco than the bundled spec still round-trips (ADR 0011 section 3, ADR 0014).
    /// Array items are matched by shape, not index: an array's item schema is the union of every
    /// item's keys, so a body that reorders or adds items is checked the same way.
    /// </summary>
    /// <param name="value">The item as the server returned it.</param>
    /// <returns>The schema document.</returns>
    public static JsonNode ShapeOf(JsonNode? value)
    {
        var shape = new Shape();
        shape.Add(value);
        var document = shape.ToSchema();
        // The shape of a position that defines no keys: closed, and its array items too, however
        // deep. A scalar or null in the live item contributes nothing below it.
        document["$defs"] = new JsonObject { ["none"] = new Shape().ToSchema() };
        return document;
    }

    /// <summary>The keys seen at one position of a live item, merged across array items.</summary>
    private sealed class Shape
    {
        /// <summary>The object keys seen here, each with the shape of its values.</summary>
        private readonly Dictionary<string, Shape> _keys = new(StringComparer.Ordinal);

        /// <summary>The shape of the array items seen here; null when no array was.</summary>
        private Shape? _items;

        /// <summary>Merges a value's keys into this shape.</summary>
        /// <param name="value">The value; a scalar or null adds nothing.</param>
        public void Add(JsonNode? value)
        {
            switch (value)
            {
                case JsonObject obj:
                    foreach (var (key, child) in obj)
                    {
                        if (!_keys.TryGetValue(key, out var shape))
                            _keys[key] = shape = new Shape();
                        shape.Add(child);
                    }
                    break;
                case JsonArray array:
                    _items ??= new Shape();
                    foreach (var item in array)
                        _items.Add(item);
                    break;
            }
        }

        /// <summary>The shape as a closed JSON Schema.</summary>
        /// <returns>The schema; its <c>$ref</c>s resolve in the document <see cref="ShapeOf"/> builds.</returns>
        public JsonObject ToSchema() =>
            new()
            {
                ["properties"] = new JsonObject(
                    _keys.Select(k =>
                        KeyValuePair.Create<string, JsonNode?>(k.Key, k.Value.ToSchema())
                    )
                ),
                ["additionalProperties"] = false,
                ["items"] = _items?.ToSchema() ?? new JsonObject { ["$ref"] = "#/$defs/none" },
            };
    }

    /// <summary>
    /// Parses a <c>--json-body</c>, failing on a key repeated within one object, at any depth.
    /// <see cref="JsonNode.Parse(string, JsonNodeOptions?, JsonDocumentOptions)"/> accepts such a
    /// body but throws an <see cref="ArgumentException"/> on first enumerating the object, which
    /// surfaced as an <c>internal</c> error; and which copy a reader keeps is not defined, so the
    /// body is refused rather than one copy chosen. Every checked body is parsed here, before its
    /// keys are checked, so <c>--allow-unknown-keys</c> does not skip this.
    /// </summary>
    /// <param name="json">The body text.</param>
    /// <returns>The parsed body, or null for a literal <c>null</c>.</returns>
    /// <exception cref="JsonException">The text is not valid JSON (the parser's own message).</exception>
    /// <exception cref="InvalidInputException">A key is repeated; the message names each one's JSON path.</exception>
    public static JsonNode? Parse(string json)
    {
        // Parsed first, so invalid JSON fails exactly as before; the scan below then only sees
        // valid JSON. (.NET 10's AllowDuplicateProperties = false would refuse the body too, but
        // its message names no path.)
        var body = JsonNode.Parse(json);
        var repeated = FindRepeated(json);
        if (repeated.Count > 0)
            throw new InvalidInputException(
                $"--json-body repeats {(repeated.Count == 1 ? "a key" : "keys")} within one "
                    + $"object: {string.Join(", ", repeated)}. Give each key once."
            );
        return body;
    }

    /// <summary>
    /// The JSON path of each key that appears more than once in the same object, in document
    /// order, each listed once however often it repeats.
    /// </summary>
    /// <param name="json">Valid JSON text.</param>
    /// <returns>The paths, or an empty list.</returns>
    private static List<string> FindRepeated(string json)
    {
        var repeated = new List<string>();
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json));
        // One frame per open object or array: its path, plus the keys seen (object) or the next
        // index (array), so each value's path can be built as the reader reaches it.
        var frames = new Stack<Frame>();
        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.PropertyName:
                    var top = frames.Peek();
                    top.Key = reader.GetString()!;
                    var path = Child(top.Path, top.Key);
                    if (!top.Keys!.Add(top.Key) && !repeated.Contains(path))
                        repeated.Add(path);
                    break;
                case JsonTokenType.StartObject:
                    frames.Push(new Frame(ValuePath(frames), []));
                    break;
                case JsonTokenType.StartArray:
                    frames.Push(new Frame(ValuePath(frames), null));
                    break;
                case JsonTokenType.EndObject:
                case JsonTokenType.EndArray:
                    frames.Pop();
                    break;
                default:
                    // A scalar still takes up an array slot.
                    ValuePath(frames);
                    break;
            }
        }
        return repeated;
    }

    /// <summary>The path of the value the reader has just reached, advancing an array's index.</summary>
    /// <param name="frames">The open objects and arrays.</param>
    /// <returns>The value's JSON path.</returns>
    private static string ValuePath(Stack<Frame> frames)
    {
        if (frames.Count == 0)
            return "$";
        var parent = frames.Peek();
        return parent.Keys is null
            ? $"{parent.Path}[{parent.Index++}]"
            : Child(parent.Path, parent.Key);
    }

    /// <summary>An open object (with <see cref="Keys"/>) or array (without) during the scan.</summary>
    /// <param name="path">Its JSON path.</param>
    /// <param name="keys">The keys seen so far for an object; null for an array.</param>
    private sealed class Frame(string path, HashSet<string>? keys)
    {
        public string Path { get; } = path;

        public HashSet<string>? Keys { get; } = keys;

        /// <summary>The key last read, whose value comes next.</summary>
        public string Key { get; set; } = "";

        /// <summary>The next item's index, for an array.</summary>
        public int Index { get; set; }
    }

    /// <summary>
    /// The <c>invalid_argument</c> error for unknown keys, worded the same on every command.
    /// </summary>
    /// <param name="unknown">The unknown keys' paths, from <see cref="FindUnknown"/>.</param>
    /// <param name="schema">Which schema they are missing from, e.g. <c>the document type update schema</c>.</param>
    /// <param name="typed">
    /// True for a body the CLI reads into its own request (content, media, blueprints): the CLI
    /// would drop the keys, and <c>--allow-unknown-keys</c> drops them and carries on (ADR 0012).
    /// False for a schema noun's body, which is sent as written: Umbraco would ignore the keys,
    /// and the flag sends the body as it is (ADR 0011).
    /// </param>
    /// <returns>The exception to throw.</returns>
    public static InvalidInputException Error(
        IReadOnlyList<string> unknown,
        string schema,
        bool typed
    )
    {
        var them = unknown.Count == 1 ? "it" : "them";
        var consequence = typed
            ? $"The CLI would drop {them} before sending the body."
            : $"Umbraco would ignore {them}.";
        var allowEffect = typed ? $"drop {them} and carry on" : "send the body as it is";
        return new InvalidInputException(
            $"--json-body has {(unknown.Count == 1 ? "a key" : "keys")} {schema} does not define: "
                + $"{string.Join(", ", unknown)}. {consequence} Run with --schema to see the "
                + $"body's shape, or pass --allow-unknown-keys to {allowEffect}."
        );
    }

    /// <summary>A schema at some position, with the document its <c>$ref</c>s resolve in.</summary>
    /// <param name="Schema">The schema.</param>
    /// <param name="Document">The whole document.</param>
    private readonly record struct Candidate(JsonNode Schema, JsonNode Document);

    /// <summary>Checks one value against every schema that describes its position.</summary>
    /// <param name="value">The value; null for a JSON null.</param>
    /// <param name="candidates">The schemas describing it.</param>
    /// <param name="path">The value's JSON path.</param>
    /// <param name="unknown">Collects the unknown keys' paths.</param>
    private static void Walk(
        JsonNode? value,
        List<Candidate> candidates,
        string path,
        List<string> unknown
    )
    {
        if (value is null or JsonValue)
            return;

        var resolved = new List<Candidate>(candidates.Count);
        foreach (var candidate in candidates)
        {
            // A boolean schema (true) or a choice of several models says nothing about the keys
            // here: any of them may be legitimate, so nothing below is reported.
            if (Resolve(candidate) is not { } schema)
                return;
            resolved.Add(schema);
        }

        switch (value)
        {
            case JsonObject obj:
                if (!resolved.All(IsClosedObject))
                    return;
                foreach (var (key, child) in obj)
                {
                    var children = resolved
                        .Where(c => c.Schema["properties"]![key] is not null)
                        .Select(c => c with { Schema = c.Schema["properties"]![key]! })
                        .ToList();
                    if (children.Count == 0)
                        unknown.Add(Child(path, key));
                    else
                        Walk(child, children, Child(path, key), unknown);
                }
                break;
            case JsonArray array:
                if (resolved.Any(c => c.Schema["items"] is null))
                    return;
                var items = resolved.Select(c => c with { Schema = c.Schema["items"]! }).ToList();
                for (var i = 0; i < array.Count; i++)
                    Walk(array[i], items, $"{path}[{i}]", unknown);
                break;
        }
    }

    /// <summary>
    /// Follows <c>$ref</c>s and a single-model <c>oneOf</c> to the schema that describes a value.
    /// </summary>
    /// <param name="candidate">The schema and its document.</param>
    /// <returns>The concrete schema, or null when it does not constrain keys (a boolean schema, or a choice of models).</returns>
    private static Candidate? Resolve(Candidate candidate)
    {
        var schema = candidate.Schema;
        while (true)
        {
            if (schema is not JsonObject obj)
                return null;
            if (obj["$ref"] is JsonValue reference)
            {
                schema = Pointer(candidate.Document, reference.GetValue<string>());
                continue;
            }
            if (obj["oneOf"] is JsonArray oneOf)
            {
                var models = oneOf
                    .OfType<JsonObject>()
                    .Where(o => o["type"]?.GetValue<string>() != "null")
                    .ToList();
                if (models.Count != 1)
                    return null;
                schema = models[0];
                continue;
            }
            return candidate with { Schema = obj };
        }
    }

    /// <summary>Whether a schema lists its keys and allows no others.</summary>
    /// <param name="candidate">A resolved schema.</param>
    /// <returns>True for a closed object schema.</returns>
    private static bool IsClosedObject(Candidate candidate) =>
        candidate.Schema["properties"] is JsonObject
        && candidate.Schema["additionalProperties"] is JsonValue additional
        && additional.TryGetValue<bool>(out var allowed)
        && !allowed;

    /// <summary>Resolves a local JSON Pointer reference (<c>#/a/b</c>) against a document.</summary>
    /// <param name="document">The document.</param>
    /// <param name="reference">The reference.</param>
    /// <returns>The node it points at, or null when it points nowhere.</returns>
    internal static JsonNode? Pointer(JsonNode document, string reference)
    {
        JsonNode? node = document;
        foreach (
            var token in reference
                .TrimStart('#')
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(t =>
                    t.Replace("~1", "/", StringComparison.Ordinal)
                        .Replace("~0", "~", StringComparison.Ordinal)
                )
        )
            node = node switch
            {
                JsonObject o => o[token],
                JsonArray a
                    when int.TryParse(
                        token,
                        System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var i
                    )
                        && i < a.Count => a[i],
                _ => null,
            };
        return node;
    }

    /// <summary>
    /// A child key's JSON path: <c>$.name</c>, or <c>$['odd key']</c> when the key is not a plain
    /// identifier, so a key with a dot or a space in it reads unambiguously.
    /// </summary>
    /// <param name="path">The parent's path.</param>
    /// <param name="key">The key.</param>
    /// <returns>The child's path.</returns>
    private static string Child(string path, string key) =>
        key.Length > 0
        && (char.IsAsciiLetter(key[0]) || key[0] is '_' or '$')
        && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '$')
            ? $"{path}.{key}"
            : $"{path}['{key.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal)}']";
}
