# ADR 0017: Refuse a changed read-only key, and accept server-added blueprint keys

- Status: Accepted
- Date: 2026-12-28
- Issues: #487, #488, #489, #491. Amends ADR 0012; extends ADR 0014 to `document-blueprint update`.

## Context

ADR 0012 accepts the keys `get` prints in a typed update body, so that edited `get` output can be
sent back, and ignores the ones an update does not write. So `{"name": "Renamed"}` sent to
`content update` exited 0 and renamed nothing: the silent no-op ADR 0011 and ADR 0012 set out to
remove, left in place for these keys.

Two gaps in the key check came up in the same review. `document-blueprint get` and `scaffold` print
the server's own JSON, so a key a newer Umbraco adds made that output fail as a body. And where the
check used several schemas, one that left a position open switched the check off there.

## Decision

### 1. A top-level read-only key in an update body must match the item

It applies to `content update`, `media update` and `document-blueprint update`. A top-level key the
update does not write (`id`, `name`, `documentType` or `mediaType`, `parent`, `isPublished`,
`isTrashed`, `flags`, `createDate`) is compared with the item's current value, as `get` prints it.
If any differs, the command fails before the PUT with exit `1` and
`invalid_argument`. The message gives each key's JSON path and what to use instead
(`variants[].name`, `--name`, `content move`). A key the body leaves out is not compared.

`--schema` says of each such key that it must match the current value.

- **Values are compared by meaning.** Ids match in any GUID format, dates as instants to the
  millisecond, aliases in any case, `flags` in any order, and null matches a missing key. An object
  matches when the keys the body gives do, so a type may be named by its id or alias alone.
- **`updateDate` is not compared.** Every save moves it, so comparing it would let one saved `get`
  output be applied only once.
- **Also not compared:** `urls`, which is not part of the item and would need its own request, and
  read-only keys below the top level (`variants[].state`), which are still ignored.
- **`--allow-unknown-keys` does not skip it.** The flag is about keys the schema does not define.

Alternative rejected: compare only `name`, the type and `parent`. The rest would still be ignored
without a word, and `isPublished: true` in particular reads like a request to publish.

Alternative rejected: compare `updateDate` too, which would refuse any body read before the item was
last saved. It would catch a stale body, but it would also refuse the second run of the same script,
and the user would have changed nothing.

### 2. The comparison adds no request

It happens in the client, on the item the update already reads. That body has no parent and no type
alias, but the read after the write fetches both, so when the body needs one it is read before the
write and used for both. For that, `UpdateDocumentBlueprintAsync` now returns the updated
blueprint, as the content and media updates do.

If the parent cannot be read, the command fails with that read's error and nothing is written. If
the type's alias cannot be read, a matching id is enough; a body with the alias alone fails.

### 3. Blueprint output goes back even when the server added a key

- **`document-blueprint update`** also accepts a key the blueprint itself has at the same position,
  as ADR 0014 does for the schema nouns. The blueprint is read for this only when the body has a key
  the schema lacks. An accepted top-level key must match, as in section 1.
- **`document-blueprint scaffold`** leaves out the keys `content create` would refuse. There is no
  live item to check a create body against, so a server-added key in it cannot be told from a
  misspelt one. The scaffold is printed to be a create body, and a create could not send the key.

`document-blueprint get` still prints everything the server returns. Making a new blueprint from
that output on a newer Umbraco may therefore need `--allow-unknown-keys`.

Alternative rejected: accept any extra key in an object that has all the keys the server prints. A
misspelt key added to such an object would pass.

### 4. The request's schema decides what is checked

Where the request describes a position, its schema alone decides whether keys there are checked: a
free-form value (`values[].value`) is not, and a closed object is, whatever the other schemas say.
Only where the request does not describe a position does an open schema stop the check. An object
that allows other keys still has its known keys checked below it.

"Check whenever any schema is closed" was rejected: the live item's shape (ADR 0014) is always
closed, so a new key inside a free-form property value would be refused.

A top-level `$schema` is accepted in these bodies and in their printed schema, so a body can point
an editor at the saved `--schema` output. It is not sent.

## Consequences

- An update body that changes a read-only key, which used to succeed without effect, now fails.
- One saved `get` output can be applied repeatedly.
- The check is not a concurrency guard: a body read before someone else saved the item still
  overwrites the values it holds.
- A key added by a newer Umbraco is missing from `scaffold` output until the CLI knows it.
