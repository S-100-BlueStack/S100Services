# Configurable Product data sources

The source registry owns source transport, normalization, identity, capabilities, filters/search,
workspace availability and active-source lifecycle. The [current contract review](../../../docs/normalized-workflow-frontend-adaptation.md)
records the normalized backend evidence and remaining limitations.

## Sources

| Source               | Production transport                                  | Capability boundary                                                                             |
| -------------------- | ----------------------------------------------------- | ----------------------------------------------------------------------------------------------- |
| ENC-package (`s101`) | `GET electronicproducts/aoi?layer=ENC`                | One Main-map work unit with capability-gated workspace navigation and package workflow actions. |
| S-57 (`s57`)         | `GET electronicproducts/{datasetName}/aoi`            | Workspace compatibility only.                                                                   |
| Paper Charts         | None                                                  | Synthetic registry fixture for explicit tests.                                                  |
| S-102 (`s102`)       | `GET electronicproducts/aoi?layer=BathymetricSurface` | Deployment opt-in. API-authorized popup actions, Product search and Product Collection.                   |

The [package foundation](../../../docs/enc-package-frontend-foundation.md) retains the technical
`s101` provider, S-101 dataset key, geometry and DisplayScale. Its declarative `workUnit` describes
the primary member and ordered metadata columns. No second Graphic or Collection store is created.
The package source has no popup Export leaves. A separate, verified package action session
owns live Pause/Resume and Discard when the backend authorizes them. Its `workUnit`
navigation capabilities allow package-aware Analyze, Review and floating History;
source-level capabilities for direct product-based workspace resolution are retained. Other simple sources
retain their existing contracts. Analyze, Review and Dashboard remain product-based surfaces.

Both popup sessions use `POST catalogue/{datasetName}?productSpecification=...`
only when the API offers `CatalogueDataset`. The S-101 request uses the canonical source name and
includes the displayed package ID. The S-102 request has no body. Its popup replaces Send with
Catalogue dataset when eligible. S-57 is registered with its S-101 package.

The package layer uses the backend aggregate `Package.Status` (the `EncPackageStatus` enum)
through `workUnitStatus.packageStatus` to determine its AOI color. Its polygon symbol has a thicker
outline, low-opacity fill and **no member-status stripes**. The Main Map filter refines only Idle,
using [the shared map projection](domain/encPackageMapState.js).
Unknown or absent Package status renders a dashed neutral symbol rather than assuming Idle.
Electronic single-Product sources retain their ProductState-based scalar symbols and Status
filter. S-102 uses a neutral footprint and its own external export status.
The previous [F2 mixed-status rendering foundation](../../../docs/package-mixed-status-rendering.md)
is historical and no longer represents runtime behavior.

The live `electronicproducts/aoi?layer=ENC` and targeted status endpoints provide the authoritative
aggregate and member states in `Attributes.Package`. The generic `electronic-aoi` normalizer projects
`workUnitStatus: { packageStatus, workflowStatus, members }` into application-owned attributes.
The aggregate and members also carry their own observed public diagnostic when supplied. An
explicit clear is distinct from omission for comparisons with corresponding Product detail.
`packageStatus` comes only from `Package.Status`; `workflowStatus` comes from top-level
`Attributes.Status`, and `members[].status` comes from each Export Candidate ProductState.
Member keys/order and transport mapping remain registry-owned. Both candidate status and candidate
error messages remain available to the popup, without changing map colors.
Contradictory package/member identity rejects the payload before publication. Geometry, source
identity and GraphicsLayer/MapView remain unchanged; no duplicate package layer is created.
The isolated compatibility layer adapter is not registered, persisted or used as a failed-source fallback.

## Registry and identity

Source definitions carry loaders, normalizers, layer definitions, identity strategies, filtering,
search, export leaves and content permissions. Feature modules consume these capabilities rather
than branching on source names. A Product identity is `{ sourceId, productKey }`. A dataset name is
the transport and display name. Legacy workspace links use the unqualified name for supported
electronic Products. Missing or duplicate stable keys reject a source before commit.

Electronic workspace availability uses the declarative `workspace.resolution: "targeted-product-aoi"`
contract rather than requiring a bulk loader. Analyze/Review keep the lightweight Product-name list
and resolve each selected Product through `electronicproducts/{datasetName}/aoi`; its returned
`ProductSpecification` is authoritative. S-57 has no Main-map loader. Catalog/force paths also avoid
bulk AOI calls. Deployment configuration and ambiguous identity still fail closed. Generic fixture
providers retain their own catalog loaders independently of Main-map selection.

## Lifecycle

