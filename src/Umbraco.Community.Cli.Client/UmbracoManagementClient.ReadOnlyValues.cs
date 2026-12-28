using System.Text.Json.Nodes;

namespace Umbraco.Community.Cli.Client;

/// <summary>
/// The current values an update body's read-only keys are compared with (#491, ADR 0017). They come
/// from the item the update has just read. The two things that read lacks, the parent and the type's
/// alias, are ones the read after the write needs as well, so each is read once and used for both:
/// the check adds no request.
/// </summary>
public sealed partial class UmbracoManagementClient
{
    private const string TypeIsFixed = "an item's type cannot be changed after it is created";
    private const string IdIsTheArgument = "the item to update is the <id> argument";

    private static readonly Dictionary<string, string> ContentRemedies = new()
    {
        ["id"] = IdIsTheArgument,
        ["name"] = "rename with variants[].name",
        ["documentType"] = TypeIsFixed,
        ["parent"] = "move with 'content move'",
        ["isPublished"] = "use 'content publish' or 'content unpublish'",
        ["isTrashed"] = "use 'content trash' or 'content restore'",
    };

    private static readonly Dictionary<string, string> MediaRemedies = new()
    {
        ["id"] = IdIsTheArgument,
        ["name"] = "rename with --name or variants[].name",
        ["mediaType"] = TypeIsFixed,
        ["parent"] = "move with 'media move'",
    };

    private static readonly Dictionary<string, string> BlueprintRemedies = new()
    {
        ["id"] = IdIsTheArgument,
        ["name"] = "rename with variants[].name",
        ["documentType"] = TypeIsFixed,
        ["parent"] = "move with 'document-blueprint move'",
    };

    /// <summary>
    /// Starts the parent read an update body with a <c>parent</c> needs before the write. Unlike
    /// the read behind <c>get</c>, a failure is not swallowed: a parent that could not be read
    /// would otherwise look like the root.
    /// </summary>
    /// <param name="given">The body's read-only keys, or null.</param>
    /// <param name="read">The parent read.</param>
    /// <returns>The read, for the check and for the read after the write; null when not needed.</returns>
    private static Task<ContentParentReference?>? ParentToCompare(
        JsonObject? given,
        Func<Task<ContentParentReference?>> read
    ) => given?.ContainsKey("parent") == true ? read() : null;

    /// <summary>Refuses the update when a read-only key in its body differs from the item.</summary>
    /// <param name="given">The body's read-only keys, or null when it was not a body.</param>
    /// <param name="item">The item as the server returned it; left unchanged.</param>
    /// <param name="typeKey"><c>documentType</c> or <c>mediaType</c>.</param>
    /// <param name="aliasOf">The cached type alias lookup.</param>
    /// <param name="parent">The read from <see cref="ParentToCompare"/>.</param>
    /// <param name="derived">The values <c>get</c> derives for this kind of item, beyond its name.</param>
    /// <param name="remedies">What to do instead, per key.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when every key matches.</returns>
    /// <exception cref="InvalidArgumentException">A key differs, or its value could not be compared.</exception>
    private static async Task CheckReadOnlyValuesAsync(
        JsonObject? given,
        JsonObject item,
        string typeKey,
        Func<Guid, CancellationToken, Task<string?>> aliasOf,
        Task<ContentParentReference?>? parent,
        JsonObject derived,
        IReadOnlyDictionary<string, string> remedies,
        CancellationToken ct
    )
    {
        if (given is not { Count: > 0 })
            return;

        given = given.DeepClone().AsObject();
        var current = item.DeepClone().AsObject();
        foreach (var (key, value) in derived)
            current[key] = value?.DeepClone();
        current["name"] ??= FirstVariant(item)?["name"]?.DeepClone();
        if (parent is not null)
            current["parent"] = await parent is { } p
                ? new JsonObject { ["id"] = p.Id.ToString() }
                : null;

        if (
            given[typeKey] is JsonObject givenType
            && givenType["alias"] is not null
            && current[typeKey] is JsonObject type
            && Guid.TryParse(type["id"]?.ToString(), out var typeId)
        )
        {
            if (await aliasOf(typeId, ct) is { } alias)
                type["alias"] = alias;
            // The id identifies the type on its own, so an alias this user may not read is no
            // reason to refuse a body that carries both.
            else if (givenType["id"] is not null)
                givenType.Remove("alias");
            else
                throw new InvalidArgumentException(
                    $"--json-body names the type by alias, but the item's own alias could not be "
                        + $"read to compare it with. Leave $.{typeKey} out, or give its id."
                );
        }

        ReadOnlyValues.Check(given, current, remedies);
    }

    /// <summary>The variant <c>get</c> takes an item's name and dates from.</summary>
    private static JsonNode? FirstVariant(JsonObject item) =>
        item["variants"] is JsonArray { Count: > 0 } variants ? variants[0] : null;

    /// <summary>
    /// The dates <c>get</c> shows at the top level of a document or media item. It prints a missing
    /// creation date as the zero date, so the same stands in for it here.
    /// </summary>
    /// <param name="item">The item as the server returned it.</param>
    /// <returns>The derived values.</returns>
    private static JsonObject DerivedDates(JsonObject item) =>
        new()
        {
            ["createDate"] = FirstVariant(item)?["createDate"]?.DeepClone()
                ?? JsonValue.Create(default(DateTimeOffset).ToString("O")),
            ["updateDate"] = FirstVariant(item)?["updateDate"]?.DeepClone(),
        };

    /// <summary>What <c>content get</c> derives for a document: its dates and publication state.</summary>
    /// <param name="document">The document as the server returned it.</param>
    /// <returns>The derived values.</returns>
    private static JsonObject DerivedContentValues(JsonObject document)
    {
        var derived = DerivedDates(document);
        derived["isPublished"] = (document["variants"] as JsonArray ?? []).Any(v =>
            v?["state"]?.ToString() is "Published" or "PublishedPendingChanges"
        );
        derived["isTrashed"] = document["isTrashed"]?.DeepClone() ?? false;
        return derived;
    }
}
