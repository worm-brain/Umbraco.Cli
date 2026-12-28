using System.CommandLine;
using System.CommandLine.Parsing;

namespace Umbraco.Community.Cli.Infrastructure;

/// <summary>Helpers for command validators and for options built by factories.</summary>
public static class CommandValidation
{
    /// <summary>
    /// Makes every command's validators run only when all the values given to it parse, so a
    /// validator can read any option or argument. System.CommandLine runs them before it converts
    /// the values, and reading a malformed one throws, which used to end the CLI with a stack
    /// trace. The malformed value is then the error reported. Applied once to the finished tree,
    /// so no command has to remember it.
    /// </summary>
    /// <param name="command">The root (or any) command; its subcommands are included.</param>
    public static void SkipOnMalformedValues(Command command)
    {
        for (var i = 0; i < command.Validators.Count; i++)
        {
            var validate = command.Validators[i];
            command.Validators[i] = result =>
            {
                if (result.Children.All(Parses))
                    validate(result);
            };
        }
        foreach (var sub in command.Subcommands)
            SkipOnMalformedValues(sub);
    }

    /// <summary>Whether the value given for an option or argument converts to its type.</summary>
    private static bool Parses(SymbolResult result)
    {
        try
        {
            // Reading is the only public way to ask; it throws when the conversion fails.
            _ = result switch
            {
                OptionResult option => option.GetValueOrDefault<object?>(),
                ArgumentResult argument => argument.GetValueOrDefault<object?>(),
                _ => null,
            };
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Marks an option required, for options built by a factory rather than an initializer.</summary>
    /// <typeparam name="TOption">The option type, kept so a subclass keeps its members.</typeparam>
    /// <param name="option">The option.</param>
    /// <returns>The same option.</returns>
    public static TOption AsRequired<TOption>(this TOption option)
        where TOption : Option
    {
        option.Required = true;
        return option;
    }
}
