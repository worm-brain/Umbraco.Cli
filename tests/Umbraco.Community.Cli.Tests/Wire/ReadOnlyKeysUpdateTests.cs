using System.Net;
using System.Text.Json.Nodes;

namespace Umbraco.Community.Cli.Tests;

/// <summary>
/// A read-only key in a typed update body must match the item (#491, ADR 0017): the command runs
/// end to end over canned HTTP, so what is asserted is the exit code, the error envelope and the
/// requests that left the CLI. <c>get</c> output is always taken from the CLI's own <c>get</c>.
/// </summary>
[Collection("ConsoleCapture")]
public sealed class ReadOnlyKeysUpdateTests : IDisposable
{
    private const string Id = "3f7a8b2e-1234-5678-abcd-ef0123456789";
    private const string TypeId = "44444444-4444-4444-4444-44444444444a";
    private const string ParentId = "55555555-5555-5555-5555-55555555555a";
    private const string Saved = "2026-02-03T04:05:06.7654321+00:00";
    private const string OtherId = "66666666-6666-6666-6666-66666666666a";

    private readonly string _body = Path.Combine(
        Path.GetTempPath(),
        $"umbraco-readonly-{Guid.NewGuid():N}.json"
    );

    /// <inheritdoc />
    public void Dispose() => File.Delete(_body);

    /// <summary>
    /// The item as the Management API returns it. <c>newer</c> and <c>documentType.newer</c> stand
    /// for keys a later Umbraco adds.
    /// </summary>
    /// <param name="typeKey"><c>documentType</c> or <c>mediaType</c>.</param>
    /// <param name="updateDate">When the item was last saved.</param>
    /// <returns>The JSON body.</returns>
    private static string Item(string typeKey, string updateDate = Saved) => $$"""
        { "id": "{{Id}}", "isTrashed": false, "newer": { "a": 1 },
          "flags": [ { "alias": "Umb.A" }, { "alias": "Umb.B" } ],
          "{{typeKey}}": { "id": "{{TypeId}}", "icon": "icon-home", "collection": null, "newer": 1 },
          "values": [ { "alias": "title", "culture": null, "segment": null, "value": "Old", "editorAlias": "Umbraco.TextBox" } ],
          "variants": [ { "culture": null, "segment": null, "name": "Home", "state": "PublishedPendingChanges",
                          "id": "{{Id}}", "flags": [],
                          "createDate": "2026-01-02T03:04:05.1234567+00:00",
                          "updateDate": "{{updateDate}}" } ] }
        """;

    /// <summary>A site holding one item, under one parent, that accepts the PUT.</summary>
    /// <param name="noun">The command noun.</param>
    /// <param name="ancestors">The status of the parent read.</param>
    /// <param name="type">The status of the type read, which gives the alias.</param>
    /// <param name="parent">The item's parent id, or null at the root.</param>
    /// <param name="updateDate">When the item was last saved.</param>
    /// <returns>The handler.</returns>
    private static RoutingHandler Site(
        string noun,
        HttpStatusCode ancestors = HttpStatusCode.OK,
        HttpStatusCode type = HttpStatusCode.OK,
        string? parent = ParentId,
        string updateDate = Saved
    )
    {
        bool Get(HttpRequestMessage r, string path) =>
            r.Method == HttpMethod.Get
            && r.RequestUri!.AbsolutePath.Contains(path, StringComparison.OrdinalIgnoreCase);

        var parentJson = parent is null ? "null" : $$"""{ "id": "{{parent}}" }""";
        return new RoutingHandler()
            .When(
                r => Get(r, "/ancestors"),
                ancestors,
                $$"""[ { "id": "{{Id}}", "parent": {{parentJson}} } ]"""
            )
            .When(r => Get(r, "-type/"), type, $$"""{ "id": "{{TypeId}}", "alias": "home" }""")
            .When(r => Get(r, "/urls"), HttpStatusCode.OK, "[]")
            .When(
                r => Get(r, Id),
                HttpStatusCode.OK,
                Item(noun == "media" ? "mediaType" : "documentType", updateDate)
            )
            .When(_ => true, HttpStatusCode.OK, "");
    }

