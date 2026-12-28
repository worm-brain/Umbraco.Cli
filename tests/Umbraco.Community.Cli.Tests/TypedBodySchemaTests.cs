using System.Text.Json;
using System.Text.Json.Nodes;
using Umbraco.Community.Cli.Client;
using Umbraco.Community.Cli.Infrastructure;

namespace Umbraco.Community.Cli.Tests;

/// <summary>
/// The typed <c>--json-body</c> verbs' <c>--schema</c> describes every body they accept
/// (ADR 0012): a body the CLI prints as a template (<c>get</c> output, <c>document-blueprint
/// scaffold</c>) has no key the printed schema leaves out, and a key accepted only because
/// <c>get</c> prints it is marked read-only.
/// </summary>
[Collection("ConsoleCapture")]
public class TypedBodySchemaTests
{
    /// <summary>A document with every key <c>content get</c> prints, nested objects filled in.</summary>
    private static readonly ContentItemResponse FullContentItem = new()
    {
        Id = Guid.NewGuid(),
        Name = "Home",
        DocumentType = new ContentTypeRef
        {
            Id = Guid.NewGuid(),
            Alias = "home",
            Icon = "icon-home",
            Collection = new ContentParentReference { Id = Guid.NewGuid() },
        },
        Parent = new ContentParentReference { Id = Guid.NewGuid() },
        Urls = [new UrlInfo { Culture = "en-US", Url = "/" }],
        IsPublished = true,
        Flags = [new FlagResponse { Alias = "Umb.ScheduledForPublish" }],
        UpdateDate = DateTimeOffset.UnixEpoch,
        Values =
        [
            new ContentValueResponse
            {
                Alias = "title",
                Culture = "en-US",
                EditorAlias = "Umbraco.TextBox",
                Value = "Welcome",
            },
        ],
        Variants =
        [
            new ContentVariantResponse
            {
                Culture = "en-US",
                Name = "Home",
                State = "Published",
                CreateDate = DateTimeOffset.UnixEpoch,
                UpdateDate = DateTimeOffset.UnixEpoch,
                PublishDate = DateTimeOffset.UnixEpoch,
                ScheduledPublishDate = DateTimeOffset.UnixEpoch,
                ScheduledUnpublishDate = DateTimeOffset.UnixEpoch,
                Id = Guid.NewGuid(),
                Flags = [new FlagResponse { Alias = "Umb.ScheduledForPublish" }],
            },
        ],
        Template = new ContentTemplateReference { Id = Guid.NewGuid(), Alias = "home" },
    };

    [Theory]
    [InlineData("content create")]
    [InlineData("content update")]
    [InlineData("document-blueprint create")]
    [InlineData("document-blueprint update")]
    public async Task PrintedSchema_ContentGetOutput_DefinesEveryKey(string command)
    {
        var schema = await TestCliRoot.PrintedSchemaAsync(command);
        var body = JsonSerializer.SerializeToNode(FullContentItem)!;

        Assert.Empty(JsonBodyKeys.FindUnknown(body, schema));
    }

    [Fact]
    public async Task PrintedSchema_MediaGetOutput_DefinesEveryKey()
    {
        var schema = await TestCliRoot.PrintedSchemaAsync("media update");
        var body = JsonSerializer.SerializeToNode(
            new MediaItemResponse
            {
                Id = Guid.NewGuid(),
                Name = "Logo",
                MediaType = new ContentTypeRef
                {
                    Id = Guid.NewGuid(),
                    Alias = "image",
                    Icon = "icon-picture",
                    Collection = new ContentParentReference { Id = Guid.NewGuid() },
                },
                Parent = new ContentParentReference { Id = Guid.NewGuid() },
                UpdateDate = DateTimeOffset.UnixEpoch,
                Values =
                [
                    new ContentValueResponse
                    {
                        Alias = "umbracoFile",
                        EditorAlias = "Umbraco.ImageCropper",
                        Value = JsonNode.Parse("""{ "src": "/media/logo.png" }"""),
                    },
                ],
                Urls = [new UrlInfo { Culture = null, Url = "/media/logo.png" }],
            }
        )!;

        Assert.Empty(JsonBodyKeys.FindUnknown(body, schema));
    }

    /// <summary>
    /// <c>document-blueprint get</c> and <c>scaffold</c> print the API's
    /// <c>DocumentBlueprintResponseModel</c>; the docs pipe it into these verbs.
    /// </summary>
    [Theory]
    [InlineData("content create")]
    [InlineData("document-blueprint create")]
    [InlineData("document-blueprint update")]
    public async Task PrintedSchema_ApisBlueprintShape_DefinesEveryKey(string command)
    {
        var schema = await TestCliRoot.PrintedSchemaAsync(command);
        var components = SpecInstance.Components();
        var body = SpecInstance.Of(components, components["DocumentBlueprintResponseModel"]!)!;

        Assert.Empty(JsonBodyKeys.FindUnknown(body, schema));
    }

    [Fact]
    public async Task PrintedSchema_KeysOnlyGetPrints_AreMarkedReadOnly()
    {
        var schema = await TestCliRoot.PrintedSchemaAsync("content update");

        Assert.Equal(
            (true, true, false),
            (
                schema["properties"]!["documentType"]!["readOnly"]?.GetValue<bool>() ?? false,
                schema["properties"]!["values"]!["items"]!["properties"]!["editorAlias"]!
                    ["readOnly"]
                    ?.GetValue<bool>() ?? false,
                schema["properties"]!["values"]!["readOnly"]?.GetValue<bool>() ?? false
            )
        );
    }

    [Fact]
    public async Task PrintedSchema_WithReadShapeKeys_StaysClosed()
    {
        var schema = await TestCliRoot.PrintedSchemaAsync("content update");
        var body = JsonNode.Parse("""{ "documentType": { "alias": "home", "aliaz": "x" } }""")!;

        Assert.Equal(["$.documentType.aliaz"], JsonBodyKeys.FindUnknown(body, schema));
    }

    [Theory]
    [InlineData("content create")]
    [InlineData("content update")]
    [InlineData("media update")]
    [InlineData("document-blueprint create")]
    [InlineData("document-blueprint update")]
    public async Task PrintedSchema_SchemaKeyAtTheTopLevel_IsDefinedThereOnly(string command)
    {
        // #489: "$schema" points an editor at the saved --schema output.
        var schema = await TestCliRoot.PrintedSchemaAsync(command);
        var body = JsonNode.Parse(
            """{ "$schema": "./s.json", "variants": [{ "$schema": "./s.json" }] }"""
        )!;

        Assert.Equal(["$.variants[0].$schema"], JsonBodyKeys.FindUnknown(body, schema));
    }

    [Theory]
    [InlineData("content update", "name", true)]
    [InlineData("content update", "urls", false)]
    [InlineData("content update", "updateDate", false)]
    [InlineData("content update", "createDate", true)]
    [InlineData("media update", "updateDate", false)]
    [InlineData("media update", "mediaType", true)]
    [InlineData("document-blueprint update", "parent", true)]
    [InlineData("document-blueprint create", "name", false)]
    public async Task PrintedSchema_TopLevelReadOnlyKey_SaysWhetherItMustMatch(
        string command,
        string key,
        bool mustMatch
    )
    {
        var schema = await TestCliRoot.PrintedSchemaAsync(command);

        Assert.Equal(
            mustMatch,
            schema["properties"]![key]!["description"]!
                .GetValue<string>()
                .Contains("must match the current value", StringComparison.Ordinal)
        );
    }
}
