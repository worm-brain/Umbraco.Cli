using System.Net;
using System.Text.Json.Nodes;
using Umbraco.Community.Cli.Client;

namespace Umbraco.Community.Cli.Tests;

/// <summary>
/// ADR 0013: the calls whose request differs on Umbraco 19. The Examine and redirect-tracking writes
/// are refused before anything is sent when <c>server/information</c> reports 19, and go ahead on
/// 18; user-group writes always carry the fields 19 requires, keeping the server's values.
/// </summary>
public class Umbraco19WireTests
{
    private static readonly Guid Id = Guid.NewGuid();

    /// <summary>A site that reports <paramref name="version"/> and answers every other call 200.</summary>
    /// <param name="version">The version <c>server/information</c> reports.</param>
    /// <param name="other">The body of every other response.</param>
    /// <returns>The handler.</returns>
    private static RoutingHandler Site(string version, string other = "{}") =>
        new RoutingHandler()
            .When(
                r =>
                    r.RequestUri!.AbsolutePath.EndsWith(
                        "/server/information",
                        StringComparison.Ordinal
                    ),
                HttpStatusCode.OK,
                $$"""{"version":"{{version}}","assemblyVersion":"{{version}}","baseUtcOffset":"00:00:00","runtimeMode":"Development"}"""
            )
            .When(_ => true, HttpStatusCode.OK, other);

    /// <summary>Whether the handler saw any request other than the version read.</summary>
    private static bool SentMoreThanTheVersionRead(RoutingHandler handler) =>
        handler.Recordings.Any(r =>
            !r.Uri.AbsolutePath.EndsWith("/server/information", StringComparison.Ordinal)
        );

