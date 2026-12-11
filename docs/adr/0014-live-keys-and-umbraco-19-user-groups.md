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

## Consequences

- `get | update --json-body -` round-trips on 17, 18 and 19 without `--allow-unknown-keys`.
- An update whose body has a key the spec lacks makes one more GET before it writes.
- A key the live item returns but the server's update model ignores is accepted, as a read-only
  key from `get` always was (ADR 0011 section 2).
