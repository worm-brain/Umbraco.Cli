# AGENTS.md

Guidance for AI agents and human contributors working **in this repository** (editing
the code, opening issues and PRs). This is the canonical instructions file; tool-specific
files such as `CLAUDE.md` redirect here.

> **Using the `umbraco` CLI to drive an Umbraco instance, not editing this repo?**
> You are in the wrong file. Read [`docs/agent-guide.md`](docs/agent-guide.md) - the
> operating manual for agents that call the CLI - and [`docs/commands.md`](docs/commands.md)
> for the full command reference.

---

## Contribution policy (read this before opening a pull request)

Ideas, bug reports, and feature requests are welcome from everyone, human or AI.
**Pull requests are issue-first and invitation-only.** Do not open a PR unless there is an
issue a maintainer has accepted (labelled `accepted` or `help wanted`). Unsolicited
AI-generated PRs for low-value changes (typo sweeps, speculative refactors, reformatting,
drive-by dependency bumps) will be closed unread. The full rules, and the reasoning, are in
[`CONTRIBUTING.md`](CONTRIBUTING.md). Read it first.

---

## What this is

A cross-platform .NET 10 CLI (`umbraco`) for the Umbraco 17+ Management API, shipped as a
NuGet global tool (`Umbraco.Community.Cli`; the command is `umbraco`). It is designed to be
driven both by humans (Spectre.Console tables) and by AI agents/scripts (structured JSON).
JSON is the default output whenever stdout is not a TTY.

## Working rules

- Verify Management API routes, models and package APIs against `spec/management.json` and the
  installed packages before use; never invent endpoints, aliases or members.
- Record decisions in [`docs/adr/`](docs/adr/): a change to a contract, a dependency, the supported
  Umbraco range or something an earlier ADR decided gets a new ADR.
- Organise by feature: one folder per noun under `Commands/`, holding its verbs (see Conventions
  below). Shared behaviour lives in `CommandExecutor` and `Infrastructure/`, not in commands.
- Tooling: xUnit v3 for tests, CSharpier for formatting, analyzers with warnings as errors.
- One tool covers several Umbraco majors: the tested range is in `VersionSupport`, and the CLI keeps
  its own SemVer line.
- Run the tests before every commit and read the build summary.
- C# members carry XML doc comments, and new or changed code comes with tests
  (`MethodName_Scenario_ExpectedBehaviour` names).
- Conventional Commits, ASCII only.
- Every user-visible change adds a line under `## [Unreleased]` in [`CHANGELOG.md`](CHANGELOG.md),
  and a command change also updates [`docs/commands.md`](docs/commands.md).
- Branches: `main` plus one short-lived branch per pull request.

## Issue tracking

The repo is hosted at **https://github.com/worm-brain/Umbraco.Cli**. **All issues, to-dos,
bugs, and tasks are tracked as GitHub issues** - there is no in-repo TODO/backlog file. When
you discover a bug or think of an improvement while working, file it as a GitHub issue
(`gh issue create`) rather than leaving a `// TODO` or noting it only in chat. Existing
issues use labels like `bug`, `ci-cd`, `infrastructure`, `architecture`, and `phase-N`;
reuse them for consistency.

## Commands

```bash
dotnet build                                   # build the solution
dotnet test                                    # run all tests
dotnet test --project tests/Umbraco.Community.Cli.Tests --filter-class "*CommandExecutorTests"   # one test class
dotnet test --project tests/Umbraco.Community.Cli.Tests --filter-method "*RunObject_ApiFailure_WritesErrorAndReturnsOne"  # one test
dotnet pack Umbraco.Community.Cli.slnx -o artifacts        # build the tool package
dotnet tool install --global --add-source ./artifacts Umbraco.Community.Cli --prerelease  # install locally to test
dotnet tool restore && dotnet csharpier format .   # format (CSharpier, pinned in .config/dotnet-tools.json)
dotnet run -c Release --project tests/Umbraco.Community.Cli.Benchmarks -- --filter "*"   # benchmarks, see its README
```

The tests are xUnit v3 on Microsoft.Testing.Platform (`global.json` selects the runner), so
`dotnet test` takes xUnit's `--filter-class`, `--filter-method` and `--filter-query` instead of
VSTest's `--filter`. Name the project with `--project` when filtering: a test project in which the
filter matches nothing fails the run.

