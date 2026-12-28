# ADR 0013: Support Umbraco 19 from the 17 client

- Status: Accepted
- Date: 2026-12-11
- Related: the Umbraco package standard v1.1 (one SDK, SDK 11, for every major).

## Context

Umbraco 19 (released 2026-12-10, STS) changes the Management API under the CLI's generated
client, which is built from the Umbraco 17 spec. Checked against a real 19.0.0 site:

- `CreateUserGroupRequestModel` and `UpdateUserGroupRequestModel` require
  `hasAccessToInvariantForVariant` (a 400 without it). It replaces the removed
  `AllowEditInvariantFromNonDefault` setting, per group.
- `POST redirect-management/status` is gone: tracking is set by configuration only.
- The `indexer` and `searcher` endpoints are gone: Umbraco Search replaces Examine management
  (`search/indexes`, `search/rebuild`, `search/search`, with different models).
- Some property editors split into single and multiple aliases (`Umbraco.MediaPicker.Single`,
  `Umbraco.DropDown.Single`, `Umbraco.Slider.Range`, ...), and the label editor splits by value
  type (`Umbraco.Label.Text`, `Umbraco.Label.DateTime`, ...).
- `segment` is no longer in the variant models; a body that still sends `segment: null` is
  accepted. API-user client credentials work unchanged.

Umbraco 18 already added user-group fields the client does not model (`elementRootAccess`,
`elementStartNode`), and 19 adds `documentBlueprintRootAccess` and `documentBlueprintStartNode`.

## Decision

1. **The tested range is 17.x-19.x** (`VersionSupport.MaxMajor = 19`). The client is not
   regenerated from a 19 spec: 17 is the oldest supported major and the spec the others extend.
2. **User-group writes always send the 19 fields.** 17 and 18 ignore keys they do not know, so
   one body serves every major, with no version check. A create sends
   `hasAccessToInvariantForVariant: true` unless the body sets it, which matches the behaviour
   before 19 and the built-in groups of a new 19 site. An update, and a `schema apply` replace,
   carry the live group's values for the fields the CLI does not model, so a PUT never resets
   them.
3. **Calls to endpoints 19 removed are refused before anything is sent**, when
   `server/information` reports 19 or later: `redirect tracking enable|disable` and every
   `indexer` / `searcher` command fail with `request_rejected` and a message saying what to do
   instead. An unknown version still sends the request. Supporting Umbraco Search is separate work.
4. **The split editor aliases are known** to `content create --example` (verified value shapes)
   and to the content diff (every label alias is read only).
5. **SDK 11 builds the repo; the tool stays `net10.0`** with `RollForward=Major`, so it starts on
   a machine that has only the .NET 11 runtime. CI installs the .NET 10 SDK alongside the pinned
   SDK 11 for the .NET 10 runtime and CSharpier (standard v1.1).

## Consequences

- A user group created by the CLI on 19 can edit invariant properties from any variant. Changing
  that needs the backoffice; the CLI has no option for it.
- `user-group get` does not show the 19-only fields, because the typed response model does not
  have them.
- On 18 and 19, `get | update --json-body` on the schema nouns fails on keys newer than the 17
  spec (`allowedInLibrary`) unless `--allow-unknown-keys` is given, as ADR 0011 section 3 foresaw.

> **Amended (ADR 0015):** the `indexer` and `searcher` commands are no longer refused on 19: they
> run on Umbraco Search. Decision 3 still holds for `redirect tracking enable|disable`.
