using System.Text.Json.Nodes;
using Microsoft.Kiota.Abstractions;
using Gen = Umbraco.Community.Cli.Client.Generated.Models;

namespace Umbraco.Community.Cli.Client;

/// <summary>
/// User-administration resources on <see cref="UmbracoManagementClient"/> - user groups (full CRUD,
/// bulk delete, and user membership) and user data (key/value CRUD) (issue #109). Kept in their own
/// partial so the main client file stays focused. Granular per-document user-group permissions
/// (#111) are read, created and merged here; the other granular kinds are carried through.
/// </summary>
public sealed partial class UmbracoManagementClient
{
    // ── User groups ────────────────────────────────────────────────────────────

    /// <summary>How many user groups to read per page while resolving references.</summary>
    private const int UserGroupPageSize = 100;

    /// <summary>
    /// Resolves user-group references - a GUID, an alias or a name - to ids, in the order given
    /// (#215). A GUID is taken as an id as it stands; anything else is matched against every
    /// group's alias and then its name, ignoring case. The group list is only read when there is
    /// something to look up.
    /// </summary>
    /// <param name="references">The references.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The ids.</returns>
    /// <exception cref="ApiException">A reference matched no group (a 404).</exception>
    private async Task<IReadOnlyList<Guid>> ResolveUserGroupIdsAsync(
        IReadOnlyList<string> references,
        CancellationToken ct
    )
    {
        var ids = new List<Guid>();
        foreach (var reference in references)
            ids.Add(await IdOfAsync(EntityKind.UserGroup, reference, ct));
        return ids;
    }

    /// <summary>Reads every user group, page by page.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>All the groups.</returns>
    private async Task<List<Gen.UserGroupResponseModel>> ReadAllUserGroupsAsync(
        CancellationToken ct
    )
    {
        var all = new List<Gen.UserGroupResponseModel>();
        while (true)
        {
            var page = await _api.Umbraco.Management.Api.V1.UserGroup.GetAsync(
                c =>
                {
                    c.QueryParameters.Skip = all.Count;
                    c.QueryParameters.Take = UserGroupPageSize;
                },
                ct
            );
            var items = page?.Items ?? [];
            all.AddRange(items);
            // Stop on a short page as well as on the total, so a server that over-reports its
            // total cannot loop forever.
            if (items.Count < UserGroupPageSize || all.Count >= (page?.Total ?? 0))
                return all;
        }
    }

    /// <inheritdoc />
    public Task<UmbracoResponse<PagedResponse<UserGroupResponse>>> GetUserGroupsAsync(
        int skip = 0,
        int take = 100,
        CancellationToken ct = default
    ) => GuardedApiAsync(ct, async () =>
        {
            // Read raw, so the fields newer majors added that the generated model lacks can be
            // shown as get shows them (ADR 0014).
            var raw = await GetRawJsonAsync(
                $"umbraco/management/api/v1/user-group?skip={skip}&take={take}",
                ct
            );
            return new PagedResponse<UserGroupResponse>
            {
                Total =
                    raw["total"] is JsonValue t && t.TryGetValue<long>(out var total)
                        ? (int)total
                        : 0,
                Items =
                [
                    .. (raw["items"] as JsonArray ?? []).OfType<JsonObject>().Select(MapUserGroup),
                ],
            };
        });

    /// <inheritdoc />
    public Task<UmbracoResponse<UserGroupResponse>> GetUserGroupByIdAsync(
        Guid id,
        CancellationToken ct = default
    ) => GuardedApiAsync(ct, async () =>
        {
            // A 200 with no body is not a user group (#119). Read raw, so the fields newer majors
            // added that the generated model lacks can be shown (ADR 0014).
            var raw = await ReadUserGroupRawAsync(id, ct)
                ?? throw NotFound($"No user group found with id '{id}'.");
            return MapUserGroup(raw);
        });

