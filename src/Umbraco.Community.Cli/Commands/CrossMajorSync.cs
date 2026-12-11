using System.CommandLine;
using Umbraco.Community.Cli.Client;

namespace Umbraco.Community.Cli.Commands;

/// <summary>
/// The check that a schema or content snapshot is synced to a site on the Umbraco major it was
/// exported from (ADR 0016). Majors can rename built-in property editors and change stored value
/// shapes (Umbraco 19 split several editors into single and multiple aliases), so a snapshot from
/// another major shows false drift on <c>diff</c>, and an <c>apply</c> would write the old shapes
/// back: undoing the target's migration, or failing with a 400 part way.
/// </summary>
public static class CrossMajorSync
{
    /// <summary>The <c>apply</c> option that runs a cross-major apply anyway.</summary>
    public const string OverrideOption = "--allow-cross-major";

    /// <summary>Where the warning sends the reader: how to sync across an upgrade.</summary>
    public const string DocsUrl =
        "https://github.com/worm-brain/Umbraco.Cli/blob/main/docs/agent-guide.md#sync-across-an-umbraco-upgrade";

    /// <summary>Creates the <see cref="OverrideOption"/> option for an <c>apply</c> command.</summary>
    /// <returns>A new option instance.</returns>
    public static Option<bool> CreateOption() =>
        new(OverrideOption)
        {
            Description =
                "Apply a snapshot exported from another Umbraco major. Without it, such an apply "
                + "is refused: editor aliases and value shapes can differ between majors.",
        };

    /// <summary>
    /// The warning for syncing a snapshot exported on one Umbraco major to a site on another, or
    /// null when they match or either version is unknown: a snapshot written before the header
    /// existed, or a site whose <c>server/information</c> could not be read. Unknown is not
    /// refused, so older snapshots still load and apply as before.
    /// </summary>
    /// <param name="kind">What the snapshot holds, for the message (<c>schema</c> or <c>content</c>).</param>
    /// <param name="snapshotVersion">The snapshot's <c>umbracoVersion</c> header, or null.</param>
    /// <param name="siteVersion">The target site's version, or null.</param>
    /// <returns>The mismatch, naming both majors, or null.</returns>
    public static string? Mismatch(string kind, string? snapshotVersion, string? siteVersion)
    {
        var (from, to) = (
            VersionSupport.MajorOf(snapshotVersion),
            VersionSupport.MajorOf(siteVersion)
        );
        if (from is null || to is null || from == to)
            return null;
        return $"the {kind} snapshot was exported from Umbraco {from} ({snapshotVersion}) but this "
            + $"site runs Umbraco {to} ({siteVersion}). Property editor aliases and value shapes "
            + "can differ between majors, so a diff can show drift that is not real and an apply "
            + $"can undo the site's upgrade. Re-export the snapshot from a site on Umbraco {to}";
    }

    /// <summary>
    /// Drops build metadata (<c>+06aa5d9</c>) from a version as <c>server/information</c> reports
    /// it, for the snapshot header: the major, minor and patch are what the check and a reader need.
    /// </summary>
    /// <param name="serverVersion">The reported version, or null.</param>
    /// <returns>The version without build metadata, or null.</returns>
    public static string? HeaderVersion(string? serverVersion) =>
        string.IsNullOrWhiteSpace(serverVersion) ? null : serverVersion.Split('+')[0];

    /// <summary>
    /// Checks a snapshot against the target site before <c>diff</c> or <c>apply</c> reads
    /// anything else. A mismatch is written to stderr as a warning, as the CLI's other warnings
    /// are, so stdout stays the report; when <paramref name="refuse"/> is set it is refused
    /// instead.
    /// </summary>
    /// <param name="client">The client for the target site; its version read is cached.</param>
    /// <param name="kind">What the snapshot holds (<c>schema</c> or <c>content</c>).</param>
    /// <param name="snapshotVersion">The snapshot's <c>umbracoVersion</c> header, or null.</param>
    /// <param name="refuse">
    /// True for a real <c>apply</c> without <see cref="OverrideOption"/>; false for <c>diff</c>,
    /// a <c>--dry-run</c>, or an apply that allows it.
    /// </param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the check is done.</returns>
    /// <exception cref="SafetyRefusalException">
    /// The majors differ and <paramref name="refuse"/> is set. Nothing has been read or written.
    /// </exception>
    public static async Task CheckAsync(
        IUmbracoManagementClient client,
        string kind,
        string? snapshotVersion,
        bool refuse,
        CancellationToken ct
    )
    {
        // No header, no check: skip the version read too.
        if (snapshotVersion is null)
            return;
        if (
            Mismatch(kind, snapshotVersion, await client.GetServerVersionAsync(ct))
            is not { } warning
        )
            return;
        if (refuse)
            throw new SafetyRefusalException(
                $"Refusing to apply: {warning}, or re-run with {OverrideOption} to apply it "
                    + $"anyway. Nothing was applied. See {DocsUrl}"
            );
        Console.Error.WriteLine(
            $"warning: {warning}. '{kind} apply' refuses it unless {OverrideOption} is given. "
                + $"See {DocsUrl}"
        );
    }
}
