using System.CommandLine;
using Umbraco.Community.Cli.Client;
using Umbraco.Community.Cli.Infrastructure;

namespace Umbraco.Community.Cli.Commands.UserGroups;

/// <summary>
/// Wires the <c>user-group</c> noun (issue #109) and its verbs: list/get/create/update/delete,
/// delete of one or several groups, and add-users/remove-users membership. Create and update set
/// granular per-document permissions with <c>--document-permission</c> (#111).
/// </summary>
public static class UserGroupsCommand
{
    /// <summary>Builds the <c>user-group</c> noun with its verbs.</summary>
    /// <param name="executor">The shared command executor.</param>
    /// <returns>The configured command.</returns>
    public static Command Build(CommandExecutor executor)
    {
        var cmd = new Command(
            "user-group",
            "List, inspect, and manage Umbraco user groups."
        ).WithExamples(
            "umbraco user-group list",
            "umbraco user-group create --alias editors --name Editors --section Umb.Section.Content"
        );
        cmd.Add(BuildList(executor));
        cmd.Add(BuildGet(executor));
        cmd.Add(BuildCreate(executor));
        cmd.Add(BuildUpdate(executor));
        cmd.Add(BuildDelete(executor));
        cmd.Add(BuildAddUsers(executor));
        cmd.Add(BuildRemoveUsers(executor));
        return cmd;
    }

    private static Command BuildList(CommandExecutor executor)
    {
        var cmd = new Command("list", "List user groups.").WithExamples(
            "umbraco user-group list",
            "umbraco user-group list --output json"
        );
        var (skipOpt, takeOpt) = PagingOptions.Add(cmd);
        cmd.SetAction(
            (parseResult, ct) =>
                executor.RunPagedAsync(
                    parseResult,
                    (client, skip, take, c) => client.GetUserGroupsAsync(skip, take, c),
                    ["Id", "Alias", "Name", "Sections"],
                    g => new[] { g.Id.ToString(), g.Alias, g.Name, string.Join(",", g.Sections) },
                    parseResult.GetValue(skipOpt),
                    parseResult.GetValue(takeOpt),
                    ct
                )
        );
        return cmd;
    }

    private static Command BuildGet(CommandExecutor executor)
    {
        var cmd = new Command("get", "Get a user group by id, alias or name.").WithExamples(
            "umbraco user-group get blogEditors"
        );
        var idArg = Reference.Argument(EntityKind.UserGroup);
        cmd.Add(idArg);
        cmd.SetAction(
            (parseResult, ct) =>
                executor.RunObjectAsync(
                    parseResult,
                    (client, c) =>
                        idArg.WithResolvedAsync(
                            parseResult,
                            client,
                            id => client.GetUserGroupByIdAsync(id, c),
                            c
                        ),
                    ct
                )
        );
        return cmd;
    }

    private static Command BuildCreate(CommandExecutor executor)
    {
        var cmd = new Command("create", "Create a user group.")
            .WithExamples(
                "umbraco user-group create --alias editors --name Editors --section Umb.Section.Content --fallback-permission Umb.Document.Read",
                "umbraco user-group create --alias blogEditors --name \"Blog editors\" --document-permission 3f7a8b2e-...=Umb.Document.Read,Umb.Document.Update"
            )
            .Mutating();
        var aliasOpt = new Option<string>("--alias")
        {
            Required = true,
            Description = "Unique group alias.",
        };
        var nameOpt = new Option<string>("--name") { Required = true, Description = "Group name." };
        var shared = new SharedGroupOptions();
        var idOpt = new Option<Guid?>("--id")
        {
            Description = "Optional client-supplied id, so a retried create is idempotent.",
        };
        cmd.Add(aliasOpt);
        cmd.Add(nameOpt);
        shared.AddTo(cmd);
        cmd.Add(idOpt);
        cmd.SetAction(
            (parseResult, ct) =>
            {
                var s = shared.ReadInto(parseResult);
                return executor.RunObjectAsync(
                    parseResult,
                    (client, c) =>
                        client.CreateUserGroupAsync(
                            new CreateUserGroupRequest
                            {
                                Id = parseResult.GetValue(idOpt),
                                Alias = parseResult.GetValue(aliasOpt)!,
                                Name = parseResult.GetValue(nameOpt)!,
                                Icon = s.Icon,
                                Description = s.Description,
                                Sections = s.Sections,
                                Languages = s.Languages,
                                FallbackPermissions = s.FallbackPermissions,
                                HasAccessToAllLanguages = s.HasAccessToAllLanguages ?? false,
                                DocumentRootAccess = s.DocumentRootAccess ?? false,
                                MediaRootAccess = s.MediaRootAccess ?? false,
                                DocumentStartNode = s.DocumentStartNode,
                                MediaStartNode = s.MediaStartNode,
                                // An entry with no verbs means "none for this document" on update;
                                // a new group has none to remove, so it is dropped.
                                DocumentPermissions =
                                [
                                    .. (s.DocumentPermissions ?? []).Where(p => p.Verbs.Count > 0),
                                ],
                                HasAccessToInvariantForVariant = s.HasAccessToInvariantForVariant,
                            },
                            c
                        ),
                    ct
                );
            }
        );
        return cmd;
    }

