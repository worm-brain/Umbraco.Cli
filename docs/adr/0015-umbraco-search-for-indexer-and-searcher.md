# ADR 0015: Run the indexer and searcher commands on Umbraco Search for 19

- Status: Accepted
- Date: 2026-12-11
- Related: ADR 0013 (decision 3, which this replaces for the `indexer` and `searcher` commands).

## Context

ADR 0013 refused every `indexer` and `searcher` command on Umbraco 19, because 19 removed the
Examine management endpoints. Umbraco 19 replaces them with Umbraco Search, which the Management
API exposes as (checked against the OpenAPI document and a real 19.0.0 site):

- `GET search/indexes`: every index, `{total, items}`, with no paging parameters. An index is
  `{indexAlias, providerName, documentCount, healthStatus}`; `healthStatus` is `Healthy`,
  `Rebuilding`, `Corrupted`, `Empty` or `Unknown`.
- `GET search/indexes/{indexAlias}`: one index; an unknown alias is a 404.
- `PUT search/rebuild?indexAlias=`: starts a rebuild; an unknown alias is a 400.
- `POST search/search?skip=&take=` with `{indexAlias, query, culture, segment}`: a read sent as a
  POST. A result is `{total, documents}`, a document `{id (GUID), objectType, name, icon}`; an
  unknown alias is a 404.

Their error bodies are bare JSON strings ("Could not resolve the indexer for the specified
index."), not ProblemDetails. Compared with Examine, an index has no field count, rebuild flag,
searcher name or health message, a result has no score or fields, and there is no searcher list:
every index is searched by its own alias. The generated client is built from the 17 spec, which
has none of these endpoints.

## Decision

1. **Keep the command names.** `indexer list|get|rebuild` and `searcher list|query` work on every
   supported major; no `search` noun and no aliases. The command names describe what a user does,
   and scripts written for 17/18 keep working after an upgrade, give or take the index names.
2. **The client picks the endpoints from the server's major**, read from the cached
   `server/information` like ADR 0013's checks: 19 and later use Umbraco Search, anything else
   (17, 18, or an unknown version) uses Examine, unchanged.
3. **One output shape for both.** The 19 data is mapped onto the records the Examine calls return.
   A field 19 does not provide is null, and null fields are left out of the output, so the 17/18
   output is byte-for-byte what it was. 19-only data gets new, nullable keys: `providerName` on an
   index, `name` and `objectType` on a search result. `searcher list` on 19 lists the index aliases,
   which are what `searcher query` takes. Paging of `indexer list` on 19 is done on the client,
   because the endpoint returns every index.
4. **`POST search/search` is a read.** The `--readonly` / `--dry-run` interceptor lets it through,
   matched by its path, so `searcher query` works in a read-only session and is not previewed as a
   write. `PUT search/rebuild` stays a write.
5. **Errors keep their meaning.** An unknown alias on `indexer get` and `searcher query` fails with
   a 404 that names it, as on 17; a string error body becomes the message, so a refused rebuild
   reports Umbraco's own words. Any other error body is still read as ProblemDetails.
6. **The 19 endpoints are declared for the contract tests** by `spec/management-19-search.json`,
   the four Umbraco Search paths and their schemas copied from a 19.0.0 site's OpenAPI document.
   The client is not regenerated: the calls are raw JSON through the same adapter.

## Consequences

- Index names differ between majors (`ExternalIndex` on 17/18, `Umb_Content` on 19), so a script
  that names an index needs the name for its major.
- The human table of `searcher query` picks its columns from the results: `Id` and `Score` for
  Examine results, as before, and `Id` and `Name` for Umbraco Search results, with `Score` kept
  only if some result has one. `CommandExecutor` gained a `RunPagedAsync` / `RunListAsync`
  overload that chooses the columns from the items; structured output is unaffected.
- Culture and segment filters on `search/search` are not exposed: they are new search features,
  outside today's command surface.
- Umbraco Search installed as a package on 17/18 is not used: those majors stay on Examine.
