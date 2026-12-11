using System.Net;
using System.Text.Json.Nodes;
using Umbraco.Community.Cli.Client;

namespace Umbraco.Community.Cli.Tests;

/// <summary>
/// ADR 0014: the index and searcher calls go to Umbraco Search on a site that reports 19, mapped
/// onto the records the Examine calls return, and stay on the Examine endpoints on 18.
/// </summary>
public class UmbracoSearchWireTests
{
    private const string Search = "/umbraco/management/api/v1/search";

    private const string TwoIndexes = """
        {"total":2,"items":[
          {"indexAlias":"Umb_Content","providerName":"search-examine-provider","documentCount":3,"healthStatus":"Healthy"},
          {"indexAlias":"Umb_Media","providerName":"search-examine-provider","documentCount":0,"healthStatus":"Empty"}
        ]}
        """;

    /// <summary>
    /// A site that reports <paramref name="version"/>, answers <paramref name="path"/> with
    /// <paramref name="status"/> and <paramref name="body"/>, and every other call 200 <c>{}</c>.
    /// </summary>
    /// <param name="version">The version <c>server/information</c> reports.</param>
    /// <param name="path">The path the canned answer is for.</param>
    /// <param name="status">Its status.</param>
    /// <param name="body">Its body.</param>
    /// <returns>The handler.</returns>
    private static RoutingHandler Site(
        string version,
        string path,
        HttpStatusCode status,
        string body
    ) =>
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
            .When(r => r.RequestUri!.AbsolutePath == path, status, body)
            .When(_ => true, HttpStatusCode.OK, "{}");

    /// <summary>An Umbraco 19 site with two Umbraco Search indexes.</summary>
    private static RoutingHandler Umbraco19Indexes() =>
        Site("19.0.0+06aa5d9", $"{Search}/indexes", HttpStatusCode.OK, TwoIndexes);

    [Theory]
    [InlineData("19.0.0+06aa5d9", true)]
    [InlineData("20.1.0", true)]
    [InlineData("18.4.0", false)]
    [InlineData(null, false)]
    public void UsesUmbracoSearch_ServerVersion_IsTrueFrom19(string? version, bool expected) =>
        Assert.Equal(expected, UmbracoManagementClient.UsesUmbracoSearch(version));