    /// <summary>Runs <c>&lt;noun&gt; update</c> with a body.</summary>
    /// <param name="site">The site.</param>
    /// <param name="noun">The command noun.</param>
    /// <param name="body">The body.</param>
    /// <param name="flags">Further options.</param>
    /// <returns>What the run did.</returns>
    private async Task<CliRun> UpdateAsync(
        RoutingHandler site,
        string noun,
        string body,
        string flags = ""
    )
    {
        await File.WriteAllTextAsync(_body, body, TestContext.Current.CancellationToken);
        return await new HttpCli(site).RunAsync($"{noun} update {Id} --json-body {_body} {flags}");
    }

    /// <summary>What <c>&lt;noun&gt; get</c> prints for the item.</summary>
    /// <param name="site">The site.</param>
    /// <param name="noun">The command noun.</param>
    /// <returns>The <c>data</c> of the envelope.</returns>
    private static async Task<JsonObject> GetAsync(RoutingHandler site, string noun)
    {
        var got = await new HttpCli(site).RunAsync($"{noun} get {Id}");
        return JsonNode.Parse(got.Stdout)!["data"]!.AsObject();
    }

    /// <summary>The error envelope's category and message, and whether a PUT was sent.</summary>
    /// <param name="run">The run.</param>
    /// <returns>The parts the tests assert on.</returns>
    private static (int Exit, string? Category, bool Put) Outcome(CliRun run) =>
        (
            run.Exit,
            run.Stderr.Length == 0
                ? null
                : JsonNode.Parse(run.Stderr)!["category"]?.GetValue<string>(),
            run.Requests.Any(r => r.Method == HttpMethod.Put)
        );

    private static string Message(CliRun run) =>
        JsonNode.Parse(run.Stderr)!["message"]!.GetValue<string>();

    [Theory]
    [InlineData("content")]
    [InlineData("media")]
    [InlineData("document-blueprint")]
    public async Task Update_GetOutputWithOnlyAValueChanged_IsWritten(string noun)
    {
        var site = Site(noun);
        var body = await GetAsync(site, noun);
        body["values"]![0]!["value"] = "New";

        var run = await UpdateAsync(site, noun, body.ToJsonString());

        Assert.True(run.Exit == 0, run.Stderr);
        Assert.Equal(
            "New",
            site.BodyOf(HttpMethod.Put, Id)["values"]![0]!["value"]!.GetValue<string>()
        );
    }