To release, move the `## [Unreleased]` entries under `## [x.y.z] - <date>` in the commit you tag,
then push the tag `vx.y.z`. `release.yml` runs the security gate, the tests on Linux, Windows and
macOS, packs, publishes to nuget.org and creates the GitHub Release from that CHANGELOG section. A
suffix (`v0.2.0-rc.1`) makes a pre-release.

There is no linter beyond the compiler + analyzers. Warnings are errors and the `latest-recommended`
analyzer set is on (`Directory.Build.props`); a rule is relaxed only in `.editorconfig`, scoped to the
files it does not fit and with the reason beside it. The generated Kiota client is excluded from
analysis. Formatting is CSharpier.

### Live integration tests: use the dev site

`tests/Umbraco.Community.Cli.IntegrationTests` runs the built CLI against a live Umbraco instance, and
skips every test when there is none. Don't rely on a hand-built instance (such as
`https://localhost:45000`): use the harness's throwaway dev site, which any machine can create.

```bash
python3 tests/hands-on/dev-site.py test                      # create/start sites/dev, run the suite
python3 tests/hands-on/dev-site.py test --filter-class "*EffectIntegrationTests"
python3 tests/hands-on/dev-site.py down                      # stop it (keeps its content)
python3 tests/hands-on/dev-site.py env                       # host + credentials, e.g. for scripts/fetch-spec.ps1
```

The first run takes a few minutes: it creates an Umbraco 17 site and fills it with the hands-on
fixture site (content, languages, media, dictionary). Later runs just start it. The suite runs
with its own CLI config (`UMBRACO_TEST_CONFIG`, a single `dev` profile), so it never reads or
writes your personal `umbraco` profiles. On Windows type `python` for `python3`. See
[`tests/hands-on/README.md`](tests/hands-on/README.md).

### One SDK and target framework

`global.json` pins the SDK band (SDK 11), and every workflow's `setup-dotnet` reads it
(`global-json-file`), so CI builds with the SDK you build with. The same step also installs the
.NET 10 SDK (`dotnet-version: 10.0.x`): the tool targets `net10.0`, its tests run on the .NET 10
runtime, and CSharpier does not roll forward. The target framework (`net10.0`), the shared build
settings and the package metadata live in `Directory.Build.props`; every package version lives in
`Directory.Packages.props` (central package management), so a `PackageReference` never carries a
version. The tool sets `RollForward=Major`, so it also starts where only a newer runtime is
installed (ADR 0013).

## Architecture

Five projects (`Umbraco.Community.Cli.slnx`):

- **`src/Umbraco.Community.Cli`** - the executable: command tree, DI wiring, config, output writers.
- **`src/Umbraco.Community.Cli.Client`** - the typed HTTP client for the Management API. Isolated so
  the generated client can be regenerated when the Umbraco API changes without touching
  command logic. The client is a Kiota-generated `UmbracoApiClient` (under `Generated/`)
  wrapped by a thin hand-written `UmbracoManagementClient` adapter.
- **`tests/Umbraco.Community.Cli.Tests`** - the unit tests: commands against a fake client, the
  client against canned HTTP, request counts against a fake Umbraco.
- **`tests/Umbraco.Community.Cli.IntegrationTests`** - the built CLI run as a subprocess against a
  live Umbraco site; every test skips when there is none (see "Live integration tests" above).
- **`tests/Umbraco.Community.Cli.Benchmarks`** - BenchmarkDotNet measurements, not tests: `dotnet
  test` skips the project; see its README.

### The command execution pipeline (the core pattern)

Every API-backed command is built the same way, so to add a command you fill in only what
differs. The flow:

1. **`Program.cs`** builds the DI container and the `System.CommandLine` root command, then
   calls each `XxxCommand.Build(executor)` to attach the subcommand tree. Each top-level noun
   (content, media, users, ...) has a folder under `Commands/` with one `XxxCommand.cs` that
   wires up child verb commands (`list`, `get`, `create`, ...).

2. **`GlobalOptions`** holds the recursive options (`--host`, `--token`, `--output`,
   `--quiet`, `--verbose`, `--config`) as singletons. They are added once to the root and are
   readable off any subcommand's `ParseResult` - so command `Build` methods do not thread
   option instances through their signatures. (Exception: the `auth login`/`logout` commands
   take specific options explicitly because they run *before* auth exists.)