Each source has a monotonic generation and AbortController. Loading and candidate layer preparation
happen before a guarded synchronous commit. Only a committed generation publishes filters/search,
Collection reconciliation, source state and persistence. Disable/reset invalidates pending work first.

Compatible source layers and Graphics reconcile in place by stable feature identity, preserving
popup/menu DOM. Structural replacements reconcile only the currently open selection; closed or
replaced sessions never reopen later. Scale visibility bindings follow the current layer set. Runtime
source changes rebind scale visibility without republishing compatibility-derived filter/search state;
compatibility publication remains owned by compatibility load/refresh boundaries.

Targeted Product status drift reads coalesce and throttle by normalized source/Product identity,
not just by source. Separate Products can refresh concurrently against one committed source operation;
each accepted change advances the visible generation without invalidating another pending Product.
Full source reload, disable, reset and destroy still supersede pending targeted reads through their
source-operation context. Only the current Graphic with matching authoritative identity is updated;
failed/missing/ambiguous Products are not replaced with another source's data.

Failed active refresh retains the previous representation, filters and search index. Failed initial
activation leaves no partial representation. Candidate layers are discarded on failure or supersession.
Source removal closes owned popup/hover state, clears that source's filter/search state and removes
its Collection items without cancelling backend jobs. Reactivation fetches fresh data.

Startup and refresh coordinate independent lookup/source outcomes before publishing completion. A valid
restored selection that resolves to no enabled available source selects exactly one eligible
selection-persistable source using the registry's default and definition ordering. Session-only sources
remain valid first-visit defaults but are not restored-state fallbacks. Recovery runs only during
controller initialization;
disabling the final source remains valid for the rest of the current session. A newer source-selection
mutation supersedes an older in-flight startup activation and owns subsequent persistence. Normal
controller persistence records registry-ordered `requestedEnabled` selection intent, so another source
that is still loading is not dropped; failed explicit activation is rolled back before that intent is saved.

## Filters and Product search

Each active provider has independent fields, facets, selections and counts. The package declares
**Package status / activity**, Display scale and Usage band. Single Products keep **Status**,
Display scale and Usage band. The ENC projection matches normalized member keys and dataset
names against the current mapping. One valid Exporting (9) or Validating (10) observation
under aggregate Idle (0) produces In production, even before an active snapshot exists.
It can represent reserved work and gives no evidence of a running Scheduler. Other aggregates
retain precedence. The top-level workflow state and detail overlays cannot establish activity.

