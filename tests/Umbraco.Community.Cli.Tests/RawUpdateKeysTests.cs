using System.Text.Json.Nodes;
using Umbraco.Community.Cli.Client;
using Umbraco.Community.Cli.Commands;

namespace Umbraco.Community.Cli.Tests;

/// <summary>
/// ADR 0014: a schema update's <c>--json-body</c> may carry a key the bundled spec lacks when the
/// live item itself has it, so <c>get | update</c> round-trips on a newer Umbraco. The item is read
/// only when the spec alone finds an unknown key.
/// </summary>
public class RawUpdateKeysTests
{
    /// <summary>A live-item read that counts its calls and returns a canned response.</summary>
    private sealed class LiveRead(UmbracoResponse<JsonNode> response)
    {
        public int Calls { get; private set; }

        public Task<UmbracoResponse<JsonNode>> Read(CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(response);
        }
    }

    private static LiveRead Live(string json) =>
        new(UmbracoResponse<JsonNode>.Success(JsonNode.Parse(json)!));

    [Fact]
    public async Task CheckUpdateKeysAsync_BodyTheSpecCovers_DoesNotReadTheItem()
    {
        // Arrange
        var live = Live("""{ "alias": "page" }""");

        // Act
        var result = await RawBodyCommand.CheckUpdateKeysAsync(
            JsonNode.Parse("""{ "name": "Page" }""")!,
            SchemaNoun.DocumentTypes,
            allowUnknownKeys: false,
            live.Read,
            CancellationToken.None
        );

        // Assert
        Assert.Equal((true, 0), (result.IsSuccess, live.Calls));
    }

    [Fact]
    public async Task CheckUpdateKeysAsync_KeyTheLiveItemHas_ReturnsTheBodyUnchanged()
    {
        // Arrange
        var body = JsonNode.Parse("""{ "allowedInLibrary": true }""")!;
        var live = Live("""{ "alias": "page", "allowedInLibrary": false }""");

        // Act
        var result = await RawBodyCommand.CheckUpdateKeysAsync(
            body,
            SchemaNoun.DocumentTypes,
            allowUnknownKeys: false,
            live.Read,
            CancellationToken.None
        );

        // Assert
        Assert.Same(body, result.Data);
    }

    [Fact]
    public async Task CheckUpdateKeysAsync_KeyNeitherHas_ThrowsNamingItsPath()
    {
        // Arrange
        var live = Live("""{ "alias": "page", "allowedInLibrary": false }""");

        // Act
        var error = await Assert.ThrowsAsync<InvalidInputException>(() =>
            RawBodyCommand.CheckUpdateKeysAsync(
                JsonNode.Parse("""{ "allowedInLibraryz": true }""")!,
                SchemaNoun.DocumentTypes,
                allowUnknownKeys: false,
                live.Read,
                CancellationToken.None
            )
        );

        // Assert
        Assert.Contains("$.allowedInLibraryz", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckUpdateKeysAsync_LiveReadFails_ReturnsTheFailure()
    {
        // Arrange
        var live = new LiveRead(UmbracoResponse<JsonNode>.Failure(404, "Not found"));

        // Act
        var result = await RawBodyCommand.CheckUpdateKeysAsync(
            JsonNode.Parse("""{ "allowedInLibrary": true }""")!,
            SchemaNoun.DocumentTypes,
            allowUnknownKeys: false,
            live.Read,
            CancellationToken.None
        );

        // Assert
        Assert.Equal((false, 404), (result.IsSuccess, result.StatusCode));
    }

    [Fact]
    public async Task CheckUpdateKeysAsync_AllowUnknownKeys_SkipsTheCheckAndTheRead()
    {
        // Arrange
        var live = Live("""{ "alias": "page" }""");

        // Act
        var result = await RawBodyCommand.CheckUpdateKeysAsync(
            JsonNode.Parse("""{ "anything": 1 }""")!,
            SchemaNoun.DocumentTypes,
            allowUnknownKeys: true,
            live.Read,
            CancellationToken.None
        );

        // Assert
        Assert.Equal((true, 0), (result.IsSuccess, live.Calls));
    }
}
