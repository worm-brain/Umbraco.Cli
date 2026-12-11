using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Kiota.Abstractions.Serialization;
using Microsoft.Kiota.Serialization.Json;

namespace Umbraco.Community.Cli.Client;

/// <summary>
/// The user-group fields that newer Umbraco majors added to the create and update bodies and that
/// the generated client (built from the 17 spec) does not model (ADR 0013). A user-group PUT replaces
/// the whole group, so a body without them would reset them; and Umbraco 19 refuses a create or
/// update without <c>hasAccessToInvariantForVariant</c> (400). Older majors ignore keys they do
/// not know, so the same body works on 17, 18 and 19 without a version check.
/// </summary>
internal static class UserGroupServerFields
{
    /// <summary>
    /// Umbraco 19's per-group replacement for the removed <c>AllowEditInvariantFromNonDefault</c>
    /// setting; required on create and update.
    /// </summary>
    public const string InvariantForVariant = "hasAccessToInvariantForVariant";

    /// <summary>
    /// The fields an update carries over from the group as read when the body leaves them out:
    /// the 19 flag above, and the element (18+) and blueprint (19) start-node access.
    /// </summary>
    private static readonly string[] Carried =
    [
        InvariantForVariant,
        "elementRootAccess",
        "elementStartNode",
        "documentBlueprintRootAccess",
        "documentBlueprintStartNode",
    ];

    /// <summary>
    /// Fills in the fields <paramref name="body"/> leaves out: each one <paramref name="current"/>
    /// has is copied from it, and <c>hasAccessToInvariantForVariant</c> then defaults to
    /// <c>true</c>, which matches the behaviour before Umbraco 19 (editing invariant properties
    /// from any variant) and the built-in groups on a new 19 site. A field the body sets is never
    /// changed.
    /// </summary>
    /// <param name="body">The create or update body; changed in place.</param>
    /// <param name="current">The group as read from the server, or null for a create.</param>
    /// <returns><paramref name="body"/>.</returns>
    public static JsonObject Complete(JsonObject body, JsonObject? current)
    {
        foreach (var field in Carried)
        {
            if (
                !body.ContainsKey(field)
                && current is not null
                && current.TryGetPropertyValue(field, out var value)
            )
                body[field] = value?.DeepClone();
        }
        if (!body.ContainsKey(InvariantForVariant))
            body[InvariantForVariant] = true;
        return body;
    }

    /// <summary>Serializes a generated model to a JSON object, as Kiota would send it.</summary>
    /// <param name="model">The generated request model.</param>
    /// <returns>The model's JSON body.</returns>
    /// <exception cref="InvalidOperationException">The model did not serialize to a JSON object.</exception>
    public static JsonObject ToJson(IParsable model)
    {
        using var writer = new JsonSerializationWriter();
        writer.WriteObjectValue(null, model);
        using var stream = writer.GetSerializedContent();
        return JsonNode.Parse(stream) as JsonObject
            ?? throw new InvalidOperationException(
                "The request model did not serialize to a JSON object."
            );
    }

    /// <summary>Reads a generated model from a raw JSON body.</summary>
    /// <typeparam name="T">The generated model type.</typeparam>
    /// <param name="body">The JSON body as read.</param>
    /// <param name="factory">The model's discriminator factory (<c>T.CreateFromDiscriminatorValue</c>).</param>
    /// <returns>The model, or null when the body is JSON null.</returns>
    public static T? FromJson<T>(JsonNode body, ParsableFactory<T> factory)
        where T : IParsable =>
        new JsonParseNode(JsonElement.Parse(body.ToJsonString())).GetObjectValue(factory);
}