Defaults exclude only the remaining Idle packages. Ordinary Products keep their ProductState
Idle (1) exclusion. See [saved filter migration](../map/filters/README.md#supported-dimensions).
The final AOI error-only preset remains deferred pending an authoritative classification/policy.
Product search result identity is `[providerId, productKey]`; layer identity identifies the current
representative Graphic, not a separate Product. Product search indexes committed active Graphics only. It does not fetch the workspace catalog or
activate sources. Geographic Locator remains independent.

Navbar Data sources and Filters use the existing coordinator, public Calcite controls and common
Escape/outside-click/focus lifecycle. No private shadow DOM or animation-dependent state is used.

## Persistence

Source state keeps `productCatalogue.dataSources.v1`, now schema 2:

```json
{ "schemaVersion": 2, "initialized": true, "enabledSourceIds": ["s101"] }
```

New visits use configured available defaults. Version 1 migration retains previously fixed S101
and removes the retired Main-map S57 selection. Retired synthetic fixture IDs can remain in
older persisted payloads but cannot become active because runtime registry construction no longer
enables those definitions. Production S-102 uses the stored selection key `s102-bathymetric-surface`
and the runtime source ID `s102`. An unavailable S-102 deployment discards its saved selection
when restoring. A schema-2 all-off selection remains valid in-session; the next startup enables
one available selection-persistable registry fallback. Session-only synthetic fixtures are never FI-031
restored-state fallbacks. Known configured-out sources retain intent and cannot be activated while
unavailable; unknown IDs are sanitized. If no eligible source is available, startup truthfully remains
all-off. Reset still uses deployment defaults. Nothing copies a combined source identity into two
standards. An old S57-only selection is sanitized and the existing empty-selection startup recovery
enables `s101` when eligible. Failed loading preserves requested package intent for retry; deployments
with no eligible source remain empty. No schema or filter-provider identity change is required.

Filter state remains separate at `pc.attributeFilters.v3`, schema 2. The old fixed S101 provider's
filter state migrates to s101, never s57, with explicit new state taking precedence. Pending state
survives temporary activation failure. Authoritative source removal clears its filter intent.
Production S-102 uses the dedicated `bathymetricSurfaceStatus` dimension. Old mock `status`
filters cannot match this dimension.

## FI-031 manual acceptance

FI-031 was manually accepted in the browser on 2026-09-17 at `c1ed794374e56383a7362f3eadb2d16b07dfdb17`. The accepted behavior keeps zero enabled Product sources valid for the current session, then recovers an explicitly empty restored selection to exactly one eligible selection-persistable registry fallback on the next full startup. A later reload preserves that recovered selection instead of expanding back to all defaults. Existing non-empty restoration, ordinary source activation/deactivation, source refresh, Filters, Product search, popup/Product Collection, Preferences, Theme, Scale hiding, keyboard/focus behavior, and light/dark presentation remained unchanged in the acceptance pass.

## S-102 deployment and Main Map behavior

The default build exposes ENC-package as the default Main Map source. To test live S-102 locally,
set `VITE_ENABLE_S102=true` and `VITE_API_BASE_URL` to the test API URL, then run `npm run build`
without enabling mock data sources. Vite development mode serves the S-102 fixture. For a deployed
build, use the existing API base URL and Windows access policy. Open Data sources and enable
**S-102**. Reset to defaults returns to the configured ENC-package default. Remove the opt-in and
rebuild to remove the live source from deployment.

Each initial selection, reactivation or existing active-source refresh uses one bulk
`BathymetricSurface` AOI GET. The geometry is the backend's WGS84 rectangular footprint for
display, navigation and overlap. The normalizer requires authoritative dataset ownership,
specification and valid geometry. It preserves dataset spelling and extension and compares
trimmed, uppercased names within this source. A malformed or failed refresh retains the committed
rows. An empty successful response removes them. Other active sources publish independently.

The popup shows the Product name, external status and a positive candidate edition when supplied.
The same eight status labels drive the source's filter facets with no default exclusions. Absent
or unsupported status is **Unknown**. **Submitted** describes the backend export projection.
Candidate edition is the export revision's edition. Product Collection is session-only and uses
the exact source-qualified identity. S-102 has no ENC workspace or report dispatch.
The configured live popup uses standalone AvailableActions and shares its existing 15-second
clock with dataset-scoped job reads. Routine job progress and success do not add a separate row;
exceptional job feedback remains visible. The development fixture opens no live session. A change
of dataset, source or export owner retires prior tracking. No Package fallback is supported.

The popup header uses shared status tones through the registry's optional `readStatusHeaderColor`
projection. Idle, Exporting, Error and Ready for distribution reuse their ProductStatus header
colors. Sending and Submitted reuse the InTransit tone, while Delivery needs review uses the
amber Hold tone. These are visual references only: the external status, label, filters and
permissions remain unchanged, and Submitted does not imply acceptance or publication. Unknown
keeps the existing neutral header fallback. The neutral footprint, overlap marker and sorting
are unaffected.

Keep the production build disabled until owners verify a sanitized nonempty AOI response,
canonical identities and geometry, and effective isolation of delivery mode provenance. The
current API selects the latest delivery without an active-mode filter. If environment isolation
cannot be proven, production activation requires a separate backend projection decision.

## Synthetic fixture boundary

The application runtime no longer enables Paper Charts or S-102 mocks in Development or through a
Vite build flag. `createDataSourceRegistry()` defaults to authoritative sources only. Tests may opt
into the retained synthetic definitions by explicitly constructing the registry with fixture options.
Explicit fixture construction
selects the synthetic S-102 definition instead of the production definition, even with the opt-in
flag configured. Main-map and workspace bootstrap use the production registry.

## Content and exports

Simple-source Edition/Update leaves are registry configured; the package declares no leaves. Backend product resolution owns specification,
mapping, version and candidate checks. User-facing S-101 remains distinct from the backend S100
metadata alias. Cancel Export keeps its presentation while using public CancelExport operation identity.

History and validation use separate `visible`/`implemented` content permissions. Electronic History
preserves BE-108A IDs/Events; diagnostics use public artifact history/download routes. Unsupported
sources return unavailable content without electronic API requests. No Batch 2 producers are added.

## PC-UX-R02 automatic refresh cadence (2026-11-11)

Main Map coordinates the compatibility AOI and enabled source refresh pipelines
with one 2-minute timer. Concurrent manual, package-action and automatic full
refreshes remain coalesced; an automatic tick in a hidden tab is deferred,
then retried once when the tab is visible again. Turning off Auto Refresh
cancels its timer and any deferred attempt. These rules do not add full
workspace refreshes to Analyze or Review; they use incremental freshness.

## Main Map panel presentation

The Main Map selector wraps source labels alongside the independent switches. Status text
and loading indicators remain below each label. The panel scrolls on short viewports so
the source rows and Reset to defaults action remain reachable.
