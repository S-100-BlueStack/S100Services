# Popup actions

PC-CONTRACT-MAP-01 and its correction: ENC and live S-102 Main Map use the package map projection and read canonical package detail through targeted source reconciliation. Open, current popups repeat the read after the 30-second source cooldown; closed, superseded or hidden sessions do not initiate further reads. PC-CONTRACT-WORKFLOW-01 restores canonical ENC package commands using the same detail read; S-102 remains read-only. The older session described below remains for its legacy tests and deferred workspace paths. The current Main Map contract is documented in [data sources](../../dataSources/README.md).

The current shared popup-action presentation is FI-029, committed at
`dbc1466400d18b92d5589d8d7392bd27ae6be86c`. Historical package foundation
and normalized workflow notes describe earlier integration stages; where those notes
conflict with FI-029, this README and the current source-owned contracts take priority.
See [demo readiness](../../../../docs/demo-readiness-plan.md) for verification limits.

Analyze map popups may opt into the same three workflow action controls through a
page-owned, verified action provider. Analyze does not display Tools or borrow the
Main Map popup's backend synchronization lifecycle. Its sidebar has no mutation
controls, and unknown or stale graphic identities cannot authorize a workflow.

Popup actions are implemented as a custom DOM action bar instead of Esri `view.popup.actions`.
FI-011C keeps the established action lifecycle while resolving every selected Product through a
source-aware Product context before rendering or dispatching an action.

On the Main Map, the visible action bar provides one four-slot row for every resolved Product:
Pause/Resume, Discard, Send/Accept and Tools. Source-owned verified action state
controls authorization; unsupported mutations are shown disabled with explanatory
application-owned help. Source-aware Product context is revalidated before any
supported dispatch. Tools exposes only supported destinations.

The older Freeze/Send/Export/Cancel Export descriptors, state machines and API
contracts remain in the codebase for compatibility, but are **not** a second visible
popup action row. Their existence does not authorize these workflow actions.

## File responsibilities

- `features/products/domain/productContext.js` resolves a Graphic into the central source-aware
  Product context and owns the explicit compatibility-AOI adapter.
- `popupWorkflowActions.js` defines the shared four-slot workflow action descriptors and
  availability semantics.
- `popupActionConfig.js` resolves the current Product context and applies verified source-owned
  workflow availability/dispatch; unsupported actions remain disabled.
- `packageActionSession.js` owns verified ENC-package action reads and dispatch, with current
  package identity and session/generation checks. It is not a standalone Product fallback.
- `features/products/domain/productActionAvailability.js` remains the legacy domain capability
  boundary for the retained non-workflow operation contracts; it is not an authorization bypass.
- `popupProductActions.js` owns confirmation, API calls, notices, operation lifecycle, and post-action
  refresh for implemented capability-gated operations.
- `popupExportState.js` tracks popup-local export leaf state by deterministic Product identity.
- `popupActionDom.js` creates and reconciles top-level action button DOM.
- `popupActionHelp.js` binds popup-scoped hover/focus and Escape behavior to the shared
  `shared/ui/tooltips/helpTooltip.js` visual tooltip. The global delegated helper
  excludes popup-owned `data-popup-help` controls.
- `popupActionHelpText.js` keeps action descriptions short without changing authorization.
- `popupActionDropdown.js` creates the dropdown, keyboard, focus, Escape, and outside-click
  behavior; `popupActionHelp.js` owns its short tooltips.
- `createPopup.js` renders electronic Product popup content and subscribes to export and
  Product-operation state.
- `features/dataSources/map/createDataSourcePopup.js` selects the electronic popup for backend-refresh
  capable sources and keeps mock popups free of electronic requests/subscriptions.
- `popupExportConfig.js` creates declarative Edition/Update leaves from Product context.
- `popupExportContract.js` owns the source/capability/operation/specification dispatch guard.
- `features/data/api/exportApi.js` starts ExportEdition, ExportUpdate and CancelExport jobs through direct routes.
- `features/data/api/productJobApi.js` calls the job start and status endpoints.
- `features/products/services/productJobService.js` persists, resumes, and polls active jobs.
- `features/products/state/productOperationState.js` combines local operations with restored backend
  jobs.

## Product context resolution

The popup and action layers consume a resolved Product context equivalent to:

```js
{
  sourceId,
  productKey,
  identityKey,
  datasetName,
  productType,
  layerId,
  capabilities,
  workUnit, // Main-map package metadata; absent for simple/workspace contexts.
  exportConfiguration,
  graphic,
}
```

Registry-backed Products must carry matching Graphic attributes and layer metadata installed by the
data-source map adapter. Attribute-only or stale source metadata fails closed. UI code must not infer
a source from layer title, popup DOM, or dataset-name patterns.

The isolated legacy `compatibility-aoi` layer adapter is not a production source or fallback.
Main map uses one ENC-package representation through the existing S101 AOI contract.
The S57 AOI contract remains available for deferred workspace compatibility.

## Current action status

The accepted F7A presentation is retained by FI-029: 40px, square, icon-only controls,
public Calcite icon scale `m`, a single non-wrapping row, application-owned hover/focus
help and no competing native `title` tooltip. Send and Accept share one stable slot,
never appearing simultaneously. Product Collection remains in the popup header.

For an ENC package, live Pause/Resume and Discard are available **only** when the
current backend package action snapshot and session authorize them. Discard first opens
our shared confirmation dialog, with Cancel as the safe default. Neither cancellation
nor dismissing the dialog sends a mutation. Cancel restores focus to the initiating
control; mouse activation does not force the keyboard-focus indicator or pin a tooltip.
Keyboard activation retains visible focus and accessible help. Confirmation revalidates the current
Product selection and backend-authorized action before entering the existing
asynchronous package Discard/Worker flow. Send/Accept
remain disabled in ordinary/production operation; a separately configured, explicitly
local development simulation may present them but makes no backend mutation.
For a standalone or synthetic Product without a verified workflow action contract,
the mutation controls remain disabled. Analyze, Review and floating History navigation
is capability-gated under Tools. No package-specific session may be used as a fallback
for an unrelated source.