    /// <inheritdoc />
    public async Task<UmbracoResponse<UserGroupResponse>> CreateUserGroupAsync(
        CreateUserGroupRequest request,
        CancellationToken ct = default
    ) =>
        // Refused before anything is sent where the server would ignore it (ADR 0014).
        UserGroupServerFields.InvariantForVariantUnsupported<UserGroupResponse>(
            request.HasAccessToInvariantForVariant,
            request.HasAccessToInvariantForVariant is null ? null : await GetServerVersionAsync(ct)
        ) ?? await GuardedApiAsync(ct, async () =>
        {
            // Client-generated id (Umbraco 14+ accepts a supplied GUID), because the 201 body is
            // empty and the id is needed for the read-back below.
            var id = request.Id ?? Guid.NewGuid();
            // Sent raw so the fields the generated model lacks can be added: Umbraco 19 refuses a
            // create without hasAccessToInvariantForVariant, and 17/18 ignore it (ADR 0013).
            var body = UserGroupServerFields.ToJson(
                new Gen.CreateUserGroupRequestModel
                {
                    Id = id,
                    Alias = request.Alias,
                    Name = request.Name,
                    Icon = request.Icon,
                    Description = request.Description,
                    Sections = request.Sections.ToList(),
                    Languages = request.Languages.ToList(),
                    FallbackPermissions = request.FallbackPermissions.ToList(),
                    HasAccessToAllLanguages = request.HasAccessToAllLanguages,
                    DocumentRootAccess = request.DocumentRootAccess,
                    MediaRootAccess = request.MediaRootAccess,
                    DocumentStartNode = Ref(request.DocumentStartNode),
                    MediaStartNode = Ref(request.MediaStartNode),
                    Permissions =
                    [
                        .. request.DocumentPermissions.Select(
                            p => new Gen.CreateUserGroupRequestModel.CreateUserGroupRequestModel_permissions
                            {
                                DocumentPermissionPresentationModel = ToWire(p),
                            }
                        ),
                    ],
                }
            );
            await SendRawJsonAsync(
                Method.POST,
                "umbraco/management/api/v1/user-group",
                UserGroupServerFields.Complete(
                    UserGroupServerFields.Set(body, request.HasAccessToInvariantForVariant),
                    current: null
                ),
                ct
            );

            // #354: read what was saved, so server-computed fields (isDeletable,
            // aliasCanBeChanged, a normalised description) match `user-group get`.
            try
            {
                if (await ReadUserGroupRawAsync(id, ct) is { } saved)
                    return MapUserGroup(saved);
            }
            catch (ApiException)
            {
                // Fall through: the group exists, only the read-back failed.
            }

            return new UserGroupResponse
            {
                Id = id,
                Alias = request.Alias,
                Name = request.Name,
                Icon = request.Icon,
                Description = request.Description,
                Sections = request.Sections,
                Languages = request.Languages,
                FallbackPermissions = request.FallbackPermissions,
                HasAccessToAllLanguages = request.HasAccessToAllLanguages,
                DocumentRootAccess = request.DocumentRootAccess,
                MediaRootAccess = request.MediaRootAccess,
                DocumentStartNode = request.DocumentStartNode,
                MediaStartNode = request.MediaStartNode,
                DocumentPermissions = request.DocumentPermissions,
            };
        });

