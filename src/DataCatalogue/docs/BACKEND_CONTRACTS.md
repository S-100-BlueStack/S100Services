# DataCatalogue Backend Contracts

## Current live integration

[Live scope](FEATURE_WORKSPACE_SCOPE.md) defines the frontend terminology.
Use technical Pipeline identifiers in routes and payloads. A saved binding and
AOI intersection determine Workspace membership. The [API README](../../DataCatalogueAPI/README.md)
documents the v1 resources and hosting paths, including the combined Workspace
overview and Package geometry reads.

The authorized binding comments, Package history and optional actor profile
contracts are below.
The accepted contextual Compilation and QC contracts are documented below.
The [backend gap register](DC_API_BACKEND_GAPS.md) tracks coordinated History v5
rollout and the archived Package lifecycle.
The prospective Workspace intersection route was locally accepted on Windows.
Live Assignment uses it in the user-reported accepted frontend commit
`425170a1`. Compatible deployment remains unverified. Dated integration notes
reflect the state at delivery.

## JOB-01-BE-01 - Contextual Compilation status

The bounded Workspace overview, paginated Workspace Packages route and read-only
MCP `list_workspace_packages` expose the same `jobStatus` object on current
membership rows. `packageId`, `shortId`, ordering and paging are unchanged.
REST callers can omit member `aoi` with `includeAoi=false` as described below.

```json
{
  "status": "open",
  "revision": "opaque-context-revision",
  "updatedAtUtc": null,
  "updatedBy": null,
  "compilationEventId": null,
  "qc": {
    "status": "notReady",
    "updatedAtUtc": null,
    "updatedBy": null,
    "rejection": null
  }
}
```

The example shows the initial state of a valid current assignment round. A
committed transition, including a return to Open, supplies the observed actor
and UTC timestamp. `done` and `noUpdate` are both eligible for QC. Membership
is derived from the active binding and current stored AOI. An AOI change may
remove a row; membership regained in the same round recovers its prior status.
Actual unbind and rebind starts a new round for that Package–Pipeline pair.

`PUT /v1/pipelines/{id}/workspaces/{workspace}/packages/{packageId}/status`
accepts `{"status":"done","expectedRevision":"<revision from this row>"}`. Use a
canonical Package ID, Pipeline ID and Workspace GUID scoped to the Pipeline.
Valid status values are `open`, `done` and `noUpdate`. The current token is a
64-character uppercase hexadecimal digest. Clients should retain it as an
opaque string. The operation uses Windows SSO, `datacatalogue:access`, and the
named authenticated principal. Workspace locks are advisory. Unexpected body
properties, including an actor, are invalid. The operation returns
`Cache-Control: no-store`.

| HTTP      | Result                                                                                                                                                                                      |
| --------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| 200       | Authoritative `status`, `revision`, `updatedAtUtc`, `updatedBy`, `compilationEventId`, `qc` and `changed`. A valid same-status request returns `changed: false` with the original evidence. |
| 400       | Invalid identifiers, status, revision or body.                                                                                                                                              |
| 401 / 403 | Existing authorization policy or missing named principal.                                                                                                                                   |
| 404       | Unknown Package, Pipeline or Workspace within that Pipeline.                                                                                                                                |
| 409       | `reason: jobStatusRevisionConflict` for a stale token on a valid member, including a same-status request.                                                                                   |
| 409       | `reason: jobMembershipChanged` when the Package is discarded, unassigned or no longer intersects.                                                                                           |
| 500       | Native geometry or event-store evidence could not be verified, or persistence failed.                                                                                                       |

**JOB-01-FE-01 reconciliation.** The client captures the full row identity and
revision and reserves both actions until its write and any required verification
settle. A verified changed receipt updates that row and invalidates its Package
History. A verified no-op preserves the existing revision and History.
For conflict or uncertain outcome, the client coalesces a complete paginated
read of the affected Workspace after its outstanding writes settle.
Duplicate identities, inconsistent page boundaries and changing totals fail
verification. Absence from the verified complete result retires the row.
Known rows reuse metadata and newly encountered members use bounded hydration.
Failure keeps the last verified snapshot and blocks further writes for the
affected item until a successful refresh. The existing catalogue refresh can
recover an unavailable or removed Workspace. The client never replays a write
automatically. The service provides no cross-page snapshot token, so same-total
membership changes can still occur between reads.

**History contract v4 (JOB-01 historical reader).** Version 4 introduced
contextual Compilation events. The current reader requests v5. Existing
description and geometry evidence is retained. A `jobStatusChanged` event
contains the stored event ID, Pipeline ID, actor and timestamp plus
`jobStatusChange` with `workspaceId`, `assignmentRoundId`, `before` and `after`.
Current Pipeline and Workspace labels may be returned when available. The
existing event-scoped profile read continues to use the recorded actor.
A Package with retained Job events returns HTTP 409 with
`reason: historyContractUpgradeRequired` for versions 1 through 3 on every
page. Existing v1 description upgrade rules still apply to Packages without
Job events. See the current v5 rollout requirements below.
Event retention is process-local pending STORE-01.

## DC-PACKAGE-QC-01-BE-01 - Contextual quality control

Accepted at `3adb2ba92e764571e46b0eb29efde2b714fb23e0` with local backend
and frontend tests passing as reported by the user. Deployment is unverified.
QC belongs to the existing
Package–Pipeline–Workspace Job in its current committed assignment round. It is
`notReady` for `open`; `done` and `noUpdate` can be `pending` or `approved`.
Legacy completed work derives `pending` with null QC actor, timestamp and
rejection. An actual Compilation status change clears current QC evidence.

`POST /v1/pipelines/{id}/workspaces/{workspace}/packages/{packageId}/qc`
uses the same canonical IDs, Windows SSO, `datacatalogue:access`, named
principal and stored-AOI membership as the status PUT. Self-review is allowed
and Workspace locks are advisory. Prefix paths with `/api` when IIS supplies
that PathBase. The JSON body limit is 32 KiB. Unexpected fields are invalid.

```json
{
  "action": "reject",
  "expectedRevision": "<64 uppercase hex characters from this row>",
  "reason": "Correct the affected data."
}
```

| Action         | Current QC | Committed result                      |
| -------------- | ---------- | ------------------------------------- |
| `approve`      | `pending`  | Keep Compilation, set QC `approved`.  |
| `approve`      | `approved` | No-op.                                |
| `undoApproval` | `approved` | Keep Compilation, set QC `pending`.   |
| `undoApproval` | `pending`  | No-op.                                |
| `reject`       | `pending`  | Atomically set `open` and `notReady`. |

Actions are case-sensitive. Rejection requires nonblank plain text at most
4,000 UTF-16 code units before trimming. Interior line breaks and wording are
retained. For approve and undo, omit `reason` or send null. Invalid bodies,
identifiers, revisions or reasons return 400, an oversized request can
return 413, and missing resources and access failures follow the status route.
A valid revision with any disallowed QC transition returns 409
`jobQcTransitionConflict`. Both routes return 409 `jobStatusRevisionConflict`
for a stale token on a valid member, and 409 `jobMembershipChanged` for loss
of membership. An unverifiable native or event-store result returns 500.
Read current Workspace membership before another write after conflict or
uncertain outcome.

Both mutation receipts return the full row's `jobStatus` fields at the top
level plus `changed` and use `Cache-Control: no-store`. The shared `revision`
changes for each committed Compilation or QC operation in that context.
No-ops require the current token and preserve all evidence. The Compilation
timestamp and actor describe the last actual Compilation change. Nested
`qc.updatedAtUtc` and `qc.updatedBy` describe the applicable explicit decision,
or are null for derived state. Only an active return to Open by QC carries
`qc.rejection` with `eventId`, `reason`, `occurredAtUtc` and `actor`.
Content edits, binding comments and AOI overlap loss/regain within the same
round preserve QC and the token. Actual unbind/rebind starts fresh. The
existing overview, Workspace Packages pages and MCP read expose the same
evidence. The QC operation is REST-only.

### DC-QC-ACTOR-01-BE-01 - Compilation event reference

The backend provides nullable `compilationEventId` in the shared status
and both mutation receipts. A nonempty GUID identifies the committed event for
the current Compilation actor and UTC timestamp. Initial Open in an untouched
context or new assignment round has null, as does unavailable Compilation event
identity. A real Compilation change uses its `JobStatusChanged` or
`JobQcChanged` envelope ID. On rejection it matches `qc.rejection.eventId`.
Approval, undo, no-ops, content edits and same-round overlap changes preserve
Compilation evidence. Replay uses original event IDs. Missing assignment-round
evidence still fails the read or write. The existing revision digest still
uses the latest shared workflow change and advances on real QC-only decisions.

Use the canonical Package ID and a nonnull reference at
`GET /v1/packages/{id}/history/{eventId}/profile`. The existing authorized,
non-cacheable profile route uses the recorded event actor. It can be called
directly without a History page or contract version. A missing event in the
selected Package returns 404. A valid event with no available profile can
return 204. The ID is independent of directory availability. Ordinary status
reads and writes perform no History scans or directory work. History v5 and
event records retain their existing contract.

FE-01 normalizes a recorded nonempty GUID with case-insensitive identity.
An absent, null, malformed or all-zero reference skips direct enrichment.
Initial Open never uses a Compilation event reference. Valid references
must agree across QC-only or no-op receipts, change on a real Compilation
transition and match the rejection event on a reject receipt. Contradictions
follow the existing targeted Workspace reconciliation. Optional absence
preserves the ordinary status contract, and changed attribution never inherits
the previous reference.

### Package History v5

Send exactly one `contractVersion=5` and verify response `contractVersion: 5`.
The existing `jobStatusChanged` entries and metadata, description, Severity
and geometry evidence retain their shapes. A `jobQcChanged` entry carries
the committed envelope `id`, Pipeline, recorded actor and UTC timestamp.
Its `jobQcChange` has `workspaceId`, `assignmentRoundId`, `action`,
`compilationBefore`, `compilationAfter`, `qcBefore`, `qcAfter`, and `reason`
(null except for rejection). The current `workspaceName` is optional, as is
the common current Pipeline label. Approval invalidation uses action
`compilationChanged` in the same event that records the new Compilation
outcome. Event-scoped profile lookup continues to use the recorded actor.
Rejection evidence remains in retained History after subsequent transitions
or rebinding.

Any retained QC event in any assignment round requires v5 for every page,
including older and empty pages. Valid v1–v4 requests then return HTTP 409
`historyContractUpgradeRequired` with a title pointing to v5. Histories
without QC still follow their earlier upgrade rules and can also be read
with v5. Use isolated data until History v5-compatible readers have been
accepted and deployed, including both History views and Discard/Reopen
verification. The FE-01 candidate requests v5 for all three consumers and
uses the authoritative QC evidence for its mode and decision controls.

## DC-ASSIGN-MATCH-PREVIEW-BE-01 - Prospective Workspace matches

The accepted v1 implementation exposes
`GET /v1/dispatcher/bindings/preview?packageId={packageId}&pipelineId={pipelineId}`.
The route uses the existing `datacatalogue:access` policy and Windows
authentication; both query IDs are required exactly once. They are canonical,
opaque and case-sensitive, without normalization. Blank values, surrounding
whitespace, control characters, `::`, duplicate values (including case variants
of the keys) and IDs longer than 200 characters are rejected before state reads.
No request geometry or additional filters are used. Successful responses and
application errors use `Cache-Control: no-store`.

Illustrative successful response (IDs and coordinates are examples):

```json
{
  "packageId": "example-package",
  "pipelineId": "example-pipeline",
  "aoi": {
    "rings": [
      [
        [12, 55],
        [12, 56],
        [13, 56],
        [13, 55],
        [12, 55]
      ]
    ],
    "spatialReference": { "wkid": 4326 }
  },
  "workspaces": [
    {
      "id": "example-workspace",
      "displayName": "Area A",
      "geometry": {
        "rings": [
          [
            [12, 55],
            [12, 56],
            [13, 56],
            [13, 55],
            [12, 55]
          ]
        ],
        "spatialReference": { "wkid": 4326 }
      }
    }
  ]
}
```

The `aoi` is the actual evaluated stored Simplified AOI. The complete matching
Workspace list is unique by Workspace ID in the requested Pipeline and keeps
Pipeline order; zero matches is `[]` with the verified AOI. Both geometry
properties are native Esri JSON objects (not strings), retaining their stored
spatial reference, multipart geometry, holes, Z/M and supported true curves.
No binding ID, ownership, profile, Detailed geometry, revision or private
storage reference is returned. New, active and previously removed bindings
are all previewable for non-discarded Packages; no binding is required.

| Status    | Meaning                                                                             |
| --------- | ----------------------------------------------------------------------------------- |
| 200       | Complete evaluated snapshot, including a verified empty result.                     |
| 400       | Missing, repeated or invalid canonical identity.                                    |
| 401 / 403 | Existing authentication or authorization rejection.                                 |
| 404       | Package or Pipeline does not exist in current event state.                          |
| 409       | Package is discarded; reopen before prospective assignment.                         |
| 500       | Evaluation unavailable; sanitized `Could not retrieve assignment preview.` problem. |

A missing or unusable AOI is an error even for a Pipeline with no Workspaces.
Every participating Workspace coverage row must be usable and scoped to the
Pipeline; failed reads, scope/owner evidence, projection or serialization
fail the whole result rather than returning a partial success. Request
cancellation propagates through the existing cancellation middleware.

One request captures one Package and one Pipeline event state, then executes
one native STA calculation: one Workspace batch, one stored AOI lookup and
the existing `SpatialQueryFilter` with `Intersects`, constrained by the exact
captured AOI reference and `PackageCoverage` code, per Workspace. Only the
already-read matched polygons and the evaluated AOI are serialized. There is
no paging cap, Detailed geometry query, AD lookup, event/index update, geometry
or ownership write. The ordinary binding path keeps its existing behavior
and does not serialize preview geometry. Response size scales with the actual
AOI and all matching stored polygons, not the overview page limit.

This is a captured-state/native snapshot, not a cross-store transaction,
reservation, eligibility guarantee or mutation receipt. Concurrent changes
can make it stale. POST assignment independently validates and recalculates.
FE-01 must keep preview separate from saved orange matches, invalidate it on
Package/draft/lifecycle and actual AOI changes, and compare the evaluated AOI
with its current authoritative evidence. Preview failure must not block Save.
No executable frontend integration is included in BE-01.