FI-029 supersedes the old simple-Product action list: all resolved Products expose the
same F7A-style Pause/Resume, Discard, Send/Accept and Tools row. For simple and mock
Products the current source contracts do not provide the verified action snapshot
required to enable mutation controls; those controls remain visible and disabled.
The existing Freeze/Send/Export/Cancel Export backend contracts remain intact but are
not used as substitutes for this workflow. Tools exposes source-supported destinations,
including Review when the Product context permits it.

Synthetic Paper Charts and S-102 definitions are retained only for explicit source-boundary tests.
They are no longer runtime-selectable or workspace-available. Their existing fail-closed ProductContext
and disabled Export contracts remain useful regression fixtures and still cannot dispatch electronic
backend mutations.

The popup-header collection action re-resolves the currently selected Graphic through Product context
before every add/remove mutation and guards both dataset name and source-aware identity. Selection
changes therefore cannot let a stale button mutate a different Product. Synthetic source fixtures may
exercise the same ProductContext-based Collection contract in tests. `Copy dataset name` remains
independent from Product Collection capability.

Unknown Product context or unknown capability fails closed and renders no backend-dependent action.
Product-search selection uses the same resolution and availability path and cannot bypass these
checks.

## Retained legacy Export contract (not displayed by FI-029)

Before FI-029, the separate popup action menu displayed `Export...` with `Edition`
and `Update` leaves. That menu is **not** part of the accepted four-slot popup UI.
The following direct API routes and internal dispatch contracts remain documented
for maintenance/regression purposes only; they must not be re-enabled in the popup,
used to implement Pause/Discard/Send, or treated as supported for an unrelated source.

### Electronic Products

The popup reads the current package status before enabling operations. Pause and Resume target
`PUT` or `DELETE /products/{packageName}/hold?productSpecification=S-101`. Discard and rejection acknowledgement use
`PUT /products/{packageName}/discard?productSpecification=S-101`. Send uses `POST /datasets/{packageName}/publications?productSpecification=S-101`.
Hold and ordinary discard require no request body. Rejection acknowledgement includes the exact rejected delivery IDs. The server pins the current build; publication retains its observed package precondition. A send job is verified against the package name and build ID while it is polled.

The retained export helper resolves the canonical package before posting to
`/datasets/{packageName}/exports?productSpecification=S-101`. Standalone S-102 export uses
`/datasets/{datasetName}/exports?productSpecification=S-102` and keeps its own workflow.

### Synthetic Paper Charts and S-102 fixtures

These test-only source definitions declare visible `Edition` and `Update` leaves with:

- `implemented: false`;
- no backend target;
- no handler;
- source-specific availability text.

The dropdown renders these leaves disabled. They cannot enter loading state, dispatch an API request,
create a notice, or block an unrelated Product. A future source can activate a leaf by supplying its
capability, handler ID, and backend target without changing popup DOM construction.

## Declarative Export contract

Export leaves keep these concerns separate:

```js
{
  id,
  label,
  operationKind,
  capability,
  visible,
  implemented,
  backendTarget,
  availabilityReason,
  handlerId,
}
```

`popupExportConfig.js` resolves the handler registry and creates UI descriptors. UI code does not map
source IDs to endpoints. `popupExportContract.js` remains a final direct-dispatch guard and currently
allows implemented Edition/Update leaves whose capability and specification match their Product context.

## Product action lifecycle

`popupProductActions.js` owns implemented action execution.

For synchronous mutations such as Freeze and Unfreeze:

```text
confirm
-> start local Product operation
-> call API
-> show notice
-> refresh selected Product
-> end local Product operation
```

For asynchronous Export, Cancel Export and Send simulation:

```text
confirm
-> reconcile backend-authoritative active jobs
-> start popup-local export state where applicable
-> enqueue backend job
-> persist job metadata
-> project job into external Product-operation state
-> poll GET /jobs/{jobId}
-> receive terminal status
-> remove persisted job
-> show success, warning, or failure notice
-> refresh affected Product data
-> end local Product operation
```

Product operations remain active until post-action refresh completes. This prevents stale
intermediate UI states.

## Persistent job tracking (legacy compatibility)

Active Product Catalogue jobs are stored under the established versioned local-storage key. On
application startup, the job service restores and polls persisted jobs, keeps conflicting actions
disabled, publishes terminal notices, and refreshes active route data. Backend active-job lookup
remains authoritative across users and computers.

## Product operation state

`productOperationState.js` combines local operations and external operations restored or discovered
from backend jobs. The normalized backend remains authoritative for job identity, specification resolution, locking,
version checks and execution guards.

## Work-unit Product metadata

Main-map package contexts expose a declarative `workUnit` with a primary member key and ordered
members (`key`, `label`, `exportStandard`). `popupProductMetadata.js` projects one column per member;
`createPopup.js` remains an arbitrary-column table renderer. For ENC-package the order is S-101,
then S-57. Related normalized `exportMetadata` can supply that member's candidate Edition, Update,
date and report links. The current exact AOI member supplies its status and public diagnostic.
An absent or invalid current status displays as neutral `Unknown`. An explicit cleared message
removes the diagnostic, even if the retained Export overlay still carries older error text.
Both members use normalized current Product metadata for their Product identity.
Simple/workspace contexts retain their existing single-column projection.

Package column presentation decorates only the Status value cell with the existing status palette.
The existing status text remains visible, unknown statuses stay uncolored, and theme text colors
remain inherited. There are no permanent Current/Candidate comparison columns.

`popupErrorDetails.js` owns one application DOM overlay per popup session. An Error button exposes
full plain text on hover/focus; click or native keyboard activation pins and focuses the overlay.
The overlay is outside the table layout, viewport-clamped and scrollable; text remains selectable.
Escape or Close restores trigger focus, while outside pointer dismissal does not steal focus.
Metadata-only signatures preserve controls/selected text during unrelated action/job updates.
Changed metadata closes stale details and restores a matching focused member control; disconnect
cleanup removes the overlay and its global listeners. No private Calcite/ArcGIS DOM is accessed.

The former standalone Freeze/Unfreeze, Send, Cancel Export and manual Edition/Update
controls are not exposed by the shared FI-029 popup row. Package actions are owned by
`packageActionSession.js` and may execute only when the backend session authorizes them;
Product-level compatibility routes are not substitutes. Package-aware Analyze/Review/History
navigation was enabled by F6A-F6D, with supported destinations under Tools.