    /// <inheritdoc />
    public async Task<UmbracoResponse<Empty>> UpdateUserGroupAsync(
        Guid id,
        UpdateUserGroupRequest request,
        CancellationToken ct = default
    ) =>
        // Refused before anything is sent where the server would ignore it (ADR 0014).
        UserGroupServerFields.InvariantForVariantUnsupported<Empty>(
            request.HasAccessToInvariantForVariant,
            request.HasAccessToInvariantForVariant is null ? null : await GetServerVersionAsync(ct)
        ) ?? await GuardedApiAsync(ct, async () =>
        {
            var path = $"umbraco/management/api/v1/user-group/{id}";
            // The PUT replaces the whole group. Carry the group's current granular permissions
            // through, so an update never silently wipes permissions set in the backoffice:
            // the kinds the CLI does not model always, and the per-document ones unless the
            // request gives a new set (#111). Read raw, so the fields newer majors added that
            // the generated model lacks can be carried through as well (ADR 0013).
            var currentRaw = await GetRawJsonAsync(path, ct) as JsonObject;
            var current = currentRaw is null
                ? null
                : UserGroupServerFields.FromJson(
                    currentRaw,
                    Gen.UserGroupResponseModel.CreateFromDiscriminatorValue
                );
            var permissions = MergePermissions(
                current?.Permissions ?? [],
                request.DocumentPermissions
            );
            var body = UserGroupServerFields.ToJson(
                new Gen.UpdateUserGroupRequestModel
                {
                    Alias = request.Alias,
                    Name = request.Name,
                    Icon = request.Icon,
                    Description = request.Description,
                    Sections = request.Sections.ToList(),
                    Languages = request.Languages.ToList(),
                    FallbackPermissions = request.FallbackPermissions.ToList(),
                    HasAccessToAllLanguages = request.HasAccessToAllLanguages,
                    DocumentRootAccess = request.DocumentRootAccess,
                    MediaRootAccess = request.MediaRootAccess,
                    DocumentStartNode = Ref(request.DocumentStartNode),
                    MediaStartNode = Ref(request.MediaStartNode),
                    Permissions = permissions,
                }
            );
            await SendRawJsonAsync(
                Method.PUT,
                path,
                UserGroupServerFields.Complete(
                    UserGroupServerFields.Set(body, request.HasAccessToInvariantForVariant),
                    currentRaw
                ),
                ct
            );
            return Empty.Value;
        });

    /// <inheritdoc />
    public Task<UmbracoResponse<Empty>> DeleteUserGroupAsync(
        Guid id,
        CancellationToken ct = default
    ) => GuardedApiAsync(ct, async () =>
        {
            await _api.Umbraco.Management.Api.V1.UserGroup[id].DeleteAsync(cancellationToken: ct);
            return Empty.Value;
        });

