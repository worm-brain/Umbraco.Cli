using System.CommandLine;
using System.Globalization;
using Umbraco.Community.Cli.Client;
using Umbraco.Community.Cli.Infrastructure;

namespace Umbraco.Community.Cli.Commands.Examine;

/// <summary>
/// Wires the read-only <c>searcher</c> noun (issue #121): list searchers and query one. Umbraco 17
/// and 18 answer through Examine, Umbraco 19 through Umbraco Search (ADR 0014).
/// </summary>
public static class SearcherCommand
{
    /// <summary>Builds the <c>searcher</c> noun with its verbs.</summary>
    /// <param name="executor">The shared command executor.</param>
    /// <returns>The configured command.</returns>
    public static Command Build(CommandExecutor executor)
    {
        var cmd = new Command(
            "searcher",
            "List searchers and query them.\n\n"
                + "Umbraco 17 and 18 query their Examine searchers; on Umbraco 19 every Umbraco "
                + "Search index is queried by its alias, and a result carries the item's name and "
                + "objectType instead of a score and fields."
        ).WithExamples("umbraco searcher query ExternalIndex --term news");
        cmd.Add(BuildList(executor));
        cmd.Add(BuildQuery(executor));
        return cmd;
    }

    private static Command BuildList(CommandExecutor executor)
    {
        var cmd = new Command(
            "list",
            "List the registered searchers.\n\n"
                + "On Umbraco 17 and 18 these are the Examine multi-searchers, a list that is often "
                + "empty (it is on Umbraco 17): every index can still be queried by its name - see "
                + "'umbraco indexer list'. On Umbraco 19 they are the index aliases."
        ).WithExamples("umbraco searcher list");
        var (skipOpt, takeOpt) = PagingOptions.Add(cmd);
        cmd.SetAction(
            (parseResult, ct) =>
                executor.RunPagedAsync(
                    parseResult,
                    (client, skip, take, c) => client.GetSearchersAsync(skip, take, c),
                    ["Name"],
                    s => new[] { s.Name },
                    parseResult.GetValue(skipOpt),
                    parseResult.GetValue(takeOpt),
                    ct
                )
        );
        return cmd;
    }

    private static Command BuildQuery(CommandExecutor executor)
    {
        var cmd = new Command(
            "query",
            "Query a searcher, or an index, for a term.\n\n"
                + "Give an index name from 'umbraco indexer list' (e.g. ExternalIndex), or its "
                + "searcherName (ExternalSearcher), which is mapped to the index when Umbraco does "
                + "not register it as a searcher. On Umbraco 19 give the index alias (e.g. "
                + "Umb_Content)."
        ).WithExamples(
            "umbraco searcher query ExternalIndex --term Docker",
            "umbraco searcher query ExternalSearcher --term news --take 10"
        );
        var nameArg = new Argument<string>("name")
        {
            Description = "An index name, or a searcher name.",
        };
        var termOpt = new Option<string>("--term")
        {
            Required = true,
            Description = "The query term.",
        };
        cmd.Add(nameArg);
        cmd.Add(termOpt);
        var (skipOpt, takeOpt) = PagingOptions.Add(cmd);
        cmd.SetAction(
            (parseResult, ct) =>
                executor.RunPagedAsync(
                    parseResult,
                    (client, skip, take, c) =>
                        client.QuerySearcherAsync(
                            parseResult.GetValue(nameArg)!,
                            parseResult.GetValue(termOpt)!,
                            skip,
                            take,
                            c
                        ),
                    QueryColumns,
                    parseResult.GetValue(skipOpt),
                    parseResult.GetValue(takeOpt),
                    ct
                )
        );
        return cmd;
    }

    /// <summary>
    /// The human table of a query's results. Examine results (Umbraco 17 and 18) have a score and
    /// no name, so they keep the <c>Id</c> and <c>Score</c> columns they always had. Umbraco
    /// Search results (19) have a name and no score (ADR 0015), so a <c>Name</c> column is added
    /// when any result has one, and <c>Score</c> is dropped when no result has one.
    /// </summary>
    /// <param name="results">The results to show.</param>
    /// <returns>The columns for those results.</returns>
    internal static TableColumns<SearchResultResponse> QueryColumns(
        IReadOnlyList<SearchResultResponse> results
    )
    {
        var withName = results.Any(r => r.Name is not null);
        var withScore = !withName || results.Any(r => r.Score is not null);
        var headers = new List<string> { "Id" };
        if (withName)
            headers.Add("Name");
        if (withScore)
            headers.Add("Score");
        return new TableColumns<SearchResultResponse>([.. headers], r =>
        {
            var cells = new List<string> { r.Id };
            if (withName)
                cells.Add(r.Name ?? "");
            if (withScore)
                cells.Add(r.Score?.ToString("0.###", CultureInfo.CurrentCulture) ?? "");
            return [.. cells];
        });
    }
}