Aggregate `Package.Status` owns map colors. F1 member-status matching and F2 mixed-status
CIM hatching are historical. The Main Map uses one status/activity option per package.

## Export state

Exports remain represented by two systems:

- `productOperationState.js` tracks a running Product export and backend-authoritative active job;
- `popupExportState.js` tracks popup-local leaf loading and scope conflicts.

The popup state API accepts Product context, source-aware identity, or the established dataset name.
Dataset names remain globally unique on the current contract, so dataset-based callers retain their
existing key. Source-aware identity is used when no dataset name exists. Loading is isolated by
Product, scope, and operation kind.

The existing scope-conflict model remains available for backend compatibility. The simplified UI no
longer exposes scope groups, but the `All` overlap rule is retained internally until backend contracts
replace it.

Source deactivation clears only popup-local UI state for that source. It does not cancel or delete a
backend-authoritative job.

## Cancel Export warnings

Terminal job responses may contain a safe backend warning. No legacy cleanup warning code is
assumed to be produced by the normalized CancelExport implementation.

The frontend treats this as a successful operation and shows a warning notice with the safe backend message.

## Popup action reconciliation

Open popups listen for:

- export-state changes via `onPopupExportStateChanged`;
- product-operation-state changes via `onProductOperationStateChanged`.

When relevant state changes, the popup reconciles the existing action buttons in place. Stable `calcite-action` elements retain their DOM identity while label, icon, loading, disabled state and dropdown configuration are updated. If a dropdown is already open, it is synchronously refreshed on the same anchor so remote job start and terminal refreshes do not collapse the menu. Keyboard focus is restored to the same enabled leaf when possible. The dropdown closes only when its action is removed or no longer exposes menu items. Subscriptions must be cleaned up when popup DOM is disconnected.

## Route refresh behavior

When a restored job reaches a terminal state:

- the main map uses the existing refresh service;
- Analyze reloads the current Analyze product set without a fullscreen loader;
- Dashboard refreshes the current range;
- Review reloads the current Review product set.

Direct popup actions continue to use their existing `afterResult` refresh callback.

## Analyze page

Analyze product actions remain in the product popup, not in the Analyze sidebar. The sidebar is reserved for analysis details, reports, XML and history content.

## Visibility boundaries

BE-105 is implemented. Product Catalogue no longer depends on browser storage to discover jobs started by another user, browser profile or computer.

`GET /jobs/active?datasetName={datasetName}` is the shared visibility source. Local storage and same-origin browser messaging remain latency and reload-recovery optimizations.

The active-job lookup is not an atomic enqueue reservation. The backend dataset lock remains the execution-time authority until a future atomic Product-operation registry is explicitly designed.

## Cross-tab job synchronization

Active job records are synchronized between same-origin browser tabs through local storage, `BroadcastChannel`, focus/pageshow/visibility reconciliation and a short fallback reconciliation interval. This keeps popup action availability responsive when a browser drops or delays a storage event. Cross-user and cross-computer visibility comes from the backend active-job endpoint.

Operation precondition failures are returned as `PRODUCT_OPERATION_REJECTED` with a backend-owned safe message, for example when a candidate is already ReadyForDistribution. Validation and execution failures retain the safe code/message supplied by the current backend.

## Backend-authoritative active job visibility (historical Hangfire design)

Active Export and Cancel Export jobs are now discovered from the shared backend through their existing backend operation identifiers with:

```text
GET /jobs/active?datasetName={datasetName}
```

The endpoint reads active Product Catalogue jobs from the existing Hangfire storage and returns only exact, case-insensitive product matches whose public status is `Queued` or `Running`.

Popup behavior:

1. opening a product popup starts an immediate backend reconciliation;
2. the popup repeats reconciliation while it remains open;
3. discovered jobs enter `productOperationState` as backend operations;
4. Export jobs are also projected into export leaf state;
5. conflicting actions remain disabled until the job is terminal;
6. normal `GET /jobs/{jobId}` polling owns terminal completion and notices.

Local storage, storage events and `BroadcastChannel` remain same-browser performance optimizations. They are not the source of truth. The backend active-job endpoint provides visibility across browser profiles, users and computers that share the same Product Catalogue backend and Hangfire storage.

Before any product mutation is dispatched, `popupProductActions.js` performs a backend reconciliation. If active-operation status cannot be verified, the action fails closed and no mutation request is sent.

## Popup-preserving map refresh

The main map refresh service now attempts an in-place GraphicsLayer reconciliation before using the full rebuild flow.

For structurally compatible refreshes:

- existing GraphicsLayer instances are retained;
- matching Graphic instances are retained by `featureKey`;
- geometry, attributes and symbols are updated in place;
- new graphics are added and removed graphics are deleted;
- the selected popup Graphic keeps object identity;
- the popup refreshes its product details through `popupRefreshBridge.js` without closing and reopening.

The existing full rebuild and popup restore flow remains the fallback when:

- the layer set or layer metadata changes;
- a layer index is invalid;
- a feature is missing a stable `featureKey`;
- duplicate feature identities are detected;
- candidate layer creation cannot use the in-place path.

The popup action bar is also retained during compatible refreshes. Action buttons are updated in place instead of being removed and recreated, preventing Calcite icons from flashing while still allowing real state transitions such as `Exporting...` to appear.

This keeps normal auto, manual and product-job refreshes visually stable while preserving the previous behavior for structural or integrity edge cases.

## BE-108A foundation and deferred producer design

BE-108A does not change popup action runtime at this baseline. The approved design is recorded in:

```text
src/ProductCatalogue/docs/be-108a-product-history-event-design.md
```

### Batch 1 boundary

The preserved Batch 1 foundation provides:

- application-owned `OperationId`;
- endpoint-specific Product History responses;
- additive explicit event normalization;
- deterministic `StateRecordId` association.

It does not connect terminal popup jobs to the audit lifecycle.

### Batch 2 boundary

The later producer/recovery batch connects Export and Rollback jobs to one public audit event per logical operation.

Canonical outcomes:

```text
Succeeded
Failed
SucceededWithWarning
RequiresManualReview
```