3. A leaf command's `SetAction` delegates to **`CommandExecutor`**, passing: the command name
   (e.g. `"content.list"`), a lambda `(client, ct) => client.SomeApiCall(...)`, and a render
   strategy. Use the right helper:
   - `RunObjectAsync` - serialize the returned object (`WriteSuccess`).
   - `RunPagedAsync` / `RunCompleteListAsync` - a list of entities. Structured output is
     serialized from the items themselves so it matches the matching `get`; the `headers` + `row`
     projection is for the human table only. Never derive JSON keys from a column caption, or
     you get `"published": "True"` where `get` says `"isPublished": true`.
   - `RunListAsync` - the general form, for a list that is not the client's own list type.
   - `RunReportAsync` - a computed report that is complete by construction (`content diff`,
     `schema diff`): the row records are serialized as they are, so it still gets real
     types rather than caption-keyed strings, and `meta` says `hasMore: false`. The apply
     commands write the same way through `CommandExecutor.WriteReport`.
   - `RunMessageAsync` - fixed success message (for delete/publish-style calls).

4. **`CommandExecutor.RunAsync`** is the single place that: builds the `CommandContext` (via
   `CommandContextFactory`), runs the client call, maps a failed `UmbracoResponse<T>` to
   `WriteError` + exit code 1, renders on success, and backstops any unexpected exception into
   a clean error. Exit codes: `0` success, `1` API/unexpected failure, `2` aborted before
   running (no host / not authenticated), `130` cancelled (Ctrl-C).

5. **`CommandContextFactory.CreateAsync`** resolves host + bearer token (precedence:
   `--token` > config/`UMBRACO_CLIENT_*` via OAuth2 client-credentials), configures the
   `HttpClient` base address + auth header, picks the `IOutputWriter`, and throws
   `CommandAbortedException` (after writing the error) when host/credentials are missing.

So: **command files contain almost no logic** - just option definitions and the lambdas.
Cross-cutting behavior (auth, error mapping, exit codes, rendering) lives in
`CommandExecutor` + `CommandContextFactory`. Put new shared behavior there, not in commands.

### Client layer

- **`IUmbracoManagementClient`** is the seam. All commands depend on this interface;
  `IUmbracoManagementClientFactory.Create(HttpClient)` produces it. Tests inject
  `FakeUmbracoManagementClient` via a fake factory - this is what makes commands testable
  without HTTP.
- **`UmbracoManagementClient`** is a thin adapter over the Kiota-generated `UmbracoApiClient`.
  Every call goes through `GuardedAsync`, which converts transport failures (unreachable host,
  timeout, unreadable JSON) into a failed `UmbracoResponse<T>` with `StatusCode = 0` rather
  than throwing. API error bodies are unwrapped to their `title`/`detail` field in
  `BuildErrorAsync`.
- **`UmbracoResponse<T>`** is the uniform envelope (`IsSuccess`, `Data`, `StatusCode`,
  `ErrorMessage`) returned by every client method - never throws for HTTP-level errors.
