namespace Umbraco.Community.Cli.Client;

/// <summary>
/// Examine resources on <see cref="UmbracoManagementClient"/> (issue #121): indexes (list/get/rebuild)
/// and searchers (list/query). Index and searcher keys are string names, not GUIDs.
/// <para>
/// Umbraco 19 replaced Examine management with Umbraco Search and removed the <c>indexer</c> and
/// <c>searcher</c> endpoints (ADR 0013), so on 19 and later every call here fails with
/// <see cref="ExamineRemovedMessage"/> before anything is sent.
/// </para>
/// </summary>
public sealed partial class UmbracoManagementClient
{
    /// <inheritdoc />
    public async Task<UmbracoResponse<PagedResponse<IndexResponse>>> GetIndexersAsync(
        int skip = 0,
        int take = 100,
        CancellationToken ct = default
    ) =>
        ExamineRemoved<PagedResponse<IndexResponse>>(await GetServerVersionAsync(ct))
        ?? await GuardedApiAsync(ct, async () =>
        {
            var paged = await _api.Umbraco.Management.Api.V1.Indexer.GetAsync(
                c =>
                {
                    c.QueryParameters.Skip = skip;
                    c.QueryParameters.Take = take;
                },
                ct
            );
            return new PagedResponse<IndexResponse>
            {
                Total = (int)(paged?.Total ?? 0),
                Items = (paged?.Items ?? []).Select(MapIndex).ToList(),
            };
        });

    /// <inheritdoc />
    public async Task<UmbracoResponse<IndexResponse>> GetIndexerAsync(
        string name,
        CancellationToken ct = default
    ) =>
        ExamineRemoved<IndexResponse>(await GetServerVersionAsync(ct))
        ?? await GuardedApiAsync(ct, async () =>
        {
            // A 200 with no body is not an indexer (#119).
            var i = await _api
                .Umbraco.Management.Api.V1.Indexer[name]
                .GetAsync(cancellationToken: ct)
                ?? throw NotFound($"No indexer found with name '{name}'.");
            return MapIndex(i);
        });

    /// <inheritdoc />
    public async Task<UmbracoResponse<Empty>> RebuildIndexAsync(
        string name,
        CancellationToken ct = default
    ) =>
        ExamineRemoved<Empty>(await GetServerVersionAsync(ct))
        ?? await GuardedApiAsync(ct, async () =>
        {
            await _api
                .Umbraco.Management.Api.V1.Indexer[name]
                .Rebuild.PostAsync(cancellationToken: ct);
            return Empty.Value;
        });

    /// <inheritdoc />
    public async Task<UmbracoResponse<PagedResponse<SearcherResponse>>> GetSearchersAsync(
        int skip = 0,
        int take = 100,
        CancellationToken ct = default
    ) =>
        ExamineRemoved<PagedResponse<SearcherResponse>>(await GetServerVersionAsync(ct))
        ?? await GuardedApiAsync(ct, async () =>
        {
            var paged = await _api.Umbraco.Management.Api.V1.Searcher.GetAsync(
                c =>
                {
                    c.QueryParameters.Skip = skip;
                    c.QueryParameters.Take = take;
                },
                ct
            );
            return new PagedResponse<SearcherResponse>
            {
                Total = (int)(paged?.Total ?? 0),
                Items = (paged?.Items ?? [])
                    .Select(s => new SearcherResponse { Name = s.Name ?? "" })
                    .ToList(),
            };
        });