A terminal popup notice and a Product History event are separate concerns:

- popup polling owns immediate current-session feedback and route refresh;
- Product History owns durable audit visibility;
- an audit finalization failure after business success must not turn the popup job into `Failed`;
- reconciliation later completes the pending audit event.

### Identity

The future flow preserves:

```text
OperationId
JobId
CorrelationId
StateRecordId
```

`StateRecordId` participates in deterministic association, but an ID match alone is insufficient. A legacy entry is suppressed only for matching Export/Export or Rollback/Rollback types when the explicit outcome is `Succeeded` or `SucceededWithWarning`; failure/manual-review outcomes, missing or mismatched IDs, different operation types, and status/note entries remain separate. Frontend timestamp-based deduplication is prohibited.

### Execution and audit failure policy

Before irreversible side effects in Batch 2:

```text
pending audit event exists
→ ProductManagerExecutionStarted is set
→ audit ExecutionStartedAtUtc is persisted
→ business side effects begin
```

Pending audit creation failure stops the job before execution with a distinct safe audit-unavailable result. If the audit execution checkpoint fails after the Hangfire execution flag is set, business execution does not begin and the event is treated conservatively as `RequiresManualReview`.

Audit persistence must not replace the dataset lock, active-job visibility, or any future operation ownership registry.

### Reconciliation ownership

Planned Batch 2 configuration:

```text
Recurring job ID: product-history-reconciliation
Initial schedule: every 15 minutes
Dedicated queue: productmanager-maintenance
Initial host: ProductCatalogueAPI Hangfire Server
Future host: shared worker
```

Unknown Hangfire states remain pending and are logged; they are not automatically mapped to failures.

## Future external worker boundary (historical design)

The current frontend contract does not depend on the Hangfire worker running inside ProductCatalogueAPI. A later migration to the shared Hangfire API/worker application can retain the start, status and active-job HTTP contracts, provided the shared worker can execute the Product Catalogue job assembly and access the required ArcGIS, compiler, connection-file and filesystem dependencies.

An external worker migration must be coordinated with the planned atomic operation-registry work. The current local dataset lock and Hangfire monitoring lookup are not sufficient as a final distributed ownership model across independently deployed workers.

## Current Package status and error presentation

The Main-map package popup renders a dedicated **Package status** row from the current source
Graphic's normalized `workUnitStatus.packageStatus` (backend `Attributes.Package.Status`).
When the [map projection](../../dataSources/domain/encPackageMapState.js) identifies production,
the popup keeps **Package status** at Idle and adds **Activity** with the value In production.
The overlap subtitle separates the same two facts. The metadata signature includes activity.
Unrelated action changes leave the table and open diagnostics intact. Neither cue initiates
a request or implies a running job. Analyze read-only rendering stays separate.

`Ready` is the aggregate status, distinct from the S-101/S-57 Export Candidate state
`ReadyForDistribution`. The two-member Product metadata table remains in registry order; its
Status row contains the ProductState label, with `Unknown` for missing or unsupported electronic
Product status. Each member diagnostic uses the same member's current `Package.S101` or
`Package.S57` AOI observation. A verified Product Error or Rejected state keeps the error
disclosure; other public messages open `Status details` through the same hover, focus and
activation controls. The aggregate row uses the Package status domain and aggregate message.

Only the source AOI/targeted-status refresh updates the map-owned aggregate, members, symbols and
filters. Product-detail freshness does not rewrite map-owned status. An absent or unsupported
aggregate status renders **Unknown** and an unclassified neutral map symbol, not Idle. When the
aggregate is known, the old ProductState-based `Package workflow:` summary is suppressed to
avoid displaying two conflicting package statuses. The popup header and overlap-picker status marker
and subtitle also use this aggregate through the layer symbolization contract; ordinary Products
continue to show their own ProductState. Pause/Resume, send/accept, error dialog focus, Tools and
all other popup actions continue through existing session ownership.

## F5 package popup read freshness

`GET electronicproducts/{name}` supplies independent current S-101 and S-57
Products. Transport normalizers project them into `workUnitMetadata.members`;
initial ENC AOIs populate the same boundary from `Attributes.Package` current
member fields. The popup shows a Product row in registry member order. Missing
members stay missing; names are never derived. The matching Export overlay supplies
candidate versions, dates and validation artifacts. The current `workUnitStatus`
member supplies status and diagnostic regardless of Export availability. Only
Status cells are colored. Unchanged presentation retains the existing DOM and
error-details focus identity.

Connected package popups use `createWorkspaceFreshnessMonitor` with its 30,000 ms
default. They prime revision, read Product detail once, then check revision again
to catch a racing change. A failed initial detail read marks recovery required.
Unchanged revisions cause no further detail read; changed revisions are acknowledged
only after successful, current detail publication. Hidden documents suppress
periodic checks; visibility re-entry shares the monitor's in-flight check. Disconnect
destroys the monitor and invalidates pending detail completion. No additional focus
or pageshow listener is installed. Package popups do not register Product-job watches or job-triggered Product-detail
callbacks, and do not poll `jobs/active` or Hangfire jobs.

Detail publication allows only `workUnitMetadata` and `exportMetadata`. Package
aggregate/member map status, filters, symbols, contextual facets, geometry and source
identity remain under the Main-map source controller. Popup freshness can request
a targeted status read when it observes the drift described below. Global AOI reads
stay on the normal source refresh path (10 minutes). Non-package job discovery
and targeted Graphic refresh remain unchanged. F5 did not add mutations; subsequent package action
sessions enabled backend-authorized Pause/Resume and Discard. F6A-F6D enabled
package-aware Analyze/Review/History navigation; FI-029 preserves that boundary.

### F5 v2: normal source refresh and an open popup

The connected package popup registers a local callback on the existing
`registerPopupRefreshHandler` / `refreshOpenProductPopup` bridge. Stable Graphic
source reconciliation uses this callback to replace the popup snapshot with the
already-refreshed Graphic's AOI-owned state, including `workUnitStatus`, current
`workUnitMetadata`, identity and filter/display fields. This callback performs no
Product-detail or AOI request and starts no timer.

