using System.CommandLine;
using System.Globalization;
using Umbraco.Community.Cli.Client;
using Umbraco.Community.Cli.Infrastructure;

namespace Umbraco.Community.Cli.Commands.Examine;

/// <summary>
/// Wires the <c>indexer</c> noun (issue #121): list Examine indexes, inspect one, and rebuild.
/// <c>rebuild</c> is an expensive server-side action, so it is confirmation-gated. Umbraco 17 and 18
/// answer through Examine, Umbraco 19 through Umbraco Search (ADR 0014).
/// </summary>
public static class IndexerCommand
{
    /// <summary>Builds the <c>indexer</c> noun with its verbs.</summary>
    /// <param name="executor">The shared command executor.</param>
    /// <returns>The configured command.</returns>
    public static Command Build(CommandExecutor executor)
    {
        var cmd = new Command(
            "indexer",
            "List, inspect, and rebuild search indexes.\n\n"
                + "Umbraco 17 and 18 list their Examine indexes; Umbraco 19 lists its Umbraco Search "
                + "indexes, named by index alias (e.g. Umb_Content), without fieldCount, canRebuild "
                + "or searcherName."
        ).WithExamples("umbraco indexer list", "umbraco indexer rebuild ExternalIndex --yes");
        cmd.Add(BuildList(executor));
        cmd.Add(BuildGet(executor));
        cmd.Add(BuildRebuild(executor));
        return cmd;
    }

    private static Command BuildList(CommandExecutor executor)
    {
        var cmd = new Command("list", "List the search indexes.").WithExamples(
            "umbraco indexer list",
            "umbraco indexer list --output json"
        );
        var (skipOpt, takeOpt) = PagingOptions.Add(cmd);
        cmd.SetAction(
            (parseResult, ct) =>
                executor.RunPagedAsync(
                    parseResult,
                    (client, skip, take, c) => client.GetIndexersAsync(skip, take, c),
                    ["Name", "Health", "Documents", "CanRebuild"],
                    i =>
                        new[]
                        {
                            i.Name,
                            i.HealthStatus ?? "",
                            i.DocumentCount.ToString(CultureInfo.CurrentCulture),
                            i.CanRebuild?.ToString() ?? "",
                        },
                    parseResult.GetValue(skipOpt),
                    parseResult.GetValue(takeOpt),
                    ct
                )
        );
        return cmd;
    }

    private static Command BuildGet(CommandExecutor executor)
    {
        var cmd = new Command("get", "Get an index by name.").WithExamples(
            "umbraco indexer get ExternalIndex"
        );
        var nameArg = new Argument<string>("name")
        {
            Description = "Index name (the index alias on Umbraco 19).",
        };
        cmd.Add(nameArg);
        cmd.SetAction(
            (parseResult, ct) =>
                executor.RunObjectAsync(
                    parseResult,
                    (client, c) => client.GetIndexerAsync(parseResult.GetValue(nameArg)!, c),
                    ct
                )
        );
        return cmd;
    }

    private static Command BuildRebuild(CommandExecutor executor)
    {
        var cmd = new Command("rebuild", "Rebuild an index by name (expensive).")
            .WithExamples("umbraco indexer rebuild ExternalIndex")
            .Mutating();
        var nameArg = new Argument<string>("name")
        {
            Description = "Index name (the index alias on Umbraco 19).",
        };
        cmd.Add(nameArg);
        cmd.SetAction(
            (parseResult, ct) =>
                executor.RunMessageAsync(
                    parseResult,
                    (client, c) =>
                        client
                            .RebuildIndexAsync(parseResult.GetValue(nameArg)!, c)
                            .Then(ItemRef.Of(parseResult.GetValue(nameArg)!)),
                    "Index rebuild triggered.",
                    ct
                )
        );
        return cmd;
    }
}
