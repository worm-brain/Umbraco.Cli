using System.Text.Json.Nodes;
using Umbraco.Community.Cli.Commands;
using Umbraco.Community.Cli.Commands.Content;
using Umbraco.Community.Cli.Commands.Schema;

namespace Umbraco.Community.Cli.Tests;

/// <summary>
/// ADR 0016: snapshots record the Umbraco version they were exported from, and diff and apply
/// check it against the target's major - a warning, or a refusal for a real apply.
/// </summary>
[Collection("ConsoleCapture")]
public sealed class CrossMajorSyncTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("umbraco-xmajor-").FullName;

    /// <inheritdoc />
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // ── Mismatch ────────────────────────────────────────────────────────────

    [Fact]
    public void Mismatch_DifferentMajors_NamesBothMajors()
    {
        var warning = CrossMajorSync.Mismatch("schema", "18.4.0", "19.0.0+06aa5d9");

        Assert.True(
            warning!.Contains("Umbraco 18 (18.4.0)", StringComparison.Ordinal)
                && warning.Contains("Umbraco 19 (19.0.0+06aa5d9)", StringComparison.Ordinal),
            warning
        );
    }

    [Theory]
    [InlineData("19.0.0+06aa5d9", "19.0.0")]
    [InlineData("18.4.0", "18.4.0")]
    [InlineData(null, null)]
    [InlineData(" ", null)]
    public void HeaderVersion_ReportedVersion_DropsBuildMetadata(
        string? reported,
        string? expected
    ) => Assert.Equal(expected, CrossMajorSync.HeaderVersion(reported));

    [Fact]
    public void Mismatch_SameMajor_IsNull()
    {
        var warning = CrossMajorSync.Mismatch("content", "19.0.0", "19.1.2");

        Assert.Null(warning);
    }

    [Theory]
    [InlineData(null, "19.0.0")]
    [InlineData("18.4.0", null)]
    [InlineData("not a version", "19.0.0")]
    public void Mismatch_EitherVersionUnknown_IsNull(string? snapshot, string? site)
    {
        var warning = CrossMajorSync.Mismatch("schema", snapshot, site);

        Assert.Null(warning);
    }

    // ── CheckAsync ──────────────────────────────────────────────────────────

    [Fact]
    public async Task CheckAsync_DifferentMajorsRefusing_ThrowsSafetyRefusal()
    {
        var fake = new FakeUmbracoManagementClient { ServerVersion = "19.0.0" };

        await Assert.ThrowsAsync<SafetyRefusalException>(() =>
            CrossMajorSync.CheckAsync(
                fake,
                "schema",
                "18.4.0",
                refuse: true,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task CheckAsync_DifferentMajorsNotRefusing_WarnsOnStderr()
    {
        var fake = new FakeUmbracoManagementClient { ServerVersion = "19.0.0" };
        var err = new StringWriter();
        var orig = Console.Error;
        Console.SetError(err);
        try
        {
            await CrossMajorSync.CheckAsync(
                fake,
                "content",
                "18.4.0",
                refuse: false,
                CancellationToken.None
            );
        }
        finally
        {
            Console.SetError(orig);
        }

        Assert.True(
            err.ToString().StartsWith("warning: the content snapshot", StringComparison.Ordinal)
                && err.ToString().Contains(CrossMajorSync.DocsUrl, StringComparison.Ordinal),
            err.ToString()
        );
    }

    [Fact]
    public async Task CheckAsync_SameMajorRefusing_DoesNotThrow()
    {
        var fake = new FakeUmbracoManagementClient { ServerVersion = "19.0.0" };

        var ex = await Record.ExceptionAsync(() =>
            CrossMajorSync.CheckAsync(
                fake,
                "schema",
                "19.0.0",
                refuse: true,
                CancellationToken.None
            )
        );

        Assert.Null(ex);
    }

    // ── The snapshot header ─────────────────────────────────────────────────

    [Fact]
    public async Task SchemaExportAsync_FullExport_RecordsTheSitesVersionWithoutBuildMetadata()
    {
        var fake = new FakeUmbracoManagementClient { ServerVersion = "18.4.0+69c16c9" };

        var result = await SchemaExporter.ExportAsync(fake, CancellationToken.None);

        Assert.Equal("18.4.0", result.Data!.UmbracoVersion);
    }

    [Fact]
    public void SchemaSnapshotFromJson_HeaderRoundTrips_KeepsTheVersion()
    {
        var json = new SchemaSnapshot { UmbracoVersion = "18.4.0" }.ToJson();

        Assert.Equal("18.4.0", SchemaSnapshot.FromJson(json).UmbracoVersion);
    }

    [Fact]
    public void SchemaSnapshotFromJson_OlderSnapshotWithoutHeader_LoadsWithNoVersion()
    {
        var snapshot = SchemaSnapshot.FromJson("""{"schemaVersion":"4","documentTypes":[]}""");

        Assert.Null(snapshot.UmbracoVersion);
    }

    [Fact]
    public void ContentSnapshotFromJson_OlderSnapshotWithoutHeader_LoadsWithNoVersion()
    {
        var snapshot = ContentSnapshot.FromJson("""{"contentVersion":"1","documents":[]}""");

        Assert.Null(snapshot.UmbracoVersion);
    }

    [Fact]
    public void ContentSnapshotToJson_WithVersion_WritesTheHeader()
    {
        var json = new ContentSnapshot { UmbracoVersion = "17.9.0" }.ToJson();

        Assert.Equal("17.9.0", JsonNode.Parse(json)!["umbracoVersion"]!.GetValue<string>());
    }

    // ── The pipelines ───────────────────────────────────────────────────────

    [Fact]
    public async Task ContentDiffAgainstLiveAsync_CrossMajorRefusing_ThrowsBeforeReadingTheTree()
    {
        var path = Path.Combine(_dir, "content.json");
        await File.WriteAllTextAsync(
            path,
            new ContentSnapshot { UmbracoVersion = "18.4.0" }.ToJson(),
            TestContext.Current.CancellationToken
        );
        var fake = new FakeUmbracoManagementClient { ServerVersion = "19.0.0" };

        await Assert.ThrowsAsync<SafetyRefusalException>(() =>
            ContentPipeline.DiffAgainstLiveAsync(
                fake,
                path,
                CancellationToken.None,
                refuseCrossMajor: true
            )
        );
    }

    [Fact]
    public async Task SchemaDiffAgainstLiveAsync_CrossMajorNotRefusing_StillDiffs()
    {
        var path = Path.Combine(_dir, "schema.json");
        await File.WriteAllTextAsync(
            path,
            """{"schemaVersion":"4","umbracoVersion":"18.4.0","documentTypes":[]}""",
            TestContext.Current.CancellationToken
        );
        var fake = new FakeUmbracoManagementClient { ServerVersion = "19.0.0" };
        var orig = Console.Error;
        Console.SetError(new StringWriter());
        try
        {
            var diff = await SchemaPipeline.DiffAgainstLiveAsync(
                fake,
                path,
                CancellationToken.None
            );

            Assert.True(diff.IsSuccess, diff.ErrorMessage);
        }
        finally
        {
            Console.SetError(orig);
        }
    }
}