    /// <inheritdoc />
    /// <remarks>
    /// #244: on Umbraco 17 <c>GET /searcher</c> is empty and an index's <c>searcherName</c>
    /// (e.g. <c>ExternalSearcher</c>) is a 404, while the <b>index</b> name (<c>ExternalIndex</c>)
    /// works, because Umbraco falls back to the index's own searcher. So a 404 on a name that is
    /// some index's <c>searcherName</c> is retried with that index's name.
    /// </remarks>
    public async Task<UmbracoResponse<PagedResponse<SearchResultResponse>>> QuerySearcherAsync(
        string name,
        string term,
        int skip = 0,
        int take = 100,
        CancellationToken ct = default
    )
    {
        if (
            ExamineRemoved<PagedResponse<SearchResultResponse>>(await GetServerVersionAsync(ct)) is
            { } removed
        )
            return removed;

        var result = await QueryAsync(name);
        if (result.StatusCode != 404)
            return result;

        var indexes = await GetIndexersAsync(0, 100, ct);
        var index = indexes.Data?.Items.FirstOrDefault(i =>
            string.Equals(i.SearcherName, name, StringComparison.OrdinalIgnoreCase)
        );
        return index is null ? result : await QueryAsync(index.Name);

        Task<UmbracoResponse<PagedResponse<SearchResultResponse>>> QueryAsync(string searcher) =>
            QueryOneSearcherAsync(searcher, term, skip, take, ct);
    }

    /// <summary>Queries one searcher (or index) by the exact name Umbraco registered it under.</summary>
    private Task<UmbracoResponse<PagedResponse<SearchResultResponse>>> QueryOneSearcherAsync(
        string name,
        string term,
        int skip,
        int take,
        CancellationToken ct
    ) => GuardedApiAsync(ct, async () =>
        {
            var paged = await _api
                .Umbraco.Management.Api.V1.Searcher[name]
                .Query.GetAsync(
                    c =>
                    {
                        c.QueryParameters.Term = term;
                        c.QueryParameters.Skip = skip;
                        c.QueryParameters.Take = take;
                    },
                    ct
                );
            return new PagedResponse<SearchResultResponse>
            {
                Total = (int)(paged?.Total ?? 0),
                Items = (paged?.Items ?? [])
                    .Select(r => new SearchResultResponse
                    {
                        Id = r.Id ?? "",
                        Score = r.Score ?? 0f,
                        Fields = (r.Fields ?? [])
                            .Select(f => new SearchResultField
                            {
                                Name = f.Name ?? "",
                                Values = f.Values ?? [],
                            })
                            .ToList(),
                    })
                    .ToList(),
            };
        });

    /// <summary>The failure message for an Examine call on Umbraco 19 or later.</summary>
    internal const string ExamineRemovedMessage =
        "Umbraco 19 replaced Examine management with Umbraco Search and removed the indexer and "
        + "searcher endpoints, so the 'indexer' and 'searcher' commands work on Umbraco 17 and 18 "
        + "only. On Umbraco 19, manage indexes under Settings > Search in the backoffice.";

    /// <summary>
    /// The failure for an Examine call when the server's major has no Examine endpoints (19+), so
    /// nothing is sent; null when the call can go ahead (17, 18, or an unknown version, which
    /// still tries).
    /// </summary>
    /// <typeparam name="T">The call's payload type.</typeparam>
    /// <param name="serverVersion">The server's version from <c>server/information</c>, or null.</param>
    /// <returns>The failure, or null.</returns>
    internal static UmbracoResponse<T>? ExamineRemoved<T>(string? serverVersion) =>
        VersionSupport.MajorOf(serverVersion) >= 19
            ? UmbracoResponse<T>.Failure(0, ExamineRemovedMessage, FailureCategory.RequestRejected)
            : null;

    /// <summary>Maps a generated index model to the command-facing DTO.</summary>
    /// <param name="i">The generated model.</param>
    /// <returns>The mapped <see cref="IndexResponse"/>.</returns>
    private static IndexResponse MapIndex(Generated.Models.IndexResponseModel i) =>
        new()
        {
            Name = i.Name ?? "",
            // HealthStatus is an object ({status, message}); ToString() on it printed the .NET
            // type name (#243). Read the enum and the message out of it.
            HealthStatus = i.HealthStatus?.Status?.ToString(),
            HealthMessage = i.HealthStatus?.Message,
            DocumentCount = i.DocumentCount ?? 0,
            FieldCount = i.FieldCount ?? 0,
            CanRebuild = i.CanRebuild ?? false,
            SearcherName = i.SearcherName,
        };
}
