# Changelog

All notable user-visible changes to this project are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses
[Semantic Versioning](https://semver.org/). Every change lands under `## [Unreleased]`; the entries
move under a version heading in the commit that is tagged, and the release workflow uses that
section as the GitHub Release notes.

## [Unreleased]

## [1.0.0] - 2027-01-01

### Added

- Umbraco 19 support: the tested range is now Umbraco 17.x-19.x, and `auth doctor` reports 19 as
  supported.
- `content create --example` knows Umbraco 19's single-value editors (`Umbraco.MediaPicker.Single`,
  `Umbraco.DropDown.Single`, `Umbraco.Slider.Range`).
- `user-group get` and `list` show the access fields Umbraco 18 and 19 added
  (`hasAccessToInvariantForVariant`, `elementRootAccess`, `elementStartNode`,
  `documentBlueprintRootAccess`, `documentBlueprintStartNode`) when the server returns them.
- `user-group create` and `update` take `--has-access-to-invariant-for-variant` to set Umbraco 19's
  per-group invariant editing; on Umbraco 17 and 18 it is refused with `request_rejected`.
- Schema and content snapshots record the Umbraco version they were exported from
  (`umbracoVersion`). `schema diff` and `content diff` warn when it is another major than the
  target's, and `schema apply` and `content apply` refuse such a snapshot unless
  `--allow-cross-major` is given (`--dry-run` only warns). Older snapshots are not checked.

### Changed

- 1.0.0 is the first stable release: install and update without `--prerelease`. From here the
  commands, flags, JSON output and exit codes follow semantic versioning, so a breaking change
  needs a new major version.
- `update --json-body` on `document-type`, `media-type`, `member-type`, `data-type` and `template`
  now accepts a key the item itself returns, so `get | update --json-body -` round-trips on
  Umbraco 18 and 19 (`allowedInLibrary`) without `--allow-unknown-keys`. Keys neither the schema
  nor the item has still fail.
- `user-group create` and `update`, and `schema apply` writing a user group, now work on Umbraco
  19. A new group can edit invariant properties from any variant, as before 19; an update keeps
  the group's own setting and its element and blueprint access instead of resetting them.
- On Umbraco 19, `redirect tracking enable|disable` fails with `request_rejected` and says what to
  do instead, rather than a 404: Umbraco 19 removed that endpoint.
- On Umbraco 19, the `indexer` and `searcher` commands run on Umbraco Search: `indexer list`, `get`
  and `rebuild` and `searcher query` take the index alias (`Umb_Content`), and `searcher list`
  lists the aliases. Output keys stay the same where 19 has the data; 19 adds `providerName` on an
  index and `name` and `objectType` on a result, and leaves out `fieldCount`, `canRebuild`,
  `searcherName`, `score` and `fields`; the human table of `searcher query` shows `Id` and `Name`
  there. 17 and 18 are unchanged.
- `content diff` no longer reports drift for Umbraco 19's label editors (`Umbraco.Label.Text` and
  the other split label aliases), whose values Umbraco does not take.
- The tool now starts on a machine that has only a newer .NET runtime (such as .NET 11).
- `content update`, `media update` and `document-blueprint update` now fail with `invalid_argument`
  when a top-level read-only key in `--json-body` differs from the item (`name`, `documentType`,
  `mediaType`, `parent` and the others `get` prints, except `urls` and `updateDate`), and write
  nothing. The message names each key and what to use instead, such as `variants[].name` or
  `content move`. Such a change used to be ignored while the command reported success. Unchanged
  `get` output is still accepted, and the same edited output can be applied again.
- `document-blueprint scaffold` leaves out any key `content create` would refuse, so its output
  stays a valid body on an Umbraco newer than the CLI. `document-blueprint update` accepts a key
  the blueprint itself has.
- A `--json-body` for content, media or a blueprint may have a top-level `$schema`, for editor
  support; it is not sent.
- `create` and `update --json-body` on `document-type`, `media-type`, `member-type`, `data-type`
  and `template` now fail with `invalid_argument` when the body has a key its `--schema` does not
  define, at any depth, listing each key's JSON path, and send nothing. Umbraco used to drop such
  keys and the command reported success. Edited `get` output is still accepted.
  `--allow-unknown-keys` sends the body unchecked, for an Umbraco newer than the CLI's schema.
- `content create` / `update`, `media update` and `document-blueprint create` / `update` now also
  fail with `invalid_argument` on a `--json-body` key their `--schema` does not define, at any
  depth, listing each key's JSON path, and send nothing. The CLI used to drop such keys while
  reporting success. Edited `get` output, a blueprint `scaffold` and `content create --example`
  output are still accepted. On these commands `--allow-unknown-keys` ignores the unknown keys
  instead of failing; it cannot send them. Their `--schema` now marks every object
  `additionalProperties: false` and lists the keys `get` prints at each position, marked
  `"readOnly": true`.
- On all of the commands above, a `--json-body` that repeats a key within one object, at any depth,
  now fails with `invalid_argument` naming each repeated key's JSON path, and sends nothing, with
  or without `--allow-unknown-keys`. The last copy used to win without a word.
- The CLI runs on .NET 10: install the .NET 10 SDK or runtime before updating. .NET 9 support ends
  in November 2026, and Umbraco 17 sites already run on .NET 10.
- The tool's assembly is now `Umbraco.Community.Cli.dll`, matching the package name. The package id
  (`Umbraco.Community.Cli`) and the command (`umbraco`) are unchanged; only something that loads the
  assembly by file name needs the new name.
- Each release also publishes a symbols package (`.snupkg`) to nuget.org, and its GitHub Release
  notes come from this file.

### Fixed

- A malformed value, such as an id that is not a GUID, now always fails with `invalid_argument`.
  `content update`, `media update` and `document-blueprint create` / `update` crashed with a stack
  trace instead, and `imaging resize-urls` did not check its ids before connecting. Where a command
  also had another problem with its options, such as `--all` beside `--take abc`, the malformed
  value is the one reported.
- A wrong-typed field in `--json-body` on `content create` / `update`, `media update` and
  `document-blueprint create` / `update` is now reported by its path and the shape it takes
  (`contentType must be an object such as {"alias": "blogPost"} or {"id": "<guid>"}`), pointing
  at `--schema`, instead of a serializer message naming an internal CLI type. A missing required
  key (`documentType` on a blueprint) is reported the same way.

## Earlier releases

The releases up to and including `0.1.0-rc.5` predate this file. Their notes are on the
[GitHub Releases](https://github.com/worm-brain/Umbraco.Cli/releases) page, generated from the
merged pull requests.

Known gaps, kept as they are rather than back-filled:

- `v0.1.0-alpha.7` and `v0.1.0-rc.2` are tags with no GitHub Release and no package on nuget.org.
- `v0.1.0-rc.1` has a GitHub Release with the `.nupkg` attached, but was never published to
  nuget.org.