    /// <inheritdoc />
    public Task<UmbracoResponse<Empty>> DeleteUserGroupsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default
    ) => GuardedApiAsync(ct, async () =>
        {
            await _api.Umbraco.Management.Api.V1.UserGroup.DeleteAsync(
                new Gen.DeleteUserGroupsRequestModel
                {
                    UserGroupIds = ids.Select(i => new Gen.ReferenceByIdModel { Id = i }).ToList(),
                },
                cancellationToken: ct
            );
            return Empty.Value;
        });

    /// <inheritdoc />
    public Task<UmbracoResponse<Empty>> AddUsersToGroupAsync(
        Guid id,
        IReadOnlyList<Guid> userIds,
        CancellationToken ct = default
    ) => GuardedApiAsync(ct, async () =>
        {
            await _api
                .Umbraco.Management.Api.V1.UserGroup[id]
                .Users.PostAsync(
                    userIds.Select(u => new Gen.ReferenceByIdModel { Id = u }).ToList(),
                    cancellationToken: ct
                );
            return Empty.Value;
        });

    /// <inheritdoc />
    public Task<UmbracoResponse<Empty>> RemoveUsersFromGroupAsync(
        Guid id,
        IReadOnlyList<Guid> userIds,
        CancellationToken ct = default
    ) => GuardedApiAsync(ct, async () =>
        {
            await _api
                .Umbraco.Management.Api.V1.UserGroup[id]
                .Users.DeleteAsync(
                    userIds.Select(u => new Gen.ReferenceByIdModel { Id = u }).ToList(),
                    cancellationToken: ct
                );
            return Empty.Value;
        });

    /// <summary>
    /// The permissions an update sends: every current permission that is not a per-document one,
    /// then either the current per-document ones (<paramref name="documents"/> null) or the given
    /// set in their place.
    /// </summary>
    /// <param name="current">The group's permissions as read.</param>
    /// <param name="documents">The complete new per-document set, or null to keep the current one.</param>
    /// <returns>The permissions for the PUT body.</returns>
    private static List<Gen.UpdateUserGroupRequestModel.UpdateUserGroupRequestModel_permissions> MergePermissions(
        IEnumerable<Gen.UserGroupResponseModel.UserGroupResponseModel_permissions> current,
        IReadOnlyList<DocumentPermission>? documents
    )
    {
        var kept = current
            .Where(p => documents is null || p.DocumentPermissionPresentationModel is null)
            .Select(p => new Gen.UpdateUserGroupRequestModel.UpdateUserGroupRequestModel_permissions
            {
                // Re-wrapped so each carried-through permission writes $type first, as
                // Umbraco requires (see UserGroupPermissionBodies).
                DocumentPermissionPresentationModel = p.DocumentPermissionPresentationModel is { } d
                    ? UserGroupPermissionBodies.Document(d)
                    : null,
                DocumentPropertyValuePermissionPresentationModel =
                    UserGroupPermissionBodies.PropertyValue(
                        p.DocumentPropertyValuePermissionPresentationModel
                    ),
                UnknownTypePermissionPresentationModel = UserGroupPermissionBodies.Unknown(
                    p.UnknownTypePermissionPresentationModel
                ),
            });
        var given = (documents ?? []).Select(
            p => new Gen.UpdateUserGroupRequestModel.UpdateUserGroupRequestModel_permissions
            {
                DocumentPermissionPresentationModel = ToWire(p),
            }
        );
        return [.. kept, .. given];
    }

    /// <summary>
    /// A per-document permission as the API takes it. The <c>$type</c> discriminator is required:
    /// Umbraco picks the permission kind from it, and Kiota does not fill it in. It must also be
    /// written first, so the model is the discriminator-first one from
    /// <see cref="UserGroupPermissionBodies"/>.
    /// </summary>
    /// <param name="permission">The permission.</param>
    /// <returns>The generated model.</returns>
    private static Gen.DocumentPermissionPresentationModel ToWire(DocumentPermission permission) =>
        UserGroupPermissionBodies.Document(
            new Gen.DocumentPermissionPresentationModel
            {
                Type = nameof(Gen.DocumentPermissionPresentationModel),
                Document = new Gen.ReferenceByIdModel { Id = permission.Document },
                Verbs = [.. permission.Verbs],
            }
        );

    /// <summary>A node reference for a start node, or null for none.</summary>
    private static Gen.ReferenceByIdModel? Ref(Guid? id) =>
        id is { } value ? new Gen.ReferenceByIdModel { Id = value } : null;

    /// <summary>Reads a user group verbatim, with the fields the generated model lacks.</summary>
    /// <param name="id">The group's id.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The group, or null when the response had no body or it was not a JSON object.</returns>
    private async Task<JsonObject?> ReadUserGroupRawAsync(Guid id, CancellationToken ct)
    {
        try
        {
            return await GetRawJsonAsync($"umbraco/management/api/v1/user-group/{id}", ct)
                as JsonObject;
        }
        catch (ApiException e) when (e.ResponseStatusCode == 204)
        {
            // No body at all, as the typed read returned null for (#119).
            return null;
        }
    }

    /// <summary>
    /// Maps a user group as read to the command-facing view, including the fields newer majors
    /// added that the generated model lacks (ADR 0014).
    /// </summary>
    /// <param name="raw">The group as the server returned it.</param>
    /// <returns>The mapped group.</returns>
    private static UserGroupResponse MapUserGroup(JsonObject raw) =>
        UserGroupServerFields.WithServerFields(
            MapUserGroup(
                UserGroupServerFields.FromJson(
                    raw,
                    Gen.UserGroupResponseModel.CreateFromDiscriminatorValue
                )!
            ),
            raw
        );

    /// <summary>Maps a generated user-group response model to the command-facing DTO.</summary>
    /// <param name="g">The generated model.</param>
    /// <returns>The mapped <see cref="UserGroupResponse"/>.</returns>
    private static UserGroupResponse MapUserGroup(Gen.UserGroupResponseModel g) =>
        new()
        {
            Id = g.Id ?? Guid.Empty,
            Alias = g.Alias ?? "",
            Name = g.Name ?? "",
            Icon = g.Icon,
            Description = g.Description,
            Sections = g.Sections ?? [],
            Languages = g.Languages ?? [],
            FallbackPermissions = g.FallbackPermissions ?? [],
            HasAccessToAllLanguages = g.HasAccessToAllLanguages ?? false,
            DocumentRootAccess = g.DocumentRootAccess ?? false,
            MediaRootAccess = g.MediaRootAccess ?? false,
            DocumentStartNode = g.DocumentStartNode?.Id,
            MediaStartNode = g.MediaStartNode?.Id,
            DocumentPermissions =
            [
                .. (g.Permissions ?? [])
                    .Select(p => p.DocumentPermissionPresentationModel)
                    .Where(p => p?.Document?.Id is not null)
                    .Select(p => new DocumentPermission
                    {
                        Document = p!.Document!.Id!.Value,
                        Verbs = p.Verbs ?? [],
                    }),
            ],
            IsDeletable = g.IsDeletable ?? false,
            AliasCanBeChanged = g.AliasCanBeChanged ?? false,
        };

    // ── User data ──────────────────────────────────────────────────────────────

    /// <inheritdoc />
    public Task<UmbracoResponse<PagedResponse<UserDataResponse>>> GetUserDataAsync(
        string? group = null,
        string? identifier = null,
        int skip = 0,
        int take = 100,
        CancellationToken ct = default
    ) => GuardedApiAsync(ct, async () =>
        {
            var paged = await _api.Umbraco.Management.Api.V1.UserData.GetAsync(
                c =>
                {
                    c.QueryParameters.Skip = skip;
                    c.QueryParameters.Take = take;
                    if (!string.IsNullOrEmpty(group))
                        c.QueryParameters.Groups = [group];
                    if (!string.IsNullOrEmpty(identifier))
                        c.QueryParameters.Identifiers = [identifier];
                },
                ct
            );
            return new PagedResponse<UserDataResponse>
            {
                Total = (int)(paged?.Total ?? 0),
                Items = (paged?.Items ?? [])
                    .Select(d => MapUserData(d.Key ?? Guid.Empty, d.Group, d.Identifier, d.Value))
                    .ToList(),
            };
        });

    /// <inheritdoc />
    public Task<UmbracoResponse<UserDataResponse>> GetUserDataByIdAsync(
        Guid id,
        CancellationToken ct = default
    ) =>
        GuardedApiAsync(ct, () =>
            UserDataByKeyAsync(id, async () =>
            {
                // A 200 with no body is not an entry either (#119).
                var d = await _api
                    .Umbraco.Management.Api.V1.UserData[id]
                    .GetAsync(cancellationToken: ct) ?? throw UserDataNotFound(id);
                // The item body carries group/identifier/value but not the key; echo the
                // requested id.
                return MapUserData(id, d.Group, d.Identifier, d.Value);
            })
        );

    /// <summary>
    /// Creates a user-data entry via <c>POST user-data</c>, then reads it back (#391) so the result
    /// is what <c>user-data get</c> shows. Only when that read fails is the request echoed.
    /// </summary>
    /// <param name="request">The entry to create.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The created entry as saved (or the echoed request), or a mapped failure.</returns>
    public Task<UmbracoResponse<UserDataResponse>> CreateUserDataAsync(
        CreateUserDataRequest request,
        CancellationToken ct = default
    ) => GuardedApiAsync(ct, async () =>
        {
            // Client-generated key, because the 201 body is empty and the key is needed for the
            // read-back below.
            var key = request.Key ?? Guid.NewGuid();
            await _api.Umbraco.Management.Api.V1.UserData.PostAsync(
                new Gen.CreateUserDataRequestModel
                {
                    Key = key,
                    Group = request.Group,
                    Identifier = request.Identifier,
                    Value = request.Value,
                },
                cancellationToken: ct
            );

            // #391: read what was saved, so the result is the entry as `user-data get` shows
            // it (as #354 did for user groups). The item body has no key; use the one sent.
            try
            {
                if (
                    await _api
                        .Umbraco.Management.Api.V1.UserData[key]
                        .GetAsync(cancellationToken: ct) is
                    { } saved
                )
                    return MapUserData(key, saved.Group, saved.Identifier, saved.Value);
            }
            catch (ApiException)
            {
                // Fall through: the entry exists, only the read-back failed.
            }

            return MapUserData(key, request.Group, request.Identifier, request.Value);
        });

    /// <inheritdoc />
    public Task<UmbracoResponse<Empty>> UpdateUserDataAsync(
        UpdateUserDataRequest request,
        CancellationToken ct = default
    ) =>
        GuardedApiAsync(ct, () =>
            UserDataByKeyAsync(request.Key, async () =>
            {
                await _api.Umbraco.Management.Api.V1.UserData.PutAsync(
                    new Gen.UpdateUserDataRequestModel
                    {
                        Key = request.Key,
                        Group = request.Group,
                        Identifier = request.Identifier,
                        Value = request.Value,
                    },
                    cancellationToken: ct
                );
                return Empty.Value;
            })
        );

    /// <inheritdoc />
    public Task<UmbracoResponse<Empty>> DeleteUserDataAsync(
        Guid id,
        CancellationToken ct = default
    ) =>
        GuardedApiAsync(ct, () =>
            UserDataByKeyAsync(id, async () =>
            {
                await _api
                    .Umbraco.Management.Api.V1.UserData[id]
                    .DeleteAsync(cancellationToken: ct);
                return Empty.Value;
            })
        );

    /// <summary>
    /// Runs a by-key user-data call, turning Umbraco's bare 404 (no ProblemDetails body) into a
    /// not-found error that names the key (#372). Without this the user saw "unexpected HTTP 404
    /// with no error details", where every other by-id read says what was not found. A 404 that
    /// does carry a ProblemDetails body is left alone, so Umbraco's own wording passes through.
    /// </summary>
    /// <typeparam name="T">The call's result type.</typeparam>
    /// <param name="key">The user-data key the call addresses.</param>
    /// <param name="call">The generated-client call.</param>
    /// <returns>The call's result.</returns>
    /// <exception cref="ApiException">A 404 naming the key, or any other API failure as thrown.</exception>
    private static async Task<T> UserDataByKeyAsync<T>(Guid key, Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (ApiException e) when (e.ResponseStatusCode == 404 && e is not Gen.ProblemDetails)
        {
            throw UserDataNotFound(key);
        }
    }

    /// <summary>The not-found error for a user-data key that does not exist.</summary>
    /// <param name="key">The missing key.</param>
    /// <returns>An <see cref="ApiException"/> with status 404.</returns>
    private static ApiException UserDataNotFound(Guid key) =>
        NotFound($"No user data with key '{key}'.");

    /// <summary>
    /// Projects a user-data entry into the command-facing DTO. Takes the fields rather than a
    /// generated model because the two read paths return different generated shapes (the list's
    /// <c>UserDataResponseModel</c> carries the key; the item's <c>UserDataModel</c> does not, so the
    /// caller supplies the requested id).
    /// </summary>
    /// <param name="key">The entry key.</param>
    /// <param name="group">The group, or null.</param>
    /// <param name="identifier">The identifier, or null.</param>
    /// <param name="value">The value, or null.</param>
    /// <returns>The mapped <see cref="UserDataResponse"/>.</returns>
    private static UserDataResponse MapUserData(
        Guid key,
        string? group,
        string? identifier,
        string? value
    ) =>
        new()
        {
            Key = key,
            Group = group ?? "",
            Identifier = identifier ?? "",
            Value = value ?? "",
        };
}