    [Fact]
    public async Task GetIndexersAsync_Umbraco19_MapsTheSearchIndexes()
    {
        var result = await Wire.Client(Umbraco19Indexes())
            .GetIndexersAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            new IndexResponse
            {
                Name = "Umb_Content",
                HealthStatus = "Healthy",
                DocumentCount = 3,
                ProviderName = "search-examine-provider",
            },
            result.Data!.Items.First()
        );
    }

    [Fact]
    public async Task GetIndexersAsync_Umbraco19_PagesOnTheClient()
    {
        var result = await Wire.Client(Umbraco19Indexes())
            .GetIndexersAsync(1, 1, TestContext.Current.CancellationToken);

        Assert.Equal((2, "Umb_Media"), (result.Data!.Total, Assert.Single(result.Data.Items).Name));
    }

    [Fact]
    public async Task GetIndexersAsync_Umbraco19NoItems_IsAnUnexpectedResponse()
    {
        var handler = Site("19.0.0", $"{Search}/indexes", HttpStatusCode.OK, """{"total":0}""");

        var result = await Wire.Client(handler)
            .GetIndexersAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(FailureCategory.UnexpectedResponse, result.Category);
    }

    [Fact]
    public async Task GetIndexersAsync_Umbraco18_ReadsTheExamineIndexes()
    {
        var handler = Site(
            "18.4.0",
            "/umbraco/management/api/v1/indexer",
            HttpStatusCode.OK,
            """{"total":0,"items":[]}"""
        );

        await Wire.Client(handler).GetIndexersAsync(ct: TestContext.Current.CancellationToken);

        Assert.DoesNotContain(handler.Recordings, r =>
            r.Uri.AbsolutePath.StartsWith(Search, StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task GetIndexerAsync_Umbraco19_ReadsTheIndexByAlias()
    {
        var handler = Site(
            "19.0.0",
            $"{Search}/indexes/Umb_Media",
            HttpStatusCode.OK,
            """{"indexAlias":"Umb_Media","providerName":"p","documentCount":2,"healthStatus":"Healthy"}"""
        );

        var result = await Wire.Client(handler)
            .GetIndexerAsync("Umb_Media", TestContext.Current.CancellationToken);

        Assert.Equal((2L, "Healthy"), (result.Data!.DocumentCount, result.Data.HealthStatus));
    }

    [Fact]
    public async Task GetIndexerAsync_Umbraco19UnknownAlias_Fails404NamingTheAlias()
    {
        var handler = Site(
            "19.0.0",
            $"{Search}/indexes/Nope",
            HttpStatusCode.NotFound,
            "\"Could not resolve the indexer for the specified index.\""
        );

        var result = await Wire.Client(handler)
            .GetIndexerAsync("Nope", TestContext.Current.CancellationToken);

        Assert.Equal(
            (404, "No index found with name 'Nope'."),
            (result.StatusCode, result.ErrorMessage)
        );
    }

    [Fact]
    public async Task RebuildIndexAsync_Umbraco19_PutsTheRebuildForTheAlias()
    {
        var handler = Site("19.0.0", $"{Search}/rebuild", HttpStatusCode.OK, "");

        await Wire.Client(handler)
            .RebuildIndexAsync("Umb_Content", TestContext.Current.CancellationToken);

        handler.Require(
            r =>
                r.Method == HttpMethod.Put
                && r.Uri.PathAndQuery == $"{Search}/rebuild?indexAlias=Umb_Content",
            "PUT search/rebuild?indexAlias=Umb_Content"
        );
    }

    [Fact]
    public async Task RebuildIndexAsync_Umbraco19Rejected_KeepsUmbracosMessage()
    {
        const string Message =
            "Could not rebuild the index with the specified index alias. See the log for details.";
        var handler = Site(
            "19.0.0",
            $"{Search}/rebuild",
            HttpStatusCode.BadRequest,
            $"\"{Message}\""
        );

        var result = await Wire.Client(handler)
            .RebuildIndexAsync("Nope", TestContext.Current.CancellationToken);

        Assert.Equal((400, Message), (result.StatusCode, result.ErrorMessage));
    }

    [Fact]
    public async Task GetSearchersAsync_Umbraco19_ListsTheIndexAliases()
    {
        var result = await Wire.Client(Umbraco19Indexes())
            .GetSearchersAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(["Umb_Content", "Umb_Media"], result.Data!.Items.Select(s => s.Name));
    }

    [Fact]
    public async Task QuerySearcherAsync_Umbraco19_PostsTheAliasAndTerm()
    {
        var handler = Site(
            "19.0.0",
            $"{Search}/search",
            HttpStatusCode.OK,
            """{"total":0,"documents":[]}"""
        );

        await Wire.Client(handler)
            .QuerySearcherAsync("Umb_Media", "news", 5, 10, TestContext.Current.CancellationToken);

        var post = handler.Require(
            r => r.Method == HttpMethod.Post && r.Uri.AbsolutePath == $"{Search}/search",
            "POST search/search"
        );
        Assert.Equal(
            ("?skip=5&take=10", "Umb_Media", "news"),
            (
                post.Uri.Query,
                JsonNode.Parse(post.Body!)!["indexAlias"]!.GetValue<string>(),
                JsonNode.Parse(post.Body!)!["query"]!.GetValue<string>()
            )
        );
    }

    [Fact]
    public async Task QuerySearcherAsync_Umbraco19_MapsTheDocuments()
    {
        var handler = Site(
            "19.0.0",
            $"{Search}/search",
            HttpStatusCode.OK,
            """{"total":7,"documents":[{"id":"a83c8976-dc81-4f85-a2f1-519027863ff6","objectType":"Media","name":"Hello News","icon":"icon-folder"}]}"""
        );

        var result = await Wire.Client(handler)
            .QuerySearcherAsync("Umb_Media", "news", ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            (
                7,
                new SearchResultResponse
                {
                    Id = "a83c8976-dc81-4f85-a2f1-519027863ff6",
                    Name = "Hello News",
                    ObjectType = "Media",
                }
            ),
            (result.Data!.Total, Assert.Single(result.Data.Items))
        );
    }

    [Fact]
    public async Task QuerySearcherAsync_Umbraco19UnknownAlias_Fails404NamingTheAlias()
    {
        var handler = Site(
            "19.0.0",
            $"{Search}/search",
            HttpStatusCode.NotFound,
            "\"No searcher was found for the index alias 'ExternalIndex'.\""
        );

        var result = await Wire.Client(handler)
            .QuerySearcherAsync("ExternalIndex", "news", ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            (404, "No index found with name 'ExternalIndex'."),
            (result.StatusCode, result.ErrorMessage)
        );
    }

    [Fact]
    public async Task QuerySearcherAsync_Umbraco19ProblemDetailsError_ReadsTheProblem()
    {
        // A body that is not a bare string is still read as Umbraco's ProblemDetails.
        var handler = Site(
            "19.0.0",
            $"{Search}/search",
            HttpStatusCode.BadRequest,
            """{"title":"One or more validation errors occurred.","status":400}"""
        );

        var result = await Wire.Client(handler)
            .QuerySearcherAsync("Umb_Media", "news", ct: TestContext.Current.CancellationToken);

        Assert.Contains(
            "One or more validation errors occurred.",
            result.ErrorMessage,
            StringComparison.Ordinal
        );
    }
}