Only the session's last accepted `exportMetadata` is preserved if the refreshed
Graphic omits that field. An explicit replacement (including undefined/null)
replaces it. The retained overlay is local to popup presentation and is not copied
back into map/filter state. The existing revision monitor alone revalidates Product
detail at its bounded 10-second cadence. A local source refresh supersedes publication of an older in-flight detail result
without duplicating simultaneous detail reads. Metadata-signature rendering still preserves
focus and error controls on semantic no-ops.

Close/disconnect unregisters both the local bridge and freshness lifecycle. Delayed
publication checks connection, source/dataset/Product identity, layer/source object
identity, source visibility and Graphic membership using application state/public
collection APIs. An invalid local callback unregisters its session.

The original F1 member-status filtering and F2 mixed-status hatching are superseded.
The status/activity filter refines Idle while symbolization retains the aggregate.
F3 contextual counts and normal source-refresh ownership remain.

### F5 v3: shared publication generation

A valid package source-refresh publication advances the same `latestRefreshId`
owned by `createPopup.js` for targeted detail publication. A detail request begun
before that publication is rejected entirely: neither its current member metadata
nor its export/validation overlay is applied. The newer AOI snapshot and currently
accepted overlay remain visible. The bridge is still network-free and starts no timer.

A superseded detail returns false, so the revision monitor does not acknowledge
that revision. The next bounded check can retry; superseded initial reads use the
existing `requireRefresh()` recovery path and subsequent initial check. There is
still one in-flight detail read and no separate generation owner. All v2 source,
identity, connection and cleanup guards remain in place.

### External Product operations: AOI status drift

An external Product operation can change the package or member observations in Product detail
before the Main-map AOI source refreshes. An open package popup first matches the aggregate and
both declared member identities to the current AOI. It compares known `Package.Status` values,
corresponding member Product statuses and explicit diagnostics from the matching observations.
An omitted message provides no comparison, and an explicit clear can be compared to earlier text.
A verified difference requests **one targeted active-source reload**. The source controller owns
publication to the map and popup through the existing generation and stable-Graphic mechanisms.

Only connected, current popup detail results may issue this request. A map-owned
coordinator coalesces in-flight source requests, uses a 30-second retry cooldown
and skips disabled/loading sources or an already-running global refresh. Failed
source loads retain the existing map representation. No global AOI polling or
new backend contract is introduced: without an open popup, status converges
through normal auto/manual source refresh. The existing package-Discard action
uses its own full refresh signal rather than also requesting a targeted reload.

## Historical F7A v3 presentation boundary (superseded by FI-029 dispatch)

`packagePopupPresentation.js` is a popup-owned pure projection of a resolved
registry work unit, not Review state. It validates the current Graphic/source and
member identity. The actual action configuration returns the package branch before
reading Product-operation availability or constructing any Product mutation callback.

Each package descriptor separates `frontendSupported`, `backendAuthorized` and
`dispatchImplemented`. The live frontend supports presentation, backend authorization
is unknown, and dispatch is unconditionally false. Unexpected Graphic fields cannot
supply workflow authorization, paused state, send count or scheduling. No package
endpoint, DTO, storage, action simulator or confirmation flow is introduced.

An optional `workflowPresentation` argument exists only on the pure helper for
presentation fixtures and a future reviewed F7B adapter. It is never read from
Graphic attributes or passed by live popup rendering. Its verified identity, explicit
paused boolean, primary action, member identities and timezone-qualified timestamp
are validated; even accepted fixture inputs cannot enable dispatch. F7B must establish
run/generation identity and real backend authorization before introducing a dispatcher.

Pause/Resume shares the stable `package-pause-resume` slot. Send/Accept shares the
stable `package-send-accept` slot, selected only by an explicit optional presentation
mode. Production supplies no mode, so only Send is shown. IC-ENC responses, Product
statuses and candidates never imply Accept; an approved result does not require it.
Discard retains its package-only identity with the shorter name. All three package
controls are icon-only, and Tools keeps its right-side placement in one row. Package
rows reconcile by ID; ordinary Product rows preserve their original reconciler.
`popupActionDom.js` applies the optional package Tools current-session guard before
opening menus. Package navigation callbacks also verify the connected anchor and
current source. Existing Product callbacks and dropdown behavior remain unchanged.

`packagePopupWorkflow.js` reconciles a sibling below `.popup-section` using a
separate presentation signature. Source-owned `workUnitStatus.workflowStatus` is
shown only when the existing status lookup has a known label. It never becomes an
action permission or Pause flag. Detail still publishes only `workUnitMetadata`
and `exportMetadata`; source refresh owns workflow/member statuses. No new data
request, polling loop or generation owner is added.

The existing snapshot/current-generation checks guard both action and workflow
presentation. Invalid source, member identity or disconnected sessions stop freshness;
invalid package publication clears the session's DOM/error overlay and unregisters
the bridge. Same-state rendering retains action hosts, member table, error controls,
selection and Tools dropdown. Workflow-only changes update just the summary text.
`popupPackageActionDom.js` renders application-owned native buttons with public
Calcite scale `m` icons in square 40px surfaces, explicit accessible names and
`aria-disabled="true"`. Buttons remain
focusable for help, while click/Enter/Space are blocked and no dispatcher exists even
for forged configs. Hover and focus expose the same transient application-owned tooltip
and description. Package controls have no native `title`; unchanged or forced reconciliation
also removes obsolete native titles from reused controls. Tools and ordinary Product
actions use the same application-owned help; their sizing is unchanged.
Escape dismisses help without moving focus; removal/disposal unregisters its temporary
keydown/scroll/resize handlers. Same-state refresh retains focused controls and help.
The workflow footer is omitted when it has no meaningful information. Idle and missing
package-state placeholders are not displayed; a real non-idle workflow, pause or scheduled
send remains visible. The old permanent action explanation panel is removed. CSS uses popup theme tokens, square controls and
one non-wrapping row, with local horizontal scrolling only at exceptionally narrow widths.

## October 2026 demo: live Pause/Resume and Discard, simulated Send/Accept

The historical [demo action note](../../../../docs/package-demo-live-actions.md) records
an opt-in development simulation; it is **not** current deployment or demo setup
approval. Reverify the flag, source session and backend/Worker behavior before using
any mutation or simulation in a demonstration. Also verify the backend-owned contract
in the matching API baseline rather than assuming this frontend snapshot is sufficient.

