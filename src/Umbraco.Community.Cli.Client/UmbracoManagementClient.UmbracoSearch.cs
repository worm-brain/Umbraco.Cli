using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Abstractions.Serialization;
using Gen = Umbraco.Community.Cli.Client.Generated.Models;

namespace Umbraco.Community.Cli.Client;

/// <summary>
/// The Umbraco 19 side of the <c>indexer</c> and <c>searcher</c> calls (ADR 0014). Umbraco 19
/// replaced Examine management with Umbraco Search: <c>search/indexes</c>,
/// <c>search/indexes/{indexAlias}</c>, <c>search/rebuild</c> and <c>search/search</c>. The
/// generated client is built from the 17 spec, which has none of them, so they are sent as raw
/// JSON through the same adapter, and mapped onto the records the Examine calls return.
/// </summary>
public sealed partial class UmbracoManagementClient
{
    /// <summary>The Umbraco Search endpoints' base path, relative to the host root.</summary>
    private const string SearchRoot = ApiRoot + "/search";

    /// <summary>
    /// The error mapping for the Umbraco Search endpoints, which answer an unknown index alias
    /// with a bare JSON string rather than a ProblemDetails body.
    /// </summary>
    private static readonly Dictionary<string, ParsableFactory<IParsable>> SearchErrorMapping =
        new() { { "4XX", SearchErrorBody.Create }, { "5XX", SearchErrorBody.Create } };

    /// <summary>Lists the Umbraco Search indexes, paged on this side: the endpoint takes no paging.</summary>
    /// <param name="skip">Number of indexes to skip.</param>
    /// <param name="take">Maximum number of indexes to return.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The page of indexes, with the total count.</returns>
    private Task<UmbracoResponse<PagedResponse<IndexResponse>>> GetSearchIndexesAsync(
        int skip,
        int take,
        CancellationToken ct
    ) => GuardedApiAsync(ct, async () =>
        {
            var indexes = ReadSearchIndexes(await SendSearchAsync(Method.GET, "indexes", null, ct));
            return new PagedResponse<IndexResponse>
            {
                Total = indexes.Count,
                Items = indexes.Skip(skip).Take(take).ToList(),
            };
        });

    /// <summary>Gets one Umbraco Search index by alias.</summary>
    /// <param name="alias">The index alias.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The index, or a 404 failure naming the alias.</returns>
    private Task<UmbracoResponse<IndexResponse>> GetSearchIndexAsync(
        string alias,
        CancellationToken ct
    ) => GuardedApiAsync(ct, async () =>
        {
            var body = await IndexNotFoundAs404Async(alias, () =>
                SendSearchAsync(Method.GET, $"indexes/{Uri.EscapeDataString(alias)}", null, ct)
            );
            return MapSearchIndex(body);
        });

    /// <summary>
    /// Starts a rebuild of one Umbraco Search index. Umbraco answers an unknown alias with a 400
    /// and its own message, which is kept.
    /// </summary>
    /// <param name="alias">The index alias.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><see cref="Empty.Value"/> once Umbraco accepted the rebuild.</returns>
    private Task<UmbracoResponse<Empty>> RebuildSearchIndexAsync(
        string alias,
        CancellationToken ct
    ) => GuardedApiAsync(ct, async () =>
        {
            await SendSearchAsync(
                Method.PUT,
                $"rebuild?indexAlias={Uri.EscapeDataString(alias)}",
                null,
                ct
            );
            return Empty.Value;
        });

    /// <summary>
    /// Lists the searchers on Umbraco 19: every index is searched by its own alias, so they are
    /// the index aliases.
    /// </summary>
    /// <param name="skip">Number of searchers to skip.</param>
    /// <param name="take">Maximum number of searchers to return.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The page of searchers, with the total count.</returns>
    private async Task<UmbracoResponse<PagedResponse<SearcherResponse>>> GetSearchSearchersAsync(
        int skip,
        int take,
        CancellationToken ct
    ) =>
        (await GetSearchIndexesAsync(skip, take, ct)).Map(
            page => new PagedResponse<SearcherResponse>
            {
                Total = page.Total,
                Items = page.Items.Select(i => new SearcherResponse { Name = i.Name }).ToList(),
            }
        );

    /// <summary>Searches one Umbraco Search index for a term.</summary>
    /// <param name="alias">The index alias.</param>
    /// <param name="term">The query term.</param>
    /// <param name="skip">Number of results to skip.</param>
    /// <param name="take">Maximum number of results to return.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The page of results, or a 404 failure naming the alias.</returns>
    private Task<UmbracoResponse<PagedResponse<SearchResultResponse>>> QuerySearchIndexAsync(
        string alias,
        string term,
        int skip,
        int take,
        CancellationToken ct
    ) => GuardedApiAsync(ct, async () =>
        {
            var request = new JsonObject { ["indexAlias"] = alias, ["query"] = term };
            var body = await IndexNotFoundAs404Async(alias, () =>
                SendSearchAsync(Method.POST, $"search?skip={skip}&take={take}", request, ct)
            );
            var documents =
                body["documents"] as JsonArray
                ?? throw new UnexpectedResponseException(
                    "POST search/search returned no documents."
                );
            return new PagedResponse<SearchResultResponse>
            {
                Total = (int)(body["total"]?.GetValue<long>() ?? documents.Count),
                Items = documents
                    .OfType<JsonObject>()
                    .Select(d => new SearchResultResponse
                    {
                        Id = d["id"]?.GetValue<string>() ?? "",
                        Name = d["name"]?.GetValue<string>(),
                        ObjectType = d["objectType"]?.GetValue<string>(),
                    })
                    .ToList(),
            };
        });