    [Theory]
    [InlineData("content", """{"name":"Renamed"}""", "$.name", "variants[].name")]
    [InlineData("content", $$"""{"parent":{"id":"{{OtherId}}"} }""", "$.parent", "content move")]
    [InlineData("content", """{"parent":null}""", "$.parent", "content move")]
    [InlineData(
        "content",
        $$"""{"documentType":{"id":"{{OtherId}}"} }""",
        "$.documentType",
        "cannot be changed"
    )]
    [InlineData(
        "content",
        $$"""{"documentType":{"id":"{{TypeId}}","alias":"article"} }""",
        "$.documentType",
        "cannot be changed"
    )]
    [InlineData("content", $$"""{"id":"{{OtherId}}"}""", "$.id", "<id> argument")]
    [InlineData("content", """{"isPublished":false}""", "$.isPublished", "content publish")]
    [InlineData("content", """{"isTrashed":true}""", "$.isTrashed", "content trash")]
    [InlineData("content", """{"flags":[]}""", "$.flags", "read the item again")]
    [InlineData("media", """{"name":"Renamed"}""", "$.name", "--name")]
    [InlineData("media", $$"""{"parent":{"id":"{{OtherId}}"} }""", "$.parent", "media move")]
    [InlineData("media", """{"mediaType":{"alias":"file"} }""", "$.mediaType", "cannot be changed")]
    [InlineData("document-blueprint", """{"name":"Renamed"}""", "$.name", "variants[].name")]
    [InlineData(
        "document-blueprint",
        $$"""{"parent":{"id":"{{OtherId}}"} }""",
        "$.parent",
        "document-blueprint move"
    )]
    [InlineData(
        "document-blueprint",
        """{"documentType":{"alias":"article"} }""",
        "$.documentType",
        "cannot be changed"
    )]
    [InlineData("document-blueprint", """{"newer":{"a":2}}""", "$.newer", "read the item again")]
    public async Task Update_ChangedReadOnlyKey_FailsBeforeThePutNamingThePathAndTheTool(
        string noun,
        string body,
        string path,
        string tool
    )
    {
        var run = await UpdateAsync(Site(noun), noun, body);

        Assert.Equal((1, "invalid_argument", false), Outcome(run));
        Assert.Contains(path + " ", Message(run), StringComparison.Ordinal);
        Assert.Contains(tool, Message(run), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Update_SeveralChangedReadOnlyKeys_NamesEachOne()
    {
        var run = await UpdateAsync(
            Site("content"),
            "content",
            $$"""{"name":"Renamed","isPublished":true,"parent":{"id":"{{OtherId}}"} }"""
        );

        Assert.Contains("$.name ", Message(run), StringComparison.Ordinal);
        Assert.Contains("$.parent ", Message(run), StringComparison.Ordinal);
        Assert.DoesNotContain("$.isPublished", Message(run), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("id in upper case", """{"id":"3F7A8B2E-1234-5678-ABCD-EF0123456789"}""")]
    [InlineData("date in another offset", """{"createDate":"2026-01-02T05:04:05.1234567+02:00"}""")]
    [InlineData("date cut to milliseconds", """{"createDate":"2026-01-02T03:04:05.123Z"}""")]
    [InlineData("type by id alone", $$"""{"documentType":{"id":"{{TypeId}}"} }""")]
    [InlineData("type by alias alone", """{"documentType":{"alias":"home"} }""")]
    [InlineData("type alias in another case", """{"documentType":{"alias":"Home"} }""")]
    [InlineData("null collection", """{"documentType":{"collection":null}}""")]
    [InlineData("flags in another order", """{"flags":[{"alias":"Umb.B"},{"alias":"Umb.A"}]}""")]
    [InlineData("urls, which are not compared", """{"urls":[{"culture":null,"url":"/old"}]}""")]
    public async Task Update_ReadOnlyValueMeaningTheSame_IsAccepted(string form, string body)
    {
        var run = await UpdateAsync(Site("content"), "content", body);

        Assert.True(run.Exit == 0, $"{form}: {run.Stderr}");
    }

    [Theory]
    [InlineData("content")]
    [InlineData("media")]
    public async Task Update_SameBodyAppliedAgainAfterOnlyUpdateDateMovedOn_IsAccepted(string noun)
    {
        // Arrange: the first update is what moves the item's updateDate past the body's.
        var body = (await GetAsync(Site(noun), noun)).ToJsonString();
        var first = await UpdateAsync(Site(noun), noun, body);
        var saved = Site(noun, updateDate: "2026-03-04T05:06:07+00:00");

        // Act
        var second = await UpdateAsync(saved, noun, body);

        // Assert
        Assert.True(first.Exit == 0, first.Stderr);
        Assert.True(second.Exit == 0, second.Stderr);
        Assert.True(Outcome(second).Put, "the second update did not write");
    }

    [Fact]
    public async Task Update_NullParentOnARootItem_IsAccepted()
    {
        var run = await UpdateAsync(
            Site("content", parent: null),
            "content",
            """{"parent":null}"""
        );

        Assert.True(run.Exit == 0, run.Stderr);
    }

    [Theory]
    [InlineData("content")]
    [InlineData("media")]
    [InlineData("document-blueprint")]
    public async Task Update_BodyWithEveryReadOnlyKey_SendsNoMoreRequestsThanOneWithout(string noun)
    {
        var body = await GetAsync(Site(noun), noun);
        // A key only this server knows is the one case that costs a read (ADR 0017 section 3).
        body.Remove("newer");
        body[noun == "media" ? "mediaType" : "documentType"]!.AsObject().Remove("newer");

        var full = await UpdateAsync(Site(noun), noun, body.ToJsonString());
        var bare = await UpdateAsync(Site(noun), noun, """{"values":[]}""");

        full.HasRequestCount(bare.Requests.Count, "the same as a body without read-only keys");
    }

    [Fact]
    public async Task Update_TypeAliasCannotBeReadButTheIdMatches_IsAccepted()
    {
        var run = await UpdateAsync(
            Site("content", type: HttpStatusCode.Forbidden),
            "content",
            $$"""{"documentType":{"id":"{{TypeId}}","alias":"home"} }"""
        );

        Assert.True(run.Exit == 0, run.Stderr);
    }

    [Fact]
    public async Task Update_TypeAliasCannotBeReadAndNoIdGiven_FailsBeforeThePut()
    {
        var run = await UpdateAsync(
            Site("content", type: HttpStatusCode.Forbidden),
            "content",
            """{"documentType":{"alias":"home"} }"""
        );

        Assert.Equal((1, "invalid_argument", false), Outcome(run));
        Assert.Contains("could not be read", Message(run), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Update_ParentCannotBeRead_FailsWithTheReadsErrorBeforeThePut()
    {
        var run = await UpdateAsync(
            Site("content", ancestors: HttpStatusCode.Forbidden),
            "content",
            $$"""{"parent":{"id":"{{ParentId}}"} }"""
        );

        Assert.Equal((1, "request_rejected", false), Outcome(run));
    }

    [Fact]
    public async Task Update_AllowUnknownKeys_StillRefusesAChangedReadOnlyKey()
    {
        var run = await UpdateAsync(
            Site("content"),
            "content",
            """{"name":"Renamed","nope":1}""",
            "--allow-unknown-keys"
        );

        Assert.Equal((1, "invalid_argument", false), Outcome(run));
        Assert.DoesNotContain("nope", Message(run), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Update_BlueprintKeyNeitherTheSchemaNorTheItemHas_FailsBeforeThePut()
    {
        var run = await UpdateAsync(
            Site("document-blueprint"),
            "document-blueprint",
            """{"newer":{"a":1},"variants":[{"nmae":"x"}]}"""
        );

        Assert.Equal((1, "invalid_argument", false), Outcome(run));
        Assert.Contains(" $.variants[0].nmae.", Message(run), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("content create")]
    [InlineData("document-blueprint create")]
    public async Task Scaffold_ServerAddsKeysTheSpecLacks_OutputIsAValidCreateBody(string create)
    {
        // Arrange (#488)
        var scaffold = JsonNode.Parse(Item("documentType"))!;
        scaffold["variants"]![0]!["foo"] = "added by the server";
        var site = new RoutingHandler()
            .When(
                r => r.RequestUri!.AbsolutePath.EndsWith("/scaffold", StringComparison.Ordinal),
                HttpStatusCode.OK,
                scaffold.ToJsonString()
            )
            .When(
                r => r.Method == HttpMethod.Get,
                HttpStatusCode.OK,
                $$"""{ "id": "{{TypeId}}", "alias": "home" }"""
            )
            .When(_ => true, HttpStatusCode.OK, "");
        var printed = await new HttpCli(site).RunAsync($"document-blueprint scaffold {Id}");
        await File.WriteAllTextAsync(
            _body,
            JsonNode.Parse(printed.Stdout)!["data"]!.ToJsonString(),
            TestContext.Current.CancellationToken
        );

        // Act
        var run = await new HttpCli(site).RunAsync($"{create} --json-body {_body}");

        // Assert
        Assert.True(run.Exit == 0, run.Stderr);
    }
}
