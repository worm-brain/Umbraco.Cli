using System.CommandLine;
using Umbraco.Community.Cli.Infrastructure;

namespace Umbraco.Community.Cli.Tests;

/// <summary>
/// A value of the wrong type is a parse error on every command. A command whose own validator read
/// such a value used to crash with a stack trace instead of an <c>invalid_argument</c> envelope.
/// </summary>
public class MalformedValueTests
{
    [Fact]
    public void Parse_MalformedValueForAnyTypedArgumentOrOption_IsReportedAsAParseError()
    {
        // Arrange: one command line per argument and option that is not free text or a switch, so
        // a command added later is covered as well.
        var root = TestCliRoot.Build();
        var lines = Commands(root, []).SelectMany(MalformedLines).ToList();

        // Act
        var failures = lines
            .Select(line => (Line: string.Join(' ', line), Problem: Problem(root, line)))
            .Where(r => r.Problem is not null)
            .Select(r => $"{r.Line}: {r.Problem}")
            .ToList();

        // Assert
        Assert.NotEmpty(lines);
        Assert.Empty(failures);
    }

    [Theory]
    [InlineData("content update notaguid --name x")]
    [InlineData("content update notaguid --json-body -")]
    [InlineData("media update notaguid --name x")]
    [InlineData("document-blueprint update notaguid --name x")]
    [InlineData("document-blueprint create --from-document notaguid --name x")]
    [InlineData("document-blueprint create --json-body - --parent notaguid")]
    [InlineData("content create --json-body - --id notaguid")]
    [InlineData("content list --all --take notaguid")]
    [InlineData("imaging resize-urls 3f7a8b2e-1234-5678-abcd-ef0123456789 notaguid --width 9")]
    public void Parse_MalformedValueBesideOtherOptions_IsReportedAsAParseError(string line) =>
        Assert.Null(Problem(TestCliRoot.Build(), line.Split(' ')));

    /// <summary>What is wrong with how a line holding the value <c>notaguid</c> is parsed, or null.</summary>
    private static string? Problem(RootCommand root, string[] line)
    {
        try
        {
            var errors = root.Parse(line, CliParserConfiguration.Create()).Errors;
            return errors.Any(e => e.Message.Contains("notaguid", StringComparison.Ordinal))
                ? null
                : $"not reported ({string.Join(" ", errors.Select(e => e.Message))})";
        }
        catch (InvalidOperationException ex)
        {
            return $"threw: {ex.Message}";
        }
    }

    private static IEnumerable<(string[] Path, Command Command)> Commands(
        Command command,
        string[] path
    ) =>
        command
            .Subcommands.SelectMany(sub => Commands(sub, [.. path, sub.Name]))
            .Prepend((path, command));

    private static IEnumerable<string[]> MalformedLines((string[] Path, Command Command) c)
    {
        // Text before the argument under test fills the ones ahead of it.
        for (var i = 0; i < c.Command.Arguments.Count; i++)
            if (IsTyped(c.Command.Arguments[i].ValueType))
                yield return [.. c.Path, .. Enumerable.Repeat("x", i), "notaguid"];
        foreach (var option in c.Command.Options.Where(o => IsTyped(o.ValueType)))
            yield return [.. c.Path, option.Name, "notaguid"];
    }

    private static bool IsTyped(Type type)
    {
        var item = type.IsArray ? type.GetElementType()! : type;
        item = Nullable.GetUnderlyingType(item) ?? item;
        // --help and --version have the type void.
        return item.IsValueType && item != typeof(bool) && item != typeof(void);
    }
}