    /// <summary>
    /// Runs a call naming an index and turns Umbraco's 404 for an unknown alias into one that
    /// names it; Umbraco's own message does not.
    /// </summary>
    /// <param name="alias">The index alias the call names.</param>
    /// <param name="call">The call.</param>
    /// <returns>The call's response body.</returns>
    /// <exception cref="ApiException">A 404 naming the alias, or the call's own failure.</exception>
    private static async Task<JsonNode> IndexNotFoundAs404Async(
        string alias,
        Func<Task<JsonNode>> call
    )
    {
        try
        {
            return await call();
        }
        catch (ApiException ex) when (ex.ResponseStatusCode == 404)
        {
            throw NotFound($"No index found with name '{alias}'.");
        }
    }

    /// <summary>
    /// Sends one request to an Umbraco Search endpoint and reads the JSON response. The request
    /// goes through the CLI's HTTP pipeline like every other call (bearer token, 401 refresh,
    /// <c>--readonly</c> / <c>--dry-run</c>).
    /// </summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="path">The path under <c>search/</c>, with any query string.</param>
    /// <param name="body">The JSON request body, or null for none.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The response body; an empty object when there is none (a rebuild's 200).</returns>
    private async Task<JsonNode> SendSearchAsync(
        Method method,
        string path,
        JsonNode? body,
        CancellationToken ct
    )
    {
        var request = new RequestInformation
        {
            HttpMethod = method,
            URI = RawUri($"{SearchRoot}/{path}"),
        };
        request.Headers.TryAdd("Accept", "application/json");
        if (body is not null)
            request.SetStreamContent(
                new MemoryStream(Encoding.UTF8.GetBytes(body.ToJsonString())),
                "application/json"
            );

        var stream = await _adapter.SendPrimitiveAsync<Stream>(request, SearchErrorMapping, ct);
        if (stream is null)
            return new JsonObject();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var text = await reader.ReadToEndAsync(ct);
        return string.IsNullOrWhiteSpace(text)
            ? new JsonObject()
            : JsonNode.Parse(text) ?? new JsonObject();
    }

    /// <summary>Reads the indexes out of a <c>search/indexes</c> response.</summary>
    /// <param name="body">The response body.</param>
    /// <returns>The mapped indexes.</returns>
    /// <exception cref="UnexpectedResponseException">The body has no <c>items</c> array.</exception>
    private static List<IndexResponse> ReadSearchIndexes(JsonNode body) =>
        (
            body["items"] as JsonArray
            ?? throw new UnexpectedResponseException("GET search/indexes returned no items.")
        )
            .OfType<JsonObject>()
            .Select(MapSearchIndex)
            .ToList();

    /// <summary>
    /// Maps an Umbraco Search index onto the record the Examine calls return. Umbraco Search
    /// reports no field count, rebuild flag, searcher or health message, so those stay null.
    /// </summary>
    /// <param name="index">One index as Umbraco 19 returns it.</param>
    /// <returns>The mapped index.</returns>
    /// <exception cref="UnexpectedResponseException">The index has no alias.</exception>
    private static IndexResponse MapSearchIndex(JsonNode index) =>
        new()
        {
            Name = index["indexAlias"]?.GetValue<string>()
                ?? throw new UnexpectedResponseException(
                    "Umbraco Search returned an index with no indexAlias."
                ),
            HealthStatus = index["healthStatus"]?.GetValue<string>(),
            DocumentCount = index["documentCount"]?.GetValue<long>() ?? 0,
            ProviderName = index["providerName"]?.GetValue<string>(),
        };
}

/// <summary>
/// An error from an Umbraco Search endpoint. Umbraco answers an unknown index alias with a bare
/// JSON string ("Could not resolve the indexer for the specified index.") rather than a
/// ProblemDetails body, and the ProblemDetails mapping would drop it. A string body becomes this
/// exception's message; any other body is still read as a ProblemDetails.
/// </summary>
internal sealed class SearchErrorBody : ApiException, IParsable
{
    /// <summary>Creates the error carrying Umbraco's message.</summary>
    /// <param name="message">The string Umbraco returned.</param>
    private SearchErrorBody(string message)
        : base(message) { }

    /// <summary>The error factory Kiota calls with the error response's root parse node.</summary>
    /// <param name="node">The root of the error body.</param>
    /// <returns>This error for a non-empty string body, otherwise a ProblemDetails.</returns>
    internal static IParsable Create(IParseNode node) =>
        node.GetStringValue() is { Length: > 0 } message
            ? new SearchErrorBody(message)
            : Gen.ProblemDetails.CreateFromDiscriminatorValue(node);

    /// <inheritdoc />
    public IDictionary<string, Action<IParseNode>> GetFieldDeserializers() =>
        new Dictionary<string, Action<IParseNode>>();

    /// <inheritdoc />
    public void Serialize(ISerializationWriter writer) { }
}