- **`UmbracoAuthService`** fetches and caches the client-credentials token (thread-safe,
  refreshes at a tenth of the token's lifetime, at most 60 s, before expiry), keyed by host,
  client id and a secret fingerprint. The CLI gives it a `FileTokenCache` so tokens outlive the
  process (off with `UMBRACO_NO_TOKEN_CACHE=1`), and `TokenRefreshHandler` retries a
  request once with a new token on a 401.
- The generated client is produced by Kiota from `spec/management.json` and checked in, so
  building needs no live Umbraco instance. Regenerate with `./scripts/regen-client.ps1` (and
  refresh the spec first with `./scripts/fetch-spec.ps1` if needed). The tested Umbraco range
  lives in `VersionSupport` (the spec only says `"Latest"`): update `MinMajor`/`MaxMajor` when
  the spec moves to a new major.

### Config & output

- **`ConfigStore`** loads/saves `CliConfig` at the OS app-data path
  (`%APPDATA%/Umbraco/config.json` etc.). Environment variables (`UMBRACO_HOST` /
  `UMBRACO_CLIENT_ID` / `UMBRACO_CLIENT_SECRET`) take precedence over the file, per-field.
- **`OutputWriterFactory`** picks the writer: explicit `--output json|human|csv`, else JSON
  when `Console.IsOutputRedirected`, else human (csv is only ever explicit). `JsonOutputWriter`
  writes the `{status, data, meta}` envelope to stdout and
  `{status, exitCode, httpStatus?, message, category, meta}` errors to **stderr**; `CsvOutputWriter` emits RFC-4180 CSV; `HumanOutputWriter` uses Spectre.Console.
  Table/`--fields` shaping is shared via `OutputShaping` so list and get output agree on
  camelCase field keys across formats. `--quiet` wraps the writer (`QuietOutputWriter`) to drop
  success chatter; `ConsoleColorSetup` honours `NO_COLOR`.

## Conventions specific to this repo

- Adding a command = new `XxxVerbCommand.cs` in the noun's folder + register it in the noun's
  `XxxCommand.Build`. Mirror an existing one (e.g. `Commands/Content/ContentListCommand.cs`)
  rather than inventing a new shape. Then add it to [`docs/commands.md`](docs/commands.md).
  A write declares `.Mutating()` (and `.Destructive(...)` / `.DestructiveWith(...)` if it can lose
  data); its call returns data via `.Then(ItemRef.Of(id))` or `.ThenRead(...)` - a write that
  returns nothing does not compile. `meta.command` is derived from the tree: never type it. Help
  text follows [`docs/conventions.md`](docs/conventions.md) section 8, which `HelpTextTests`
  enforces. That includes checking that every `Examples:` line parses against the tree, using the
  8.5 placeholders, and that `docs/commands.md` names only real command paths and options.
  (Folder and class names such as `ContentTypes/` predate the singular nouns.)
- Errors are data, not exceptions: return `UmbracoResponse.Failure(...)` from the client; let
  `CommandExecutor` translate to exit codes. Do not `Console.WriteLine`/`throw` from commands
  for expected failures.
- Tests that capture stdout/stderr share the `[Collection("ConsoleCapture")]` collection
  because `Console.SetOut/SetError` are process-global - keep new console-capturing tests in
  that collection.
- The machine-readable command catalog (`umbraco commands`) is generated from the command
  tree, so it stays in sync automatically. When you change a command's options or help, the
  catalog updates for free - but the hand-written [`docs/commands.md`](docs/commands.md) does
  not, so update it in the same PR.
- New top-level nouns are registered in `Commands/CliRoot.cs`, the one place the tree is
  assembled.

## CLI surface consistency

The public surface (nouns, verbs, arguments, options, output, error categories, exit codes) must
be consistent. Consistency and the best design for the user outrank any single earlier decision.

Sources of truth, in order:

1. [`docs/conventions.md`](docs/conventions.md) - the design rules.
2. [`docs/surface.json`](docs/surface.json) - the current surface, generated from the command
   tree. `SurfaceSnapshotTests` fails when it is stale; regenerate it with
   `UPDATE_SURFACE=1 dotnet test --project tests/Umbraco.Community.Cli.Tests --filter-class "*SurfaceSnapshotTests"` and commit
   it with the change, so every surface change is one reviewable diff.
3. ADRs, plans and issue bodies - history and rationale, not requirements. An issue's plan is a
   snapshot of intent from when it was written.

Rules:

- **Before adding or changing anything on the surface**, read `conventions.md` and find how
  comparable commands already do it in `surface.json`. Match them.
- **If an ADR, plan or issue conflicts with the conventions**, or would make the surface
  inconsistent, don't silently follow it or silently ignore it: name it, say what is outdated,
  and propose the alternative.
- **If doing it properly means changing other commands too**, propose the cross-cutting change and
  list every affected command. No one-off exceptions.
- **Bug fixes stay local.** File any cross-cutting surface problem you notice as a GitHub issue
  labelled `api-consistency` and mention it in your summary, rather than widening the fix.
- **You may propose a convention change; only the maintainer accepts one.** An accepted change
  is made to the rule in `conventions.md` itself; the issue and commit carry the reason.
- **When asking the maintainer a design question**, first summarise the relevant current surface
  and conventions, and how each option compares to existing commands.

## Domain glossary and decisions

- Ubiquitous language: [`CONTEXT.md`](CONTEXT.md).
- Architecture decisions: [`docs/adr/`](docs/adr/).