This replaces only F7A's
**unavailable dispatch** boundary; icon row sizing, focus/Escape/help,
source-aware package identity, member data and Tools remain unchanged.

`packageActionSession.js` is the package-popup-owned action and request lifecycle;
FI-029 does not grant this session authority over standalone Products.
Pause/Resume and Discard require an authoritative backend package ID;
Send/Accept, when explicitly opted in through `VITE_PACKAGE_DEMO_ENABLED=true`
under `npm run dev`, only show a toast and toggle that same popup's primary
action. This historical toast-demo behavior is superseded by paired Send rules;
the development flag no longer authorizes Send or Accept.

### October 2026 follow-up: package action copy, incomplete tracks and Discard refresh

Package tooltips now describe normal workflow actions rather than demo plumbing.
Only the simulated Send/Accept notices state the demo boundary. The action
session distinguishes an unavailable API/current package from an existing
package whose member tracks are missing or still processing; absent server
permission still never installs a live click dispatcher. Missing members cannot
be synthesized from a dataset name or Graphic attributes.

After a confirmed Discard Worker success, the existing popup generation owner
invalidates old detail reads, clears its candidate overlay and performs one
targeted Product-detail refresh. The regular source-refresh event still updates
AOI-owned status and symbol data. The same popup, row and focus patterns remain;
there is no new timer or polling owner. A failed detail read warns without
undoing the successful Discard or reintroducing discarded candidate details.

### Popup help consistency (October 2026)

The package buttons, ordinary Product actions, Tools/Export menu entries, and application-owned
popup-header Copy/Collection buttons use `bindPopupActionHelp`. No native `title` is set on these
controls; the global title helper skips `data-popup-help` targets. Tooltip text is brief and
intended for normal operation; demo disclosure remains in Send/Accept notices only.

A single viewport-clamped tooltip is shown at a time. It follows the mouse with a small offset,
while keyboard-focus help remains anchored to its control. Tooltips cannot capture pointer events
or block hover on neighboring Tools/Export menu items. Tooltip state updates in place with action
changes and is disposed with its owner. Enabled Analyze, Review and History Tools items
use their visible labels. Explicit consequences and disabled or busy explanations still
use the shared tooltip, with hover bound to the menu node for native disabled buttons.
Escape follows the established menu-close path inside Tools. Non-interactive headings and empty action-bar
areas do not show tooltips merely because they have accessible labels. Product error triggers show
only the existing selectable error overlay on hover/focus, which can be pinned by clicking.

The change covers application-owned popup actions; ArcGIS/Calcite-supplied framework controls
are not modified through private component internals. It makes no change to backend eligibility,
workflow state, Product attributes or action dispatch.

### Targeted package-status reconciliation (October 2026)

A current popup compares the primary Product-detail status with the AOI-owned
S-101 member state. On drift it delegates to the Main-map source controller,
which fetches `GET /electronicproducts/{sourceName}/status` and validates the
same canonical S-101/S-57 package projection as the full AOI path. Only the
matching Graphic is updated; symbols, filters and popup reconciliation use
existing public application-owned boundaries. No geometry or full AOI list is
requested in this flow. An in-flight full source refresh, deactivation or
replacement supersedes a stale targeted result. Failed/partial responses do not
publish any status, and normal manual/periodic AOI refresh remains available.

`Package.HasActivePackage` is server-owned and never inferred from standalone
track errors. Missing packages suppress the package action read and controls.
If a package disappears between reads, the action endpoint returns an explicit
200 `actionsAvailable: false` response without claiming package absence;
backend authorization remains required
for every real mutation. The existing popup generation, focus, tooltip and
navigation semantics are unchanged.

## Unified popup action presentation (FI-029)

All resolved Product contexts use the same four-slot F7A-style action bar and stable keyed controls. `popupWorkflowActions.js` owns the shared action descriptors. `popupActionConfig.js` attaches live dispatch only through a verified source-owned session; unsupported controls remain focusable with explanation and cannot dispatch. The established `packageActionSession.js` still requires authoritative package identity and must not be invoked for standalone or mock sources. Backend Freeze/Export/Cancel Export modules remain in the codebase but no longer define a separate popup action row. Tools navigations remain capability-aware.

### PC-UX-POLISH-01B popup presentation

The status-tinted header keeps its existing copy, Collection and close controls. The 40 px action
slots use native medium Calcite icons, with Tools visually separated at the end of the Main Map
row. The Tools menu can open above the trigger when space below is limited. Analyze continues to
use its three page-owned workflow slots. A separate Package status band precedes the member table,
where report previews and downloads use aligned square controls inside the owning member column.

### FI-029 UI acceptance record (2026-10-26)

The shared four-slot action presentation was committed at `dbc1466400d18b92d5589d8d7392bd27ae6be86c`. The owner manually reviewed the existing ENC-package UI and reported no apparent popup regression. This is presentation/regression acceptance only: there were no standalone/non-package Products available for an end-to-end mutation test. Keep non-package Pause/Resume, Discard and Send/Accept disabled until the actual source-owned backend eligibility and dispatch contract is verified. Do not route the Product through a different source's package session or the previous Freeze/Export/Cancel Export workflow. See `../../../../docs/demo-readiness-plan.md` for current regression scope.

## November 2026 generated-response package Send (superseded)

The server action snapshot now exposes optional `CanSend`. When true, the existing Send control posts the exact active package ID to `electronicproducts/packages/{source}/send` and polls `electronicproducts/packages/send-jobs/{jobId}`. Both server modes must be Simulation; no development build flag is required. The distribute policy applies server-side. Current package/revision, Pause and candidate guards are repeated by the Worker and SQL reservation.

The session blocks duplicate actions while polling, aborts on teardown, invalidates the old snapshot after enqueueing and requests the normal source refresh on completion or uncertainty. It does not synthesize accepted state. The separate, backend-authorized Accept
operation is described below. Generated responses update the normal backend workflow; provisional outcomes stay pending. A development demo preference cannot override server send denial.

### Delivery permission after Resume