    /// <summary>
    /// Builds <c>user-group update</c>: reads the group, lays the given options over it and writes
    /// it back, so an omitted option keeps its value (docs/conventions.md 5.1). The API itself takes
    /// the whole group, which is why this used to reset everything not passed.
    /// </summary>
    /// <param name="executor">The shared command executor.</param>
    /// <returns>The configured command.</returns>
    private static Command BuildUpdate(CommandExecutor executor)
    {
        var cmd = new Command(
            "update",
            "Update a user group by id, alias or name. Omitted options keep their values.\n\n"
                + "--document-permission replaces the permissions on the documents it names and keeps the "
                + "rest; <id>= with no verbs removes that document's entry, so the fallback permissions "
                + "apply to it again."
        )
            .WithExamples(
                "umbraco user-group update editors --name \"Site editors\"",
                "umbraco user-group update editors --section Umb.Section.Media --document-start-node <id>",
                "umbraco user-group update editors --document-permission 3f7a8b2e-...=Umb.Document.Read",
                "umbraco user-group update editors --document-permission 3f7a8b2e-...=   # remove it"
            )
            .Mutating();
        var idArg = Reference.Argument(EntityKind.UserGroup);
        var aliasOpt = new Option<string?>("--alias") { Description = "New group alias." };
        var nameOpt = new Option<string?>("--name") { Description = "New group name." };
        var shared = new SharedGroupOptions();
        cmd.Add(idArg);
        cmd.Add(aliasOpt);
        cmd.Add(nameOpt);
        shared.AddTo(cmd);
        cmd.SetAction(
            (parseResult, ct) =>
            {
                var s = shared.ReadInto(parseResult);
                return executor.RunMessageAsync(
                    parseResult,
                    (client, c) =>
                        idArg.WithResolvedAsync(
                            parseResult,
                            client,
                            async id =>
                            {
                                var current = await client.GetUserGroupByIdAsync(id, c);
                                if (!current.IsSuccess)
                                    return UmbracoResponse<UserGroupResponse>.FailureFrom(current);
                                var request = Merge(
                                    current.Data!,
                                    parseResult.GetValue(aliasOpt),
                                    parseResult.GetValue(nameOpt),
                                    s
                                );
                                // An update's data is the resulting group, as get shows it.
                                return await client
                                    .UpdateUserGroupAsync(id, request, c)
                                    .ThenRead(() => client.GetUserGroupByIdAsync(id, c));
                            },
                            c
                        ),
                    "User group updated.",
                    ct
                );
            }
        );
        return cmd;
    }

