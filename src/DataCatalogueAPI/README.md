# DataCatalogueAPI

A .NET 10 controller-based REST API with API versioning, OpenAPI document generation,
Serilog logging, HTTPS, and two browsable documentation UIs (Swagger UI and Scalar).


| Purpose            | URL                                            |
| ------------------ | ---------------------------------------------- |
| Scalar             | <https://localhost:51849/scalar>                |
| Swagger UI         | <https://localhost:51849/swagger>               |
| OpenAPI v1 document| <https://localhost:51849/openapi/v1.json>       |
| OpenAPI v2 document| <https://localhost:51849/openapi/v2.json>       |
| Health check       | <https://localhost:51849/health>                |

## API route base and IIS hosting

Controller route templates are relative to the ASP.NET Core application root.
Direct Kestrel hosting exposes `/v1/...` and `/v2/...`. With an IIS Application
mounted at `/api`, IIS supplies the `PathBase` and the **public** URLs are
`/api/v1/...` and `/api/v2/...`. Do not add `/api` to controller attributes or
configure an extra `/api` with `UsePathBase` in the hosted API.

| Resource | Direct Kestrel | IIS Application `/api` |
| --- | --- | --- |
| Pipelines | `/v1/pipelines` | `/api/v1/pipelines` |
| Products v2 | `/v2/products` | `/api/v2/products` |
| OpenAPI v1 | `/openapi/v1.json` | `/api/openapi/v1.json` |
| Swagger UI | `/swagger` | `/api/swagger` |
| Scalar UI | `/scalar` | `/api/scalar` |
| Health | `/health` | `/api/health` |

The request examples later in this document use public IIS paths. For direct
Kestrel calls, remove the leading `/api` prefix. Route alignment changes only
URL composition; controller behavior, Windows Negotiate and access policies stay
unchanged. To verify the IIS deployment and local configuration, see
[DC-DEPLOY-01 validation](../DataCatalogue/docs/DC_DEPLOY_01_VALIDATION.md).



## Contextual Compilation and quality control

The bounded Workspace overview, paginated Workspace Packages and read-only
MCP `list_workspace_packages` share the current Job workflow projection.
Status is scoped to the canonical Package, Pipeline, Workspace and assignment
round. Use the existing status PUT to change Compilation and the sibling
`POST /api/v1/pipelines/{id}/workspaces/{workspace}/packages/{packageId}/qc`
to approve, undo approval or reject. Both require the current shared revision
and return the full authoritative workflow snapshot plus `changed`.
Use the recorded Workspace membership to reconcile an uncertain outcome.

Approval and undo preserve the Compilation outcome. Rejection atomically
returns the affected context to Open and records its reason. The same access
policy supports self-review independently of advisory Workspace locks.
Actual Compilation changes clear QC evidence. The current rejection remains
available until the next real Compilation change or new assignment round.

The accepted actor backend adds nullable `compilationEventId` to Workspace
membership, overview, MCP and both mutation receipts. The reference identifies
the committed event for the current Compilation actor and timestamp. QC-only
decisions preserve it, while rejection and approved-state Compilation changes
supply their own event ID. New assignment rounds start with null. Replay uses
original event IDs and the shared revision calculation is unchanged.

