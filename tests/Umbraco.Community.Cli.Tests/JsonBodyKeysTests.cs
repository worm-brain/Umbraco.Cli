using System.Text.Json.Nodes;
using Umbraco.Community.Cli.Commands;
using Umbraco.Community.Cli.Infrastructure;

namespace Umbraco.Community.Cli.Tests;

/// <summary>
/// The key check every <c>--json-body</c> goes through (ADR 0011): a key is unknown only where
/// none of the given schemas defines it, at its own position.
/// </summary>
public class JsonBodyKeysTests
{
    // A request with a name and a list of items, each with an alias and a free-form value.
    private static readonly JsonNode Request = JsonNode.Parse(
        """
        { "type": "object", "additionalProperties": false, "properties": {
            "name": { "type": "string" },
            "items": { "type": "array", "items": { "type": "object", "additionalProperties": false,
              "properties": { "alias": { "type": "string" }, "value": true } } },
            "first": { "$ref": "#/properties/items/items" } } }
        """
    )!;

    // A read shape that adds an id at the top and a state on each item.
    private static readonly JsonNode Read = JsonNode.Parse(
        """
        { "type": "object", "additionalProperties": false, "properties": {
            "id": { "type": "string" },
            "items": { "type": "array", "items": { "type": "object", "additionalProperties": false,
              "properties": { "alias": { "type": "string" }, "state": { "type": "string" } } } } } }
        """
    )!;

    [Fact]
    public void FindUnknown_KeysEitherSchemaDefinesAtTheirPosition_ReturnsNothing()
    {
        var body = JsonNode.Parse(
            """{ "id": "x", "name": "n", "items": [{ "alias": "a", "value": 1, "state": "Draft" }] }"""
        )!;

        Assert.Empty(JsonBodyKeys.FindUnknown(body, Request, Read));
    }

    [Fact]
    public void FindUnknown_KeyDefinedOnlyAtAnotherPosition_IsUnknownWhereItIs()
    {
        // "id" is a top-level key of the read shape, not an item key of either.
        var body = JsonNode.Parse("""{ "items": [{ "alias": "a", "id": "x" }] }""")!;

        Assert.Equal(["$.items[0].id"], JsonBodyKeys.FindUnknown(body, Request, Read));
    }

    [Fact]
    public void FindUnknown_KeyUnderAReference_IsResolvedThroughThePointer()
    {
        var body = JsonNode.Parse("""{ "first": { "alias": "a", "nope": 1 } }""")!;

        Assert.Equal(["$.first.nope"], JsonBodyKeys.FindUnknown(body, Request));
    }

    [Fact]
    public void ShapeOf_KeysTheLiveItemHasAtAnyDepth_AreKnown()
    {
        // ADR 0014: the live item's keys count, array items matched by shape rather than index.
        var live = JsonNode.Parse("""{ "newer": true, "items": [{ "alias": "a", "flag": 1 }] }""")!;
        var body = JsonNode.Parse(
            """{ "newer": false, "items": [{ "alias": "b" }, { "alias": "c", "flag": 2 }] }"""
        )!;

        Assert.Empty(JsonBodyKeys.FindUnknown(body, Request, JsonBodyKeys.ShapeOf(live)));
    }

    [Fact]
    public void ShapeOf_KeyTheLiveItemDoesNotHave_IsStillUnknown()
    {
        var live = JsonNode.Parse("""{ "newer": true, "items": [{ "alias": "a" }] }""")!;
        var body = JsonNode.Parse(
            """{ "newer": true, "items": [{ "alias": "a", "flagz": 1 }] }"""
        )!;

        Assert.Equal(
            ["$.items[0].flagz"],
            JsonBodyKeys.FindUnknown(body, Request, JsonBodyKeys.ShapeOf(live))
        );
    }

    [Fact]
    public void ShapeOf_LiveValueIsNull_DoesNotOpenTheKeysBelowIt()
    {
        // A null in the live item says nothing about the keys of an object put there.
        var live = JsonNode.Parse("""{ "first": null }""")!;
        var body = JsonNode.Parse("""{ "first": { "alias": "a", "nope": 1 } }""")!;

        Assert.Equal(
            ["$.first.nope"],
            JsonBodyKeys.FindUnknown(body, Request, JsonBodyKeys.ShapeOf(live))
        );
    }

    [Fact]
    public void FindUnknown_KeysInsideAFreeFormValue_AreNotChecked()
    {
        var body = JsonNode.Parse(
            """{ "items": [{ "alias": "a", "value": { "anything": [1] } }] }"""
        )!;

        Assert.Empty(JsonBodyKeys.FindUnknown(body, Request));
    }

    [Fact]
    public void Error_OneKeyInATypedBody_SaysTheCliWouldDropIt()
    {
        var error = JsonBodyKeys.Error(["$.a"], "the content update schema", typed: true);

        Assert.Equal(
            "--json-body has a key the content update schema does not define: $.a. "
                + "The CLI would drop it before sending the body. Run with --schema to see the "
                + "body's shape, or pass --allow-unknown-keys to drop it and carry on.",
            error.Message
        );
    }

    [Fact]
    public void Error_SeveralKeysInATypedBody_SaysTheCliWouldDropThem()
    {
        var error = JsonBodyKeys.Error(
            ["$.a", "$.b[0].c"],
            "the content update schema",
            typed: true
        );

        Assert.Equal(
            "--json-body has keys the content update schema does not define: $.a, $.b[0].c. "
                + "The CLI would drop them before sending the body. Run with --schema to see the "
                + "body's shape, or pass --allow-unknown-keys to drop them and carry on.",
            error.Message
        );
    }

    [Fact]
    public void Error_OneKeyInASchemaNounBody_SaysUmbracoWouldIgnoreIt()
    {
        var error = JsonBodyKeys.Error(["$.a"], "the template update schema", typed: false);

        Assert.Equal(
            "--json-body has a key the template update schema does not define: $.a. "
                + "Umbraco would ignore it. Run with --schema to see the body's shape, or pass "
                + "--allow-unknown-keys to send the body as it is.",
            error.Message
        );
    }

    [Fact]
    public void Parse_KeyRepeatedInANestedObject_FailsNamingItsPath()
    {
        var ex = Assert.Throws<InvalidInputException>(() =>
            JsonBodyKeys.Parse("""{ "variants": [{ "name": "a", "name": "b" }] }""")
        );

        Assert.Contains("$.variants[0].name", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_SameKeyInSeparateObjects_IsNotARepeat()
    {
        var body = JsonBodyKeys.Parse(
            """{ "a": { "x": 1 }, "b": { "x": 2 }, "c": [{ "x": 1 }, { "x": 2 }] }"""
        );

        Assert.Equal(2, body!["c"]![1]!["x"]!.GetValue<int>());
    }
}