    /// <summary>
    /// The update request for a group: each given value over the current one. Lists given replace
    /// the list; a start node and root access say opposite things, so setting one clears the other.
    /// Document permissions merge by document: a given document's entry replaces the current one
    /// (or, with no verbs, removes it) and the others are kept; none given leaves them to the client
    /// to carry through.
    /// </summary>
    /// <param name="current">The group as it is now.</param>
    /// <param name="alias">The new alias, or null to keep it.</param>
    /// <param name="name">The new name, or null to keep it.</param>
    /// <param name="given">The shared options as parsed; null or empty means not given.</param>
    /// <returns>The request to send.</returns>
    internal static UpdateUserGroupRequest Merge(
        UserGroupResponse current,
        string? alias,
        string? name,
        SharedGroupValues given
    )
    {
        var documentRoot = given.DocumentRootAccess
            ?? (given.DocumentStartNode is not null ? false : current.DocumentRootAccess);
        var mediaRoot = given.MediaRootAccess
            ?? (given.MediaStartNode is not null ? false : current.MediaRootAccess);
        return new UpdateUserGroupRequest
        {
            Alias = alias ?? current.Alias,
            Name = name ?? current.Name,
            Icon = given.Icon ?? current.Icon,
            Description = given.Description ?? current.Description,
            Sections = given.Sections.Count > 0 ? given.Sections : current.Sections,
            Languages = given.Languages.Count > 0 ? given.Languages : current.Languages,
            FallbackPermissions =
                given.FallbackPermissions.Count > 0
                    ? given.FallbackPermissions
                    : current.FallbackPermissions,
            HasAccessToAllLanguages = given.HasAccessToAllLanguages
                ?? current.HasAccessToAllLanguages,
            DocumentRootAccess = documentRoot,
            MediaRootAccess = mediaRoot,
            DocumentStartNode = documentRoot
                ? null
                : given.DocumentStartNode ?? current.DocumentStartNode,
            MediaStartNode = mediaRoot ? null : given.MediaStartNode ?? current.MediaStartNode,
            DocumentPermissions = given.DocumentPermissions is { Count: > 0 } set
                ?
                [
                    .. current.DocumentPermissions.Where(p =>
                        set.All(s => s.Document != p.Document)
                    ),
                    .. set.Where(p => p.Verbs.Count > 0),
                ]
                : null,
            // Null leaves the client to carry the group's current value (ADR 0013).
            HasAccessToInvariantForVariant = given.HasAccessToInvariantForVariant,
        };
    }

    /// <summary>
    /// Turns <c>--document-permission</c> values (<c>&lt;id&gt;=&lt;verb&gt;,&lt;verb&gt;</c>, already
    /// validated, so each names a different document) into permissions. Verbs are trimmed and
    /// de-duplicated, since Umbraco takes them as a set.
    /// </summary>
    /// <param name="raw">The option values, or null when not given.</param>
    /// <returns>One permission per value, in the order given; an empty verb list is kept.</returns>
    internal static IReadOnlyList<DocumentPermission> ParseDocumentPermissions(string[]? raw) =>
        [
            .. KeyValuePairs
                .Parse(raw)
                .Select(p => new DocumentPermission
                {
                    Document = Guid.Parse(p.Key),
                    Verbs =
                    [
                        .. p
                            .Value.Split(
                                ',',
                                StringSplitOptions.RemoveEmptyEntries
                                    | StringSplitOptions.TrimEntries
                            )
                            .Distinct(StringComparer.Ordinal),
                    ],
                }),
        ];

    /// <summary>
    /// How <c>--document-permission</c> compares its keys: as document ids, the way
    /// <see cref="ParseDocumentPermissions"/> reads them, so one id spelled in two cases or with
    /// and without its dashes is one document. A key that is not an id (refused by its own check)
    /// is compared as written.
    /// </summary>
    internal static readonly IEqualityComparer<string> SameDocument =
        EqualityComparer<string>.Create(
            (a, b) => DocumentKey(a) == DocumentKey(b),
            k => DocumentKey(k).GetHashCode(StringComparison.Ordinal)
        );

    /// <summary>A <c>--document-permission</c> key in one spelling per document.</summary>
    /// <param name="key">The key as given.</param>
    /// <returns>The id in its standard form, or the key unchanged when it is not an id.</returns>
    private static string DocumentKey(string? key) =>
        Guid.TryParse(key, out var id) ? id.ToString() : key ?? "";

