using System.CommandLine;
using Umbraco.Community.Cli.Client;
using Umbraco.Community.Cli.Commands;
using Umbraco.Community.Cli.Infrastructure;
using Umbraco.Community.Cli.Infrastructure.Config;
using Umbraco.Community.Cli.Infrastructure.Http;

namespace Umbraco.Community.Cli.Tests;

/// <summary>
/// Builds the real <c>umbraco</c> command tree (via <see cref="CliRoot"/>) with inert
/// dependencies, for tests that need the shipped surface but never make a request.
/// </summary>
internal static class TestCliRoot
{
    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    /// <summary>Builds the fully-assembled root command.</summary>
    /// <returns>The same tree <c>Program.cs</c> parses against.</returns>
    public static RootCommand Build()
    {
        var stub = new StubHttpClientFactory();
        // A throwaway config path so building the tree never touches the user's real config.
        var configStore = new ConfigStore(
            Path.Combine(Path.GetTempPath(), $"umbraco-test-root-{Guid.NewGuid()}.json")
        );
        var authService = new UmbracoAuthService(stub);
        var globalOptions = new GlobalOptions();
        var factory = new CommandContextFactory(
            configStore,
            authService,
            stub,
            globalOptions,
            new UmbracoManagementClientFactory(),
            new MutationInterceptState()
        );
        var executor = new CommandExecutor(factory, new ConsoleConfirmationPrompt());

        return CliRoot.Build(
            globalOptions,
            configStore,
            authService,
            executor,
            stub,
            new UmbracoManagementClientFactory()
        );
    }

    /// <summary>
    /// Runs <c>&lt;command&gt; --schema</c> against the real tree and returns the JSON Schema it
    /// prints. Captures stdout, so only call it from a <c>ConsoleCapture</c> test.
    /// </summary>
    /// <param name="command">The command path, e.g. <c>content update</c>.</param>
    /// <returns>The printed schema.</returns>
    public static async Task<System.Text.Json.Nodes.JsonNode> PrintedSchemaAsync(string command)
    {
        var out_ = Console.Out;
        var stdout = new StringWriter();
        Console.SetOut(stdout);
        try
        {
            var exit = await Build().Parse($"{command} --schema").InvokeAsync();
            Assert.Equal(0, exit);
        }
        finally
        {
            Console.SetOut(out_);
        }
        return System.Text.Json.Nodes.JsonNode.Parse(stdout.ToString())!;
    }
}