Candidate baseline: `5e290ba6f7f7df665631f5d879b5f7bcb099b2c1`. The source and
contract were reviewed against the verified export; Windows x64/CoreHost
build and tests remain unrun in this environment. The frontend executable
files are unchanged. Broad Node tests reproduce the baseline result (967
passed, 3 missing-ArcGIS import failures, 3 skipped); the npm format/check
gates are blocked by missing Prettier. See the [gap register](DC_API_BACKEND_GAPS.md)
and tracker for acceptance and rollout.

## PAGE-01 - Retained Package search

`GET /v1/packages` at the configured API base accepts optional `q`. One raw
decoded value is allowed (including a bare or empty value). The API rejects
duplicate keys, including case variants, control characters, invalid UTF-16
and terms longer than 200 UTF-16 code units before trimming. These errors use
400 validation problems with an error at `q`. Outer whitespace is trimmed
using .NET `Trim`; internal whitespace and punctuation remain literal.

A nonempty term matches exact ordinal canonical ID or a literal ordinal
case-insensitive substring in stored `metaData.shortId`, `title`, `refId` or
`source`. Missing fields do not match. Comparison has no accent folding,
transliteration or Unicode normalization. Filename, URI, description and other
fields are outside the search. Empty terms browse retained Packages, including
discarded, unbound and reopened records, under existing catalogue authorization.
The API combines search and all supplied category, current AOI and assignment
filters before counting and paging in ordinal canonical ID order. Existing
full items, assignment status and all active bindings are returned. The
current projection has eventual visibility and no cross-page snapshot.

Successful responses with explicit `q` contain `appliedQuery` as the exact
trimmed string, including `""` and empty result pages, and set
`Cache-Control: no-store`. The no-`q` response omits the property. Geometry,
Workspace and MCP reads retain their existing contract.

BE-01 was accepted locally on 2026-12-01 at
`968c7a95a9631659e095f522aec9b7c2bb954efb` per the user. Deployment and
production scale are unverified. The revised PAGE-01-FE-01 was accepted locally
at `1487857f0c4d3b0993db302eb3442b7cc17043b3` as reported by the user. It uses
this contract in the existing Package Assignment selector. Each browse,
query, page, filter and refresh requests 25 items and explicit `q`, including
`q=`. The shared service validates the acknowledged query, requested page,
total and row count, canonical identities, filters and assignment summaries
before publishing. An older API that omits acknowledgment is unavailable for
search. Legacy no-`q` calls retain their contract. Individual Package History
in Assignment uses the same canonical paths as Main Map History.
Dated page-local search notes below describe their original deliveries.

## PAGE-02B-BE-01 - Optional Package AOIs in membership reads

The accepted backend accepts `includeAoi` on both GET routes below.

- `/v1/pipelines/{pipelineId}/workspaces/overview`
- `/v1/pipelines/{pipelineId}/workspaces/{workspaceId}/packages`

Omitted or true returns the full stored Esri JSON `aoi` object. False
omits that key entirely from nested and direct membership rows. Invalid
booleans return 400. No flag is echoed. Repeat the option on each page.
Workspace `esriJSON`, ownership, membership order, page totals, status,
revision and attribution are unchanged. Unknown evidence stays unknown.
Only response hydration and its validation are skipped. A successful
membership read cannot guarantee a subsequent full AOI read. MCP retains
its full response and existing parameters. The frontend sends
`includeAoi=false` on every page of both routes, including fallback and
targeted reads. It accepts full responses as well, ignoring membership AOI.
Deploy the backend first. Verify the query and missing member key in Network
because older servers may ignore the option. Map geometry loads separately.

## PAGE-02A-BE-01 - Exact-ID Package metadata

The accepted backend provides `POST /v1/packages/metadata/batch` at the
configured API base. The application-relative v1 route uses JSON, the
existing catalogue access policy and `Cache-Control: no-store`. The body is
`{"packageIds":["canonical-id"]}`, limited to 256 KiB and 1–200 distinct
canonical IDs. IDs use exact ordinal identity and are limited to 200 decoded
UTF-16 code units each. Blank or padded IDs, control characters, invalid
Unicode and `::` are rejected. Validation precedes all Package state reads.

A 200 response has non-null `items` and `missingPackageIds` arrays. Each
preserves relative input order, and together they account for every input ID
exactly once. Items use ordinary single-GET event-state metadata, including
public source references, all active bindings and exact uint64 Severity.
Edit context is omitted. Retained Packages are eligible regardless of
assignment, discard state or membership. Case variants and Short IDs only
match if they are themselves exact canonical IDs. Only genuine stream
absence is reported as missing. Technical failure aborts the request.
The batch supplies no shared snapshot; membership is independently
authoritative.

Invalid input returns 400, access failures return 401/403, an oversized
request at the application host returns 413 and an unsupported media type
returns 415. The backend reads sequentially inside each batch. BE-01 was
locally accepted and committed at `8faeebd054163c97a768d28513b754a15d51ecee`
as reported by the user. Exact native body-limit probe and timing logs are
unavailable.

The accepted PAGE-02A frontend validates the full partition and normalizes found
Packages through the ordinary precision-safe Package reader. Main Map
deduplicates member IDs, retains its bounded assigned-list shortcut and
uses a single GET when only one authoritative ID is needed. Other
authoritative reads use batches of up to 200 IDs and at most two concurrent
requests per load. Required missing metadata fails the affected live load
or reconciliation. The client preserves verified membership and uses the
existing explicit refresh and error paths. A failed or unsupported batch
has no individual or mock fallback. Deploy the backend before the
frontend.

## DC-PACKAGE-EDITOR-BE-01 - Edit Package metadata and Severity