    /// <summary>
    /// Builds <c>user-group delete &lt;id&gt;...</c>: one or more groups, by id, alias or name
    /// (docs/conventions.md 3.3 - several known targets are a variadic positional, not a
    /// <c>delete-many</c> verb).
    /// </summary>
    /// <param name="executor">The shared command executor.</param>
    /// <returns>The configured command.</returns>
    private static Command BuildDelete(CommandExecutor executor)
    {
        var cmd = new Command(
            "delete",
            "Delete one or more user groups by id, alias or name.\n\n"
                + "A group with users is refused unless --force is given: they lose the sections and permissions it grants."
        )
            .WithExamples(
                "umbraco user-group delete blogEditors",
                "umbraco user-group delete blogEditors newsEditors --yes",
                "umbraco user-group delete blogEditors --force --yes"
            )
            .Mutating();
        var idsArg = new Argument<string[]>("id")
        {
            Description = "The user groups to delete: each an id, alias or name.",
            Arity = ArgumentArity.OneOrMore,
        };
        cmd.Add(idsArg);
        InUseGuard.ProtectEach(
            cmd,
            EntityKind.UserGroup,
            idsArg,
            "Delete even though the groups have users, taking away what the groups grant them."
        );
        cmd.Destructive(parseResult =>
            parseResult.GetValue(idsArg)! is [var only]
                ? $"Permanently delete user group {only}?"
                : $"Permanently delete {parseResult.GetValue(idsArg)!.Length} user groups?"
        );
        cmd.SetAction(
            (parseResult, ct) =>
                executor.RunMessageAsync(
                    parseResult,
                    async (client, c) =>
                    {
                        // Resolve every reference before deleting any, so a typo deletes nothing.
                        var ids = await client.ResolveIdsAsync(
                            EntityKind.UserGroup,
                            parseResult.GetValue(idsArg)!,
                            c
                        );
                        if (!ids.IsSuccess)
                            return UmbracoResponse<ItemRefs>.FailureFrom(ids);
                        var delete = ids.Data! is [var one]
                            ? client.DeleteUserGroupAsync(one, c)
                            : client.DeleteUserGroupsAsync([.. ids.Data!], c);
                        return await delete.Then(ItemRefs.Of(ids.Data!));
                    },
                    "User group(s) deleted.",
                    ct
                )
        );
        return cmd;
    }

    private static Command BuildAddUsers(CommandExecutor executor)
    {
        var cmd = new Command("add-users", "Add users to a user group.")
            .WithExamples(
                "umbraco user-group add-users blogEditors --user <guid> --user editor@example.com"
            )
            .Mutating();
        var idArg = Reference.Argument(EntityKind.UserGroup);
        var usersOpt = ListOption
            .Strings("--user", "A user to add: id, email or username.")
            .AsRequired();
        cmd.Add(idArg);
        cmd.Add(usersOpt);
        cmd.SetAction(
            (parseResult, ct) =>
                executor.RunMessageAsync(
                    parseResult,
                    (client, c) =>
                        idArg.WithResolvedAsync(
                            parseResult,
                            client,
                            async id =>
                            {
                                var users = await client.ResolveIdsAsync(
                                    EntityKind.User,
                                    parseResult.GetValue(usersOpt)!,
                                    c
                                );
                                if (!users.IsSuccess)
                                    return UmbracoResponse<ItemRef>.FailureFrom(users);
                                return await client
                                    .AddUsersToGroupAsync(id, users.Data!, c)
                                    .Then(ItemRef.Of(id));
                            },
                            c
                        ),
                    "Users added to group.",
                    ct
                )
        );
        return cmd;
    }

    private static Command BuildRemoveUsers(CommandExecutor executor)
    {
        var cmd = new Command("remove-users", "Remove users from a user group.")
            .WithExamples("umbraco user-group remove-users blogEditors --user <guid>")
            .Mutating();
        var idArg = Reference.Argument(EntityKind.UserGroup);
        var usersOpt = ListOption
            .Strings("--user", "A user to remove: id, email or username.")
            .AsRequired();
        cmd.Add(idArg);
        cmd.Add(usersOpt);
        cmd.SetAction(
            (parseResult, ct) =>
                executor.RunMessageAsync(
                    parseResult,
                    (client, c) =>
                        idArg.WithResolvedAsync(
                            parseResult,
                            client,
                            async id =>
                            {
                                var users = await client.ResolveIdsAsync(
                                    EntityKind.User,
                                    parseResult.GetValue(usersOpt)!,
                                    c
                                );
                                if (!users.IsSuccess)
                                    return UmbracoResponse<ItemRef>.FailureFrom(users);
                                return await client
                                    .RemoveUsersFromGroupAsync(id, users.Data!, c)
                                    .Then(ItemRef.Of(id));
                            },
                            c
                        ),
                    "Users removed from group.",
                    ct
                )
        );
        return cmd;
    }

