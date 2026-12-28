# ADR 0016: Check the Umbraco major before syncing schema or content

- Status: Accepted
- Date: 2026-12-11
- Related: ADR 0005 (schema export, diff and apply), ADR 0006 (content export, diff and apply),
  ADR 0013 (Umbraco 19 support).

## Context

Schema and content snapshots are verbatim Management API bodies, so they carry the property
editor aliases and value shapes of the site they came from. Majors change those: Umbraco 19's
upgrade moves built-in data types to new single and multiple editor aliases
(`Umbraco.MediaPicker.Single`, `Umbraco.DropDown.Single`, the split `Umbraco.Label.*` aliases).
An 18 snapshot diffed against an upgraded 19 site shows drift that is not real, and an apply puts
the old alias back: it undoes the migration or fails with a 400 part way through. Until now a
snapshot recorded its layout version and, for the schema, its `dictionaryValueFormat`, but not the
Umbraco version it came from, so nothing could tell.

## Decision

1. **Snapshots record the source version.** `schema export` and `content export` write an optional
   `umbracoVersion` header: the version the site's `server/information` reports (the cached read
   the CLI already makes). It follows the `dictionaryValueFormat` pattern: optional, left out when
   unknown, and it does not change the layout version, so older snapshots load as they are and an
   older CLI ignores it.
2. **`diff` warns, `apply` refuses.** When the snapshot's major and the target's differ, `schema
   diff` and `content diff` print a `warning:` on stderr (stdout stays the report) that names both
   majors and links to the docs on syncing across an upgrade. A real `schema apply` or `content
   apply` refuses before reading the live site: exit `2`, category `refused`, nothing applied.
   This is the conservative answer to the ticket's open question (refuse or only warn).
3. **`--allow-cross-major` overrides the refusal**, on both apply commands; the warning is still
   printed. It is a dedicated option rather than `--force`, which conventions.md names for
   overriding a refusal, because `--force` on these commands already means "prune even what is in
   use" and is only valid with `--prune`: one name, one meaning.
4. **`apply --dry-run` warns and previews**, as it marks an in-use prune `needs --force` instead of
   refusing: a preview writes nothing.
5. **Unknown is not checked.** A snapshot without the header, or a site whose version cannot be
   read, is synced as before. Only the major is compared: minors and patches share editor aliases.
6. **Media snapshots are not checked.** The ticket covers schema and content; media values are
   mostly files and focal points, and its snapshot format is separate (ADR 0008).

## Consequences

- Every `schema export` (full) and `content export` makes one more request, the
  `server/information` read.
- A snapshot exported before this change gives no warning on a newer major; re-exporting adds the
  header.
- No alias rewriting: an 18-to-19 alias map that rewrites the source side before diffing is
  possible follow-up work, not part of this decision.
