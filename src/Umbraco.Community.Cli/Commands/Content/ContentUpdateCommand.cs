using System.CommandLine;
using System.Text.Json;
using Umbraco.Community.Cli.Client;
using Umbraco.Community.Cli.Infrastructure;

namespace Umbraco.Community.Cli.Commands.Content;

/// <summary>Wires the <c>content update</c> command.</summary>
public static class ContentUpdateCommand
{
    /// <summary>
    /// Builds the <c>content update</c> command: the body is merged into the item unless <c>--replace</c> is given.
    /// </summary>
    /// <param name="executor">The shared command executor.</param>
    /// <returns>The configured command.</returns>
    public static Command Build(CommandExecutor executor)
    {
        var cmd = new Command(
            "update",
            "Update an existing content item from a JSON body file.\n\nValues and variants in the body are MERGED into the item, matched on alias + culture + segment: anything you leave out keeps its current value, and the item's template is preserved. Pass --replace for the old behaviour, where the body's values and variants replace the item's wholesale."
        )
            .WithExamples(
                "umbraco content update 3f7a8b2e-... --json-body ./update.json",
                "umbraco content update 3f7a8b2e-... --json-body ./full.json --replace",
                "umbraco content update 3f7a8b2e-... --json-body ./update.json --template blogPost",
                "umbraco content update 3f7a8b2e-... --template blogPost"
            )
            .Mutating();
        // id and --json-body are optional at the PARSE level only so that `--schema` can
        // describe the body without them. A nullable id makes "omitted" (null) unambiguous
        // versus an explicit all-zero GUID. Both are required for an actual update, enforced by
        // the parse-level validator below (a proper, local parse error).
        var idArg = new Argument<Guid?>("id")
        {
            Description = "Content item ID.",
            Arity = ArgumentArity.ZeroOrOne,
        }.RequiredUnless("--schema");
        // A --template change needs no body (#208), so --template is an alternative too.
        var body = new JsonBodyOption(
            "Path to a JSON file (or - for stdin) containing the update request body."
        )
            .BodyRequiredUnless("--schema", "--template")
            .WithAllowUnknownKeys(typed: true);
        var replaceOpt = new Option<bool>("--replace")
        {
            Description =
                "Replace the item's values and variants with the body's instead of merging into them. "
                + "Anything absent from the body is cleared.",
        };
        // Replacing drops whatever is not given, which the CLI cannot restore (docs/conventions.md 5.2).
        cmd.DestructiveWith(replaceOpt, _ =>
            "Replace this content item's values and variants, clearing anything the body leaves out?"
        );
        var templateOpt = new Option<string?>("--template")
        {
            Description =
                "Template to set on the item, by alias, name or id. Omitted, the current template is kept.",
        };
        cmd.Add(idArg);
        cmd.Add(replaceOpt);
        cmd.Add(templateOpt);
        body.AddTo(cmd);

        cmd.Validators.Add(result =>
        {
            if (body.SchemaRequested(result))
                return;
            // A --template change needs no body (#208): the update merges, so an empty body
            // leaves every value as it is and only the template moves. --replace is the
            // exception - with no body it would clear every value - so it still needs one.
            var hasBody = body.HasBody(result);
            var hasTemplate = TemplateValue(result.GetValue(templateOpt)) is not null;
            if (result.GetValue(idArg) is null || !(hasBody || hasTemplate))
                result.AddError(
                    "Supply the content id and --json-body (or --template on its own). "
                        + "Run with --schema to see the JSON body shape."
                );
            else if (result.GetValue(replaceOpt) && !hasBody)
                result.AddError(
                    "--replace needs --json-body: with no body it would clear every value."
                );
        });

        cmd.SetAction(
            (parseResult, ct) =>
            {
                // --schema is a local describe-and-exit (like --help).
                if (body.SchemaRequested(parseResult))
                {
                    JsonBodySchema.Print<UpdateContentRequest>();
                    return Task.FromResult(0);
                }

                return executor.RunObjectAsync(
                    parseResult,
                    async (client, c) =>
                    {
                        // The validator guarantees an id, and a body or a --template.
                        var id = parseResult.GetValue(idArg)!.Value;

                        // No body means a template-only change: an empty request merges as
                        // "change nothing", so only the --template below takes effect.
                        var request = body.HasBody(parseResult)
                            ? ReadRequest(
                                await body.ReadAsync(parseResult, c),
                                body.UnknownKeysAllowed(parseResult)
                            )
                            : new UpdateContentRequest();

                        // --template wins over a template in the body, the way an explicit flag
                        // normally beats a file the caller may not have written.
                        if (TemplateValue(parseResult.GetValue(templateOpt)) is { } template)
                            request = request with
                            {
                                Template = ContentTemplateReference.Parse(template),
                            };

                        return await client.UpdateContentAsync(
                            id,
                            request,
                            WriteModes.FromReplaceFlag(parseResult.GetValue(replaceOpt)),
                            c
                        );
                    },
                    ct
                );
            }
        );

        return cmd;
    }

    /// <summary>Reads the body into the request, with its read-only keys to compare (#491).</summary>
    /// <param name="json">The body text.</param>
    /// <param name="allowUnknownKeys"><c>--allow-unknown-keys</c>.</param>
    /// <returns>The request.</returns>
    /// <exception cref="InvalidInputException">The body is not a valid update request.</exception>
    private static UpdateContentRequest ReadRequest(string json, bool allowUnknownKeys)
    {
        var request = JsonBodyModel.Deserialize<UpdateContentRequest>(
            json,
            allowUnknownKeys,
            "the content update schema"
        ) ?? throw new InvalidInputException("Invalid JSON body.");
        return request with
        {
            ReadOnlyValues = JsonBodyModel.ReadOnlyValues<UpdateContentRequest>(
                JsonBodyKeys.Parse(json),
                allowUnknownKeys
            ),
        };
    }

    /// <summary>
    /// The <c>--template</c> value, or null when it was not given. A blank value counts as not
    /// given. One rule, shared by the validator and the action.
    /// </summary>
    /// <param name="raw">The raw option value.</param>
    /// <returns>The template reference text, or null.</returns>
    private static string? TemplateValue(string? raw) => raw is { Length: > 0 } ? raw : null;
}