This section defines version 1 (the default) of the edit representation.
[Version 2](#dc-package-editor-descriptions-be-01---version-2) extends it
through explicit negotiation on the same API routes.

The API paths below are application relative. IIS supplies `/api` when mounted
there. Both routes require `datacatalogue:access`. Writes additionally require a
named authenticated principal. The server captures the account using
`PackageHistoryActor.FromPrincipal`. AD enrichment remains optional, scoped to
an actual History event, and outside the write.

### Read and compare

`GET /v1/packages/{id}?includeEditContext=true` returns the existing Package
detail with an `editContext` object and `Cache-Control: no-store`. Use the
canonical `id`. Clients must require the object as acknowledgment of the opt-in.
An omitted object means the edit contract is unavailable. The context compares
the original Package established during creation or import with the current
Package. Read raw current text in the normal response's `metaData` and
Severity in its `severity`. An absent metadata object has null field values
for comparison. Use the existing precision-safe JSON path for both numeric
Severity fields. Browser `Number` is insufficient.

| Member              | Exact meaning                                                                                                                                                                                                                                                                                                       |
| ------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `comparisonScope`   | Always `"metadataAndSeverity"`.                                                                                                                                                                                                                                                                                     |
| `editRevision`      | Opaque server-issued string for this Package and committed stream head, or `null` if unverifiable.                                                                                                                                                                                                                  |
| `editableFields`    | Ordered array of exact patch field paths under current policy. An empty array indicates read-only.                                                                                                                                                                                                                  |
| `readOnlyReason`    | `null`, `"discarded"`, `"unsupportedCategory"`, or `"originalUnavailable"`.                                                                                                                                                                                                                                         |
| `original`          | Creation evidence, with `metaData` containing nullable `title`, `type`, `source`, `refId`, plus `severity`, `severityAvailable`, `fileName`, nullable `absoluteUri`, and `createdAtUtc` from the creation event. `null` indicates no independently established creation snapshot for an otherwise readable Package. |
| `original.severity` | Exact JSON uint64 number when established by a retained creation batch, or `null` with `severityAvailable: false` when evidence is unavailable. The current creation contract always writes a numeric initial Severity.                                                                                             |
| `modifiedFields`    | All differing fields in order `metaData.title`, `metaData.type`, `metaData.source`, `metaData.refId`, `severity`, including a difference on a now-protected field. `[]` confirms no differences in this scope. `null` means comparison is unavailable.                                                              |

Comparisons preserve null, case, whitespace, Unicode representation and exact
unsigned value. A revert clears the corresponding marker and both edits remain
in History. Geometry and Process bindings are outside the comparison. A
retained stream that cannot establish current Package identity returns an
unavailable-response error. The original source fields use the same mapping as current source fields in
REST and MCP. Reference-based creation derives the filename from
the URI path, using the host for a bare database reference. Legacy filenames
derived from the complete URI are projected without query, fragment or
credentials. Stored archive names and bytes are preserved. Database references
expose the scheme, host and port. Other URIs use the existing absolute path
mapping. Source availability and retention cannot be inferred from these
references.

### Write

`PATCH /v1/packages/{id}` accepts UTF-8 `application/json` up to 16,384 bytes.
Send the exact `editContext.editRevision` as `expectedRevision`. At least one
field is required. Root keys are `expectedRevision`, `metaData`, and `severity`.
`metaData`, when present, is an object containing any allowed subset of
`title`, `type`, `source`, and `refId`. Omit a field to preserve its value.
Keys are case-sensitive and duplicates, including casing variants, are
rejected. Unknown fields such as actor, Package or source identifiers,
geometry and assignments are rejected.

| Category                                                                                       | Editable fields                                                                                                                          |
| ---------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------- |
| `GeneralSubmission`                                                                            | `metaData.title`, `metaData.type`, `metaData.source`, `metaData.refId`, `severity`. A text field may be cleared with explicit JSON null. |
| `NoticeToMariners`, `MarineAggregateExtraction`, `WorkZone`, `ENC`, `Landdata`, `CoastAndRock` | `metaData.title` (nonblank local catalogue label) and `severity`.                                                                        |
| Unknown category, discarded Package or unverifiable original                                   | Read-only.                                                                                                                               |

Assignment is independent of edit eligibility. Any supplied non-null text
must contain valid Unicode with no control characters, and cannot be blank.
Title and Source are bounded at 512, Type at 128 and RefId at 256 UTF-16 code
units. The API preserves exact supplied text. Treat it as untrusted plain
text when rendering. Omitted legacy values remain unchanged.

`severity` is an exact JSON integer from `0` to `18446744073709551615`, inclusive.
Null, strings, negative numbers, fractions, and exponent forms are invalid.
Omission preserves the current value, including any legacy null.

| Result       | Meaning                                                                                                                                                            |
| ------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `200`        | The committed Package and its `editContext`, with `Cache-Control: no-store`. A valid unchanged patch retains the revision and timestamp and appends zero events.   |
| `400`        | Malformed request or precondition, missing fields, limits exceeded, or a prohibited field/value.                                                                   |
| `401`, `403` | Existing access policy or missing named authenticated account.                                                                                                     |
| `404`        | Package does not exist.                                                                                                                                            |
| `409`        | `reason` in ProblemDetails is `staleRevision`, `discarded`, `unsupportedCategory`, or `originalUnavailable`. Reload current state before deciding how to continue. |
| `415`, `500` | Unsupported content type or unexpected persistence/read failure. An interrupted or failed response can leave the outcome uncertain.                                |

Both changes append together to one Package stream. A write intervening on
that stream, including discard/reopen, geometry replacement or an internal
Severity update, invalidates the revision. Process bindings use separate
streams. On a lost response, read authoritative detail and History, retain
the draft on uncertainty, and avoid automatic retries. Reusing the old
revision cannot duplicate a committed edit. Matching values alone cannot
prove which operation wrote them. Catalogue search and list reads use the
existing eventual projection of current metadata; ordinary detail, list,
create, geometry and MCP responses omit the metadata edit context.

### History and rollout

History adds `metadataUpdated` and retains `severityUpdated`. For changed
fields, `changes` contains objects with `field`, `previousValueAvailable`,
`before`, and `after`. Text values are raw strings or null. Severity changes
carry exact decimal strings and retain the existing `severity` decimal
string. Unknown prior values are `before: null` with
`previousValueAvailable: false`. A true flag distinguishes a known null.
The initial Severity entry has no `changes`. New edits carry `editOperationId`.
A combined save shares this operation ID, UTC timestamp and account across
its events. History IDs and continuations remain the committed event IDs.
Prior values are derived in stream revision order, before merging binding
history, sorting and pagination.

### Frontend integration

The accepted Assignment Editor uses opt-in detail for selection and a fresh opt-in
detail for the editor. Older responses without the edit acknowledgment can
still supply Details. The Editor submits the permitted changed fields and
opaque revision and validates the acknowledged snapshot before publication.
A conflict retains the original draft and requires explicit reapplication
against freshly read values, followed by a separate Save action.

The version 1 History consumers accepted with FE-01 displayed metadata/Severity changes
within the existing cursor order. They relate compatible events only when both events
have been loaded. The cursor and event-scoped profile paths continue to use
the original server identifiers.

**Deployment gate.** The user reported acceptance and commit of FE-01 at
`db1564183e0dd7d390e68c3be13856ccf3d04271`. Shared metadata/Severity
writes require coordinated compatible deployments including both History
consumers. Deployment remains unverified. STORE-01 and immutable source
retention and authorized access remain production requirements.

## DC-PACKAGE-EDITOR-DESCRIPTIONS-BE-01 - Version 2

Select the representation with exactly one `contractVersion=2` on
`GET /v1/packages/{id}?includeEditContext=true`, `PATCH /v1/packages/{id}`
or `GET /v1/packages/{id}/history`. Omit the query parameter or use
`contractVersion=1` for the established representation. An explicit version
on detail requires `includeEditContext=true`. Empty, repeated and
noncanonical versions fail with 400. Version 2 acknowledges `contractVersion: 2`
inside `editContext` and in the History page envelope. Preserve no-store
on edit context, PATCH and History. Ordinary REST and MCP reads retain
their response shape and project current descriptions.

**Permission and comparison.** Active GeneralSubmission supports ordered
descriptions regardless of manual or ZIP provenance or current assignment.
The six supported imported categories retain local Title and Severity edits.
Version 2 reports `descriptionEdit: { "readOnlyReason": null }` when editable.
A global `discarded`, `unsupportedCategory` or `originalUnavailable` reason
takes precedence. Otherwise the description-specific reasons are
`importedCategory`, `descriptionDataUnavailable` and
`descriptionLimitExceeded`. Metadata/Severity remain independently editable
when only descriptions are unavailable. Structurally valid GeneralSubmission
uses `comparisonScope: "metadataSeverityAndDescriptions"` and includes
`original.descriptionSnapshot.entries` when original evidence exists, even
when entries are known null or exceed the edit limit. Malformed strings or
entries and other categories retain metadata/Severity scope.
`editableFields` appends `descriptions` after `severity` only when permitted.
`modifiedFields` adds it when exact ordered entries differ. Null and empty
lists compare equal. Null and empty languages differ. Unavailable original
or revision evidence retains the existing null comparison semantics.

**Write.** Supply the exact expected revision and at least one editable
field. Version 2 accepts up to 65,536 raw UTF-8 bytes and preserves sparse
metadata and exact JSON uint64 Severity rules. An omitted `descriptions`
list preserves every value. Explicit null fails with 400. An array is the
complete desired order and `[]` removes all existing entries.

| Entry                              | Meaning                                                                                                       |
| ---------------------------------- | ------------------------------------------------------------------------------------------------------------- |
| `{"currentIndex":0}`               | Retain that entry from the current revision. Optional `language` and `text` replace only the supplied values. |
| `{"originalIndex":0}`              | Restore the exact creation entry. The index must appear alone.                                                |
| `{"language":null,"text":"A & B"}` | Add a new entry. Both properties are required.                                                                |

Use zero-based decimal JSON integer indices. Each index can appear once in
its own reference set. The server validates the revision before resolving
indices. Duplicate values at distinct indices are allowed. The request
rejects unknown and duplicate object keys. A supplied language is null or
a valid nonblank string of up to 64 UTF-16 code units without Unicode
whitespace or control characters. New or replacement text is nonblank valid
Unicode up to 4,096 UTF-16 code units, with TAB, LF and CR allowed. The
server escapes only `&`, `<` and `>` once. It preserves all other characters,
whitespace and line endings. Language-only edits and references preserve
retained HTML exactly. Consumers must handle stored markup as untrusted data.

Original, current and resulting snapshots for description writes are limited
to 16 entries and 8,192 bytes each using Web JSON camelCase, default escaping
and explicit null language. Valid larger legacy lists remain readable and
comparable. Malformed retained lists remain readable under the existing
ordinary read contract. The command rejects supplied descriptions for these
snapshots, including an empty list. Clear writes persist an empty array
when entries were present. Equivalent lists retain the current representation
and append no event. Exact restoration clears only its Modified marker.

**Atomicity and audit.** One conditional append records changed kinds in
order `MetadataUpdated`, `SeverityUpdated`, `DescriptionsUpdated`. All
changed events use the same authenticated actor, UTC instant and
`editOperationId`, with distinct committed GUIDs. The response folds the
committed events on the captured preimage. Other Package writes invalidate
the revision. Bindings retain their separate streams and the metadata-only
version 1 PATCH remains available with a fresh revision.

Version 2 History preserves sorting, GUID cursors, page sizes and profile
scope. A `descriptionsUpdated` item contains a `descriptionChange` object with
`previousValueAvailable`, nullable `before` and non-null `after`. The latter
two preserve raw entries in stream revision order, including a known null
before and an empty array after clearing. Scalar `changes` remain exclusive
to metadata and Severity. An unrepresentable event or known previous
snapshot on the requested page fails with 500. The 8,192-byte per-snapshot
limit adds at most 819,200 bytes for 50 events and 1,638,400 bytes for 100,
plus fixed change and envelope overhead.

For any valid version 1 History request on a Package with a retained
description update, including after a revert or on a different page, the
API returns 409 ProblemDetails with `reason: "historyContractUpgradeRequired"`.
The same event GUID remains available to version 2 cursors and the existing
scoped profile route. Both History consumers must adopt the version 2
contract and correlate up to three distinct compatible events.

**Rollout.** Keep description writes on isolated data until DESCRIPTIONS-FE-01
and both History consumers are accepted, compatible versions are deployed and
incompatible clients retired. This is an operational gate. Coordinate the
backend-first rollout. The edit preserves original normalized creation
evidence and existing source references. It performs no attachment or
geometry writes. STORE-01 and immutable source retention and authorized
retrieval are separate production dependencies.

### Version 2 frontend integration

The Assignment Details Editor continues to opt into version 2 on the existing
`/v1` routes and requires a numeric version 2 acknowledgement. At the
DESCRIPTIONS-FE-01 delivery both History views used version 2; accepted FE-02
uses version 3 while retaining the description evidence defined here.
Ordinary Package details may still be displayed with unavailable comparison
when edit context is unavailable. History errors remain visible, including
an incompatible backend. Pagination and scoped profile routes keep their
existing event identities.

The Editor stores exact raw entries and sends sparse, revision-bound
commands. It validates the 65,536-byte UTF-8 request limit locally.
The Editor and History use the UTF-8 byte length of compact JavaScript JSON
as a conservative lower bound for ordered snapshots. The backend provides
the exact 8,192-byte default Web JSON snapshot check, including additional
escapes, and can report an over-limit edit snapshot as read-only and
comparable. A 400 keeps the local draft available for correction. The client
validates exact acknowledged results, including the content and order
of omitted and retained entries. An invalid or interrupted response
triggers one read-only review attempt. Reapply can reuse description
indices only when both raw preimages still match.

## DC-PACKAGE-REFERENCES-01-BE - Package references

`POST /v1/packages` accepts top-level `referencedPackageIds` on manual
requests with simple or detailed geometry and on archive requests for
`WorkZone`, `MarineAggregateExtraction`, `ENC`, `Landdata` and `CoastAndRock`.
The caller supplies the IDs in JSON. ZIP contents, metadata derivation and
upload rules are unchanged. The external identifier `metaData.refId` and
the existing client mapping `references` retain their meaning.

Omission, null and `[]` all produce an empty array. Supply at most 200
distinct canonical IDs, each up to 200 decoded UTF-16 code units. Comparison
is ordinal, with no normalization, trimming or Short ID resolution. Blank
or padded IDs, control characters, invalid Unicode and `::` are invalid.
Only previously created, retained Packages qualify, across categories and
regardless of assignment, discard or contextual QC. The API reads each
requested stream sequentially under the existing catalogue access policy.
It never follows a target's own links. Invalid input, duplicates and missing
targets return 400 before reservation, geometry storage or event append.
Unexpected store errors and inconsistent identities return 500.

The ordered IDs travel in `V1.PackageCreated`. Ordinary `PackageResponse`
values always include the array, including creation, GET, list, metadata
batch, edit and geometry PUT receipts, MCP `get_package` and `list_packages`.
Old events yield `[]`. Reads use the source Package snapshot without loading
targets. There is no reverse link, target mutation, search filter or extra
History row. PATCH rejects reference edits. Other mutations preserve the
IDs. Binding order, Workspace payloads, History v5 and revisions are unchanged.

Deploy and verify the backend first. Confirm that a nonempty ordered list
round-trips through both creation modes before enabling client input.
An older server may ignore the new field.

## WorkZone archive creation

Use the existing category catalogue and exact ID `WorkZone`. The client
checks a nonempty .zip name and size up to 16 MiB compressed. The repository
accepts one multipart `File` with its filename at `POST /v1/packages/repository`.
The browser sets the boundary. HTTP 201 supplies `absoluteUri`, a database
authority with one nonzero GUID and optional root slash. Upload stores bytes.
Creation validates the DataCatalogue archive with root `workzone.json`,
`aoi.geojson` and optional declared `documents/` entries.

The current Creator sends only `category`, the issued `absoluteUri` and `importFromArchive: true`
as JSON to `POST /v1/packages`. The server derives metadata, descriptions,
identifiers, detailed surfaces, projected coverage and automatic bindings.
Severity defaults to 18446744073709551615. Complete 201 metadata suffices.
Compare canonical IDs, exact category and the same database UUID ignoring
case and root slash. Location can be hidden by CORS. Conflicting evidence
prevents ID selection. With a single trusted endpoint Location or a body ID
associated with the expected category and upload, verify incomplete results
via `GET /v1/packages/{id}`. Archive readback validates the original response
projection before display normalization, retaining the server's `fileName`.
The current metadata fields may be null or edited; `descriptions` must be
explicitly null or a valid ordered array with nullable language and string
HTML. Invalid or absent required projections keep recovery read-only. Exact
uint64 Severity is preserved independently of other JSON field types. Manual
and ordinary Package reads keep their existing projections.
Stored display uses only `GET /v1/packages/{id}/geometry`.

A definite upload rejection allows correction. An uncertain upload blocks
creation and reupload. Create 400, 401, 403 or 409 retains the receipt for
explicit creation retry after correction. Replace invalid contents. Create
404 requires replacement. Timeouts, 5xx, unexpected success and unusable
receipts block replay. A trusted partial 201 retains its acknowledgement
across read failures. Neither a subsequent 404 nor list absence proves
failure. Geometry retry repeats only the stored read.

## DC-CREATOR-EDITOR-02 - Manual Package creation

- `GET /v1/dispatcher/categories` returns the complete catalogue page. The
  Creator requires exact ID `GeneralSubmission`, seeded as General
  Submissions. The API owns category activity, identifier prefix eligibility
  and automatic binding. The catalogue response has no eligibility flag.
- `POST /v1/packages` uses `category` and absolute `absoluteUri`. When the
  draft has a manually drawn polygon, `esriJSON` carries its JSON string.
  The Creator leaves `importFromArchive` absent. For a manually drawn polygon the Creator also
  omits `calculateSimplifiedAoiIfMissing`. Without a valid drawn polygon,
  Creator selects calculation, omits top-level `esriJSON`, sends the flag as true
  and supplies valid detail groups with the CE-03 WGS 84 envelope as the nested
  fallback. The backend calculates the final envelope after projection.
  Optional `metaData` includes `title`, `type`, `source` and `refId`.
  An optional `descriptions` entry carries `description` and optional
  `language`. Creator requires text when a language is selected and a
  language code for Other. The backend description array is nullable.
  Source URI uses the existing absolute reference rules. Blank Severity
  uses the server default `18446744073709551615`. Explicit Severity is a
  JSON integer.
- The repository stores projected explicit coverage as one
  `PackageCoverage` polygon, with optional details. A polygon can have
  multiple rings, disjoint parts and holes. The backend uses the active
  binding and intersection with saved coverage for Workspace membership.
- HTTP 201 returns a server-assigned canonical ID and `metaData.shortId`,
  exact Severity, category, assignment status and active `pipelineBindings`.
  The response exposes a database URI as an authority and other URIs as the
  absolute path. `metaData.refId` is optional source metadata and is not unique.
- `GET /v1/packages/{id}/geometry` retrieves authoritative stored geometry.
  `GET /v1/packages/{id}` supports read-only reconciliation when the create
  response exposes a canonical ID. Creation records the authenticated actor.
  There is no create operation receipt or replay key.

## DC-PACKAGE-EDITOR-BE-02 - Sparse geometry editing

The accepted backend at `f309b6f4` provides
`PATCH /v1/packages/{id}/geometry` and an
opt-in geometry context on individual GET. `includeEditContext=true` adds
`geometryEditContext` (version 1, scope `geometry`). Use
`includeOriginal=true` to include exact stored creation geometry, or null if
unavailable. The flags accept one literal Boolean each. Any `includeOriginal`
value requires a true edit context flag. Opt-in requests reject
`contractVersion`. The ordinary response contains `aoi` and
`detailedGeometry` with its existing null and point ordering semantics.

PATCH accepts JSON with an uppercase 64-hex `expectedRevision` from the
shared Package stream. Specify at least one operation. An omitted field
retains its complete references.

| Field                       | Operations                                                                       |
| --------------------------- | -------------------------------------------------------------------------------- |
| `aoi`                       | `replace` with polygon `geometry`, `calculate`, `restoreOriginal`                |
| `detailedGeometry.points`   | `replace` with ordered point/multipoint `geometries`, `clear`, `restoreOriginal` |
| `detailedGeometry.curves`   | `replace` with polyline `geometry`, `clear`, `restoreOriginal`                   |
| `detailedGeometry.surfaces` | `replace` with polygon `geometry`, `clear`, `restoreOriginal`                    |

Supply explicit `mode` in each operation. Only `replace` carries a
coordinate payload. New input is linear WGS84 Esri JSON with finite XY values
and exactly `spatialReference: {"wkid":4326}`. The route accepts UTF-8 JSON
up to 8,000,000 bytes and depth 12, rejects unknown and duplicate keys,
and permits at most 150,000 positions and 10,000 parts plus point features.
Counts include ring closures and native pointset expansion. Known oversized
geometry remains readable. Sparse native writes must prove the edited subset
fits and any excess is retained by omission at a nonincreasing total.
Reference-only clear and restore can select larger proven reference sets.

The active GeneralSubmission policy applies equally to manual and ZIP
Packages. The read-only reasons in order are `discarded`,
`unsupportedCategory` and `originalUnavailable`. Original comes from a
proven creation append and its readable referenced rows. Comparison uses
stored structural values and preserves unknown comparisons. The context
reports `editRevision`, UTC `lastUpdatedUtc`, `originalAvailable`,
`readOnlyReason`, ordered `editableFields`, `modifiedFields` (null if
any comparison is unknown), four `fields` in route order, and
`currentComplexity`. Each field exposes its modes, replacement restriction,
comparison and compact current/original summaries. Exact stored coordinates
are returned in their native spatial references.

Explicit calculation uses the resulting details projected to the AOI class
reference. Only a collapsed axis may extend using the captured current AOI.
The final AOI must be a valid polygon. Native writes require local
geodatabase transactional staging and exact structure and readback
agreement. Geometry requiring unproven projection or provider precision
normalization can be ineligible or rejected.

| Status    | Geometry Editor response                                                              |
| --------- | ------------------------------------------------------------------------------------- |
| 200       | Captured read, acknowledged committed event, or verified no-op receipt.               |
| 400       | `invalidGeometryRequest`, `invalidGeometry`, or `geometryLimitExceeded`.              |
| 401 / 403 | Existing access policy and named actor for PATCH.                                     |
| 404       | Unknown canonical Package.                                                            |
| 409       | `staleRevision`, a Package read-only reason, or `geometryFieldReadOnly` with `field`. |
| 413 / 415 | Oversized request or unsupported media type.                                          |
| 500       | Generic `geometryPersistenceFailed` or `geometryOutcomeUnknown`.                      |

Use separate Details and geometry Saves. A stale or uncertain response
requires a fresh authoritative read and review before any further Save.
History `contractVersion=3` retains v2 semantics and adds compact before
and after geometry summaries to new PATCH-produced `geometryReplaced`
events. Existing History v1/v2 retain their response shape, including the
v1 upgrade error for description streams. Legacy PUT retains its prior
calculated replacement policy and can still overwrite later geometry.
See the [backend gap register](DC_API_BACKEND_GAPS.md#dc-package-editor-be-02---legacy-geometry-writes-and-nativeevent-store-boundary)
for write asymmetry, cross-store failure and coordinated deployment.
The accepted FE-02 delivery requested History `contractVersion=3`.
JOB-01-FE-01 upgrades the shared reader used by Assignment, Main Map and
Discard/Reopen recovery to v4. FE-01 subsequently upgrades the same readers
to v5. Details inputs continue to use version 2. A verified no-op keeps the revision and triggers
no mutation-related invalidation. An actual geometry receipt invalidates
History even when the changed group's before and after counts match.

## DC-CREATOR-EDITOR-03 - Detailed geometry input

The existing explicit `POST /v1/packages` accepts optional
`detailedGeometry`. When either draft layer is active, the Creator sends
any drawn Simplified AOI in top-level `esriJSON` and the required
`detailedGeometry.aoi` compatibility field. Optional `points`, `curves`
and `surfaces` carry Esri JSON strings containing a multipoint, a
polyline and a polygon respectively. The Creator omits empty groups and
omits the entire detailed member when the detailed draft is empty.
Rectangle, Polygon and Circle contribute to the surface group.

### Simplified AOI creation policy

For non-archive requests, `calculateSimplifiedAoiIfMissing` defaults to `false`.
A valid supplied top-level `esriJSON` polygon is persisted after projection and
dimension matching, even with details and even when the flag is true. If it is
omitted/null, calculation requires explicit `true`, valid nonempty detail groups
and valid nested `aoi` fallback. Blank or invalid supplied AOI is rejected. An explicit null flag is invalid. Supplied detail groups must always be valid and nonempty;
the existing nested `aoi` shape is retained, but is used as geometry only for
calculation. A persisted simplified polygon is mandatory; details are optional.
The calculated path keeps the previous projected extent union and collapsed-axis
fallback. Archive import, sample initialization and legacy geometry PUT retain
that calculated policy explicitly. No change to source URI, identity, authorization,
Workspace matching or geometry GET. See the API README for the validation matrix.
Windows and native acceptance of the combined candidate remain pending.

Source point members are submitted in creation order, including coincident
positions. The backend stores ordered point references or one multipoint,
depending on the target feature class. The direct geometry GET returns stored
AOI and details as Esri objects. Points are read in stored reference order.
The stored output is authoritative for the preview and membership. Verify
native round-trip tolerances and complete member order on the target.

## COMMENT-03 - Package discard decisions and reasons

| Route                             | Contract                                                                                                                                                                                                      |
| --------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `GET /v1/packages/{id}/comments`  | Returns saved discard reasons only. Each item includes operation `id`, actual `historyEventId`, `kind: discardReason`, text, actor and UTC time. Newest-first operation cursor, default 50, allowed 1–100.    |
| `PUT /v1/packages/{id}/discarded` | Accepts `{ operationId, discarded, reason }`. A new Discard requires a fresh, nonempty reason. Reopen accepts a null or omitted reason. Returns the committed operation receipt and current effective status. |
| `GET /v1/packages`                | Optional `assignmentStatus` (`assigned`, `notAssigned`, or `discarded`), applied before count and paging. The status intersects with category, geometry, `hasPipeline`, and `pipelineId`.                     |
| `GET /v1/packages/{id}/history`   | Adds `packageDiscarded` and `packageReopened` with operation UUIDs distinct from History event UUIDs. The discard reason appears on its single decision entry.                                                |

Trimmed reason text is required for every new Discard and is bounded to 4000
UTF-16 code units before trimming. Requests are limited to 32 KiB. Actor and
UTC come from the server. No standalone Package comment write route exists.
Invalid input or cursor returns 400, missing Package returns 404, and
incompatible state or UUID reuse returns 409. Matching retries acknowledge
their original event without reapplying it. Binding and Package decision UUIDs
are checked in both directions. Bind/restore for a discarded Package returns
409 until it is reopened.

The legacy `hasPipeline=false` still includes both Not assigned and Discarded.
The COMMENT-02 binding views and the event-authorized History profile endpoint
retain their existing scope.

## COMMENT-02 - Main Map binding-comment reads

`POST /v1/packages/binding-comments/availability` is an authorized read with
`Cache-Control: no-store`. Supply 1–200 distinct canonical Package–Pipeline
pairs and a body at most 512 KiB.

```json
{ "bindings": [{ "packageId": "package-1", "pipelineId": "enc" }] }
```

```json
{ "items": [{ "packageId": "package-1", "pipelineId": "enc", "hasBindingComments": false }] }
```

Each identifier has at most 200 UTF-16 code units with no outer whitespace,
control characters or `::`. Invalid identifiers, duplicate exact pairs and
invalid list sizes return 400. At six JSON bytes per code unit, 200 pairs
need at most 480,000 bytes for identifier characters and less than 8 KiB
more for compact JSON structure. The host applies the action's 512 KiB
request-size limit to the full body.

The response contains exactly one item per pair. `true` means the verified
binding has a retained comment. `false` confirms that an identifiable retained
binding exists without saved comments. `null` covers missing or unverifiable
Package/binding identity. The read checks the exact retained binding stream and
its event identities under the existing store lock. It uses no directory,
geometry or global event read.

`GET /v1/packages/{id}/binding-comments?pipelineId={pipelineId}` reads only
that binding before sorting, validating `before` and taking a page. The
response echoes `pipelineId` for scoped reads, including empty pages, so a
client can distinguish confirmed absence from an unscoped response. A missing
or unverifiable binding returns 404. An invalid filter or a cursor from another
binding returns 400. Omit the filter for existing Assignment readback across
all Package bindings.

Comment GET items use the actual committed stream event UUID as
`historyEventId` for `GET /v1/packages/{id}/history/{eventId}/profile`. The
comment `id`, `nextBefore` and POST acknowledgment retain their operation UUID
behavior. Profile identity still requires the existing Package/event check.

<a name="comment-01---workstream-binding-comments"></a>

## COMMENT-01 - Process binding comments

Both methods on `/v1/packages/{id}/binding-comments` use the canonical Package
ID and existing Windows SSO and `datacatalogue:access` policy. On IIS, prepend
the configured application base. Responses use `Cache-Control: no-store`.

| Method | Input                                                                      | Successful response                                               |
| ------ | -------------------------------------------------------------------------- | ----------------------------------------------------------------- |
| GET    | Optional `pageSize` (1–100, default 50) and `before` from the same Package | `200` with `{ packageId, items, nextBefore }`                     |
| POST   | JSON `{ pipelineId, operationId, text }`                                   | `200` with the committed comment, including on an identical retry |

Each comment exposes `id` (the operation UUID), `pipelineId`, `text`, `actor`
(the full recorded Windows account), and `occurredAtUtc` (server UTC timestamp).
POST accepts at most 4,000 UTF-16 code units of plain text before trimming.
Leading and trailing whitespace is trimmed and internal line breaks are stored.
The request limit is 32 KiB. Package and Pipeline identifiers are bounded to
200 characters and use the same canonical identities as the binding. POST
uses the authenticated principal and the server clock. Incoming actor and time
properties have no effect.

GET includes active and inactive bindings and sorts newest first by UTC and
then UUID descending. Pass each `nextBefore` as the next `before`. A null
value marks the end. An existing Package with no retained comments returns empty
`items`. Reload the first page to see newer writes that arrived while paging.
The read uses the binding history streams and performs no Workspace
intersection. The active-only Dispatcher binding reads keep their existing
semantics. The frontend reads the selected Package's pages as one cancellable
operation with its existing 30-second deadline, grouping them by Process.

A new append requires an existing active binding. A matching retry on the same
Package, Pipeline, UUID, normalized text and Windows account returns the
original record even after unbind. Account comparison is case-insensitive.
The invariant applies across bindings in the current event store. Reusing a
UUID for different content, actor or valid binding scope returns `409`. An
inactive binding or expected-version conflict also returns `409`. Missing
Package or binding returns `404`. Malformed IDs, text, or pagination return
`400`. Oversized bodies may return `413`. Existing authentication and
authorization produce `401`/`403`. There are no edit or delete operations.

The `V1.BindingCommentAdded` event is appended to the existing
`packageId::pipelineId` binding stream. Package History projects it as
`bindingCommentAdded` with the Process context and `commentText`.
History uses its own stored event GUID for paging and profile lookup.
Old events have no comment text. Comment persistence, history and retry
identities follow the in-memory event store's retention, including loss on
process restart. No atomic multi-binding Save is provided.

## DC-PACKAGE-TIMELINE-04 - Actor profile enrichment (2026-11-25)

`GET /v1/packages/{id}/history/{eventId}/profile` uses the canonical Package ID
and the GUID of a recognized history event. The existing `datacatalogue:access`
policy, Windows authentication, credential handling and configured API base
apply; on IIS the public path includes `/api` when configured as its application
base. The server verifies the event belongs to the selected Package and resolves
only its original recorded actor. There is no account search endpoint and no
client-supplied username parameter. The history and mutation contracts are unchanged.

A `200` response contains current AD attributes, not a historical profile:

```json
{
  "actor": "PROD\\B123456",
  "displayName": "Example user",
  "photoMediaType": "image/jpeg",
  "photoBase64": "..."
}
```

`actor` exactly matches the committed event's account. `displayName` is nullable
and limited to 256 characters; `photoMediaType` and `photoBase64` are both null
when no accepted thumbnail is available. Only JPEG/PNG with a recognized file
signature and at most 102,400 decoded bytes are returned. A name-only or
photo-only profile is valid. `204` means no profile is available (including
System, unknown/unqualified actor, lookup failure, timeout or capacity limit);
`404` means unknown Package or event, and existing `401`/`403` apply. The response
is non-cacheable by the browser (`Cache-Control: no-store`). No raw directory
errors, arbitrary image URLs, SID values or directory records are returned.

The API's Windows execution identity resolves the full qualified account to
a current SID and
searches the API's default directory naming context with integrated credentials,
signing/sealing, and no referral chasing. Different domains are not guessed.
This is a best-effort current display profile: AD rename/deletion/account reuse
can change or remove the enrichment, not the event's recorded actor. The
original account remains visible and the domain-qualified value remains in a
tooltip. Profile reads are separate from history paging and all writes.

The frontend normalizer checks exact actor identity, size and image signature,
then constructs a bounded `data:image/...;base64,...` source. Native image decode
failure or hosting CSP rejection leaves the neutral icon. A failed profile read
never marks history failed. No profile lookup occurs in mock mode or for System
and unknown/unqualified accounts. History Refresh retries enrichment (subject to
backend TTL). The API caches up to 256 entries by full account (case insensitive),
30 min for successful profiles / 2 min for missing or failed directory results.
At most four directory operations run concurrently; same-account readers share
one lookup. Reader cancellation or five-second timeout does not prematurely free
a slot for a synchronous directory call that has not finished.

---

## DC-PACKAGE-TIMELINE-03 - Windows actor attribution (2026-11-25)

The existing nullable `actor` response field is populated from the original
committed event. The request's authenticated `HttpContext.User.Identity.Name`
is captured on Package creation, geometry replacement, binding creation,
restoration and removal. Internal Package commands for detailed geometry and
severity also accept the captured actor. The server never accepts an actor from
an HTTP request body, query parameter or arbitrary identity header. The
existing Windows authentication and catalogue access policy are unchanged.

- `actor`: full account identity as supplied by the authenticated principal
  (e.g. `PROD\B123456`). The frontend shortens a domain-qualified account to
  its account name and preserves the original identity in a tooltip.
- `actor: "System"`: explicitly marked internal sample initialization, including
  automatic and seeded manual bindings. Request-triggered automatic bindings
  inherit the initiating request's actor.
- `actor: null`: legacy events, or internal operations without a known actor.
  UI: `Actor not recorded`. Do not backfill from the reading principal.

`PackageCreated`, `SeverityUpdated`, `DetailedGeometryAdded`, `GeometryReplaced`,
`Binded`, and `Unbound` retain their existing Eventuous type names and gain an
optional trailing `Actor` string (serialized as `actor`). No separate attribution
write, replay side effect or actor-dependent geometry fingerprint is introduced.
Existing retries must not change prior actors. At the TIMELINE-03 milestone
there was no directory lookup; TIMELINE-04 adds only a separate read resource.

---

## DC-PACKAGE-TIMELINE-02 - Individual Package history (2026-11-25)

Accepted by the user in `d453900ffe342354aaf52a628f0b085fd905d6e7`.
Deploy the matching API before enabling the live frontend. TIMELINE-03 adds
write-time actor attribution without changing the public response shape.
[COMMENT-01](#comment-01---process-binding-comments) extends this projection
with the committed binding comment event and optional `commentText`.

`GET /v1/packages/{id}/history?pageSize=50&before={eventId}` reads one canonical
Package ID (not Short ID, Job key or Workspace ID). Use the configured API base;
IIS may mount the application at `/api`. The existing `datacatalogue:access` policy
and credentials apply. `pageSize` defaults to 50 and must be between 1 and 100;
`before` is omitted on the first page. Pass `nextBefore` from the previous page
unchanged to request older events. `null` means no more events.

Illustrative wire shape (not actual Package data):

```json
{
  "packageId": "canonical-package-id",
  "items": [
    {
      "id": "00000000-0000-0000-0000-000000000001",
      "eventType": "pipelineAssigned",
      "occurredAtUtc": "2026-11-25T09:00:00+00:00",
      "actor": null,
      "pipelineId": "pipeline-id",
      "pipelineName": "ENC",
      "severity": null
    }
  ],
  "nextBefore": null
}
```

| Wire event type         | Existing stored event   | Context                                                                |
| ----------------------- | ----------------------- | ---------------------------------------------------------------------- |
| `packageCreated`        | `PackageCreated`        | None                                                                   |
| `severityUpdated`       | `SeverityUpdated`       | Exact decimal uint64 string, including the initial severity            |
| `metadataUpdated`       | `MetadataUpdated`       | Changed metadata fields and edit operation ID                          |
| `detailedGeometryAdded` | `DetailedGeometryAdded` | None                                                                   |
| `geometryReplaced`      | `GeometryReplaced`      | None                                                                   |
| `pipelineAssigned`      | `Binded`                | `pipelineId`, optional current `pipelineName`; also covers restoration |
| `pipelineUnassigned`    | `Unbound`               | `pipelineId`, optional current `pipelineName`                          |

Every entry has the stored event GUID and domain UTC timestamp. `actor` is the
recorded account (e.g. `PROD\B123456`), `System` for explicitly identified sample
initialization, or null for events without recorded attribution. See
[edit History](#history-and-rollout) for scoped before/after fields added by
DC-PACKAGE-EDITOR-BE-01. History omits source file URLs, raw event payloads,
Workspace identity, raw geometry and inferred progress in the original
projection. The v4 Job event adds explicit contextual Workspace evidence.
Pipeline names are current projection values; they can be absent. Process is
the frontend label for Pipeline, not a different wire entity.

The service takes a snapshot of relevant committed streams, including inactive
bindings, then orders by timestamp descending, stream revision descending and
GUID descending. Paging bounds the returned payload; the server currently sorts
all relevant events per request, not the entire catalogue. It is not a frozen
snapshot across multiple requests. Refresh starts at the newest events; cursors
are valid only for the current retained history. Unknown event types are not
projected. Unknown Package returns 404, invalid size/cursor returns 400, access
uses existing 401/403 behavior, and server failures remain errors. An empty
successful page is distinct from unavailable API or a failed read. Existing
created Packages normally include at least the creation and initial severity.

The active store is in-memory; no durability across restarts is promised.
This read is not an archive search. History will follow the planned durable event
store and its retention policy; its read implementation must be adapted when
that store is adopted. No separate history persistence is required. The original
timeline predates committed Compilation events. See the [v5 contract](#package-history-v5)
for the current projection. TIMELINE-03 changed the stored event payloads
additively and retained the original public write DTOs and timeline shape.

---

## Frontend terminology boundary (2026-12-14)

Process / Processes is a presentation-only name for the existing Pipeline
entity in DataCatalogue. This contract document deliberately retains the actual
Pipeline entity, `/v1/pipelines` routes, `pipelineId`, `hasPipeline`,
`pipelineBindings` and existing binding request/response fields. Workspace is
unchanged. No backend contract, permissions, identity, normalization or wire
schema is migrated by the label change. The older mock `Work stream`
prototype is not the live Pipeline contract. Backend diagnostics remain verbatim.

---

## OWNER-01 - Workspace responsibility

The lock route is `/v1/pipelines/{pipelineId}/workspaces/{workspaceId}/lock`
relative to the API base. Workspace IDs are the coverage GlobalIDs, and the
Workspace must belong to the requested Pipeline. The existing Windows SSO
and `datacatalogue:access` policy apply. Lock actions and the lock reads require
a `PROD\B<number>` principal under the catalogue's current domain convention.
The account is normalized to lowercase and persisted as a bare B-number.

| Method and suffix   | Behavior                                                                                            |
| ------------------- | --------------------------------------------------------------------------------------------------- |
| GET `/lock`         | Returns `{ pipelineId, workspaceId, owner, isOwnedByCurrentUser }`. No geometry, memberships or AD. |
| POST `/lock`        | Claims or takes over for the caller. An optional `expectedOwner` checks the current row.            |
| DELETE `/lock`      | Releases only the caller's lock. A confirmed unlocked row is an idempotent success.                 |
| GET `/lock/profile` | Returns optional directory enrichment for the stored owner or 204 when unavailable or unlocked.     |

An omitted body, or an object without `expectedOwner`, makes a claim
unconditional. Explicit `{"expectedOwner":null}` requires unlocked state.
A B-number value represents the observed owner. Invalid or duplicate input
returns 400. A matching current caller makes a claim an idempotent success even
if the old expectation differs. Otherwise, a stale expectation or a release
attempt by a different owner returns 409 and preserves the row. POST and DELETE
return the existing `PipelineResponse`; use GET to reconcile a lost response.
The previous POST URL without `/lock` is retired.

A successful current-lock read always includes `owner`. Explicit null confirms
unlocked. The profile uses the existing actor DTO, with `actor` equal to the
stored B-number. Callers must discard profiles that no longer match their
Workspace and owner snapshot. The directory lookup is optional, uses the
trusted domain and accepts no caller-supplied actor. Owner reads/writes work
independently of AD. The lock and profile use `Cache-Control: no-store`.
Malformed Workspace IDs return 400, invalid authentication/account identity
returns 401, denied access returns 403, and unknown or out-of-Pipeline
Workspaces return 404.

Existing Workspace-bearing REST and MCP reads use current coverage ownership.
They retain `owner` and nullable `lockedAtUtc`; claim time is always null.
The Workspace list filters current database values before paging. Overview
preserves geometry and Package membership when owner is unavailable, omitting
`workspace.owner` for the affected row. Other owner-bearing reads fail when
ownership cannot be verified. No expiry or lock enforcement is added.
OWNER-01-BE-01 is committed at `e30788b9b985611c65d365b12d9cc364b958dccc`
per the [tracker](PROJECT_TRACKER.md#owner-01-be-01---advisory-workspace-locks).

The OWNER-01-FE-01 implementation compares Pipeline IDs exactly and Workspace GUIDs
in the case-normalized hyphenated representation used by the catalogue.
The client requires explicit `owner` and boolean `isOwnedByCurrentUser`,
validates the bare lowercase B-number, and rejects null owner with a true
caller flag. Every frontend POST includes `expectedOwner`. DELETE sends no
actor or body. Mutation acknowledgements are validated for scoped identity,
and a separate GET supplies displayed ownership. Conflicts and uncertain
responses use readback without automatic write replay.

The profile request is limited to the scoped resource. The response actor must
match the observed B-number. History profile account validation is shared only
at the response decoding boundary and retains its separate request validation.

---

## DC-PERF-FE-01 — Frontend consumer of combined Workspace overview (2026-11-16)

The live **Main Map** now uses the DC-PERF-BE-02 endpoint described below.
The existing `createCatalogueClient` continues to apply the configured API base
and credentials exactly once. `createCatalogueService.workspaceOverview` normalizes
1-based Workspace pages (1–20 per page), Pipeline-scoped Workspace identity,
Esri JSON strings and nullable first-200 membership pages. The shared overview
read is reused by main-map geometry hydration and the initial scoped Jobs
membership read. DC-MAIN-MAP-PERF-01 also uses a fresh overview for each
post-startup live Jobs read that needs the API. Package Assignment uses its
existing APIs.

A `null` geometry or membership component is a failed component, not empty data.
The corresponding unchanged individual route is used as fallback; Package
membership counts above 200 require the unchanged paged membership route starting
at page two. Healthy complete first pages need no individual membership
requests. An invalid overview fails the current load. Manual Refresh bypasses
panel reuse and reads current Workspace identities and memberships. The endpoint
does not provide a cross-page or cross-Pipeline snapshot token. The frontend
keeps the backend authorization contract.

**Deployment prerequisite:** DC-PERF-BE-02 must be installed at the configured
API origin. A missing/unauthorized overview route is an explicit catalogue-load
error, not an automatic legacy fallback or a mock success. Browser/SSO acceptance
and measured end-to-end performance remain pending.

---

## DC-PERF-BE-02 — Bounded combined Workspace read (backend candidate, 2026-11-16)

A new opt-in v1 backend route is proposed/implemented in the current **uncommitted
backend candidate**: `GET /v1/pipelines/{pipelineId}/workspaces/overview?page=1&pageSize=20`.
It returns a Workspace page containing `{ workspace, esriJSON, packages }` per
Workspace. `packages` uses the existing membership page envelope with the first
200 results. Pagination applies to Workspaces (at most 20 per page), **not** to
Package matches across all Workspaces. Missing `esriJSON`/`packages` (`null`)
indicates a partial read failure requiring legacy per-Workspace fallback;
`packages.items=[]` with `totalCount=0` is authoritative empty membership.
Packages beyond the first 200 require follow-up calls to the existing
`GET /v1/pipelines/{pipelineId}/workspaces/{workspaceId}/packages?page=N&pageSize=200`.

This route preserves the existing `datacatalogue:access` authorization policy,
Pipeline scope and Esri JSON semantics. It is **not** a current production
frontend dependency or verified deployed contract until this candidate is
accepted. The API uses one existing STA ArcGIS dispatcher, one Workspace
coverage scope and one Package AOI scope per bounded page. The old per-Workspace
read endpoints remain available. See the backend validation document
`src/DataCatalogueAPI/docs/DC_PERF_BE_02_VALIDATION.md`.

---

## DC-BE-FE-02 — Consuming verified Pipeline geometry filters

The already verified backend `GET /v1/packages/geometry` route accepts
`hasPipeline=true` combined with an exact active `pipelineId`. Main Map now
uses these together for each page, with `includeDetails=false` and 1-based
transport pages normalized at the client boundary. The response excludes
unassigned Packages; Package rows without intersecting Workspaces may still
have valid direct Pipeline bindings and generalized AOIs. Workspace selection
in the Main Map Packages list is a client-side filter over contextual Jobs,
**not** a query argument to this geometry endpoint. No new backend route or
mutable contract is introduced by this correction.

---

## DC-BE-FE-01 — Verified backend read-contract extensions (2026-11-12)

Backend commit `313ea65a4fc07276da587a3f0acb038b72190e66` adds `hasPipeline: boolean` and `pipelineBindings: [{id,pipelineId}]` to the existing Package list/detail response. They represent **active direct Package–Pipeline bindings**, not derived Workspace membership or Job completion. The frontend now maps them to `status` and `pipelineIds` without per-row binding GETs. Missing contract fields remain unknown rather than being treated as an empty binding set. Selection/Save continues to use the existing binding readback and reconciliation.

The same commit adds `GET /v1/packages/geometry` with 1-based page, `pageSize` 1–200, `includeDetails=false` (default), optional category/spatial/assignment filters, and `{ items: [{packageId,shortId,aoi,detailedGeometry}], page, pageSize, totalCount }`. Stored `aoi` is Esri polygon JSON with an explicit spatial reference. The frontend fetches only the `aoi` overview, with bounded pages and rendering. The resource path is relative to the configured API base, which may be `/api` at a given IIS host; it must not be prefixed twice.

The geometry page is not a membership/Jobs read. Historical assertions below that the backend lacks these two read contracts describe earlier snapshots, not the reviewed backend commit. Deployment, authorization and live geometry performance remain unverified. See [DC_BE_FE_01_VALIDATION.md](DC_BE_FE_01_VALIDATION.md).

---

## DC-DEPLOY-01 — Public vs application-relative API paths (2026-11-11)

The endpoint URLs in this document use the **IIS `/api` subapplication example**.
When the API is hosted under that IIS Application, the public path is
`/api/v1/packages` while the controller route is application-relative
`/v1/packages`. The frontend uses `VITE_CATALOGUE_API_BASE_URL=/api` with the
resource path `/v1/packages` so the public prefix is applied exactly once.

If an environment exposes the API at the same-origin website root, its public
path is instead `/v1/packages`, and the frontend base should be unset. Direct
Kestrel serves `/v1/...` at the configured origin. OpenAPI is under `/openapi/`
at the application root, with the hosting path added only where applicable.
The 2026-11-11 test-server report says the frontend worked without an explicit
`/api` base; the actual public route and effective build variables remain to be
verified from browser Network traffic. The endpoint table below describes the
`/api` case and does not mandate that topology for every deployment.

No request/response shape, API version, permission or persistence contract changes.
See [DC_DEPLOY_01_VALIDATION.md](DC_DEPLOY_01_VALIDATION.md).

---

## DC-UX-01 v5 — Package summaries use existing selected reads (2026-11-06)

V4 per-page `GET /api/v1/dispatcher/bindings?packageId=...` fan-out was removed
because browser testing showed unacceptable list load performance. The frontend
now reads bindings only when the user selects a Package or invokes an existing
Save/reconciliation workflow, and retains the last verified Pipeline names and
assignment status for inspected Packages within the current page session.
Uninspected Packages cannot show authoritative Pipeline names from the v1 list
response without an additional verified contract. No new backend API is assumed.
A future batch/page summary endpoint could support population of every row if
needed, but it is not used by this candidate.

The v4 section below is historical and superseded for this frontend candidate.

---

## DC-UX-01 v4 — Read-only binding summary fan-out (2026-11-06)

The v1 Package listing still has no bundled assignment status or Pipeline-name
summary. The frontend now supports visible-page hydration using the already
verified `GET /api/v1/dispatcher/bindings?packageId=...` plus Pipeline catalogue
names. It caps concurrent detail reads at four and aborts superseded batches.
This is client-side request orchestration, not a backend bulk endpoint. The
Package list remains paged and user search is limited to the loaded page; neither
full catalogue search nor historical completion pagination has been added.

A future backend batch/page summary route (PAGE-01 follow-up) should return
Package identity, authoritative assignment flag and saved Pipeline names with
consistent snapshot/paging semantics, avoiding per-page N+1 intersection reads.
Workspace-overrides (OVERRIDE-01) and binding comments (COMMENT-01) still lack
verified persistence contracts; the UI must not send invented writes.

---

## DC-UX-01 v3 — Binding comment and Workspace draft UI (2026-11-06)

This historical draft-only behavior was superseded for comments by [COMMENT-01](#comment-01---process-binding-comments).

The frontend now exposes Pipeline comment drafts and always-visible nested
Workspace selection previews, but the **v1 executable backend remains unchanged**.
`OVERRIDE-01`: provide explicit effective Workspace override read/write semantics
(scoped to Package, Pipeline, Workspace) preserving automatic overlap. The UI
must later reconcile saved and draft selections against that authoritative state.
`COMMENT-01`: define a binding-scoped comment read/write contract, identity,
permissions, author/time and history semantics before enabling live comment Save.
Until then, the frontend blocks saving a draft with comments and never calls an
undocumented route. Existing Package listing supplies no per-row Pipeline name
summary; binding details can be shown for the selected Package after an
existing authoritative read, not assumed for the whole page.

---

## DC-UX-01 v2 — Workspace override contract still missing (2026-11-06)

The current `GET /api/v1/workspaces` supports `pipelineId` and paging, so the
frontend can show all selectable Workspaces within a Pipeline and pre-check the
saved auto-intersection memberships returned by `GET /api/v1/dispatcher/bindings`.
Those are **verified reads**, not a manual assignment API. Neither the current
`POST /api/v1/dispatcher/bindings` (Package + Pipeline) nor a Workspace ownership
lock operation may be used to persist manual Package–Workspace includes/excludes.

The new editor is explicitly preview-only. Pending manual changes block Pipeline
Save and remain in the draft until reset/discard; the authoritative binding
response, assignment map and Jobs retain only backend-calculated membership.
A backend implementation must supply per-Package/Pipeline override read/write
(including version/preconditions), effective membership consistently for both
bindings and Workspace Package paging, and server-authoritative reconciliation.
Do not describe preview checkbox changes as committed state. See `OVERRIDE-01`
in `DC_API_BACKEND_GAPS.md`.

---

## DC-UX-01 — Verified filtering capabilities and deferred history (2026-11-06)

The pinned backend `PackageController.GetPackages` (`GET /api/v1/packages`)
accepts `category`, `geometry`, `hasPipeline`, `pipelineId`, `page` and
`pageSize`. It does **not** accept free-text terms, a saved workflow status,
completion dates, or historical-status filters. Source: local `main` commit
`2d596754d43d00352fe0adfac9b0f8420fb817c8` (read-only backend export).

The frontend Package assignment selector provides **Search this page** over
only the received names, short IDs and titles. This is a page-local view
filter, not an API query, deep-description search or a claim that a Package is
absent from the full catalogue. Category and binding-status queries retain
existing server-side filtering and pagination.

The main-map `Done` and `No update` actions update the existing temporary
context-scoped mock status adapter and return to internal open state when
pressed again. The UI name **Packages** does not change the underlying Job
identity `(packageId, pipelineId, workspaceId)` or create a persisted Package
status. Historical discovery requires agreement with the backend owner on
status ownership, terminal timestamps, reversible transitions, filtering,
stable ordering, pagination and authorization across old and current records.
No routes or request/response properties have been fabricated.

---

## DC-API-06 — Verified read-only Package geometry (2026-11-05)

Backend source snapshot: `8960c5f815d4a4bb3a1af6733406250d024b2334`.
The verified v1 `PackageController.GetGeometry` route is
`GET /api/v1/packages/{id}/geometry`, authorized by `datacatalogue:access`.
Its `PackageGeometryResponse` is `{ aoi, detailedGeometry }`, **not**
`{ simplified, detailed }`. `aoi` is the stored rectangular/generalized AOI
as an Esri polygon JSON object (or `null`), not a Feature Service reference.
`detailedGeometry` is `null` when no detail is stored; when present it has
`points` (an array of Esri point/multipoint objects), `curves` (Esri polyline or
`null`), and `surfaces` (Esri polygon or `null`). A detail object with empty
`points` and null remaining groups is valid. Each geometry carries its own
spatial reference; curves may use Esri `curvePaths`/`curveRings`. The response
does not include a Package ID, version, paging, or a geometry ETag.

Rechecked at `af4cb616846d4dfc12200e736a375e5aa8b27f35` for
DC-DETAILED-POINT-LABELS-01: `PackageDetailedGeometryResponse.Points` is in
stored reference order. The Notice importer enumerates source parts and their
features, appending Point and MultiPoint members to one ordered point list.
Current Point-class storage inserts one row per member and retains the ordered
`PointRefs` through events and replay; geometry reads resolve those references
rather than sorting by ObjectID or position. A multipoint is returned as its
Esri `points` array. The frontend preserves both array orders. This does not
expose Notice part boundaries, external coordinate-list numbering or a guarantee
for data imported outside this path. Native storage and real source-list
comparison require local acceptance; no backend contract change is introduced.

The route declares 200, 400, 401/403, 404 and 500. Missing referenced rows
return a server error instead of fabricated partial coordinates. The
frontend validates the envelope/groups and spatial references, bounds the
read and display payload, projects into the current MapView, and treats
`detailedGeometry: null` as a legitimate AOI-only case. A failed live read
never substitutes Workspace polygons or mock geometry. `PUT /geometry`
remains separate and is not called by the frontend renderer.

Scope: Selected Package geometry on the assignment map; selected Job's
Package geometry on the Jobs map. This is **not** a request to fetch every
Package's geometry at startup. Full integration is still subject to local
runtime/SSO, geometry/projection and browser checks; .NET tests were not run
in the offline frontend candidate environment.

The earlier DC-API-04 section below describes the **older backend baseline**
before the read route was introduced, not the current API.

---

## DC-API-04 v3 — manual membership requirement versus implemented API (2026-10-29)

The confirmed product direction allows users to override Workspace membership for a
Package/Pipeline assignment, including manually adding Workspaces with no AOI intersection.
**This is not supported by the current verified v1 binding contract:** `BindRequest`
contains only `PackageId` and `PipelineId`; the backend computes `BindingResponse.Workspaces`
from current geographic intersection, and Workspace package listing also uses the spatial
query. A persistent override needs backend-owned read and write semantics and must affect
both binding responses and Workspace package listing (Jobs). See
`DC_API_BACKEND_GAPS.md` (`OVERRIDE-01`). No routes or response fields are assumed.

Current Package geometry references do not expose generalized AOI coordinates or detailed
Feature geometry to the browser (`GEO-01`, `GEO-04`). The frontend uses only verified
Workspace Esri JSON geometry and does not require a published Feature Service.

## DC-API-04 verified geometry reads (2026-10-29)

Baseline `829bb6ee9ff9b6925431d5f040f9a1b55eba297d`. Backend source was read only.
These findings supersede the earlier deferred-overlay and Feature Service prerequisites.

- `PipelineController.GetWorkspace`, `WorkspaceDetailResponse` (declared in
  `Models/Responses/WorkspaceResponse.cs`) and `WorkspaceService.GetWorkspaceAsync` confirm
  `GET /api/v1/pipelines/{id}/workspaces/{workspace}` returns `{ workspace, esriJSON }`.
  `esriJSON` is a string containing the actual stored polygon, not GeoJSON or a FeatureSet.
- `DispatchRepository.Workspaces.cs` projects on write into the surface feature class SR,
  then reads its stored polygon; `ToJson()` retains that SR. No fixed EPSG code can be inferred
  from the WGS84 test fixtures. The frontend explicitly projects to the current MapView SR.
- The detail response has Workspace identity, but no independent Pipeline field. The frontend
  validates the Workspace ID, carries Pipeline context from the encoded request route, checks
  any catalogue/binding geometry reference against detail, and never claims independent
  verification of a Pipeline field absent from the DTO.
- The route uses existing access authorization. Source declares 400 for invalid inputs,
  404 for missing Pipeline/Workspace, plus ordinary auth/server/network failures. Those remain
  map-scoped errors with no fallback or changes to credentials, CORS or binding operations.
- Workspace create validation accepts `rings` or `curveRings`, a known SR and a nonempty
  simple polygon; input size is capped at 1,000,000 characters. The browser adapter supports
  straight rings up to 2,000,000 characters / 100,000 vertices per polygon. It explicitly
  rejects curves rather than pretending they are straight. SDK projection/topology failures
  are scoped per Workspace. XY is retained; optional Z/M (including null) is not used as elevation.
- `PackageController` exposes GET list/detail and **PUT**, not GET, `{id}/geometry`.
  `PackageResponse.geometryRef` and `detailedGeometry` identify stored features; they do not
  contain coordinates. `GeometryReferenceResponse` explicitly documents geodatabase storage.
  A geometry query parameter filters Packages but does not return AOI coordinates. No executable
  public Package AOI read was found in the bundled executable v1 controller routes. V2 is not used.

No backend contract was added. Package/Job AOI retrieval needs and required tests are recorded
as a proposal in [GEO-01](DC_API_BACKEND_GAPS.md). A published Feature Service is not required.
SDK references: [Polygon](https://developers.arcgis.com/javascript/latest/references/core/geometry/Polygon/),
[projectOperator](https://developers.arcgis.com/javascript/latest/api-reference/esri-geometry-operators-projectOperator.html),
[simplifyOperator](https://developers.arcgis.com/javascript/latest/api-reference/esri-geometry-operators-simplifyOperator.html).
The renderer uses `isSimple` to reject unsupported topology, not to repair returned geography.

## DC-API source-verified v1 contract (2026-10-28)

Baseline `08d9281fe35b06012bda430c94767ef69a439d3e`. This section supersedes earlier
"unverified routes" and Feature assignment assumptions below. Runtime availability is still
unverified. Backend projects were inspected, not changed.

| Operation                                                    | Contract used by the candidate                                                                                                                                                                   |
| ------------------------------------------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| GET `/api/v1/packages`                                       | Paged `items/page/pageSize/totalCount`; one-based page, size 1–200; Category and hasPipeline filters in assignment UI. Adapter also supports pipelineId. No name search or global Severity sort. |
| GET `/api/v1/packages/{id}`                                  | Package ID, metaData.shortId, category, descriptions/charts, nullable dates/Severity, generalized geometryRef and distinct detailedGeometry.                                                     |
| GET `/api/v1/pipelines`                                      | Complete catalogue in a page envelope; controller does not implement requested paging. Incomplete response is rejected.                                                                          |
| GET `/api/v1/dispatcher/categories`                          | Complete Category catalogue in a page envelope; used for the live Category filter.                                                                                                               |
| GET `/api/v1/workspaces`                                     | Paged Pipeline-context Workspace records; adapter supports pipelineId/owner/unassigned. UI reads the full catalogue with no implicit owner selection.                                            |
| GET `/api/v1/pipelines/{id}/workspaces/{workspace}/packages` | Paged `{ packageId, shortId }` from binding plus generalized AOI overlap; Package details are hydrated separately.                                                                               |
| GET `/api/v1/pipelines/{id}/workspaces/{workspace}`          | Workspace plus Esri JSON string; service method used for the live Workspace overlays on both maps.                                                                                               |
| GET `/api/v1/dispatcher/bindings?packageId=...`              | Active bindings with exact binding ID, Package ID, Pipeline ID and derived Workspace array.                                                                                                      |
| POST `/api/v1/dispatcher/bindings`                           | `{ packageId, pipelineId }`; independent result, normally 201; conflicts reported.                                                                                                               |
| DELETE `/api/v1/dispatcher/bindings/{id}`                    | Uses returned opaque binding ID; 204 supported; no Package/Workspace deletion.                                                                                                                   |

Evidence: PackageController, PipelineController, WorkspaceController, DispatcherController;
PackageResponse/PipelineResponse/WorkspaceResponse/PagedResponse; PackageRepository;
WorkspaceService/WorkspaceQueryService/PipelineAssignmentService; Package and WorkspaceAndRouting
integration tests; bundled v1 OpenAPI. V2 ProductsController is excluded from compilation.

Package is the assignment unit; Workspace membership is derived and read-only. Job status is
not a backend field. Existing labels are isolated mock state keyed by the contextual tuple.
Ownership does not imply progress. Comments, deadlines and generated follow-ups have no live
contract. Temporary in-memory backend persistence is accepted only for integration testing.

Severity is `ulong?` in source. MVC configuration adds only enum conversion; no uint64 string
converter is configured. The client reads raw response text, preserves unsafe integer tokens
as strings and then validates exact uint64 values. Decimal strings are accepted too. Already-
rounded unsafe Number values fail, as do unsupported unsafe exponent/decimal representations.
Zero is highest priority; the maximum is Not prioritized. Null is Unspecified. Live wire
verification and numeric priority bands remain separate gaps; confirmed meanings are settled.

The existing transport wraps errors through the shared service/result boundary. No retries
are performed for writes. A network failure may have committed; authoritative reads precede
retry. No transaction, ETag guarantee, mock fallback or backend durability is claimed.

For actual origins/auth/CORS, geometry joins, status persistence, comments and scalability,
see the [current gap register](DC_API_BACKEND_GAPS.md).

## Historical and preserved demo contract notes

This document tracks backend assumptions, draft contracts, open questions and integration decisions for DataCatalogue.

Backend development is owned by the colleague. This scoped frontend baseline does not verify API readiness or contracts. Do not treat any draft below as final until it has been checked against the supplied backend contract.

Earlier phase notes preserve the previous Jobs/AOI assumptions and are historical. References in those notes to an unavailable or future backend do not establish its current implementation status. The role split below and section 13 record the accepted DataCatalogue direction.

## 1. Current backend status

Status: Integration contracts unverified; no API implementation changes in this candidate.

The exported repository inventory includes `src/DataCatalogueAPI`, but API implementation bodies are not part of this frontend contract review.

Expected ownership from scoping:

| Data or responsibility                    | Expected owner | Verification state                                                      |
| ----------------------------------------- | -------------- | ----------------------------------------------------------------------- |
| Incoming packages and individual Features | Package API    | Role agreed; routes and responses unverified.                           |
| Work streams and work areas               | Workspace API  | Frontend term changed; external contract name/routes remain unverified. |
| Assignments and comments                  | Undecided      | Ownership, retention and mutation semantics need confirmation.          |
| Production ArcGIS service-account access  | Backend        | Required future boundary; not implemented here.                         |
| Microsoft AD identity and permissions     | Backend        | No application login page; identity/authorization contract unverified.  |

Existing Jobs remain on the mock adapter and existing AOIs remain on the configured FeatureLayer. Their final identifiers and relation contracts remain provisional.

The first new assignment-page prototype instead requires mock Feature/Work stream application data plus live map context accessed directly in the browser. This test exception must be isolated and replaced by server-mediated access for production. No new map-source settings or authentication are implemented by the rename itself.

## 2. Frontend integration principles

The frontend must not be tightly coupled to the future backend contract.

Rules:

- UI must use service functions, not raw backend or mock calls.
- Incoming data must be normalized before it reaches UI components.
- Mock backend behavior must stay isolated behind services.
- Backend-specific field names must not leak into UI components.
- The app must not commit private endpoints, tokens or credentials.

## 2.1 Phase 11 readiness review

Status: Reviewed after Phase 10

Current findings:

- `.env.example` contains placeholder URLs only.
- Runtime config only reads safe browser-exposed `VITE_` values.
- No private backend endpoint, token, credential or portal-specific secret is committed.
- Jobs are accessed through `features/jobs/services/jobService.js`.
- Mock Jobs remain isolated under `features/jobs/mock`.
- AOI Feature Service assumptions are centralized in `features/aoi/config/aoiFieldConfig.js`.
- AOI FeatureLayer readiness validation is isolated in `features/aoi/services/aoiService.js`.
- AOI map display is still owned by the ArcGIS FeatureLayer.
- AOI/Job relation source values already allow `mock`, `frontendGeometry` and `backend`.

Decision:

Do not add a backend API base URL or backend auth config until the backend exists. Keep browser-exposed runtime config limited to values that are safe to expose.

## 2.2 Phase 18 Job service adapter preparation

Status: Done

Current decision:

Job service now has an explicit adapter boundary.

Current behavior:

- Mock remains the default Job data source.
- `features/jobs/services/jobService.js` exposes the current service-facing methods.
- `features/jobs/services/mockJobServiceAdapter.js` adapts the existing mock backend.
- `features/jobs/services/unavailableHttpJobServiceAdapter.js` exists only as a future seam.
- No backend API base URL is introduced.
- No endpoint path is introduced.
- No authentication behavior is introduced.
- No final backend response contract is introduced.

Adapter expectation:

```txt
loadJobs()
  -> { jobs }

updateJobStatus(jobId, status)
  -> { job, createdJobs }
```

The adapter expectation mirrors the existing frontend service need and mock behavior. It should not be treated as a final backend contract until a real backend exists.

Backend implication:

Future backend work can implement an HTTP adapter behind the existing Job service without changing Jobs UI or map/list coordination first.

## 2.3 Current mock backend behavior

Status: Done for current mock/frontend phase

The mock backend exists to exercise frontend UX and service boundaries before the real backend exists.

Current behavior:

- Jobs are loaded through `features/jobs/services/jobService.js`.
- Mock implementation lives under `features/jobs/mock`.
- UI components must not import mock backend modules directly.
- Mock Jobs are normalized into the stable frontend Job model.
- Mock Jobs include point and polygon geometry.
- Mock Jobs include `relatedAoiIds` for relation testing.
- Mock load operations simulate latency.
- Mock load operations can fail.
- Mock status mutations simulate latency.
- Mock status mutations can fail.
- Completing a Job can create a generated Job.
- Generated Jobs are stored in the mock backend immediately.
- Generated Jobs are returned from the mutation result as `createdJobs`.
- Generated Jobs are not inserted into the current visible Jobs store immediately.
- Generated Jobs become visible after refresh or panel reopen.

Default mock configuration:

```txt
latencyMinMs: 250
latencyMaxMs: 1000
loadFailureRate: 0.05
mutationFailureRate: 0.15
cyclicJobCreationRate: 0.85
```

Generated Job behavior:

```txt
Job marked Done
  -> mock backend updates the completed Job
  -> mock backend may create a generated Job
  -> generated Job is stored in mock backend
  -> mutation result returns updated Job and createdJobs
  -> Jobs store updates the completed Job only
  -> created Job becomes visible after refresh or panel reopen
```

Current frontend mutation-to-map sync behavior:

```txt
Visible Job status updated
  -> Jobs store updates the visible Job snapshot
  -> app composition detects a successful jobStatusUpdated change
  -> map Job layers are refreshed from the shared Jobs store snapshot
  -> AOI renderer summaries are rebuilt from the same visible Jobs snapshot
  -> active map scope/highlight state is reapplied best-effort
```

Generated Job behavior remains intentionally different:

```txt
Generated mock Job created
  -> generated Job is stored in mock backend
  -> generated Job is returned for notice/future compatibility
  -> generated Job is not inserted into the visible Jobs store
  -> generated Job is not rendered on the map until refresh or panel reopen
```

Backend implication:

The future backend may choose whether status mutation responses can include newly created follow-up Jobs. The current frontend supports a `createdJobs` mutation result shape for notices and future compatibility, but treats returned generated Jobs as queued work for the current visible session. New Jobs should not appear in the current visible map/list snapshot until the frontend receives them through the normal load/refresh path, unless that product decision changes later.

## 2.4 Phase 23 hardened baseline review

Status: Reviewed

Current decision:

No backend contract changes are introduced by the hardened baseline review.

Current blockers remain unchanged:

- Job HTTP adapter implementation is blocked until a real endpoint shape, authentication behavior and guaranteed Job fields are known.
- Final AOI integration work is blocked until real AOI Feature Service fields, auth requirements, geometry type, spatial reference, service size and relation identifier ownership are confirmed.
- AOI details, canonical queried AOI state, selected-Job permanent AOI filtering and AOI clustering remain deferred until those inputs exist.

Backend implication:

The next safe frontend work should avoid adding endpoint paths, auth assumptions or final AOI relation assumptions.

## 2.5 Phase 25 UI polish review

Status: Reviewed

Current decision:

No backend contract changes are introduced by the Job popup, Jobs panel or panel layout polish.

Current behavior remains unchanged:

- Job data still flows through the Job service adapter boundary.
- AOIs still flow through the configured ArcGIS FeatureLayer.
- AOI/Job relations remain service/domain-derived and source-flexible.
- No Job endpoint paths, auth behavior, response shapes or AOI relation ownership assumptions are introduced.

Backend implication:

The next safe frontend work should continue to avoid endpoint paths, auth assumptions and final AOI relation assumptions unless real backend/AOI inputs are available.

## 2.6 Phase 26 Filters popover polish review

Status: Reviewed

Current decision:

No backend contract changes are introduced by the Filters popover layout, scrolling or close/focus polish.

Current behavior remains unchanged:

- Job filters still use the existing frontend Job filter state.
- AOI overview filters still use the existing map presentation state and relation-service snapshots.
- Job point clustering settings still use the existing map clustering state.
- No Job endpoint paths, auth behavior, response shapes or AOI relation ownership assumptions are introduced.

Backend implication:

Future backend/AOI work remains blocked by the same real endpoint, auth, field and relation-ownership inputs as before Phase 26.

## 2.7 Phase 27 map/list state transition polish review

Status: Reviewed

Current decision:

No backend contract changes are introduced by the map/list state transition polish.

Current behavior remains unchanged:

- Job data still flows through the Job service adapter boundary.
- AOIs still flow through the configured ArcGIS FeatureLayer.
- AOI/Job relations remain service/domain-derived and source-flexible.
- Map/list transition cleanup is frontend orchestration only.
- No Job endpoint paths, auth behavior, response shapes or AOI relation ownership assumptions are introduced.

Backend implication:

Future backend/AOI work remains blocked by the same real endpoint, auth, field and relation-ownership inputs as before Phase 27.

## 2.8 Phase 28 baseline readiness gate

Status: Reviewed

Current decision:

No backend contract changes are introduced by the Phase 28 baseline review.

The current frontend baseline should pause backend-dependent implementation until real backend inputs are available.

Backend work remains blocked by:

- real Job endpoint shape
- authentication behavior
- guaranteed Job fields
- status mutation request/response shape
- error and conflict response behavior
- whether status mutations can return created follow-up Jobs

AOI-related backend/service work remains blocked by:

- final AOI Feature Service fields
- AOI authentication requirements
- AOI geometry type and spatial reference
- AOI service size and density
- stable AOI identifier ownership
- whether AOI/Job relations are returned by backend or calculated elsewhere

Current behavior remains unchanged:

- mock remains the default Job adapter
- the HTTP adapter remains an unavailable future seam
- AOIs still flow through the configured ArcGIS FeatureLayer
- AOI/Job relations remain service/domain-derived and source-flexible
- no Job endpoint paths, auth behavior, response shapes or AOI relation ownership assumptions are introduced

Backend implication:

The next backend/AOI implementation package should start only after the missing real backend or AOI inputs are available.

## 2.8 Phase 29 backend/AOI input checklist review

Status: Reviewed

Current decision:

No backend contract changes are introduced by the backend/AOI input checklist.

Current behavior remains unchanged:

- Job data still flows through the mock Job service adapter by default.
- The future HTTP adapter remains an unavailable seam.
- AOIs still flow through the configured ArcGIS FeatureLayer.
- AOI/Job relations remain service/domain-derived and source-flexible.
- No Job endpoint paths, auth behavior, response shapes or AOI relation ownership assumptions are introduced.

Backend implication:

The checklist defines what must be confirmed before backend/AOI-dependent implementation can continue. It is not a final contract.

## 3. Expected backend responsibilities

Likely future backend responsibilities:

- return Jobs
- update Job status
- return or calculate AOI/Job relations
- manage automatic priority changes over time
- return user-safe errors
- possibly return operation conflict responses
- possibly support refresh or operation status endpoints later

## 4. Draft frontend Job model

The frontend should normalize backend or mock Job data into this shape:

```js
{
  id: "job-001",
  title: "Review affected AOIs",
  summary: "Short user-facing description of the work.",
  createdAt: "2026-06-15T10:00:00.000Z",
  deadline: "2026-06-30T00:00:00.000Z",
  priority: "medium",
  status: "todo",
  geometry: {
    type: "polygon",
    rings: [],
    spatialReference: {
      wkid: 4326
    }
  },
  relatedAoiIds: ["aoi-001", "aoi-002"]
}
```

Mock Jobs may use either point or polygon geometry. Geometry should be within Denmark or the surrounding Danish waters.

Initial geometry types:

```txt
point
polygon
```

Internal status values:

```txt
todo
inProgress
done
```

User-facing status labels:

```txt
To do
In Progress
Done
```

Internal priority values:

```txt
low
medium
high
```

User-facing priority labels:

```txt
Low
Medium
High
```

### Current frontend Job geometry map implementation

Status: Done for current mock/frontend phase

The frontend displays mock Job geometry on the map through read-only client-side FeatureLayers.

Current behavior:

- point Job geometry is displayed in a dedicated point layer
- polygon Job geometry is displayed in a dedicated polygon layer
- Job map attributes are derived from the normalized frontend Job model
- Job layer data is loaded through `jobs/services`
- Job geometry popup shows basic Job metadata
- Job popup action can open Job details in the Jobs panel
- selecting a Job can highlight the selected Job geometry and related AOIs
- Job point clustering is implemented for geographic overview
- Job cluster picker can open the normal Job feature popup for a cluster member Job

Current limitations:

- editing Job geometry is not supported
- Job polygon clustering is not supported
- final backend geometry ownership is not confirmed
- map Job layers are refreshed from the shared startup/manual-refresh Jobs snapshot and from successful visible Job status mutations
- generated mock Jobs are intentionally not inserted into map Job layers until they become part of the visible Jobs store after refresh or panel reopen

Backend assumptions remain unchanged:

- backend may later provide Jobs and Job geometry directly
- backend may later own authoritative Job/AOI relation calculation
- frontend should continue normalizing incoming Job geometry before UI or map use

Decision:

Keep AOI FeatureLayer ownership for map display until the real AOI Feature Service is confirmed. The AOI service should provide validation and normalization helpers, but should not eagerly query all AOIs into frontend state without a concrete UI/backend requirement.

## 5. Draft frontend AOI model

The frontend should normalize AOI data into a stable model before UI use.

```js
{
  id: "aoi-001",
  name: "Area of Interest 001",
  geometry: null,
  attributes: {},
  jobSummary: {
    total: 2,
    active: 1,
    highPriority: 1
  }
}
```

The actual source fields from the AOI Feature Service are not known yet.

### Current AOI Feature Service integration status

Status: In progress

The frontend has an AOI Feature Service configuration skeleton based on `VITE_AOI_FEATURE_SERVICE_URL`.

No private endpoint, token or credential is committed.

Current frontend implementation:

- resolves AOI source configuration from runtime config
- can create an ArcGIS `FeatureLayer` from the configured AOI Feature Service URL
- centralizes current test-service field names in `features/aoi/config/aoiFieldConfig.js`
- exposes an AOI service facade with a stable API result shape
- validates AOI FeatureLayer readiness after the layer loads
- validates required and recommended provisional AOI fields
- checks AOI feature count best-effort
- shows map warnings for missing config, field mismatch and empty AOI sources
- shows a user-facing notice when the AOI layer cannot be loaded
- filters AOI popup field rows to fields available in the loaded Feature Service
- includes AOI normalization helpers for current test-service field names and legacy/provisional fallbacks
- configures an AOI popup template using available test-service metadata

Current limitations:

- real AOI querying into AOI state is not implemented in the AOI service yet
- AOI FeatureLayer remains the owner of map AOI display
- AOI clustering is deferred until real geometry characteristics are known
- current field mapping is based on a temporary test Feature Service and must not be treated as the final backend contract
- normalized canonical AOI state is intentionally deferred until real AOI field, auth, geometry and service-size requirements are confirmed

Current required provisional AOI fields:

```txt
GlobalID
PRODUCTNAME
```

Current recommended provisional AOI fields:

```txt
OBJECTID
PRODUCTID
SERIES
EDITION
ISSUEDATE
```

Decision:

Use `GlobalID` as the provisional frontend AOI identifier for the test Feature Service. Use `PRODUCTNAME` as the provisional display name. Use `OBJECTID` for ArcGIS/service mechanics only. Do not treat this as the final backend contract until the real AOI Feature Service is created.

Keep AOI FeatureLayer ownership for map display until the real AOI Feature Service is confirmed. The AOI service should provide validation and normalization helpers, but should not eagerly query all AOIs into frontend state without a concrete UI/backend requirement.

### Phase 19 AOI service readiness review

Status: Reviewed

Current decision:

AOI FeatureLayer ownership remains the right current approach.

Current behavior to preserve:

- AOI FeatureLayer owns current map AOI display.
- AOI service owns readiness validation for the configured FeatureLayer.
- AOI service exposes a stable `loadAois()` facade but does not query all AOIs into canonical frontend state.
- AOI field mapping remains based on the current test service only.
- `GlobalID` remains the provisional AOI identifier.
- `PRODUCTNAME` remains the provisional AOI display field.
- `OBJECTID` remains ArcGIS/service mechanics only.
- AOI overview filtering can only safely filter AOIs when relation ids are compatible with the configured AOI identifier field.

Deferred until real AOI/backend inputs exist:

- canonical queried AOI state
- AOI details
- AOI clustering or representative-point overview layer
- selected-Job permanent AOI layer filtering
- AOI auth handling
- final AOI relation identifier ownership

Backend implication:

A future backend or relation service should return AOI identifiers compatible with the configured AOI Feature Service identifier field if those relations are expected to drive AOI map filtering.

## 6. Draft relation model

AOI/Job relation data should be represented independently of its source.

```js
{
  jobId: "job-001",
  aoiIds: ["aoi-001", "aoi-002"],
  source: "mock"
}
```

Possible relation sources:

```txt
mock
frontendGeometry
backend
```

The `source` field is intended for diagnostics and development. It should normally not be shown to users.

## 7. Draft Job API assumptions

These are draft assumptions only.

### Load Jobs

Expected frontend service need:

```txt
loadJobs()
```

Possible backend shape later:

```txt
GET /jobs
```

Expected result:

```js
{
  jobs: [];
}
```

### Update Job status

Expected frontend service need:

```txt
updateJobStatus(jobId, status)
```

Possible backend shape later:

```txt
PATCH /jobs/{jobId}/status
```

Expected request:

```js
{
  status: "inProgress";
}
```

Expected result:

```js
{
  job: {},
  createdJobs: []
}
```

`createdJobs` supports the cyclic work scenario where completing one Job may create follow-up Jobs.

## 8. Draft AOI/Job relation API assumptions

Expected frontend service needs:

```txt
loadAoiJobRelations()
getJobsForAoi(aoiId)
getAoisForJob(jobId)
```

Possible backend options:

1. Backend returns relations with Jobs.
2. Backend returns a dedicated relation endpoint.
3. Backend calculates spatial intersections and returns affected AOIs per Job.
4. Frontend temporarily derives relations from mock data.

No option is final yet.

### Current frontend relation implementation

Status: Done for current mock/frontend phase

The frontend has a relation foundation under `features/relations`.

Current behavior:

- relation model uses `jobId`, `aoiIds` and `source`
- initial relation source is `mock`
- mock relations are derived from normalized Job `relatedAoiIds`
- AOI summaries can be derived from Jobs and relations
- relation lookup supports both AOI-to-Jobs and Job-to-AOIs direction
- map renderer consumes AOI summaries as best-effort data
- Jobs panel can show Jobs scoped to a selected AOI using relation helpers
- map Job layers can be scoped to Jobs related to a selected AOI
- relation snapshots can apply current Job filters before summaries are built

Current AOI summary fields:

```txt
total
active
highPriority
activeHighPriority
jobIds
```

Field meaning:

- `total` counts all related Jobs.
- `active` counts related Jobs that are not `Done`.
- `highPriority` counts all related high-priority Jobs.
- `activeHighPriority` counts related high-priority Jobs that are not `Done`.
- `jobIds` is intended for frontend lookup and diagnostics.

User-facing AOI summaries should normally display counts, not raw IDs.

Backend assumptions remain unchanged:

- backend may later return AOI/Job relations directly
- backend may later calculate spatial intersections
- frontend relation source can change from `mock` to `frontendGeometry` or `backend`
- UI should not need to change when the relation source changes

### Current AOI overview filtering implication

Status: Done for current frontend phase

AOI overview filters currently use relation service snapshots to derive which AOIs should remain visible on the map.

Current frontend behavior:

- AOI overview filtering is controlled by frontend map state.
- Relation membership is derived behind `features/relations`.
- Current Job filters are applied before AOI membership is calculated.
- AOI FeatureLayer filtering uses provisional `GlobalID` matching.
- If relation AOI ids do not look compatible with `GlobalID`, the frontend falls back to showing all AOIs.
- The frontend does not call ArcGIS `queryFeatures` to validate generated AOI filter expressions.

Backend implications:

- A future backend relation contract should provide AOI identifiers that match the configured AOI Feature Service identifier field.
- If the backend provides AOI/Job relations directly, those relation ids should be stable and documented.
- If the backend calculates spatial intersections, the returned AOI ids should be compatible with the frontend AOI id field.
- Final AOI identifier ownership remains open until the real AOI Feature Service and backend relation direction are confirmed.

Phase 17 frontend UX implication:

The frontend now distinguishes between two AOI overview edge cases:

```txt
Active AOI overview filter has compatible AOI ids but no matches
  -> AOI FeatureLayer can be filtered to no AOIs
  -> map status explains that no AOIs match the active AOI overview and Job filters

Active AOI overview filter has relation AOI ids that are incompatible with the current AOI service id field
  -> AOI FeatureLayer is not destructively filtered
  -> all AOIs remain visible
  -> map status explains that the AOI overview filter could not be safely applied
```

Backend implication remains unchanged: future relation ids should match the configured AOI Feature Service identifier field if backend-provided AOI/Job relations are expected to drive AOI map filtering.

## 9. Error handling assumptions

Backend errors should eventually be normalized into user-safe frontend errors.

The frontend should distinguish at least:

- load failure
- mutation failure
- validation failure
- conflict
- unauthorized
- unavailable backend
- unknown error

User-facing error messages must be English.

## 10. Open backend questions

| ID     | Question                                                |      Status | Notes                                                                                                                    |
| ------ | ------------------------------------------------------- | ----------: | ------------------------------------------------------------------------------------------------------------------------ |
| BE-001 | Will the backend provide AOI/Job relations directly?    |        Open | Important for relation service design.                                                                                   |
| BE-002 | Will backend calculate spatial intersections?           |        Open | Preferred if backend has authoritative geometry access.                                                                  |
| BE-003 | What Job fields are guaranteed?                         |        Open | Needed before final normalization.                                                                                       |
| BE-004 | Can updating a Job return newly created follow-up Jobs? |        Open | Useful for cyclic work UX.                                                                                               |
| BE-005 | Will status updates support conflict responses?         |        Open | Useful for multi-user safety.                                                                                            |
| BE-006 | Will AOI Feature Service require authentication?        |        Open | Important for config/security. Do not add tokens or credentials to source code.                                          |
| BE-007 | Which AOI fields are stable identifiers?                | In progress | Test service uses `GlobalID` provisionally. Final service identifier is not confirmed.                                   |
| BE-008 | Will priority be returned as a current computed value?  |        Open | Frontend should not compute long-term priority.                                                                          |
| BE-009 | What AOI field should be used as the display name?      | In progress | Test service uses `PRODUCTNAME` provisionally. Final display field is not confirmed.                                     |
| BE-010 | What is the AOI geometry type and spatial reference?    |        Open | Required before deciding renderer, selection behavior and clustering strategy.                                           |
| BE-011 | How large and dense is the AOI Feature Service?         |        Open | Required before deciding whether to query all AOIs eagerly or page/filter.                                               |
| BE-012 | Should `PRODUCTID` participate in AOI/Job relations?    |        Open | It may be domain-relevant, but current test field is nullable, so it should not replace `GlobalID` without confirmation. |

## 11. Backend/AOI input checklist

This checklist is the handoff surface for backend/AOI-dependent work. It lists required inputs, not final answers.

### 11.1 Job backend inputs required

Before implementing a real Job HTTP adapter, confirm:

- backend base URL or hosting path
- whether the frontend calls the backend through the same origin or a separate origin
- authentication behavior
- whether browser requests must use credentials
- CORS expectations, if the backend is not same-origin
- load Jobs endpoint path and method
- whether Job loading is paged, filtered server-side or returned as a complete list
- guaranteed Job identifier field
- guaranteed Job title or display field
- guaranteed created date field and date format
- optional/required deadline field and date format
- status enum values accepted by the backend
- priority enum values returned by the backend
- whether priority is stored or computed by backend rules
- Job geometry format
- Job geometry spatial reference
- whether Jobs can have point, polygon or additional geometry types
- whether Jobs can exist without geometry
- whether related AOI ids are returned with Jobs
- whether relation ids match the AOI Feature Service identifier field
- status mutation endpoint path and method
- status mutation request shape
- status mutation response shape
- whether status mutation can return generated follow-up Jobs
- whether status mutation supports conflict detection
- expected error response shape
- user-safe error message policy
- refresh/freshness expectations
- whether silent/auto refresh is required later

### 11.2 AOI Feature Service inputs required

Before implementing AOI details, canonical queried AOI state or AOI clustering decisions, confirm:

- final AOI Feature Service URL
- target layer id, if the service has multiple layers
- authentication behavior
- whether browser requests require ArcGIS identity, same-origin auth or another mechanism
- stable AOI identifier field
- stable AOI display field
- fields that should be shown to users in AOI popup/details
- fields that should not be shown to users
- geometry type
- spatial reference
- approximate feature count
- expected geometry density and scale distribution
- whether features are small/uniform enough for direct visual overview
- whether representative-point or centroid logic is acceptable for overview/clustering
- supported query operations
- supported `definitionExpression` behavior
- expected performance for querying all AOIs or filtered AOI subsets
- whether AOI data can be cached client-side
- whether `OBJECTID` is stable only for ArcGIS mechanics or can be used in business logic
- whether `PRODUCTID` or another product field participates in AOI/Job relations

### 11.3 AOI/Job relation inputs required

Before replacing mock relation behavior, confirm:

- whether relations are returned with Jobs
- whether relations are returned from a dedicated endpoint
- whether backend calculates spatial intersections
- whether frontend ever needs to calculate temporary spatial intersections
- relation identifier field used for AOIs
- whether relation AOI ids match the AOI Feature Service stable identifier field
- whether relation source should be visible in diagnostics
- expected behavior when a Job relates to zero AOIs
- expected behavior when an AOI has no Jobs
- expected behavior when relation data is stale compared with the AOI Feature Service

### 11.4 Minimum unblock criteria

Job HTTP adapter work can start when these are confirmed:

- backend URL/path strategy
- auth and credentials behavior
- load Jobs endpoint
- status mutation endpoint
- guaranteed Job fields
- status and priority enum mapping
- geometry format and spatial reference
- error response shape

AOI details work can start when these are confirmed:

- final AOI Feature Service URL/layer
- auth behavior
- stable AOI id field
- user-facing display/metadata fields
- query support and expected service size

AOI clustering or cluster-like overview work can start when these are confirmed:

- AOI geometry type
- AOI spatial reference
- feature count and density
- whether representative points are acceptable
- whether direct polygon overview would be misleading

Relation replacement work can start when these are confirmed:

- relation ownership
- relation source shape
- AOI identifier compatibility
- behavior for missing, stale or empty relations

Until those inputs exist, keep the mock adapter, FeatureLayer ownership and relation-service abstraction unchanged.

## 12. Notes for future updates

When backend work begins, update this document with:

- confirmed endpoints
- request/response examples
- error response shapes
- authentication assumptions
- relation calculation ownership
- known limitations

## 13. Feature/Work stream integration inputs

The accepted UI requirements are in `FEATURE_WORK_STREAM_SCOPE.md`. Mock behavior is a frontend testing model, not a final API contract. `Work stream` is the frontend domain term; `Workspace API` remains the current external contract name until its owner explicitly changes it.

Before replacing the mocks, obtain:

- Feature identity, display name, Type, optional information fields, geometry/spatial reference, paging/filtering and errors from Package API.
- Work stream and work-area identities, optional geography and catalogue paging from the external Workspace API.
- The owner of assignments/comments; current-state reads; create/remove/recreate semantics; immutable comment records, author/time, retained history and error shapes.
- Save atomicity or partial-failure semantics. The explicit frontend Save must not falsely acknowledge an entire draft when only some operations succeeded.
- Authentication and authorization, and later version/conflict behavior for concurrent edits.

For the live direct-browser test map, verify the configured MapServer layer metadata and expected DK1-DK5 bindings to layers 4-8, browser origin/CORS support, supported runtime auth, expiry/refresh/cancellation behavior and safe user-facing failures. A MapServer path must not be silently rewritten to an assumed FeatureServer path.

Do not make the user's private service URL a committed fixture or embed credentials in source, browser-exposed environment variables or local mock persistence. The frontend test cannot keep a browser runtime token secret from the person controlling that browser; production service-account access remains a backend responsibility.

A Work stream may bind to multiple layers or no geography. Future grouping of DK1-3 and DK4-5 must not require treating a Work stream ID as an individual map layer or ENC ID.

The temporary mock retains comments when an assignment is removed and shows them again on recreation. Deterministic history on `NM260004` and `NM260005` exists only to exercise browser validation; it does not prescribe immutable connection records, soft deletion, an audit stream or any backend fixture. Confirm the actual backend model before implementing an adapter.

Per-ENC completion and work-area locking require separate later contracts. Neither is represented by the first page's Assigned/Not assigned state.

### DC-001 adapter status

Features, Work stream definitions, assignments, comments and all mutations are currently mocked. `createAssignmentWorkflow` is the composition seam for replacing these services; its UI receives normalized frontend values and never imports storage or constructs backend payloads. Package API and Workspace API integration are deferred; no endpoint or authentication contract is introduced.

Only Work stream geography is read directly from ArcGIS in the browser. `VITE_WORK_STREAM_MAP_SERVICE_URL` accepts an HTTPS MapServer base URL without user information, query parameters or fragments. Layer IDs come from Work stream bindings. `createDirectWorkStreamSource` is the temporary source seam to replace with backend-mediated geography. It does not rewrite the URL to FeatureServer, store credentials or introduce a login flow.

The frontend Work stream catalogue exposes neither free-text name search nor pagination. Its normalized service returns the complete applicable Work stream list or an active-ID subset for the panel's internal scroll region. This frontend contract does not prescribe Workspace API query capabilities or payload shape; an eventual adapter must reconcile the verified external contract with this UI requirement.

Production ArcGIS access and Microsoft AD identity/authorization belong behind the backend. Assignment relation/comment API ownership remains unresolved. The local storage envelope, prototype storage key and prototype comment identifiers are provisional test details, not API contracts. The mock assumes one browser user editing at a time; cross-tab and concurrent-user conflict handling remains deferred.

The service metadata could not be retrieved in this implementation environment. Actual fields, spatial reference, browser-origin CORS, session authentication, token expiry and rendering therefore remain manual integration gates. See `DC_001_VALIDATION.md`. ENC completion and Work-area locking remain separate later workflows.

### DC-API-04 v4 contract boundary (2026-10-29)

Live Package rows are identified by `metaData.shortId` (fallback canonical `id`);
Package name search is not part of the verified v1 API. The existing geographic
Workspace API supplies polygon coordinates. Package `geometryRef` and detailed
Feature references are not equivalent to coordinates. The assignment map must not
render Workspace polygons as a substitute for a selected Package AOI.

Backend-owned follow-ups: the read-only generalized/detailed Package geometry
contract (selected Package only in assignment) and an explicit override contract for
manual Workspace inclusion/exclusion alongside overlap-derived memberships. No
frontend write to an unverified Workspace endpoint is allowed. See
`DC_API_BACKEND_GAPS.md` GEO-01/GEO-04/OVERRIDE-01.