    /// <summary>
    /// The option set shared by <c>create</c> and <c>update</c> (everything except alias, name, and
    /// the create-only <c>--id</c>). Owning the options in one cohesive object - rather than a loose
    /// positional tuple threaded through several call sites - keeps the two verbs in step and removes
    /// the risk of mis-ordering interchangeable options.
    /// </summary>
    internal sealed class SharedGroupOptions
    {
        private readonly Option<string?> _icon = new("--icon")
        {
            Description = "Backoffice icon (e.g. icon-users).",
        };
        private readonly Option<string?> _description = new("--description")
        {
            Description = "Free-text description.",
        };
        private readonly Option<string[]> _sections = ListOption.Strings(
            "--section",
            "Section aliases the group can access."
        );
        private readonly Option<string[]> _languages = ListOption.Strings(
            "--culture",
            "Culture ISO codes the group can edit."
        );
        private readonly Option<string[]> _fallback = ListOption.Strings(
            "--fallback-permission",
            "Default permission verbs applied where no node-specific permission is set."
        );
        private readonly Option<bool?> _allLanguages = new("--has-access-to-all-languages")
        {
            Description = "Grant edit access to content in every language.",
        };
        private readonly Option<bool?> _documentRoot = new("--document-root-access")
        {
            Description = "Set the content start node to the tree root.",
        };
        private readonly Option<bool?> _mediaRoot = new("--media-root-access")
        {
            Description = "Set the media start node to the tree root.",
        };

        // ADR 0014: Umbraco 19 made this a per-group setting; older majors refuse it (the client
        // checks the server's version) rather than ignore it and report success.
        private readonly Option<bool?> _invariantForVariant = new(
            "--has-access-to-invariant-for-variant"
        )
        {
            Description =
                "Umbraco 19+: let the group edit invariant properties from a non-default language "
                + "variant. A new group gets true unless this is given; refused on Umbraco 17 and 18.",
        };

        // #217: without these a group could only start at the root, so "editors limited to the
        // Blog node" was not possible.
        private readonly Option<Guid?> _documentStart = new("--document-start-node")
        {
            Description =
                "Content node id the group's content tree starts at (instead of the root).",
        };
        private readonly Option<Guid?> _mediaStart = new("--media-start-node")
        {
            Description = "Media node id the group's media tree starts at (instead of the root).",
        };

        // #111: granular per-document permissions. key=value options are repeat-only
        // (docs/conventions.md 4.3); the commas separate the verbs.
        private readonly Option<string[]> _documentPermissions = new("--document-permission")
        {
            Description =
                "A granular permission on one document, as <id>=<verb>,<verb> (e.g. Umb.Document.Read). "
                + "Repeatable. It replaces the group's fallback permissions on that document. <id>= with no "
                + "verbs removes that document's entry on update (and is ignored on create).",
        };