    [Fact]
    public async Task GetIndexersAsync_Umbraco19_IsRefusedWithoutARequest()
    {
        var handler = Site("19.0.0+06aa5d9");

        var result = await Wire.Client(handler)
            .GetIndexersAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            (false, FailureCategory.RequestRejected, false),
            (result.IsSuccess, result.Category, SentMoreThanTheVersionRead(handler))
        );
    }

    [Fact]
    public async Task GetIndexersAsync_Umbraco18_ReadsTheIndexes()
    {
        var handler = Site("18.4.0", """{"total":0,"items":[]}""");

        var result = await Wire.Client(handler)
            .GetIndexersAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccess, result.ErrorMessage);
    }

    [Fact]
    public async Task QuerySearcherAsync_Umbraco19_IsRefusedWithTheSearchMessage()
    {
        var handler = Site("19.0.0");

        var result = await Wire.Client(handler)
            .QuerySearcherAsync("ExternalIndex", "news", ct: TestContext.Current.CancellationToken);

        Assert.Equal(UmbracoManagementClient.ExamineRemovedMessage, result.ErrorMessage);
    }

    [Fact]
    public async Task RebuildIndexAsync_Umbraco19_SendsNothing()
    {
        var handler = Site("19.0.0");

        await Wire.Client(handler)
            .RebuildIndexAsync("ExternalIndex", TestContext.Current.CancellationToken);

        Assert.False(SentMoreThanTheVersionRead(handler));
    }

    [Fact]
    public async Task SetRedirectTrackingAsync_Umbraco19_RefusesNamingTheSetting()
    {
        var handler = Site("19.0.0");

        var result = await Wire.Client(handler)
            .SetRedirectTrackingAsync(false, TestContext.Current.CancellationToken);

        Assert.Equal(
            (false, FailureCategory.RequestRejected, true, false),
            (
                result.IsSuccess,
                result.Category,
                result.ErrorMessage!.Contains(
                    "DisableRedirectUrlTracking to true",
                    StringComparison.Ordinal
                ),
                SentMoreThanTheVersionRead(handler)
            )
        );
    }

    [Fact]
    public async Task SetRedirectTrackingAsync_Umbraco18_PostsTheStatus()
    {
        var handler = Site("18.4.0", """{"status":"Enabled","userIsAdmin":true}""");

        await Wire.Client(handler)
            .SetRedirectTrackingAsync(true, TestContext.Current.CancellationToken);

        Assert.Contains(handler.Recordings, r =>
            r.Method == HttpMethod.Post
            && r.Uri.AbsolutePath.EndsWith("/redirect-management/status", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task CreateSchemaRawAsync_UserGroupFromAnOlderSnapshot_AddsInvariantForVariantAccess()
    {
        var handler = Wire.Blank();

        await Wire.Client(handler)
            .CreateSchemaRawAsync(
                EntityKind.UserGroup,
                JsonNode.Parse("""{ "alias": "editors", "name": "Editors" }""")!,
                TestContext.Current.CancellationToken
            );

        var post = handler.BodyOf(HttpMethod.Post, "/umbraco/management/api/v1/user-group")!;
        Assert.True(post["hasAccessToInvariantForVariant"]!.GetValue<bool>());
    }

    [Fact]
    public async Task MergeSchemaItemAsync_ReplaceUserGroup_KeepsTheLiveGroupsNewerFields()
    {
        // A 17/18 snapshot body replacing a 19 group: the group's own values survive the PUT.
        var handler = new RoutingHandler()
            .When(
                r => r.Method == HttpMethod.Get,
                HttpStatusCode.OK,
                """{ "alias": "editors", "hasAccessToInvariantForVariant": false, "documentBlueprintRootAccess": true }"""
            )
            .When(_ => true, HttpStatusCode.OK, "");

        await Wire.Client(handler)
            .MergeSchemaItemAsync(
                EntityKind.UserGroup,
                Id,
                JsonNode.Parse("""{ "alias": "editors", "name": "Editors" }""")!,
                WriteMode.Replace,
                TestContext.Current.CancellationToken
            );

        var put = handler.BodyOf(HttpMethod.Put, $"/umbraco/management/api/v1/user-group/{Id}")!;
        Assert.Equal(
            (false, true),
            (
                put["hasAccessToInvariantForVariant"]!.GetValue<bool>(),
                put["documentBlueprintRootAccess"]!.GetValue<bool>()
            )
        );
    }

    [Fact]
    public async Task MergeSchemaItemAsync_ReplaceUserGroupThatSetsTheFlag_SendsTheBodysValue()
    {
        var handler = new RoutingHandler()
            .When(
                r => r.Method == HttpMethod.Get,
                HttpStatusCode.OK,
                """{ "alias": "editors", "hasAccessToInvariantForVariant": false }"""
            )
            .When(_ => true, HttpStatusCode.OK, "");

        await Wire.Client(handler)
            .MergeSchemaItemAsync(
                EntityKind.UserGroup,
                Id,
                JsonNode.Parse(
                    """{ "alias": "editors", "hasAccessToInvariantForVariant": true }"""
                )!,
                WriteMode.Replace,
                TestContext.Current.CancellationToken
            );

        var put = handler.BodyOf(HttpMethod.Put, $"/umbraco/management/api/v1/user-group/{Id}")!;
        Assert.True(put["hasAccessToInvariantForVariant"]!.GetValue<bool>());
    }

    // -- user groups: the 19 access fields (ADR 0014) --------------------------

    /// <summary>A raw user group as Umbraco 19 returns it, with the fields the 17 model lacks.</summary>
    private static readonly string Group19 = $$"""
        { "id": "{{Id}}", "alias": "editors", "name": "Editors", "sections": [], "languages": [],
          "fallbackPermissions": [], "permissions": [], "hasAccessToAllLanguages": true,
          "documentRootAccess": true, "mediaRootAccess": true,
          "hasAccessToInvariantForVariant": false, "elementRootAccess": true, "elementStartNode": null,
          "documentBlueprintRootAccess": false,
          "documentBlueprintStartNode": { "id": "{{Id}}" } }
        """;

    [Fact]
    public async Task GetUserGroupByIdAsync_Umbraco19Group_ShowsTheNewerAccessFields()
    {
        var handler = new RoutingHandler().When(_ => true, HttpStatusCode.OK, Group19);

        var result = await Wire.Client(handler)
            .GetUserGroupByIdAsync(Id, TestContext.Current.CancellationToken);

        Assert.Equal(
            ((bool?)false, (bool?)true, (Guid?)null, (bool?)false, (Guid?)Id),
            (
                result.Data!.HasAccessToInvariantForVariant,
                result.Data.ElementRootAccess,
                result.Data.ElementStartNode,
                result.Data.DocumentBlueprintRootAccess,
                result.Data.DocumentBlueprintStartNode
            )
        );
    }

    [Fact]
    public async Task GetUserGroupByIdAsync_Umbraco17Group_LeavesTheNewerFieldsNull()
    {
        var handler = new RoutingHandler().When(
            _ => true,
            HttpStatusCode.OK,
            $$"""{ "id": "{{Id}}", "alias": "editors", "name": "Editors", "permissions": [] }"""
        );

        var result = await Wire.Client(handler)
            .GetUserGroupByIdAsync(Id, TestContext.Current.CancellationToken);

        // Null is what the CLI's writers leave out (WhenWritingNull), so 17 shows no such field.
        Assert.Equal(
            ((bool?)null, (bool?)null, (bool?)null),
            (
                result.Data!.HasAccessToInvariantForVariant,
                result.Data.ElementRootAccess,
                result.Data.DocumentBlueprintRootAccess
            )
        );
    }

    [Fact]
    public async Task GetUserGroupsAsync_Umbraco19Groups_ShowTheNewerAccessFields()
    {
        var handler = new RoutingHandler().When(
            _ => true,
            HttpStatusCode.OK,
            $$"""{ "total": 1, "items": [ {{Group19}} ] }"""
        );

        var result = await Wire.Client(handler)
            .GetUserGroupsAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            (1, (bool?)false),
            (result.Data!.Total, Assert.Single(result.Data.Items).HasAccessToInvariantForVariant)
        );
    }

    [Fact]
    public async Task CreateUserGroupAsync_InvariantForVariantGivenOnUmbraco19_SendsIt()
    {
        var handler = Site("19.0.0", Group19);

        await Wire.Client(handler)
            .CreateUserGroupAsync(
                new CreateUserGroupRequest
                {
                    Alias = "editors",
                    Name = "Editors",
                    HasAccessToInvariantForVariant = false,
                },
                TestContext.Current.CancellationToken
            );

        var post = JsonNode.Parse(
            handler.Recordings.First(r => r.Method == HttpMethod.Post).Body!
        )!;
        Assert.False(post["hasAccessToInvariantForVariant"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("17.9.0")]
    [InlineData("18.4.0")]
    public async Task CreateUserGroupAsync_InvariantForVariantGivenBefore19_IsRefusedWithoutARequest(
        string version
    )
    {
        var handler = Site(version);

        var result = await Wire.Client(handler)
            .CreateUserGroupAsync(
                new CreateUserGroupRequest
                {
                    Alias = "editors",
                    Name = "Editors",
                    HasAccessToInvariantForVariant = true,
                },
                TestContext.Current.CancellationToken
            );

        Assert.Equal(
            (false, FailureCategory.RequestRejected, false),
            (result.IsSuccess, result.Category, SentMoreThanTheVersionRead(handler))
        );
    }

    [Fact]
    public async Task CreateUserGroupAsync_InvariantForVariantNotGiven_DoesNotReadTheVersion()
    {
        var handler = Site("17.9.0");

        await Wire.Client(handler)
            .CreateUserGroupAsync(
                new CreateUserGroupRequest { Alias = "editors", Name = "Editors" },
                TestContext.Current.CancellationToken
            );

        Assert.DoesNotContain(handler.Recordings, r =>
            r.Uri.AbsolutePath.EndsWith("/server/information", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task UpdateUserGroupAsync_InvariantForVariantGivenOnUmbraco19_OverridesTheGroupsValue()
    {
        var handler = Site("19.0.0", Group19);

        await Wire.Client(handler)
            .UpdateUserGroupAsync(
                Id,
                new UpdateUserGroupRequest
                {
                    Alias = "editors",
                    Name = "Editors",
                    HasAccessToInvariantForVariant = true,
                },
                TestContext.Current.CancellationToken
            );

        var put = JsonNode.Parse(handler.Recordings.First(r => r.Method == HttpMethod.Put).Body!)!;
        Assert.True(put["hasAccessToInvariantForVariant"]!.GetValue<bool>());
    }

    [Fact]
    public async Task UpdateUserGroupAsync_InvariantForVariantGivenOn18_IsRefusedWithoutARequest()
    {
        var handler = Site("18.4.0");

        var result = await Wire.Client(handler)
            .UpdateUserGroupAsync(
                Id,
                new UpdateUserGroupRequest
                {
                    Alias = "editors",
                    Name = "Editors",
                    HasAccessToInvariantForVariant = false,
                },
                TestContext.Current.CancellationToken
            );

        Assert.Equal(
            (false, FailureCategory.RequestRejected, false),
            (result.IsSuccess, result.Category, SentMoreThanTheVersionRead(handler))
        );
    }
}
