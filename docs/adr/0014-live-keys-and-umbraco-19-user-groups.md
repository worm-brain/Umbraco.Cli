# ADR 0014: Accept the keys the live item returns, and expose Umbraco 19 user-group access

- Status: Accepted
- Date: 2026-12-11
- Related: ADR 0011 (unknown `--json-body` keys), ADR 0013 (Umbraco 19 from the 17 client).

## Context

The CLI checks a schema noun's `--json-body` against the bundled Umbraco 17 spec (ADR 0011) and
sends it on Umbraco 17, 18 and 19 alike (ADR 0013). Umbraco 18 and 19 return keys the 17 spec
lacks: document, media and member types carry `allowedInLibrary`. So `get | update --json-body -`,
the round trip ADR 0011 section 2 promises, fails on 18 and 19 unless the caller passes
`--allow-unknown-keys`, which turns the whole check off and lets a misspelt key through again.

## Decision

### 1. An update accepts a key the live item has at the same position

When the update schema alone finds an unknown key, the item being updated is read (as `get` reads
it) and the body is checked again with the item's own shape as a third schema beside the request
and read-only ones. A key the item has at the same position is known; array items are matched by
shape (the union of every item's keys), not by index, so a body that reorders or adds items is
checked the same way. A key neither defines still fails with the ADR 0011 error, and nothing is
written. The accepted keys are sent on unchanged. A body the spec fully covers costs no extra
request; a failed read fails the command with the read's error.

Alternatives rejected:

- **A per-major allow-list in code** (`allowedInLibrary` for 18+, ...). It needs the server's major
  on every update, and a list per major that someone must keep up with each Umbraco release; each
  release that adds a key would break the round trip again until the list catches up. The live
  item is exact for the site in front of the CLI, including majors the CLI has never seen.
- **Regenerate the client from a newer spec.** Out of scope: 17 is the oldest supported major and
  the spec the others extend (ADR 0013).

`create` is unchanged: there is no live item to read, and a create body is not a `get` round trip.
`--allow-unknown-keys` still skips the check (and the read) entirely.

### 2. User groups show the newer access fields and set the 19 flag, refused before 19

ADR 0013 sent the Umbraco 19 user-group fields without showing them or letting a caller set them.
`user-group get` and `list` now read the group raw and show `hasAccessToInvariantForVariant`,
`elementRootAccess`, `elementStartNode`, `documentBlueprintRootAccess` and
`documentBlueprintStartNode` when the server returns them; on a major without them they are null
and so left out of the output. `create` and `update` take `--has-access-to-invariant-for-variant`.
Without it the ADR 0013 behaviour stands: `true` on create, the group's own value on update.

On Umbraco 17 and 18 the option is **refused** with `request_rejected` before anything is sent,
naming the `Umbraco:CMS:Content:AllowEditInvariantFromNonDefault` setting that decides it there.
Those majors ignore the key, so accepting it (with a warning) would report a change that never
happened, which is what ADR 0011 refuses for body keys; the refusal follows ADR 0013 section 3's
version check. The version is read only when the option is given; an unknown version still sends.

The element and blueprint fields are shown but have no options (non-goal); an update keeps them.

## Consequences

- `get | update --json-body -` round-trips on 17, 18 and 19 without `--allow-unknown-keys`.
- An update whose body has a key the spec lacks makes one more GET before it writes.
- A key the live item returns but the server's update model ignores is accepted, as a read-only
  key from `get` always was (ADR 0011 section 2).
- The ADR 0013 consequences that `user-group get` does not show the 19 fields and that the CLI
  has no option for invariant-for-variant access no longer hold.
- `user-group get` and `list` read the group as raw JSON rather than through the generated model.