        /// <summary>Adds every shared option, and their validators, to a command.</summary>
        /// <param name="cmd">The command to add the options to.</param>
        public void AddTo(Command cmd)
        {
            cmd.Add(_icon);
            cmd.Add(_description);
            cmd.Add(_sections);
            cmd.Add(_languages);
            cmd.Add(_fallback);
            cmd.Add(_allLanguages);
            cmd.Add(_documentRoot);
            cmd.Add(_mediaRoot);
            cmd.Add(_invariantForVariant);
            cmd.Add(_documentStart);
            cmd.Add(_mediaStart);
            cmd.Add(_documentPermissions);
            KeyValuePairs.Validate(
                cmd,
                _documentPermissions,
                "--document-permission must be <id>=<verb>,<verb>, e.g. 3f7a8b2e-1234-5678-abcd-ef0123456789=Umb.Document.Read",
                SameDocument
            );
            // The document must be an id: content has no alias to resolve, and a typo'd node would
            // otherwise reach Umbraco as a permission on nothing.
            cmd.Validators.Add(result =>
            {
                var bad = KeyValuePairs
                    .Parse(result.GetValue(_documentPermissions))
                    .Where(p => p.Key.Length > 0 && !Guid.TryParse(p.Key, out _))
                    .Select(p => p.Key)
                    .ToArray();
                if (bad.Length > 0)
                    result.AddError(
                        $"--document-permission takes a document id before the '='. Not an id: {string.Join(", ", bad)}."
                    );
            });
            // A start node and root access say opposite things; refuse rather than pick one.
            cmd.Validators.Add(result =>
            {
                if (
                    !result.TryGetValue(_documentStart, out var documentStart)
                    || !result.TryGetValue(_mediaStart, out var mediaStart)
                )
                    return;
                if (result.GetValue(_documentRoot) == true && documentStart is not null)
                    result.AddError(
                        $"{_documentRoot.Name} and {_documentStart.Name} cannot be used together."
                    );
                if (result.GetValue(_mediaRoot) == true && mediaStart is not null)
                    result.AddError(
                        $"{_mediaRoot.Name} and {_mediaStart.Name} cannot be used together."
                    );
            });
        }

        /// <summary>Reads the shared option values off a parsed command line.</summary>
        /// <param name="parseResult">The parsed command line.</param>
        /// <returns>The shared field values, ready to copy into a create/update request.</returns>
        public SharedGroupValues ReadInto(ParseResult parseResult) =>
            new(
                parseResult.GetValue(_icon),
                parseResult.GetValue(_description),
                parseResult.GetValue(_sections) ?? [],
                parseResult.GetValue(_languages) ?? [],
                parseResult.GetValue(_fallback) ?? [],
                parseResult.GetValue(_allLanguages),
                parseResult.GetValue(_documentRoot),
                parseResult.GetValue(_mediaRoot),
                parseResult.GetValue(_documentStart),
                parseResult.GetValue(_mediaStart),
                ParseDocumentPermissions(parseResult.GetValue(_documentPermissions)),
                parseResult.GetValue(_invariantForVariant)
            );
    }

    /// <summary>The parsed values of the shared create/update options.</summary>
    /// <param name="Icon">The backoffice icon.</param>
    /// <param name="Description">The free-text description.</param>
    /// <param name="Sections">The section aliases the group can access.</param>
    /// <param name="Languages">The culture ISO codes the group can edit.</param>
    /// <param name="FallbackPermissions">The default permission verbs.</param>
    /// <param name="HasAccessToAllLanguages">Whether the group can edit every language; null when not given.</param>
    /// <param name="DocumentRootAccess">Whether the content start node is the tree root; null when not given.</param>
    /// <param name="MediaRootAccess">Whether the media start node is the tree root; null when not given.</param>
    /// <param name="DocumentStartNode">The content start node, or null for none.</param>
    /// <param name="MediaStartNode">The media start node, or null for none.</param>
    /// <param name="DocumentPermissions">
    /// The <c>--document-permission</c> values, one per document; an entry with no verbs removes
    /// that document's permissions on update. Null or empty when not given.
    /// </param>
    /// <param name="HasAccessToInvariantForVariant">
    /// Umbraco 19+: whether the group can edit invariant properties from a non-default variant; null
    /// when not given.
    /// </param>
    internal readonly record struct SharedGroupValues(
        string? Icon,
        string? Description,
        IReadOnlyList<string> Sections,
        IReadOnlyList<string> Languages,
        IReadOnlyList<string> FallbackPermissions,
        bool? HasAccessToAllLanguages,
        bool? DocumentRootAccess,
        bool? MediaRootAccess,
        Guid? DocumentStartNode,
        Guid? MediaStartNode,
        IReadOnlyList<DocumentPermission>? DocumentPermissions = null,
        bool? HasAccessToInvariantForVariant = null
    );
}