Resume reloads the authoritative action snapshot after the mutation completes. The Resume response contains only Pause state/control version, so the previous snapshot's `CanSend` cannot be retained: it was read while delivery was paused. Failed permission refreshes disable actions until a subsequent successful snapshot. Send continues to require explicit backend authorization and remains blocked during requests and after popup teardown.

The GUI integration test covers a PascalCase `GetActions` response with `CanSend: true`, both eligible members, the real Send click, exact package ID dispatch, job status polling and duplicate-click suppression. A newly opened popup must enable Send for this response. If deployed behavior differs, rebuild/redeploy the separate Vite frontend or restart its development server, then reload the browser; publishing the API does not build the frontend assets.

### Paired package sending

The shared action session used by Main Map and Analyze requires explicit server `CanSend`, Ready package status, no package error, and both matching eligible S-101/S-57 members. InTransit, Error, Hold, Idle, unknown status and a single eligible member cannot authorize Send. A development demo flag cannot override a denial. Resume continues to reload the authoritative action snapshot.

The API repeats these guards before queueing. The Worker validates both immutable exchange sets before one System DB transaction commits both permanently marked simulated deliveries, manifests, InTransit states and history. A local preflight or write failure leaves neither newly sent. Retrying the same committed Hangfire job resumes that pair without creating another send or rerolling captured responses. Generated provisional/final responses remain independent after both sends are committed.

Analyze retains its page-owned sessions, source/graphic identity checks, stale-request handling and mutation refresh lifecycle. Its successful Send refreshes the affected Product through the same owner as Pause/Resume/Discard, without publishing synthetic status to Main Map.

## PC-ICENC-01: Operator Accept using backend Acknowledge (November 2026)

The active Package popup keeps the established four controls: Pause/Resume,
Discard, a single **Send/Accept** slot and Tools. The backend action snapshot
at `GET /electronicproducts/packages/{sourceName}/actions` supplies the
`CanAcknowledge` permission. Only when that value is exactly `true` does the
third workflow control switch from **Send** to **Accept** and become eligible.
No additional Acknowledge button is rendered. The unchanged stable
`package-send-accept` ID retains keyboard focus across permission refreshes.
Ordinary Products, invalid Package identities and unverified permissions fail
closed. `CanSend` continues to control the Send operation independently.

**Accept is an operator-facing name for the existing backend Acknowledge
command**, not a client-generated provider approval. After confirmation,
`createPackageActionSession` dispatches
`POST /electronicproducts/packages/{sourceName}/acknowledge` with the exact active
backend `packageId`. In the verified `17ff8653` backend, the operation retires both
current candidates and resets both tracks to Idle, while leaving recorded provider
decisions and the prior published versions intact. It does **not** finalize the
accepted sibling in a mixed Accepted/Rejected result. The UI does not promise
publication through this endpoint or change the provider verdict.

The server requires `productmanager:manage` and rechecks Package eligibility.
Success requires the same `packageId`, `sourceDatasetName` and the backend's
Idle status. `403`, `409`, ambiguous receipts, stale popups and superseded
permissions cannot produce UI success. A successful operation invalidates the
old action snapshot and triggers the existing targeted Product/source refresh
without directly writing a new Graphic status. Analyze uses the same workflow
contract through its independently owned Product popup session.

**Updated backend eligibility (`946013f6`):** `CanAcknowledge` is now true only
for an exact, safe S-101/S-57 pair with at least one member in `Rejected`.
An internal SevenCs error, an outbound send failure or an Error-only pair no
longer grants this action. The server rechecks eligibility inside its
transaction. The frontend trusts the exact boolean and fails closed rather
than replicating ProductState rules.

The email review endpoint remains server-protected; never put the IC-ENC
operator key in browser JavaScript, Vite configuration or network requests.
See [IC-ENC integration gaps](../../../../docs/pc-icenc-01-backend-gaps.md).

## PC-UX-R10 - SevenCs validation report viewer

Verified VLD artifacts expose a **View report** action beside their existing download. The
[shared validation viewer](../../validationViewer/README.md) owns on-demand byte retrieval, structured findings, raw
text, filtering, and modal lifecycle. The current Product/member and artifact identities,
report availability, download behavior and the underlying view's lifecycle are preserved.
ZIP files and other report formats remain download-only.

R10 v2 uses a compact validation-file row inside each member column: **View report**
with an icon-only download for a verified VLD, and **Download ZIP** for a single
ZIP file. Exact filenames and download targets remain available through the
controls' accessible names and download metadata. Multiple VLDs or ZIPs retain
visible filenames to distinguish them. A single current member's exact
`{datasetName}-validation-summary.json` uses **Download summary**; its original
filename remains the accessible name, title and download filename. Other formats
retain filename links. Current detail links inherit their enclosing member's
identity during normalization, so the existing viewer can verify the exact owner.

## S-102 Main Map popup

The registry declares the read-only S-102 popup and fields: dataset, package lifecycle status,
published edition and published update, plus the current candidate edition when verified detail
contains it. The body updates from committed targeted and bulk
refreshes. The header Collection action revalidates the current Graphic and exact source-qualified
identity. The live popup does not start the retired standalone action or job session; all mutations
remain disabled by the source capability boundary.

### Canonical Main Map package actions

The canonical session consumes `AvailableActions` from the successful targeted Package detail
read, validates package and member identity, and keeps eligibility local to the open popup.
It reuses the 30-second source coordinator and requests a fresh detail before and after a
command, bypassing cooldown for these explicit reads, changed job authority, or a new popup
without a snapshot.
A changed action snapshot cancels dispatch. Backend admission still evaluates the current
package transactionally; there is no server-side expected-version precondition. The UI does
not retry a mutation automatically. A 202 receipt means queued work, not completed production;
204 confirms a synchronous command. Job observation follows the canonical contract below.

The existing toolbar slots retain their identities. Hold/Release replace Pause/Resume for
canonical packages; Acknowledge rejection closes the rejected package and retires all current
candidates. The shared `Acknowledge` enum also covers manual delivery decisions, which are not
implemented here. The bodyless command is offered only with explicit rejection evidence and
resolved transfers. Additional eligible primary operations are shown when needed, without
replacing the existing primary slot. S-102 remains read-only by registry capability.

### Scheduler-backed package actions (legacy)

