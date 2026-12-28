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

    /// <summary>Sets <c>hasAccessToInvariantForVariant</c> on a body when the caller gave a value.</summary>
    /// <param name="body">The create or update body; changed in place.</param>
    /// <param name="value">The value to send, or null to leave the body as it is.</param>
    /// <returns><paramref name="body"/>.</returns>
    public static JsonObject Set(JsonObject body, bool? value)
    {
        if (value is { } v)
            body[InvariantForVariant] = v;
        return body;
    }

    /// <summary>
    /// The failure for a request that sets <c>hasAccessToInvariantForVariant</c> on a server older
    /// than Umbraco 19, which would ignore it and report success (ADR 0014); null when the request
    /// can go ahead (the field not set, 19 or later, or an unknown version, which still sends).
    /// </summary>
    /// <typeparam name="T">The call's payload type.</typeparam>
    /// <param name="requested">The value the caller set, or null.</param>
    /// <param name="serverVersion">The server's version from <c>server/information</c>, or null.</param>
    /// <returns>A <c>request_rejected</c> failure, or null.</returns>
    public static UmbracoResponse<T>? InvariantForVariantUnsupported<T>(
        bool? requested,
        string? serverVersion
    ) =>
        requested is not null && VersionSupport.MajorOf(serverVersion) < 19
            ? UmbracoResponse<T>.Failure(
                0,
                $"Umbraco {VersionSupport.MajorOf(serverVersion)} has no per-group invariant-for-variant "
                    + "access: it was added in "
                    + "Umbraco 19. Before 19 the Umbraco:CMS:Content:AllowEditInvariantFromNonDefault "
                    + "setting in appsettings decides it for every group.",
                FailureCategory.RequestRejected
            )
            : null;

    /// <summary>
    /// Adds the newer majors' access fields, as the server returned them, to a group mapped from
    /// the generated model (which drops them). A field the server did not return stays null, so it
    /// is left out of the output on majors that lack it.
    /// </summary>
    /// <param name="group">The group mapped from the generated model.</param>
    /// <param name="raw">The same group as read.</param>
    /// <returns>The group with the fields filled in.</returns>
    public static UserGroupResponse WithServerFields(UserGroupResponse group, JsonObject raw) =>
        group with
        {
            HasAccessToInvariantForVariant = Flag(raw, InvariantForVariant),
            ElementRootAccess = Flag(raw, "elementRootAccess"),
            ElementStartNode = StartNode(raw, "elementStartNode"),
            DocumentBlueprintRootAccess = Flag(raw, "documentBlueprintRootAccess"),
            DocumentBlueprintStartNode = StartNode(raw, "documentBlueprintStartNode"),
        };

    /// <summary>A boolean field of a raw group, or null when it is absent or not a boolean.</summary>
    /// <param name="raw">The raw group.</param>
    /// <param name="field">The field name.</param>
    /// <returns>The value, or null.</returns>
    private static bool? Flag(JsonObject raw, string field) =>
        raw[field] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    /// <summary>The id of a raw group's <c>{ "id": ... }</c> start-node field, or null for none.</summary>
    /// <param name="raw">The raw group.</param>
    /// <param name="field">The field name.</param>
    /// <returns>The id, or null.</returns>
    private static Guid? StartNode(JsonObject raw, string field) =>
        raw[field]?["id"] is JsonValue v
        && v.TryGetValue<string>(out var s)
        && Guid.TryParse(s, out var id)
            ? id
            : null;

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
