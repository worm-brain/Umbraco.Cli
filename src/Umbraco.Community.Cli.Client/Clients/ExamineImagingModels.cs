using System.Text.Json.Serialization;

namespace Umbraco.Community.Cli.Client;

// Command-facing records for the search indexes (indexer/searcher) and imaging (issue #121).
// One shape serves Examine (Umbraco 17 and 18) and Umbraco Search (19, ADR 0014): a field one
// side does not provide is null, and null fields are left out of the output, so the 17/18
// output is unchanged.

/// <summary>A search index: an Examine index on Umbraco 17 and 18, an Umbraco Search index on 19.</summary>
public record IndexResponse
{
    /// <summary>The index name (its key); on Umbraco 19 the index alias.</summary>
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    /// <summary>The index health status (e.g. Healthy, Unhealthy, Rebuilding).</summary>
    [JsonPropertyName("healthStatus")]
    public string? HealthStatus { get; init; }

    /// <summary>Umbraco's explanation of the health status, when it gives one (usually only when unhealthy).</summary>
    [JsonPropertyName("healthMessage")]
    public string? HealthMessage { get; init; }

    /// <summary>The number of documents in the index.</summary>
    [JsonPropertyName("documentCount")]
    public long DocumentCount { get; init; }

    /// <summary>The number of fields in the index; null on Umbraco 19, which does not report it.</summary>
    [JsonPropertyName("fieldCount")]
    public int? FieldCount { get; init; }

    /// <summary>Whether the index can be rebuilt; null on Umbraco 19, which does not report it.</summary>
    [JsonPropertyName("canRebuild")]
    public bool? CanRebuild { get; init; }

    /// <summary>The name of the searcher that reads this index; null on Umbraco 19, where the index alias is the searcher's key.</summary>
    [JsonPropertyName("searcherName")]
    public string? SearcherName { get; init; }

    /// <summary>The Umbraco Search provider that holds the index (Umbraco 19 only; null on 17 and 18).</summary>
    [JsonPropertyName("providerName")]
    public string? ProviderName { get; init; }
}

/// <summary>A searcher: a registered Examine searcher on Umbraco 17 and 18, an index alias on 19.</summary>
public record SearcherResponse
{
    /// <summary>The searcher name (its key).</summary>
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";
}

/// <summary>A single search result from a searcher query (issue #121).</summary>
public record SearchResultResponse
{
    /// <summary>The result document id: an Examine id string on 17 and 18, the item's key (a GUID) on 19.</summary>
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    /// <summary>The relevance score; null on Umbraco 19, which does not return one.</summary>
    [JsonPropertyName("score")]
    public float? Score { get; init; }

    /// <summary>The indexed fields returned with the result; null on Umbraco 19, which returns none.</summary>
    [JsonPropertyName("fields")]
    public IReadOnlyList<SearchResultField>? Fields { get; init; }

    /// <summary>The item's name (Umbraco 19 only; on 17 and 18 it is among the fields).</summary>
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    /// <summary>The item's kind, such as <c>Document</c> or <c>Media</c> (Umbraco 19 only).</summary>
    [JsonPropertyName("objectType")]
    public string? ObjectType { get; init; }
}

/// <summary>One field of a search result (issue #121).</summary>
public record SearchResultField
{
    /// <summary>The field name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    /// <summary>The field's values.</summary>
    [JsonPropertyName("values")]
    public IReadOnlyList<string> Values { get; init; } = [];
}

/// <summary>The resized URLs for one media item (issue #121).</summary>
public record MediaResizeUrlResponse
{
    /// <summary>The media item id.</summary>
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    /// <summary>The resized URLs, one per culture.</summary>
    [JsonPropertyName("urls")]
    public IReadOnlyList<MediaResizeUrl> Urls { get; init; } = [];
}

/// <summary>A single resized media URL for a culture (issue #121).</summary>
public record MediaResizeUrl
{
    /// <summary>The culture the URL applies to, if any.</summary>
    [JsonPropertyName("culture")]
    public string? Culture { get; init; }

    /// <summary>The resized image URL.</summary>
    [JsonPropertyName("url")]
    public string? Url { get; init; }
}

/// <summary>The crop mode for image resizing (issue #121).</summary>
public enum ImageResizeMode
{
    /// <summary>Crop to fill the target dimensions.</summary>
    Crop,

    /// <summary>Resize so the image fits within the target dimensions.</summary>
    Max,

    /// <summary>Stretch to the target dimensions (ignores aspect ratio).</summary>
    Stretch,

    /// <summary>Pad to the target dimensions.</summary>
    Pad,

    /// <summary>Box-pad to the target dimensions.</summary>
    BoxPad,

    /// <summary>Resize so the image covers at least the target dimensions.</summary>
    Min,
}