The selected S-101 product status includes the exact package identity, authorized controls,
pause version and rejected delivery IDs. The package Pause/Resume control uses
`PUT/DELETE /products/{packageName}/hold?productSpecification=S-101`. Individual ENC member holds are not supported. Discard and Accept use `PUT /products/{packageName}/discard?productSpecification=S-101`; Accept supplies exact rejected delivery IDs only. Validate uses `POST /datasets/{packageName}/validations?productSpecification=S-101` when advertised.
Send enqueues publication for the exact package and polls the shared job.
The UI refreshes authoritative status after a command and keeps the selected
popup session and focus. These older action contracts describe the retained legacy implementation,
not the canonical Main Map popup. Neither current source dispatches them.

### Scheduler job observation and popup presentation

**PC-CONTRACT-JOBS-01:** canonical ENC Main Map uses the persistent Package job
contract described in [Backend contracts](../../../../BACKEND_CONTRACTS.md#canonical-main-map-job-observation-pc-contract-jobs-01).
The canonical action session owns detail and admission; the existing scheduler observer
tracks exact admitted IDs and discovers subsequent Package/member jobs. Job reads
verify PackageId, PackageName, CandidateId and member identity, then reconcile
authoritative detail on changed or terminal evidence. A failed detail reconciliation
retains newly discovered and previously reconciled job identities for retry without
publishing stale progress or granting authority. The ordinary 30-second detail clock remains; the independent
15-second job clock stops on teardown and suspends reads in hidden tabs. The first
Pending observation of an admitted ID reuses the post-command detail read. Unchanged
job observations do not force detail. Job issues never grant an action or override
aggregate/member statuses. No global map refresh or Scheduler availability claim.
S-102 remains read-only. The legacy session behavior described below is preserved
for compatibility consumers, not the current canonical contract.

Package and member statuses (or standalone Status) are the primary workflow display.
The canonical ENC Main Map popup shows current Pending and Running jobs in a separate
blue **Job status** summary row using the operation and member standard, where applicable.
This row updates in place, clears on completion, unavailable observations or teardown,
and does not replace Package status, Activity or member statuses. Legacy and Analyze
popups retain their issue-only presentation.
A compact **Job issue** row is shown only for exceptional observation feedback:
failed, cancelled or superseded jobs, unavailable job status, or a current server
warning. Pending jobs with `LongPending` show “waiting 5+ min” and add “no recent
claim observed” only for `NotRecentlyObserved`. Running jobs with `LeaseExpired`
show “execution lease expired”. These warnings identify the operation and any ENC
member standard. They clear when the observation clears. The row updates in place
without replacing metadata or focused controls. Successful job execution does not
establish successful validation or publication. Popup body text uses the application
font, normal-weight metadata values and medium-weight labels. Package status,
Activity and Job issue share the same summary-row label weight, inset and
right-aligned compact status fill. Activity reuses the blue production palette;
Job issue uses an amber attention cue rather than the authoritative Package error
color. Terminal issue text identifies the affected operation and, for an ENC
member job, the standard. Only recognized public failure codes add explanatory
text; otherwise the operation outcome is shown without inventing a cause.
The selected owner discovers active
work independently of Product freshness. ENC discovery uses the canonical PackageName
to include an unbound ExportDataset snapshot before Package receipt. When there is no
active Package, the popup observes only the source snapshot, without requesting
Package action status or granting Package actions. A validated Package status replaces
source-only observation; jobs of another Package generation do not establish ownership. A validated HTTP 202 starts exact-ID observation
and refreshes action eligibility in every mounted consumer of that owner. Newly
discovered active jobs and changes in their state or cancellation flag also refresh
authority; unchanged observations do not. Only terminal evidence requests the shared
`pc-package-action-refresh` for publication. The issuing session never retries a command.
Unresolved reads and active publication block Send while independently eligible actions
remain available when the refreshed backend snapshot explicitly allows them. A fresh
action snapshot is required after terminal evidence or recovery.
Closing the popup releases its subscription. Reopening discovers active work again.
Legacy Hangfire discovery and simulated Send examples above do not govern these sessions.

**Batch 4 contract update:** Current publication admission uses `AvailableActions` and the Windows `productmanager:distribute` policy, without an operator key. The existing publish route and operator rejection controls are unchanged. External decisions use `PUT /datasets/{datasetName}/publications/acknowledge?productSpecification=...`; exceptional transfer recovery uses `PUT /jobs/{jobId}/transfers/{deliveryId}/reconcile?datasetName=...&productSpecification=...`. These privileged evidence operations are not ordinary GUI rejection acknowledgement. Earlier operator-key and mailbox route descriptions above are historical, not current contracts. Automatic provider ingestion and a dedicated evidence/reconciliation UI remain outstanding.

### Canonical Package artifacts (PC-CONTRACT-HISTORY-01A)

The Main Map canonical ENC popup renders one Artifacts row aligned with the Product columns.
View report opens the verified VLD viewer, which owns the VLD download.
Each member lists other files by name in a floating Download popover, even for one file. It uses the verified detail already acquired by the
canonical action session; the artifact list is never an action-authority source.
The Product-scoped API may return historical files, so only matching CandidateId
records are shown. Existing authenticated downloads and the SevenCs VLD viewer
are reused; non-VLD files remain download-only. File labels remain explicit.

On initial detail, reconciled terminal job evidence and candidate identity/status/validation
result changes, request
one artifact list per affected member (all current members after terminal evidence). Unchanged verified observations do not
request another list, and unsuccessful artifact reads retry on a subsequent
verified detail observation. A map publication retains matching Product controls while detail is
rechecked. Removed members lose their controls immediately. Skipped detail during map reload retains matching files while command authority is revoked.
Failed detail clears links and
aborts outstanding reads. No new timer or job polling dependency. A same-state
external attachment change is observed on reopening or source/detail invalidation;
supporting-file editing and historical/IC-ENC integration are separate scope.
Artifact failures display "Artifacts unavailable", distinct from a confirmed empty
list. The metadata and job rows remain independently rendered.

When a global map refresh blocks a canonical detail read, the popup waits for
both refresh branches to settle before requesting fresh Package detail once.
Repeated skips share the same completion signal. Only the current popup can
restore actions from verified AvailableActions. Commands are never replayed.