Clients may use a nonnull reference with the canonical Package ID at the
existing authorized `GET /api/v1/packages/{id}/history/{eventId}/profile`
route. Directory lookup is optional and ordinary status reads and writes
perform none. See the [wire contract](../DataCatalogue/docs/BACKEND_CONTRACTS.md#dc-package-qc-01-be-01---contextual-quality-control)
for actions, errors and History compatibility. The user accepted QC through
frontend commit `748b019f412cf36c6a28130d93ad75b76ba5b7f1`. The user locally
accepted Compilation attribution in the QC list and committed it at
`58cfd5605fd5304ba5eccd8533796c36577b52a7`. Deployment is pending. Corrected
backend Windows checks and the distinct compiler/reviewer account scenario
remain unconfirmed. Verify all History consumers support version 5 before
shared rollout. The event store is process-local for current development.
Related rework-Package creation, role separation and STORE-01 are deferred.

## Read and append Workstream binding comments

`GET /api/v1/packages/{id}/binding-comments` returns retained comments for a
canonical Package across active and inactive Pipeline bindings. Optional
`pageSize` (1–100, default 50) and `before` page the result via `nextBefore`.
`POST` to the same route with `pipelineId`, a client-generated `operationId`
UUID and `text` (at most 4,000 UTF-16 code units). New comments require an
active binding. The API trims outer whitespace and records the authenticated
Windows actor and server UTC time. Both methods use the existing catalogue
policy and non-cacheable responses.

POST returns the committed comment with `200`. A matching retry returns that
same record, and conflicting UUID reuse returns `409`. Comments are immutable
and survive unbind/restore for the lifetime of the existing in-memory store.
The binding comment event also appears in Package History and uses its existing
profile route. See the full [wire contract](../DataCatalogue/docs/BACKEND_CONTRACTS.md#comment-01---workstream-binding-comments).

```powershell
dotnet test tests/DataCatalogueAPI.Tests/DataCatalogueAPI.Tests.csproj -p:Platform=x64 --filter "FullyQualifiedName~BindingComment"
```

## Check retained binding-comment availability

`POST /api/v1/packages/binding-comments/availability` is a non-cacheable read
under the catalogue access policy. Provide `{"bindings":[{"packageId":"...","pipelineId":"..."}]}`
with 1–200 distinct canonical pairs (512 KiB request cap). Each result echoes
the pair and `hasBindingComments` (`true` for retained comments, `false` for
an identifiable binding with none, `null` for missing or unverifiable identity).

To page only one binding, send `pipelineId` on the comment GET. The filter
applies before cursor validation and pagination. The scoped response echoes the
Pipeline ID. Omit the filter to read all retained Package binding comments.
Comment GET items retain the committed `historyEventId` for the Profile route.
Comment `id`, the cursor and POST acknowledgment retain their original operation
UUID behavior. See the [COMMENT-02 contract](../DataCatalogue/docs/BACKEND_CONTRACTS.md#comment-02---main-map-binding-comment-reads).

## Discard reasons and editable Discarded

Use `GET /api/v1/packages/{id}/comments` to read retained Discard reasons and
`PUT /api/v1/packages/{id}/discarded` to discard or reopen. One event records
each Discard with its fresh required reason. Active bindings prevent Discard.
A discarded Package must be reopened before bind/restore. List
`assignmentStatus` composes with legacy `hasPipeline`.
See the [wire contract](../DataCatalogue/docs/BACKEND_CONTRACTS.md#comment-03---package-discard-decisions-and-reasons).

## Reference existing Packages at creation

Add an optional top-level field to the existing JSON body of
`POST /v1/packages` (`/api/v1/packages` under the IIS application base).
For example, replace these placeholders with canonical IDs from Package reads.

```json
{"referencedPackageIds":["earlier-package-id","another-package-id"]}
```

Manual creation and all archive categories accept the same field. Keep the
uploaded ZIP unchanged. Omitted, null and empty lists mean no links.
Supply at most 200 distinct IDs in the desired order. Each must match a
retained Package exactly, including case, and fit in 200 decoded UTF-16 code
units. The same character rules as metadata batch apply. Short IDs and
external `metaData.refId` values have no alias lookup. Discarded Packages,
Packages with approved QC and other categories are eligible.

Invalid, duplicate or absent targets return 400 before identity reservation,
geometry writes or event appends. A failed replay or inconsistent stream
identity returns 500. Each target is read independently with cancellation.
An upload already stored by the separate repository request remains stored.

The creation receipt and all ordinary REST and MCP Package metadata include
`referencedPackageIds` in original order. Earlier events replay as `[]`.
Links are immutable, outgoing only and carry no target data. They have no
effect on assignment or membership. PATCH rejects the field. Deploy and
verify the API before enabling selection in the client.

## Read authoritative Package metadata in a batch

`POST /api/v1/packages/metadata/batch` reads current metadata for exact
canonical IDs under the existing `datacatalogue:access` policy and Windows SSO.
The application-relative path is `/v1/packages/metadata/batch`.
The JSON body has a 256 KiB (262,144-byte) limit.

```json
{"packageIds":["package-1","package-2"]}
```

Supply 1–200 distinct IDs, each at most 200 decoded UTF-16 code units.
Blank IDs, outer whitespace, control characters, invalid Unicode and `::`
are invalid. IDs use ordinal case-sensitive comparison without normalization.
The endpoint validates the entire request before reading the event store.

A successful response has `items` (ordinary `PackageResponse` values without
edit context) and `missingPackageIds` (genuinely absent IDs). Both arrays are
always present and preserve relative request order. Together they account for
every requested ID exactly once. Clients match by ID. Short IDs and case
variants have no alias lookup. Existing retained and discarded Packages are
included regardless of membership. Severity keeps the ordinary exact uint64
JSON number and source references use the ordinary public URI mapping.

The action is read-only and sets `Cache-Control: no-store`. Each Package
reads its event state independently and uses the ordinary assignment mapping.
The batch provides no cross-Package snapshot. Technical failures abort the
batch and cancellation propagates. The route returns 400 for invalid input,
401 or 403 under the existing access policy, 413 for an oversized body at the
application host, 415 for an unsupported media type, and 5xx for technical
failures. A proxy or IIS request filtering rule can reject a request before
the application receives it.

Run the focused checks from the repository root with Windows x64, licensed
ArcGIS Pro/CoreHost and the original local fixtures. TestHost covers the
contract and comparable in-process reads. Exercise both fixed-length and
chunked oversized JSON against the local native host to verify transport
enforcement.

```powershell
dotnet test tests/DataCatalogueAPI.Tests/DataCatalogueAPI.Tests.csproj -p:Platform=x64 --filter "FullyQualifiedName~PackageMetadataBatch"
```

## Edit Package metadata and Severity

Read `GET /api/v1/packages/{id}?includeEditContext=true` and require an
`editContext` acknowledgment. Use its opaque `editRevision` as
`expectedRevision` in `PATCH /api/v1/packages/{id}`. Exact current and original
Severity use JSON uint64 numbers. The [edit wire contract](../DataCatalogue/docs/BACKEND_CONTRACTS.md#dc-package-editor-be-01---edit-package-metadata-and-severity)
defines the category policy, bounded sparse request, nullable values,
comparison scope, and conflict recovery. A changed write appends one atomic
Package-stream batch. The response is derived from the committed snapshot.
The Package catalogue projection catches up asynchronously. Edit operations
preserve existing source references and leave attachment bytes untouched.

FE-01 metadata/Severity support in both History consumers was accepted at
`db1564183e0dd7d390e68c3be13856ccf3d04271`, per the user. Verify coordinated
deployments before allowing shared metadata/Severity writes.

## Edit GeneralSubmission descriptions (contract version 2)

Select exactly one `contractVersion=2` in the query on the existing edit
context, PATCH and History routes. Detail also requires
`includeEditContext=true`. The existing version 1 is the default.
Version 2 adds an ordered, revision-bound description array to PATCH.
Retain with `currentIndex`, restore with `originalIndex`, or supply
`language` and new plain `text`. Omit the array to preserve or send `[]`
to clear. Only supplied text is escaped. Retained HTML remains exact.
The conditional append can include a dedicated `DescriptionsUpdated` event
alongside metadata and Severity changes, sharing actor, UTC and edit
operation ID. History exposes raw before/after snapshots with prior-value
availability. Affected version 1 History streams return 409 with
`historyContractUpgradeRequired` on every valid page.

See the [version 2 wire contract](../DataCatalogue/docs/BACKEND_CONTRACTS.md#dc-package-editor-descriptions-be-01---version-2)
for bounds, legacy data policy and negotiation. Use isolated data until
DESCRIPTIONS-FE-01 and both updated History consumers are accepted and
compatible clients deployed. Retire incompatible clients before shared
description writes. Durable event storage (STORE-01) and immutable original
source retention and authorized access remain production prerequisites.

## Read individual Package history

`GET /api/v1/packages/{id}/history` returns actual committed Package and binding
events, including removed/restored Pipeline assignments, through the existing
`datacatalogue:access` policy. Use the canonical Package ID. Optional `pageSize`
(default 50, range 1-100) bounds the page; pass the previous response's
`nextBefore` GUID as `before` for older events. `null` means the end. The response
contains `packageId`, `items` and `nextBefore`; entries expose `id`, `eventType`,
`occurredAtUtc`, nullable `actor`, `pipelineId`, `pipelineName`, `severity`,
and `commentText` for committed binding comment events.
Severity is an exact decimal string for severity events. A metadata edit
adds `metadataUpdated`. Metadata and changed Severity entries expose
`changes` with before/after values and prior-value availability. The
initial Severity entry retains its original shape. New edit events carry
`editOperationId`. Pipeline names are
current names, not historical names. The nullable `actor` field projects the
account captured from the authenticated principal at mutation time; explicit
sample initialization records `System`, and older events without attribution
remain null. Automatic bindings inherit the initiating creation actor. Existing
V1 event names and public mutation DTOs are retained; a nullable trailing
`Actor` field is added to the stored Package and binding event records. Unknown
Package returns 404, invalid continuation/size returns 400. No raw event
payloads, geometry, source file URLs or historical Workspace membership are
exposed. No directory lookup is required to capture an actor.

`PackageHistoryService` reads a snapshot of committed streams from the current
`InMemoryEventStore`; the existing append path indexes historical binding stream
identities. Attribution is included in the original event, not a separate
write. The store is process-local; retention follows the planned future event
store, and this read must be adapted during that migration. No separate durable
history persistence is needed. See
[frontend backend contracts](../DataCatalogue/docs/BACKEND_CONTRACTS.md) for
the complete history contract and the metadata-edit rollout gate.

Focused tests on the existing Windows/.NET/ArcGIS Pro environment:

```powershell
dotnet test tests/DataCatalogueAPI.Tests/DataCatalogueAPI.Tests.csproj -p:Platform=x64 --filter "FullyQualifiedName~PackageHistory"
```

## Read optional history actor profiles

`GET /api/v1/packages/{id}/history/{eventId}/profile` uses the same access policy
as Package history. The API resolves the original recorded actor from the
requested Package/event, not a caller-provided username. Returns `200` with
`actor`, nullable `displayName`, `photoMediaType` and `photoBase64`; `204` when
no profile is available; `404` when the Package/event is not found. Photos are
bounded JPEG/PNG thumbnails, not URLs. Responses are marked no-store. The
original account is authoritative and current AD names/photos are presentation
only. No profile writes, event changes or additional persistence.

Requires the pinned `System.DirectoryServices` 10.0.13 NuGet package (included in
DataCatalogueAPI.csproj). The service uses the API's Windows execution identity
and default AD naming context; no credentials or separate directory configuration
are supplied. It resolves a full qualified account to a SID and searches with
signing/sealing, without referrals. Confirm the actual process/application pool
can read `displayName` and `thumbnailPhoto` for recorded users. No LDAP call in
startup, Package mutations or ordinary history reads. The dedicated cache has a
256-entry limit, 30-minute positive and 2-minute negative TTLs, and at most four
concurrent directory operations; each request waits at most five seconds for a
lookup. A synchronous OS lookup can outlive a reader; its slot remains occupied
until it exits. Directory failures use the normal missing-profile fallback.
The API logs the directory exception type only. The matching frontend retains
the recorded account and neutral icon when profile enrichment is unavailable.
Verify the deployed IIS application pool's directory access, the result for
a different permitted recorded account, and browser CSP for thumbnail display.
See [profile wire semantics](../DataCatalogue/docs/BACKEND_CONTRACTS.md#dc-package-timeline-04---actor-profile-enrichment-2026-11-25)
and [local acceptance status](../DataCatalogue/docs/PROJECT_TRACKER.md#dc-package-timeline-04---active-directory-actor-profiles-2026-11-25).

```powershell
dotnet test tests/DataCatalogueAPI.Tests/DataCatalogueAPI.Tests.csproj -p:Platform=x64 --filter "FullyQualifiedName~ActorProfile"
```

## Geometry JSON format

Package creation (`CreatePackageRequest`), severity areas (`AddSeverityAreaRequest`)
and workspaces (`AddWorkspaceRequest`) accept **Esri JSON**, not GeoJSON. Their
C# property is `EsriJSON`, exposed as `esriJSON` in JSON request bodies and OpenAPI.
MA, WorkZone, ENC, Landdata and Coast and Rock use an archive import mode: the request supplies
the uploaded ZIP URI and `importFromArchive=true`, and the server converts the
archive's source GeoJSON internally as described below.
Replace the previous request field `geoJSON` with `esriJSON` in API clients;
there is no legacy field alias.

The value is a JSON-encoded **string**, for example:

```json
{
  "esriJSON": "{\"rings\":[[[12,55],[12,56],[13,56],[13,55],[12,55]]],\"spatialReference\":{\"wkid\":4326}}"
}
```

This fragment shows the geometry field only; supply the other required fields
for the endpoint. Esri polygon JSON uses `rings` and `spatialReference`, whereas
GeoJSON uses `type` and `coordinates`. The repository helper `FromEsriJson`
passes Esri JSON directly to `PolygonBuilderEx.FromJson`; it performs no format
conversion. Detailed geometry request fields (`aoi`, `points`, `curves`,
`surfaces`) also contain Esri JSON strings and retain their existing names.

### Simplified AOI creation policy

For non-archive `POST /v1/packages`, `calculateSimplifiedAoiIfMissing`
(default `false`) permits calculation only when `esriJSON` is omitted or null.
The flag is a nonnullable boolean. Explicit JSON null is invalid. A persisted
simplified polygon is mandatory and detailed geometry is optional.

| Top-level `esriJSON` | Detailed geometry | Flag | Result |
| --- | --- | --- | --- |
| Valid polygon | Absent or valid groups | Any | Store supplied polygon after native projection and dimension matching. |
| Omitted/null | Valid groups and fallback | `true` | Calculate existing post-projection envelope. |
| Omitted/null | Any | Omitted/`false` | 400 |
| Omitted/null | Absent/invalid groups | `true` | 400 |
| Blank/invalid polygon | Any | Any | 400; never fall back to calculation. |
| Valid polygon | Supplied but empty/invalid groups | Any | 400 |

An explicit polygon can contain multiple parts, holes and gaps. It is not
replaced by the envelope of details, even when the flag is true. Every supplied
detail group must be valid and nonempty. The existing nested `detailedGeometry.aoi`
member remains required by the grouped request shape; it is parsed and validated
as geometry only on the calculation path. Nonempty valid Esri JSON, known spatial
reference, finite coordinates and positive polygon coverage are validated before
successful publication. The existing native dispatcher, geometry transaction and
event-after-geometry ordering are retained; they are not a cross-store transaction.

Archive import remains its own authoritative mode: external requests need not
supply the flag, and its value does not affect archive derivation. The normalized
internal archive request and Notice/GeneralSubmission sample readers explicitly
opt in without supplying top-level AOI. Legacy geometry PUT keeps its existing
calculation policy and request/event contracts. The calculated policy unions the
projected detail extents and uses the projected fallback only on collapsed axes.

The Creator always sends the drawn simplified polygon and submits optional
detail groups in the same request. It omits the calculation flag. Verify
Windows native round-trip, sample imports and Workspace membership before
deployment.

Niord notice samples are different: their source geometry is genuinely GeoJSON.
`PackageTypes/NoticeToMariners.cs` converts those source geometries to Esri JSON
before passing them to the package API. The original notice sample JSON is
therefore retained in its source format.

## Read package coordinates

`GET /api/v1/packages/{id}/geometry` resolves the package's current geometry
references and returns coordinates as Esri JSON **objects**, including each
geometry's stored spatial reference. It requires the `datacatalogue:access`
policy, like the other package endpoints.

| Response field | Content |
| --- | --- |
| `aoi` | Required current AOI geometry object; an absent reference is an integrity error (500). |
| `detailedGeometry` | Current detail groups, or null when no points, curves or surfaces exist. |
| `detailedGeometry.points` | Array of all referenced point or multipoint geometry objects; empty when absent. |
| `detailedGeometry.curves` | Multipart polyline object, or null when absent. |
| `detailedGeometry.surfaces` | Polygon object with all rings and holes, or null when absent. |

Points may be stored as multiple individual features or as one multipoint;
the array includes every referenced feature in reference order. Coordinates
retain their stored spatial reference, Z/M dimensions and curve definitions.
The endpoint does not project, merge or simplify geometry. Read the
`spatialReference` on each object rather than assuming WGS84.

The read captures one package event state and resolves only those references,
so retained historical rows are excluded and concurrent replacements cannot
mix reference sets. Unknown packages return 404. Missing or unusable referenced
geometry returns a generic 500 problem response; details are logged server-side.
Package metadata responses omit internal geometry references. Geometry reads retain
their coordinate response shape. Legacy geometry PUT returns updated metadata.

Focused integration coverage is in
`tests/DataCatalogueAPI.Tests/Integration/PackageGeometryReadTests.cs`. Run on
Windows x64 with .NET 10, licensed ArcGIS Pro and the `s100ed17.zip` template:

```powershell
dotnet test tests/DataCatalogueAPI.Tests/DataCatalogueAPI.Tests.csproj -p:Platform=x64 --filter FullyQualifiedName~PackageGeometryReadTests
```

## Sparse Package geometry edits

`GET /api/v1/packages/{id}/geometry?includeEditContext=true&includeOriginal=true`
adds the version 1 geometry context and exact stored Original geometry.
Omit `includeOriginal` to keep only Current coordinates and Original summaries.
The context uses the same Package stream revision as Details.
`PATCH /api/v1/packages/{id}/geometry` accepts this independent Save:

```json
{
  "expectedRevision": "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF",
  "aoi": { "mode": "calculate" },
  "detailedGeometry": {
    "points": {
      "mode": "replace",
      "geometries": [
        { "x": 12, "y": 55, "spatialReference": { "wkid": 4326 } }
      ]
    },
    "curves": { "mode": "clear" }
  }
}
```

The example keeps surfaces and calculates from all resulting details. Omit
the AOI operation to retain existing coverage. `restoreOriginal` reuses proven
creation refs. Active GeneralSubmission and a named Windows actor are required
for mutation. Input geometry is WGS84 XY Esri JSON, with 8,000,000 UTF-8 bytes,
depth 12, 150,000 positions, and 10,000 parts plus point features as the edit
limits. The exact [geometry contract](../DataCatalogue/docs/BACKEND_CONTRACTS.md#dc-package-editor-be-02---sparse-geometry-editing)
covers request validation, per-field capabilities and retained size exceptions.

The receipt contains actual stored geometry and the acknowledged revision.
Read `GET /api/v1/packages/{id}/history?contractVersion=3` for compact PATCH
change evidence. History v1/v2 and existing PUT retain their previous
contracts. A later legacy PUT may overwrite a successful PATCH.

Use an isolated copy of the `s100ed17.zip` mobile geodatabase template with
licensed ArcGIS Pro/CoreHost and .NET 10 on Windows x64. Inspect native shape
types, coordinate reference, dimensions, expansion of pointsets, precision,
transaction-local readback and rollback. Staged writes use local geodatabases
and fail on unproven native precision or structure changes.

The v1 Windows x64 run built the production project and then compiled the
test project with the local History v3 variable-name correction. It recorded
30 passing tests and four failures on Point replacements. The available log
does not identify the differing native property. Correction 01 retains
exact readback validation and records sanitized `GeometryPatchReadback`
diagnostics (event 4201) for readback errors or rejected staged geometry.
The diagnostics distinguish shape type, class dimension flags, native
spatial reference identity, XY equality, scale, ordered vertex dimensions
and topology without outputting coordinates or private references.
The targeted v2 Windows test subsequently confirmed differing X, Y and Z
ordinates with the same Point shape, class dimensions and spatial reference.
Correction 02 verifies changed ordinates against the unique nearest node of
the destination class grid before accepting readback. The grid uses the
class false origins and reciprocal XY/Z scales. Unsupported or ambiguous
representations fail closed. Only the exact canonical zero-grid node can
represent nonzero neutral Z. Diagnostics report differences in grid steps
and expected-node flags without coordinate values. Exact stored comparisons
and the native coverage containment check remain authoritative.
Local CoreHost verification remains required for Correction 02.

The mobile geodatabase staging guard and connection both resolve relative
paths against the application base directory. After a successful native
commit, append completion remains independent of request cancellation even
if all staged replacement rows were identical and removed in the transaction.

```powershell
dotnet test tests/DataCatalogueAPI.Tests/DataCatalogueAPI.Tests.csproj -p:Platform=x64 --filter 'FullyQualifiedName~Relative_mobile_geodatabase_and_point_readback_report_safe_diagnostics' --logger 'console;verbosity=detailed'
dotnet test tests/DataCatalogueAPI.Tests/DataCatalogueAPI.Tests.csproj -p:Platform=x64 --filter 'FullyQualifiedName~PackageGeometryEdit' --logger 'console;verbosity=detailed'
dotnet test tests/DataCatalogueAPI.Tests/DataCatalogueAPI.Tests.csproj -p:Platform=x64
dotnet test tests/DataCatalogueAPI.Tests/DataCatalogueAPI.Tests.csproj -p:Platform=x64
```

## Filtered package geometry pages

Use `GET /api/v1/packages/geometry` to draw packages across categories or
pipelines without one HTTP request per package. Geometry belongs to packages;
`pipelineId` restricts the selection to an explicit pipeline assignment.
This uses the same subscription-backed filtering as `GET /api/v1/packages`.

| Query parameter | Meaning |
| --- | --- |
| `includeDetails` | Default `false`: load only the simplified, stored AOI. `true`: also load every available point, curve and surface. |
| `geometry` | Optional Esri JSON envelope or polygon with `spatialReference`; intersects the current package AOI. |
| `category` | Optional exact category ID. |
| `pipelineId` | Optional exact active pipeline assignment. |
| `hasPipeline` | Optional `true` for assigned, `false` for unassigned, omitted for both. |
| `page`, `pageSize` | One-based page (default 1); size 1–200 (default 20). |

The response has `items`, `page`, `pageSize`, `totalCount`, and `totalPages`.
Each item contains `packageId`, `shortId`, `aoi`, and `detailedGeometry`.
Geometry fields have the same shape as the individual geometry endpoint.
When `includeDetails=false`, `detailedGeometry` is null and detail rows are
never fetched. With `true`, all three groups are included if present; absent
points are `[]`, absent curves/surfaces are null. If no detail exists, the
whole `detailedGeometry` is null. Simplified means the stored AOI, not a
generalization of the detailed geometry's vertices.

```http
GET /api/v1/packages/geometry?includeDetails=false&pageSize=200
GET /api/v1/packages/geometry?category=GeneralSubmission&includeDetails=true&page=1&pageSize=20
GET /api/v1/packages/geometry?pipelineId=PIPELINE_ID&includeDetails=true
```

All filters combine with AND. Items are ordered by ordinal package ID, with
counting and pagination before coordinate hydration. Only the selected page
is read, using one ArcGIS dispatcher action and one geodatabase connection.
Retained historical AOIs cannot match after replacement. Missing referenced
geometry returns a generic 500 rather than a partial 200 result; malformed
queries return 400. The endpoint has the existing access policy. An unmatched
filter or a page beyond the last page returns an empty `items` array with the
matching total count. Fetch subsequent pages to obtain all matching packages.

## Package pipeline assignment status

Package responses (including `GET /api/v1/packages/{id}` and package listings)
now include `hasPipeline` and `pipelineBindings`. Each binding contains the
existing dispatcher binding `id` and `pipelineId`. Bindings are all active
assignments, ordered by pipeline ID, independently of workspace intersections,
AOI filters and the pipeline filter used to select a package. An unassigned
package returns `false` and `[]`. These fields use the existing assignment
index, which is updated by successful binding mutations and protected against
delayed subscription updates; reading metadata does not trigger spatial queries.
Removed assignments disappear, while restoring an assignment makes it visible
again. This is routing status; it does not introduce a workflow state enum.

## Sample descriptions and workspace coverage

MA descriptions use paragraphs and bold field labels (`p`, `strong`), rather
than definition-list markup. External values remain HTML-encoded and permit
links retain their existing HTTP(S) validation. MA descriptions already use
`en`. General Submission samples now default their description language to
`en`; an optional `language` string in `submission.json` overrides that default
and is trimmed and lowercased. This labels source text; it does not translate it.
The ENC workspace fixtures use DK2 dataset identifiers as display names and
retain the source coverage polygons. The sample excludes `DK20109C`,
`DK20909C`, `DK21733C` and `DK21741C`. The 18 paper-chart footprints are split
between the ESRI and CARIS sample pipelines, with their coordinates preserved.
Restart the development API to recreate the sample data.

Regression coverage includes `PackageGeometryPageTests`,
`PackageGeometryReadTests`, `PackageSampleTests`,
`MarineAggregateExtractionTests`, and `InitializationAndSecurityTests`.

## Binding read performance

`GET /api/v1/dispatcher/bindings?packageId=...` returns active Pipeline
bindings with Workspaces intersecting the Package's **current** AOI. Each
Pipeline's Workspace coverage and intersection checks run on the existing
single-threaded `ArcGisDispatcher`. For a Pipeline with N Workspaces the read
now opens one Workspace coverage geodatabase/feature class and one Package AOI
geodatabase/feature class, rather than reopening both for each Workspace.
Each Workspace still uses the existing GlobalID-restricted spatial `Intersects`
query. This is a request-scoped resource reuse optimization, **not** a cache of
Workspace membership or Package geometry. Changes to Package AOIs remain visible
on the next read.

Two structured timing events are emitted at Information level:

- `Bindings read`: `AssignmentReadMs`, `TotalMs`, and returned binding count.
- `Workspace intersection read`: `EventStateMs`, `ArcGisQueueWaitMs`,
  `WorkspaceGeometryMs`, `AoiIntersectionMs`, `TotalMs`, Workspace count and
  match count (one event per active Pipeline).

The difference between elapsed time and the named stages includes coordination,
response mapping, and logging; timings also include failures or cancellation
and should not be interpreted as database-only measurements. The frontend needs
no change. Use the same Package and test dataset for before/after timing and
compare repeated warm requests, not one cold request. See
[DC_BIND_PERF_01_VALIDATION.md](docs/DC_BIND_PERF_01_VALIDATION.md) for tests,
limits, and baseline provenance.

## Advisory Workspace locks (OWNER-01-BE-01 candidate)

The Workspace coverage feature on `surface` owns the nullable `locked_by`
text field (at least 16 characters, editable, without a domain or non-null
default). The Dispatcher uses the public ArcGIS SDK to add the missing field
to the configured mobile geodatabase before caching definitions. It leaves a
compatible field and its values in place. The existing sample extraction can
recreate the demo database. A retained database must remain outside that
demo extraction and deletion path. Workspace definitions still depend on the
existing event store.

For a managed geodatabase, review and add the field to the existing feature
class with a supported ArcGIS schema tool before startup. Confirm the
Workspace feature's GlobalID, editable field, null handling, absence of
attribute rules or defaults that populate it, and support for
`Geodatabase.ApplyEdits` under the API account. Automatic schema editing is
limited to the configured mobile geodatabase. Run native verification with
the licensed x64 CoreHost and the original template before using this candidate.

The REST lock resource, identity rules and read behavior are documented in
[DataCatalogue backend contracts](../DataCatalogue/docs/BACKEND_CONTRACTS.md#owner-01---workspace-responsibility-be-01-candidate).
Lock writes do not append events or generate claim timestamps. The current
single-host dispatcher serializes edits; multiple host processes and ArcGIS
Pro writers require a database-level conditional write verified for that
provider. The optional profile lookup qualifies the stored B-number in
`PROD`; confirm that trusted account convention on the target Windows host.

## Workspace Packages read performance

`GET /api/v1/pipelines/{pipelineId}/workspaces/{workspaceId}/packages`
retains its current Esri JSON response, authorization, spatial membership, Pipeline
scoping, pagination and ordinal Package ordering. The spatial AOI query and the
returned page's AOI geometry reads share one request-scoped Package geodatabase
connection. Workspace coverage still uses the separate Dispatcher geodatabase
configuration; there is no cross-request cache or geometry contract change.

`Workspace packages read` logs event state, ArcGIS queue wait, Workspace geometry,
Package spatial query, Package AOI hydration, DTO parsing and full service elapsed
time. `Workspace packages result executed` logs MVC result execution (including
JSON serialization and response writing). The latter is **not** a serializer-only
benchmark. Concurrent frontend Workspace reads still contend for one STA ArcGIS
worker. See [DC_PERF_02_VALIDATION.md](docs/DC_PERF_02_VALIDATION.md) for its
accepted request-scoped read performance baseline.

DC-PERF-03 proposes a bounded internal read batcher (up to four requests, six-millisecond
collection window) while retaining the same HTTP contract and per-request cancellation.
The two configured geodatabases remain separate. During one dispatcher action, Workspace
polygon reads share a Workspace connection/feature class, and spatial Package reads share
a Package connection/feature class. `Workspace packages read` now also reports `BatchSize`,
`BatchWaitMs`, `WorkspaceScopeMs` and `PackageScopeMs`; shared setup timings must not be
summed across request records. This is a candidate pending local acceptance, not a
verified HTTP speedup. See [DC_PERF_03_VALIDATION.md](docs/DC_PERF_03_VALIDATION.md).

### Workspace detail and membership coalescing (DC-PERF-BE-01)

Both `GET /api/v1/pipelines/{pipelineId}/workspaces/{workspaceId}` and the
Workspace `packages` route use the existing singleton `WorkspacePackageReadBatcher`.
Up to four requests arriving within six milliseconds share one bounded ArcGIS
STA action and one Dispatcher coverage read scope. Duplicate Workspace geometry
references in the same batch are read only once; a membership read reuses the
same in-memory polygon as a concurrent detail read. The separate Package AOI
geodatabase scope is opened only when membership queries are present.

The Workspace detail route, its Esri JSON and error semantics remain unchanged.
`Workspace detail read` now logs batch size, collection wait, ArcGIS queue wait,
shared Workspace scope time, per-geometry read time and serialization time.
Shared times are not independent per-request costs. Cancellation remains
request-local; when two callers share a polygon read, canceling one cannot
cancel the other's geometry. The dispatcher remains single-threaded, and no
persistent geometry cache, new endpoint or dependency is introduced. This is
an implementation candidate, **not** a measured startup speedup. See
[DC_PERF_BE_01_VALIDATION.md](docs/DC_PERF_BE_01_VALIDATION.md).

### Bounded Workspace overview (DC-PERF-BE-02)

`GET /v1/pipelines/{pipelineId}/workspaces/overview?page=1&pageSize=20`
returns a `PagedResponse<WorkspaceOverviewResponse>` (workspace page size 1–20).
Each item contains the existing `workspace` metadata, `esriJSON` polygon string
and `packages` as the **first** existing `PagedResponse<WorkspacePackageResponse>`
with `pageSize=200`. The response preserves Pipeline ordering and the current
bound-Package membership and AOI rules; a Workspace with no Packages has a
non-null empty `packages` page with `totalCount=0`.

The Workspace geometry and Package AOI feature classes are each opened once
per bounded page on the existing single STA dispatcher. The request does not
initialize a second CoreHost or persist geometry in a cache. A null `esriJSON`
or `packages` means that component failed to load, **not** an empty geometry or
zero matches. A client must retry the individual Workspace route; when
`packages.totalCount > packages.items.length`, fetch additional pages with the
existing per-Workspace `/packages` endpoint.

The live Main Map uses the combined read with these fallbacks. The existing
Workspace detail and membership routes also support independent assignment map
geometry and manual Packages refresh, respectively. See
[backend validation](docs/DC_PERF_BE_02_VALIDATION.md) and
[frontend validation](../DataCatalogue/docs/DC_PERF_FE_01_VALIDATION.md)
for the original checks and local measurement instructions.

### Optional membership AOIs (PAGE-02B-BE-01)

Only these application-relative GET routes accept the optional boolean query
parameter `includeAoi`. Set it independently on each page.

- `/v1/pipelines/{pipelineId}/workspaces/overview`
- `/v1/pipelines/{pipelineId}/workspaces/{workspaceId}/packages`

Omission and `true` return the stored Package `aoi` Esri JSON object with its
spatial reference. The MCP tool keeps its existing inputs and full output.
Invalid boolean values yield 400. With `false`, the property is absent on
every member. The indexed intersection, active binding, current reference,
canonical order, paging, contextual status, Workspace polygon and ownership
evidence remain unchanged. Membership alone does not validate the subsequent
response shape lookup. Only full reads perform that extra lookup, shape
validation, Esri JSON conversion and parsing. A full hydration failure still
fails the individual read or makes that overview membership page unavailable.

Service logs record `IncludeAoi`, `SpatialQueryCount` (calls to the membership
query, including attempts that fail before cursor creation) and
`AoiHydrationAttempts` (actual calls to ReadAoi). Continuation metrics are
per page. A failed or canceled read without a returned native result has
unknown counters. Overview sums native attempts and phase durations across
its first pages, including failed pages returned by the repository. Matches
and returned rows count only available pages. Check failure fields and
warnings before comparing successful runs. Empty overview pages bypass STA.
`PackageHydrationMs` includes paging and row assembly even with zero AOI
reads. `ResponseBuildMs` covers status and DTO mapping and, for overview,
Workspace serialization and owner projection. `TotalMs` covers service time.
The separate MVC result duration includes serialization and response writing.
Measure end-to-end HTTP independently. No native speedup is established.

## Package search and pagination

`GET /v1/packages` uses the configured API base path and returns a bounded page
of retained Packages. It accepts the following parameters.

| Query parameter    | Meaning                                                                                                                                                                |
| ------------------ | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `q`                | Optional literal text match. A single decoded value, up to 200 UTF-16 code units before trimming.                                                                      |
| `assignmentStatus` | Optional exact effective status: `assigned`, `notAssigned` or `discarded`.                                                                                             |
| `category`         | Optional exact, case-sensitive category identifier.                                                                                                                    |
| `hasPipeline`      | `true` for Packages with any active Pipeline binding, `false` for unbound Packages, or omit for both.                                                                  |
| `pipelineId`       | Optional exact Pipeline assignment filter.                                                                                                                             |
| `geometry`         | Optional URL-encoded Esri JSON envelope or polygon with `spatialReference.wkid` or `spatialReference.wkt`. Maximum 16,384 characters; hosting URL limits may be lower. |
| `page`             | One-based page number, default 1.                                                                                                                                      |
| `pageSize`         | Page size from 1 to 200, default 20.                                                                                                                                   |

With a nonempty `q`, an ordinal exact match on the canonical Package ID or
an ordinal case-insensitive substring in the actual `ShortId`, `Title`,
`RefId` or `Source` matches. Missing metadata fields are skipped. The API
preserves punctuation, internal spaces and stored text. The comparison does
not fold accents, transliterate or normalize decomposed Unicode. Empty,
bare or whitespace-only values browse. Repeated keys (including case
variants), values longer than 200 decoded UTF-16 code units, control
characters and invalid UTF-16 are rejected before trimming with a 400
validation problem keyed to `q`.

Authorized catalogue users can search all retained records, including unbound
and discarded Packages. Assignment status reflects the active bindings and
current discard decision; a reopened record appears once in its current state.
Any explicit category, geometry, Pipeline and assignment filters intersect
with the text match before count and pagination. Spatial filters use current AOIs.
The page returns complete `PackageResponse` items with all current active
bindings and exact unsigned Severity values in ordinal canonical ID order.
A beyond-end page has empty items and the matching total. Zero matches give
zero total pages. Invalid geometry or paging values return 400 validation
problem details.

Successful requests with explicit `q` return `appliedQuery` with the exact
trimmed string, including `""` for browse and on empty result pages. Those
responses set `Cache-Control: no-store`. Omit `q` to receive the legacy
JSON shape and cache behavior. Geometry pages, Workspace pages and MCP do
not acknowledge `q`. Clients requesting search must validate the page envelope
and require the exact expected string acknowledgment. Treat a missing, invalid
or mismatched acknowledgment as an unsupported or invalid response.

Non-spatial search scans the existing in-memory projection and sorts the
matching rows. It performs no per-result geometry, stream or external reads.
The output is bounded and may reflect projection lag. Results can move between
pages on concurrent changes. Retained records reflect the current store's
lifetime. Durable retention and completed or archived Package semantics
remain separate gaps.

**Client change:** the formerly unbounded list now returns at most `pageSize`
items, including requests without filters. Use `totalCount`/`totalPages` to page
through the rest. Reset `page` to 1 when category or map extent changes.

For an ArcGIS Maps SDK for JavaScript/Calcite client, use the MapView extent's
Esri JSON directly; `URLSearchParams` handles query-string encoding:

```javascript
const query = new URLSearchParams({
    geometry: JSON.stringify(view.extent.toJSON()),
    page: "1",
    pageSize: "50"
});
if (category) query.set("category", category);
const response = await fetch(`/api/v1/packages?${query}`, { signal });
if (!response.ok) throw new Error(`Package search failed (${response.status})`);
const result = await response.json();
// result.items, result.page, result.pageSize, result.totalCount, result.totalPages
```

Here `view` is an initialized MapView, `category` is the selected category or
null, and `signal` is the current request's AbortSignal. Debounce map navigation
and abort obsolete requests so earlier responses do not replace newer results.
A typical unencoded `geometry` value is:

```json
{"xmin":12,"ymin":55,"xmax":13,"ymax":56,"spatialReference":{"wkid":4326}}
```

Polygon AOIs use `rings` (or `curveRings`) and the same spatial-reference object.
The supplied rectangle/polygon is projected into the `surface` feature class's
spatial reference when necessary. The repository runs `SpatialQueryFilter`
with `Intersects` and `code = 'PackageCoverage'`, retrieving only GlobalID and
`attributebindings`. It resolves package IDs through the singleton subscription
projection. Shapes are neither fetched nor intersected in application memory.

Geometry replacement retains historic coverage features. Spatial matches must
therefore also equal the projected package's current `GeometryRef`; obsolete
rows, orphan rows and duplicate coverage rows cannot inflate the page or count.
The metadata count and page come from the same captured states, but ArcGIS and
the subscription do not share a transaction. Results are eventually consistent;
concurrent changes can shift results between separate page requests.

For large/complex polygon AOIs, recommend a future `POST /api/v1/packages/search`
with a JSON body containing `category`, `geometry` as a JSON object, `page` and
`pageSize`, returning the same response and reusing this repository query. This
avoids URL length limits and double-encoded JSON. This change implements GET
only; it does not add POST search or alter package creation. For dateline-crossing
AOIs, use a correctly normalized multipart polygon rather than an inverted
envelope (`xmin >= xmax` is rejected).

Verification on a Windows development instance with ArcGIS installed:

- Request pages 1 and 2 with `pageSize=5`; confirm bounded items, ordinal ID
  ordering, no overlap for unchanged data, and identical totals.
- Combine an exact category with a known intersecting extent; verify the total
  excludes both other categories and nonintersecting current package AOIs.
- Query the same footprint in WKID 4326 and 3857; compare IDs and counts.
- Move a package AOI using the existing geometry replacement endpoint, wait for
  its subscription event, then query its old location. The historic row must
  not match unless the new AOI also intersects that location.
- Verify zero matches and an out-of-range page, including `page=2147483647`,
  return empty items without overflow; an unknown category returns total zero.
- Check invalid JSON, missing/unknown spatial reference, empty/degenerate AOI,
  inverted bounds, `page=0`, and `pageSize=201` return 400.

## Pipeline listing

`GET /api/v1/pipelines` returns all pipelines in identifier order using the same
`items`, `page`, `pageSize` and `totalCount` envelope as categories and packages.
An empty catalogue returns an empty `items` array and zero `totalCount`.
`InMemoryPipelineRepository` projects pipeline creation and workspace events
through the existing dispatcher subscription. The controller and subscription
resolve the same singleton; listing does not scan the event store. Like the
other subscription-backed listings, newly created pipelines appear once their
events have been processed, including startup's ENC, Paper Chart ESRI and Paper Chart CARIS pipelines.

## ENC, Landdata and Coast and Rock submissions

Upload each ZIP using multipart field `File` on `POST /api/v1/packages/repository`.
Use its returned URI in the body of `POST /api/v1/packages`.

```json
{
  "category": "CoastAndRock",
  "absoluteUri": "database://11111111-2222-3333-4444-555555555555",
  "importFromArchive": true
}
```

| Category ID | Short ID prefix | Required ZIP contents |
| --- | --- | --- |
| `ENC` | `ENC` | Root `metadata.json`, a nonempty `.000` dataset and a nonempty `.vld` report. The metadata includes an `aoi` WGS84 GeoJSON Polygon or MultiPolygon. |
| `Landdata` | `LD` | Root `metadata.json` and exactly one nonempty `.geojson` file. |
| `CoastAndRock` | `CR` | Root `metadata.json` and exactly one nonempty `.geojson` file. |

Metadata requires `title` and `source`. Optional fields are `shortId`, `refId`,
`createdUtc` (ISO 8601), `summary` (plain text) and `language` (defaults to `en`).
Omit `shortId` to allocate the next `PREFIX-NNN-YY` identifier. The ZIP is
retained as the original attachment. For ENC, package geometry comes from the
supplied footprint. DataCatalogue checks the presence of the dataset and report
and stores both as supplied. It does not interpret the report or validate the
chart. The sample ENC archive contains a synthetic S-57 cell and a placeholder
validation report.

GeoJSON uses two-dimensional WGS84 longitude/latitude. Point, line and polygon
geometries, their multipart forms, and collections are supported. The detailed
geometry is stored in the catalogue and its envelope becomes the package AOI.
Import limits are 16 MiB compressed, 64 MiB expanded, 64 KiB metadata, and
8 MiB for the standalone GeoJSON.

## Automatic pipeline bindings

Set `automaticPipelineIds` on `POST /api/v1/dispatcher/categories` using IDs
from `GET /api/v1/pipelines`. To replace the list, send
`PUT /api/v1/dispatcher/categories/{id}/automatic-pipelines` with the full list.

```json
{
  "automaticPipelineIds": ["the-first-pipeline-id", "the-second-pipeline-id"]
}
```

An empty array clears the defaults. Unknown IDs return 400 and duplicate IDs
are collapsed. The category read and list endpoints return the saved list.
Creation uses the category defaults it reads during creation and commits
the package and its initial binding events as one event-store batch.
Editing defaults affects future packages. Existing bindings can still be
removed or added through the dispatcher binding endpoints.

## WorkZone submissions

`WorkZone` identifies submissions originating from **WorkZone**, the case and
document management system. The category display name is **WorkZone**, with
catalogue short-ID prefix `WZ`. A package represents a submission from one source
case, optionally including registered documents, with a supplementary geographical
AOI for DataCatalogue routing and chart assessment.

This is a **DataCatalogue import ZIP contract**, not a native WorkZone export
schema. A producer maps the organization's source case/document metadata into
this contract and supplies the AOI. No WorkZone API, URL structure, internal ID
format or native geometry field is assumed. There is no live integration, source
case update or source permission synchronization. Existing DataCatalogue access
policies apply to imported packages.

Upload through `POST /api/v1/packages/repository` (multipart field `File`), then
create through the existing `POST /api/v1/packages` JSON endpoint:

```json
{
  "category": "WorkZone",
  "absoluteUri": "database://UUID-RETURNED-BY-UPLOAD",
  "importFromArchive": true
}
```

| ZIP entry | Content |
| --- | --- |
| `workzone.json` | Required UTF-8 DataCatalogue metadata object for one source case |
| `aoi.geojson` | Required supplementary WGS84 Polygon/MultiPolygon, Feature or one-feature FeatureCollection |
| `documents/…` | Optional included case document files, each referenced by a `documents[].file` entry |

Example `workzone.json` (all identifiers below are fictional):

```json
{
  "schemaVersion": "1.0",
  "category": "WorkZone",
  "title": "Harbour chart information case",
  "summary": "Registered correspondence and a decision submitted for chart assessment.",
  "caseNumber": "SAMPLE-2026-001",
  "caseId": "sample-case-001",
  "language": "en",
  "documents": [
    {
      "documentId": "sample-document-001",
      "documentNumber": "SAMPLE-DOC-001",
      "title": "Registered decision",
      "file": "documents/decision.txt"
    }
  ]
}
```

`schemaVersion`, `category`, `title`, `summary` and `caseNumber` are required and
must be nonempty. `caseId`, `language` and `documents` are optional. Language
defaults to `en`; source case/document IDs are opaque strings. No source creation
timestamp is invented. Additional metadata remains in the preserved original ZIP.

Document entries require a unique nonempty `documentId` and a nonempty `title`.
`documentNumber` is optional. `file` is optional: omit it for metadata-only
references. When supplied, it must identify a distinct existing file under
`documents/`, with exact case-sensitive spelling. Every included document file
must be declared. Document contents remain unchanged in the original ZIP and
are not interpreted by the importer.

| Source value | Catalogue mapping |
| --- | --- |
| `title` | `metaData.title` |
| WorkZone source system | `metaData.source = "WorkZone"` |
| `caseNumber` | `metaData.refId` and encoded description |
| `caseId`, document IDs/numbers/titles/file references | Encoded descriptions and original manifest |
| `summary` | HTML-encoded `descriptions` content |
| Catalogue identifier | Generated Nanoid plus `WZ-NNN-YY` short ID |

The generic response model and event schema remain unchanged. Source case
numbers are independent of catalogue short IDs; submissions are not upserts.
Repeated creates may produce multiple packages from the same source case.

Example supplementary `aoi.geojson`:

```json
{
  "type": "Polygon",
  "coordinates": [[[12.60,55.68],[12.62,55.68],[12.615,55.69],[12.60,55.68]]]
}
```

Complete polygons, including holes and separate parts, are stored as detailed
surfaces. Their rectangular envelope, recomputed after native projection, is
the catalogue AOI. Coordinates must be finite 2D WGS84 longitude/latitude values,
with closed nonzero-area rings. Other CRSs and antimeridian crossings are
rejected. Polygon topology is not repaired. This geometry is supplementary
submission data; it is not described as a built-in WorkZone case field.

Limits: 16 MiB compressed, 64 MiB cumulative expanded, 100 entries, 64 KiB
metadata and 8 MiB GeoJSON. Declared and streamed sizes are bounded. Unsafe
paths, symbolic links, duplicate archive paths and missing/duplicate/undeclared
document references are rejected. No files are extracted or remote links fetched.
Invalid archive input returns 400 before identity/geometry writes; missing uploads
return 404. The original ZIP and filename remain stored through `absoluteUri`.

Startup creates the WorkZone category and specification, then imports five
fictional case submissions from `Samples/WorkZone` in filename order through the
registered upload/create controllers. Each includes two clearly labeled sample
text documents, case/document references and a supplementary Danish AOI. Topics
include chart correction correspondence, survey documentation, a cable permit,
facility registration and harbour information. Samples exercise holes and
multipart polygons and participate in the existing geometry verification and
balanced random pipeline assignment. Fixtures are copied to build/publish/test
output. This corrected contract replaces the earlier working-area draft; no
migration of previously seeded ephemeral sample data is required.

Run on the existing Windows x64 .NET 10 / ArcGIS development environment:

```powershell
dotnet test tests/DataCatalogueAPI.Tests/DataCatalogueAPI.Tests.csproj -p:Platform=x64 --filter "FullyQualifiedName~WorkZone|FullyQualifiedName~InitializationAndSecurityTests"
```

## Startup sample data

`Program.Main` resolves `SampleDataInitialization` once in a startup DI scope
and calls `InitializeAsync` after building the app and before `RunAsync`.
Its constructor receives the DI-registered `DispatcherController`,
`PackageController`, `PipelineController`, the initialization-only `SamplePackageReader`
and logger. The sample reader creates API request models from the local fixture files;
all packages still go through `PackageController.CreatePackage`. Production
package types define how each archive is parsed. Startup creates the
`NoticeToMariners`, `GeneralSubmission`, `MarineAggregateExtraction`, `WorkZone`,
`ENC`, `Landdata` and `CoastAndRock` categories and imports their sample packages. Startup creates `ENC`, `Paper Chart ESRI` and
`Paper Chart CARIS` through `PipelineController.Create`. Sample category defaults
route ENC packages to ENC and route Landdata and Coast and Rock packages to
both paper-chart pipelines. Additional randomly chosen samples are manually
bound to one pipeline each so that half of the packages have at least one binding.

Bindings use typed package/pipeline stream names and persist their own ID.
Creation returns 201 and a retrievable binding URL; missing package/pipeline IDs
return 404, and an existing pair returns 409. A package can be bound to multiple
pipelines. `GET /api/v1/dispatcher/bindings/{id}` reads the saved link.
Pipeline IDs are logged at startup and can be read using
`GET /api/v1/pipelines/{id}`. Missing bindings/pipelines return 404; unexpected
store failures and cancellation are no longer disguised as missing records.

Every package receives an 18-character lowercase alphanumeric Nanoid, using the
same alphabet and length as Pipeline. This internal ID is used in routes, event
streams and geometry bindings. The human-readable identifier is stored in
`metaData.shortId`: published notice short IDs are preserved, while sources
without one receive `PREFIX-NNN-YY` using the category prefix and UTC year.
Duplicate short IDs return HTTP 409. Reservations belong to the singleton
`PackageIdentityService`, matching the lifetime of the current in-memory event
store; listing/subscription lag cannot cause duplicate allocations. A failed
pre-geometry create releases its reservation, although generated sequences may
have gaps. Restarting this development host resets the event store and allocator.

Package metadata contains `shortId`, `type`, `title`, `source`, `refId` and
`createdUTC`; there is no metadata `number`. The source notice UUID remains in
metadata `refId`. Title and source use the Danish description, falling back to
English and then the first description; source creation dates are converted to UTC.

Packages expose `descriptions` and `charts` as first-class properties in requests,
commands, creation events, projected state and responses. There is no `content`
wrapper or package-specific serialized document.

`descriptions` contains `PackageDescription` records with `partIndex`, `language`
and `description`. Notice mapping reads every `parts[].descs[].details` entry and
preserves its HTML unchanged as a string, with the source `indexNo` and `lang`.
Entries remain separate and in source order; repeated indices or languages are
not merged. Root notice descriptions still supply metadata title/source. General
submissions use `submission.json.description` with null part index and language.
No supplied descriptions yields null.

`charts` contains `PackageChart` records with `chartNumber` (text) and nullable
`internationalNumber` (integer), keeping each pair together. Missing, null or
empty source charts yield null. GeneralSubmission does not infer chart numbers
and leaves this property null. Other notice source fields are not retained as
package attributes; the original source remains identified by its source URI.

`POST /packages` does not accept a package `id`; it is generated by the server.
An optional published short ID belongs in `metaData.shortId`. Existing package
routes continue to identify packages by their internal `id`.

There is no invented severity mapping: the existing `ulong.MaxValue` default is
used, and display scale stays null.

### Marine aggregate extraction samples (Indvindingsområder)

The category ID is `MarineAggregateExtraction`, its display name is
**Marine Aggregate Extraction Areas**, and its identifier prefix is `MA`.
This describes seabed sand, gravel and stone extraction; it is separate from
dumping dredged material. Miljøstyrelsen describes the source layers at
<https://mst.dk/erhverv/groen-produktion-og-affald/raastofindvinding/raastofindvinding-paa-havet/kort-og-gis-data>.

The supplied ArcGIS Pro project is a collection/inspection workflow. Its notebook
fetches `https://api.raastofindvinding.dk/v1/extraction-sites`, exports MARIS
GeoJSON and projects it into its own file geodatabase. It also exports four WFS
layers from `https://wfs2-miljoegis.mim.dk/raastofpaahavet/ows`.
Neither the project, ArcPy, notebook nor file geodatabase is needed for fixture
parsing. The existing Windows/ArcGIS CoreHost requirements still apply to
persisting and retrieving the package geometry.

MA submissions use one ZIP per site. Each ZIP has this version 1.0 contract:

| File | Contents |
| --- | --- |
| `manifest.json` | Submission category, schema version, source URL, actual retrieval time and file references |
| `areas.geojson` | A WGS84 FeatureCollection containing exactly one site's geometry and properties |
| `documents/*.pdf` | Optional PDFs explicitly referenced by the manifest; retained in the original archive |

Example `manifest.json`:

```json
{
  "schemaVersion": "1.0",
  "category": "MarineAggregateExtraction",
  "sourceUrl": "https://api.raastofindvinding.dk/v1/extraction-sites",
  "retrievedAtUtc": null,
  "geoJsonFile": "areas.geojson",
  "documents": []
}
```

`retrievedAtUtc` is null when capture time is unknown. When known, supply an ISO
8601 timestamp with an explicit UTC offset (`Z` or `+00:00`). Packaging time and
permit effective/expiry dates must not be substituted for source retrieval time.
Manifest fields are submission metadata; site attributes remain solely in each
GeoJSON feature's `properties`. Unrecognized manifest fields are rejected for
version 1.0. No URLs are fetched during import, including permit links.

The ten `MA-01-*.zip` through `MA-10-*.zip` fixtures contain the first ten sites
from the supplied snapshot, with source properties and geometry unchanged.
They contain no downloaded PDFs. The original 141-site
`MARIS_Raastof_Live.geojson` remains a reference fixture and parser test input;
startup imports only the first ten ZIPs in ordinal filename order. It uploads
each ZIP through `PackageController.UploadFile` before calling
`PackageController.CreatePackage` with archive import enabled. Existing category
and pipeline creation still uses the registered controllers. The initializer
uses category defaults and sample bindings as described above.

| Source value | Package mapping |
| --- | --- |
| Site UUID | `metaData.refId`; exactly one site per ZIP |
| Number, name, optional subsite | `metaData.title` and description; area numbers are not assumed unique |
| Common / Auction / Builder | `metaData.type` |
| Authority | `metaData.source = Miljøstyrelsen / MARIS` |
| No published catalogue short ID | Server allocates `MA-NNN-YY` |
| No source creation timestamp | `metaData.createdUTC = null` |
| Polygon or MultiPolygon | Full `detailedGeometry.surfaces`, preserving parts and holes |
| Geometry envelope | Rectangular AOI; existing persistence projects and recomputes it |
| Permit dates, snapshot status, remarks, deadline value, volume ID, permit URL | HTML-encoded description; HTTP(S) permit URLs become links |
| Manifest provenance and PDF paths | Additional HTML-encoded description; PDFs are not extracted or linked as external resources |
| Original ZIP | Existing attachment repository, referenced by the package's `database://UUID` source URI |

#### Import through the existing API

1. Upload the original ZIP as multipart field `File` to
   `POST /api/v1/packages/repository` and retain its returned `absoluteUri`.
2. POST JSON to the existing `POST /api/v1/packages` route:

```json
{
  "category": "MarineAggregateExtraction",
  "absoluteUri": "database://<UUID-returned-by-upload>",
  "importFromArchive": true
}
```

Successful creation returns 201. The response retains the complete database URI
and the original archive filename. Severity and display scale may still be
supplied; geometry, metadata, descriptions and charts must be omitted because
they are derived from the archive. Existing explicit-geometry JSON requests
use the simplified AOI creation policy above when `importFromArchive` is false
or omitted. Archive import supports MA, WorkZone, ENC, Landdata and CoastAndRock. It does not
read client-supplied local paths or arbitrary HTTP URLs.

Missing uploaded archives return 404. Invalid manifests, geometry, file
references, conflicting input fields and size/path violations return 400 before
package identity or geometry writes. The already uploaded original stays in the
repository if creation fails, allowing inspection or another create attempt.
Uploading and creating are separate operations, as before; repeated create
requests create separate packages and are not a source synchronization/upsert.

`MarineAggregateArchive.ReadAsync` reads a ZIP in memory without extracting to
disk. Limits are 16 MiB compressed, 64 MiB cumulative expanded, 100 entries,
64 KiB manifest and 8 MiB GeoJSON. Header sizes and actual streamed sizes are
bounded. Unsafe paths, duplicate names (case insensitive), symbolic links,
undeclared files and missing referenced PDFs are rejected. ZIP entry names use
portable ASCII paths with forward slashes. The GeoJSON parser validates finite
WGS84 positions and closed nonzero-area rings, converts shell/hole winding to
Esri JSON, and does not repair polygon topology. Existing CoreHost dispatching,
geometry projection, transaction and event creation flow remain in use.

The source snapshot labels 42 sites `Aktiv` and 99 `Udløbet`. These labels were
calculated by the notebook when it ran; the importer does not assert that they
are current. The other supplied exports contain 19 common-area features,
5 auction permits, 18 builder permits and 264 potential/historical features.
They are deliberately not merged into the MARIS packages: layers can overlap,
their identifiers differ, and permit dates conflict (for example, Thyborøn
562-PA expires in 2024 in the MARIS snapshot and in 2034 in the builder WFS
snapshot). The potential/historical export also uses EPSG:25832, whereas MARIS
and the other three WFS exports use longitude/latitude.

To inspect these packages after startup, use
`GET /api/v1/packages?category=MarineAggregateExtraction&pageSize=200`, then
`GET /api/v1/packages/{id}/geometry` for the AOI and detailed coordinates.
The reference snapshot and ZIP fixtures are copied to build, publish and test output.

Live synchronization is a separate feature. Before implementing it, decide the
authoritative source and reconciliation rules, whether expired/missing sites
remain available, and whether one package represents a site or a source change.
The current sample initializer assumes fresh stores and is not a recurring,
idempotent import. The initializer verifies every sample geometry through the
package read path.

`PackageTypes/NoticeToMariners.cs` reads every geometry from every part and
converts GeoJSON into Esri JSON in WGS84. Notice sample creation explicitly opts
into calculation without a top-level AOI. The calculated AOI is a rectangle covering
the combined detailed geometry envelope in the target coordinate system.
Point-only/collapsed extents are expanded by 0.000005 degrees on each collapsed
side before projection so the AOI has positive area. Complete point coordinates
are grouped into a multipoint, line parts into a multipart curve, and polygon
rings into a multipart surface. Polygon shell/hole orientation is converted to
Esri convention without simplifying coordinates or dropping parts.

`PackageRepository.AddPackageGeometries` writes AOI/detail rows on the existing
ArcGIS dispatcher in one transaction, projecting into each destination feature
class. Single points use the point feature class; multiple points use pointset.
The actual destination shape type determines storage: a Point feature class
receives one row per coordinate, while a Multipoint feature class receives one
multipoint row. The supplied template's `main.pointset` is a Point class.
All references are retained in `DetailedGeometry.PointRefs`; `PointRef` is only
populated when exactly one feature represents the point details. Every point
row is associated with the same package through its attribute bindings.
Before assignment, geometry is checked against the actual feature class shape
type and rebuilt with the feature class's Z/M settings. When a 2D sample must be
stored in a Z-enabled class, the development Z placeholder is zero; missing M
values remain NaN. Logs include the source/target type and dimensional flags,
and any native write failure includes the package and table in its diagnostic.
The supplied context excludes the geodatabase itself, so a precise native-schema
failure cannot be reproduced without the runtime data. The method returns the
references used by the existing `PackageCreated` and `DetailedGeometryAdded`
events. `PackageState` now folds the already-defined
detail and severity events. `PackageState.DetailedGeometry` is one
`DetailedGeometry(PointRef, CurveRef, SurfaceRef)` record. These storage references
are internal; clients read coordinates through the geometry endpoint. The existing event's three reference
parameters remain available. An optional `PointRefs` collection carries all point
references through the command/event and replay; older events without it fall
back to their single `PointRef`.

Event storage stays in memory. Geometry rows use the disposable
`s100ed17.geodatabase` already rebuilt from ZIP by `Program`; the initializer
requires `Packages:Geodatabase` to refer to that file in the application output
folder. Existing ArcGIS runtime, archive and package archive-folder prerequisites
still apply. No SQL connection or migration is required. A fresh process rebuilds
the development data. The initializer assumes fresh stores and performs no stream existence lookups.
Creation actions retain their duplicate guards; calling initialization again in
the same process can therefore fail on an existing category or package.
Failures propagate and stop startup.

Example: `GET /api/v1/packages/00e4d439-a4fc-49cd-b0b1-0abcd35c9247`.
To add more development notices, add JSON files in the same source folder.
To stop sample loading later, remove the startup initialization scope in
`Program.cs`. This delivery does not add or change any test project.

## Notice naming and initial configuration

Use the following names consistently:

| Purpose | Name |
| --- | --- |
| One notice / domain record | `NoticeToMariners` |
| Package type / default category ID | `NoticeToMariners` |
| Category display name | Notices to Mariners |
| Sample collection folder | `Samples/NoticesToMariners` |
| Danish display name | Efterretninger for Søfarende |

`Notice` is singular for one item; `Mariners` remains plural because a notice is
addressed to seafarers collectively. Use `To` in identifiers rather than `2`.

Sample initialization creates the default category using the equivalent of:

```http
POST /api/v1/dispatcher/categories
Content-Type: application/json
```

```json
{
  "id": "NoticeToMariners",
  "displayName": "Notices to Mariners",
  "description": "Incoming Notices to Mariners packages."
}
```

Package creation uses the existing `POST /api/v1/packages` endpoint with
`category` set to `NoticeToMariners`. The category ID identifies the stream;
the display name is the human-readable label. Sample startup recreates the
in-memory data with these names; no stored-data migration is needed for this
development setup.

## How the pieces fit together

**Versioning.** `Asp.Versioning.Mvc` handles version selection; `Asp.Versioning.Mvc.ApiExplorer`
makes the versions visible to the API explorer. The explorer's `GroupNameFormat` of `'v'VVV`
produces group names `v1` and `v2`, which is what ties an operation to an OpenAPI document.

URL segment versioning is the primary strategy (`/api/v2/products`). The header
(`X-Api-Version`) and query string (`?api-version=2.0`) readers are also registered, so
clients can choose. `ReportApiVersions` adds `api-supported-versions` and
`api-deprecated-versions` response headers.

**OpenAPI.** Documents come from the built-in `Microsoft.AspNetCore.OpenApi`. One document is
registered per entry in `ApiVersions.DocumentNames`, and `OpenApiOptions.ShouldInclude` filters
each document down to the operations in the matching group. `ApiVersionDocumentTransformer`
fills in the title, version, contact, licence and the deprecation notice.

`GenerateDocumentationFile` is on, so .NET 10 lifts the XML doc comments on controllers,
actions and models directly into the generated documents — the `<summary>`, `<response>` and
`<example>` tags you see in the source are what shows up in the UIs.

**UIs.** Swagger UI and Scalar are both just viewers here; neither generates documents. Both
are driven from `IApiVersionDescriptionProvider`, so adding a version automatically adds an
entry to both version pickers. They are served only when `OpenApi:EnableUi` is `true`
(default: `true` in Development, `false` elsewhere — see `appsettings*.json`).

**Serilog.** Configured from the `Serilog` configuration section, so sinks and levels can be
changed without a rebuild. A bootstrap logger catches startup failures before the host exists.
`UseSerilogRequestLogging` collapses the per-request ASP.NET Core noise into a single enriched
event, including the resolved API version.

**Client cancellation.** `ClientCancellationMiddleware` runs immediately inside Serilog
request logging. If a downstream operation throws `OperationCanceledException` **and**
`HttpContext.RequestAborted` is canceled, the middleware marks the request `499`
(Client Closed Request) before Serilog completes its request log, without writing a
response body. Status-code pages are disabled for that request. Cancellation that is
not tied to a disconnected client, and unrelated exceptions even after a disconnect,
continue to the existing exception handling and are not silently suppressed. If
response headers have already started, they cannot be replaced with `499`; the
middleware still stops expected cancellation exceptions from propagating. No
controller, authentication, API contract or ArcGIS cancellation behavior changes.
See `docs/DC_CANCEL_01_VALIDATION.md` for verification and browser checks.

**HTTPS.** `UseHttpsRedirection` with a 308 (method-preserving) redirect, plus HSTS outside
Development. For production, configure Kestrel endpoints via environment variables or a
`Kestrel:Endpoints` configuration section rather than `launchSettings.json`, which is a
local-development-only file.

## Adding a version 3.0

1. Add `V3Text` / `V3` and `"v3"` to `ApiVersions`.
2. Add `Controllers/V3/` with `[ApiVersion(ApiVersions.V3Text)]`.
3. Mark v1 or v2 `Deprecated = true` when appropriate.

Nothing in the OpenAPI or UI wiring needs to change.

## Note on `Asp.Versioning.OpenApi`

Asp.Versioning 10 ships a companion package, `Asp.Versioning.OpenApi`, that replaces the
per-version `AddOpenApi(name)` loop and the `ShouldInclude` filter with:

```csharp
services.AddApiVersioning()
        .AddApiExplorer(options => options.GroupNameFormat = "'v'VVV")
        .AddMvc()
        .AddOpenApi();          // from the Asp.Versioning namespace

app.MapOpenApi().WithDocumentPerVersion();
```

It also adds sunset and deprecation policy links to the documents automatically. This project
does **not** use it, because as of the 10.0.0 release that package is still published as
`10.0.0-rc.1` (pending [dotnet/aspnetcore#66408](https://github.com/dotnet/aspnetcore/issues/66408)),
and a project skeleton shouldn't depend on a prerelease. Once it goes stable it is worth
switching to — the manual wiring in `OpenApiConfiguration` and `ApiVersionDocumentTransformer`
becomes redundant.

Note that with that package, `AddOpenApi(options => ...)` hands you a `VersionedOpenApiOptions`,
so transformers are registered through `options.Document.AddDocumentTransformer(...)`.



### Category queries and geometry references

Default categories are event streams created before packages. They are not
geodatabase rows. `GET /api/v1/dispatcher/categories` now returns their current
states directly from the in-memory event store, without waiting for the
background subscription. Categories created through POST are included as well.
`GET /api/v1/dispatcher/categories/{id}` reads an individual category. The old
`categoriess` routes remain aliases. Specification events are replayed when
reading category state. Sample startup creates categories before packages through the registered
controllers, without looking up streams before creation.

Package category values identify category streams; they are not SQL foreign keys.
The HTTP package creation endpoint rejects missing/terminated categories before
writing geometry.

Package and workspace metadata responses omit `geometryRef`. Package metadata
also omits `detailedGeometry`, which previously contained feature references.
Severity creation returns `201` with `{}`. Bindings and pipelines use the same
workspace response without coverage references. Geometry references remain in
internal state/events for replay; no event migration or storage change is required.
Read package coordinates through `GET /api/v1/packages/{id}/geometry` and workspace
coordinates through `GET /api/v1/pipelines/{id}/workspaces/{workspace}`.

### Editable sample workspace coverage

`Samples/Workspaces/ENC.json`, `Samples/Workspaces/PaperChart.json` and
`Samples/Workspaces/PaperChartCARIS.json` define the ENC, Paper Chart ESRI and
Paper Chart CARIS workspaces, respectively. Each file is an array of objects
with `displayName`, an optional `displayScale`, and `aoi` as an Esri JSON polygon
with `rings` and `spatialReference`. Names must be unique per pipeline.
Files are copied to build, publish and test output. Restart the application to
load edits; normal startup rebuilds the development stores as before.

```json
[
  {
    "displayName": "Copenhagen approaches",
    "displayScale": { "maximumDisplayScale": 1, "minimumDisplayScale": 19999999 },
    "aoi": {
      "rings": [[[12.3,55.5],[12.3,55.9],[12.8,55.9],[12.8,55.5],[12.3,55.5]]],
      "spatialReference": { "wkid": 4326 }
    }
  }
]
```

Initialization validates all samples through `PackageController.GetGeometry`
after import and before assignment. Every sample must resolve a nonempty AOI
and at least one detail group; a failed native lookup or incomplete geometry
stops startup with the sample identifier rather than leaving unusable samples.
All supplied notice fixtures contain source geometry. The additional sample
bindings are spread across the pipelines. Package choices vary each startup.

`GET /api/v1/pipelines/{id}/workspaces/{workspace}/packages` retains pagination,
ordinal package ordering and total matching count. Every item now includes
`packageId`, `shortId`, and `aoi`: the current simple AOI as an Esri JSON object
with its stored spatial reference, matching the package geometry read. Only AOIs
for the returned page are loaded; detailed geometry is not hydrated for this list.

Regression coverage is in `InitializationAndSecurityTests`,
`PackageGeometryReadTests`, and `WorkspaceAndRoutingTests`. It checks every
seeded package's coordinates, half-assignment counts, independent file-based
workspaces, absence of public storage references, and current AOIs after replacement.
Run on Windows x64 with .NET 10, licensed ArcGIS Pro, `s100ed17.zip`, and the
sample ZIP fixtures (binary fixtures are excluded from filtered context exports):

```powershell
dotnet test tests/DataCatalogueAPI.Tests/DataCatalogueAPI.Tests.csproj -p:Platform=x64
```
