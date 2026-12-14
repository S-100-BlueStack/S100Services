# DataCatalogue Architecture

## Current ownership

- The app shell composes the live Main Map and Package Assignment workflows
  with explicit live and mock sources. Domain decisions and API normalization
  belong to the owning adapters, services and shared API modules.
- Main Map Work Scope connects Packages and Workspace visibility. The map
  feature owns the existing ArcGIS views, layers, geometry and labels. Package
  Assignment owns Process binding drafts and shows backend-derived saved
  Workspace matches on its own map. The live preview owner tracks unsaved
  additions outside binding drafts and publishes to an Assignment-only
  layer. See [live scope](FEATURE_WORKSPACE_SCOPE.md)
  and the [Workspace map README](../src/features/map/workspaces/README.md).
- In Main Map Package Details, the left panel owns contextual actions and
  Package History. The right overlay shows the selected Package's read-only
  metadata. The history loader owns independent read and profile lifecycles.
  The backend owns event identity, actor capture and retention.
- Package Assignment owns the live search input and paginated list. The
  shared catalogue client sends explicit `q` and the service validates the
  acknowledged server page. Result changes retain the independently guarded
  selected Package, map and binding draft. The information panel's compact
  Details and History tabs share that committed selection. History has its
  own lazy request lifecycle and reuses the established profile enrichment.
  See [Assignment search and information](../src/features/assignmentPage/README.md).
- The [tracker](PROJECT_TRACKER.md) records acceptance and current priorities.
  Dated notes below describe changes in their delivery context. The preserved
  mock workflow retains its separate Feature/Work stream domain.

## JOB-01 - Compilation status in Binding streams

The in-memory event store projects the latest committed bind and the latest
status envelope per Workspace in its round. Stream appends update this
projection with retained event envelopes under the existing store monitor.
The stored `Binded` event GUID identifies the round, including older events
and automatic assignment at creation. Unbind ends that projection, and a
later bind starts a fresh one. Truncating the current bind removes round
evidence. The contextual revision is SHA-256 over an unambiguous JSON tuple
of canonical context IDs, bind GUID and optional last status event GUID.
Comments, other Workspace changes and Package content stay outside the token.

Membership keeps the existing native spatial matcher, assignment index and
page hydration. An internal bind global position travels with the captured
row. The current projection must match that exact position before returning
status. A missing or changed round invalidates the membership page; overview
retains its unavailable Package evidence for that Workspace. Each returned
page performs one bounded batch under the event-store monitor, with constant
projection lookups per row, no history replay, no extra native read or
dispatcher entry, and no directory read. Reads remain eventually consistent
with the catalogue projection across requests and pages.

Status acquires the shared geometry edit gate before the assignment gate,
validates authoritative Package and Pipeline streams, and runs the existing
native coverage/intersection check while both gates are held. Neither gate
owner acquires the other. The STA action does not wait on either gate. The
store monitor is acquired only for synchronous lookup and append, outside
the awaited dispatcher action. The append checks the contextual revision
under that monitor and submits the actual current Binding stream version.
A concurrent change in another Workspace or a comment can advance the
stream without creating a contextual conflict. Acquire with cancellation
and release both gates in reverse order. Automatic assignment is published
atomically with a new Package ID and uses a new Binding stream. There is no
existing Package Native AOI or assignment to race on that creation path.
These guarantees are process-local. See the [status and History contract](BACKEND_CONTRACTS.md#job-01-be-01---contextual-compilation-status).

The frontend catalogue service normalizes membership and mutation evidence.
It maps API `open` to internal `todo` and carries the opaque revision on each
contextual row. The Job store owns publication, pending writes, reconciliation
and the existing full-catalogue refresh. A write retires earlier list reads
and captures the revision observed by the user. Pending writes on separate
rows settle independently. A verified receipt updates the matching row and
retains its current metadata without an extra catalogue, coverage or AOI read.

Conflicts and unconfirmed writes share a read of the affected Workspace's
complete membership after the writes already dispatched in that scope settle.
New members use the existing bounded metadata loader. Failed verification
retains previously loaded rows and blocks the affected action until verified.
Scoped results leave the full catalogue refresh time intact. Confirmed membership
changes use the existing selection, visibility, color and AOI owners.
The current Package History view is invalidated on committed changes and
refreshed lazily when the timeline is closed. Assignment and Main Map share
the v5 reader and contextual event rendering with Discard/Reopen readback.

## DC-PACKAGE-EDITOR-BE-01 - Authoritative metadata edits

The controller opts into one Package stream snapshot for current metadata,
creation evidence and revision. The application service applies the category
policy and submits one conditional event batch. The store checks the expected
version, head event identity and retained creation prefix under its existing
append lock. The editor folds the committed events for its response.
Package search continues to use the current subscription projection.

The creation events establish the original Package. A Severity event counts
as initial only if it was committed with creation. The in-memory store retains
this append boundary with its stream records. Edit events share an operation ID
when one save changes metadata and Severity. History derives field differences
in revision order using retained events. The original source is represented
by its pre-existing name/reference, with source bytes managed by the import
or upload path. Editor operations perform no geometry or attachment I/O.
See the [edit contract](BACKEND_CONTRACTS.md#dc-package-editor-be-01---edit-package-metadata-and-severity)
for the deployment gate and storage prerequisites.

## DC-PACKAGE-EDITOR-DESCRIPTIONS-BE-01 - Ordered description snapshots

The editor formatter negotiates the request version and reads strict raw JSON.
The description policy checks category and snapshot eligibility, then resolves
indices within the revision-protected Package snapshot. New text encoding
runs only for supplied text. The same conditional append can commit metadata,
Severity and the immutable description event in order. State replay and
the Package catalogue subscription project the current raw descriptions.
The creation event remains authoritative for Original.

Package History records a reference to prior description evidence in stream
revision order. It sorts and pages with retained bindings, then bounds and
materializes the selected description changes. Actor profile scope still
uses the real event identity. Version 1 History explicitly conflicts on
affected streams while the version 1 metadata/Severity edit remains valid.
See the [version 2 contract](BACKEND_CONTRACTS.md#dc-package-editor-descriptions-be-01---version-2)
for error shapes, size rules and isolated rollout.

## DC-PACKAGE-EDITOR-BE-02 - Sparse geometry edit ownership

The Geometry Editor captures current and creation references from one
Package stream and uses the same revision generator as Details. The native
dispatcher owns geometry reads, topology checks, replacement planning,
transaction-local readback and staged-row removal for equivalent content.
Reference-only clear and restore reuse the retained reference set. The shared
geometry write gate serializes PATCH with public legacy PUT. The conditional
append checks the exact stream head and version. The PATCH receipt uses the
acknowledged event and readback coordinates. The subscription retains its
existing ownership of catalogue and Workspace projection.

Native rows and events commit in separate stores. The API records bounded
diagnostics for staged rows on uncertain or rejected appends. History v3
projects compact evidence from the event without native reads. Read the
[geometry contract](BACKEND_CONTRACTS.md#dc-package-editor-be-02---sparse-geometry-editing)
for provider restrictions. The user reported Windows x64/CoreHost acceptance
at `f309b6f4`.

## DC-PACKAGE-EDITOR-FE-02 - Shared revision and scoped projection

The Assignment pencil opens one modal. The Editor session owns a paired
Details and geometry context, a separate draft per panel, the opt-in geometry
Original read, and one serialized mutation lifecycle. Each Save commits its
own draft. A new revision requires one sibling context read and full preimage
and capability proof before a sibling draft can carry forward. Review has
separate views for the acknowledged base, the fetched state and staged work.
An uncertain write has one automatic readback pair per attempt.

The Editor map owns a separate MapView and graphics. The display waits for
current geometry and MapView readiness independently of Sketch, and fits the
stored AOI after the first successful publication. The two editing scopes are
Simplified AOI and Detailed geometry. Point, curve and surface ownership
stays internal to Detailed geometry; server permissions determine editable
tools and graphics. Completed Detailed changes share one undo stream, while
active operations retain native Sketch undo. The sparse policy keeps raw
preimages upstream of the display and has no polygon union or calculated AOI
preview. The server decides stored precision and computes explicit AOI
operations. Detailed geometry More actions lists explicit permitted clear and
restore actions for Points, Curves and Surfaces without a separate target selector.
Imported read-only descriptions span the Details pane; their sanitized tables
scroll in dedicated containers.

The confirmed geometry receipt retires older display work for the canonical
Package. Any actual geometry change invalidates both History consumers.
Only an actual stored AOI change or an unresolved AOI-capable write marks
spatial projections for reconciliation. Assignment updates saved Workspace
matches separately from the binding draft. Main Map uses its existing
membership refresh on return and checks affected identities using the
authoritative binding read. A lagging or failed projection keeps the last
confirmed geometry. The individual geometry GET revalidates a receipt using
the captured event-stream state and bypasses the browser cache. Assignment and
Main Map share receipt identity across MapView recreation. A current 401, 403
or 404 from the individual geometry route revokes that Package's cached
receipt and retires its selected graphics and in-flight preparation in both
maps. A superseded response cannot revoke newer acknowledged geometry.
Coverage pages retain their own authorization and consistency boundary.
Revocation removes any AOI substituted from the selected geometry receipt
while preserving independently sourced coverage. An interrupted Save can publish
current geometry from the coherent recovery pair while the local drafts and
unconfirmed outcome stay in review. A verified no-op produces no mutation-driven
invalidation.

## DC-PACKAGE-EDITOR-FE-01 - Assignment edit ownership

The Package Editor owns a fresh raw edit context, a sparse draft and the
lifecycle of a conditional write. Assignment retains its committed binding
baseline and draft. A validated edit receipt updates metadata on the existing
selection in place and leaves spatial selection with the Assignment map
owner. Search retains server-owned pages, ordering and counts even when the
selected Package is absent. The Original tab uses the selected edit context.

Both History consumers share the event parser, loader and renderer. Recorded
before/after values render as text. Matching operation identity, actor and
full-precision UTC time establish a relationship only when the two distinct
events are loaded. Each consumer owns its normal cursor and profile lifecycle.

Assignment and Main Map protect confirmed metadata from a lagging list per
canonical Package. An affected listed Package can use one bounded detail
confirmation in the existing refresh. A successful detail may supersede a
receipt. Agreement between a projection and a subsequent authoritative read
retires the guard. Metadata return joins the existing Jobs refresh owner;
membership invalidation remains owned by binding changes.

## DC-PACKAGE-EDITOR-DESCRIPTIONS-FE-01 - Version 2 consumers

Assignment selection, the Editor and both History views require the version
2 acknowledgement. The Editor session holds ordered raw current and original
snapshots independently of Details presentation. Description drafts reference
entries in the captured revision and send plain text only for explicit
replacements and additions. A restore drafts the original indices in
creation order. Snapshot validation and receipt checks belong to the shared
domain and API layers. The dialog owns input and sanitized previews.

A conflict or interrupted response retains the base, draft and readback
separately. Explicit Reapply requires matching ordered current and original
description preimages for dirty description commands. Discard description
changes lets the user keep their other edits and review the fresh state.
Changing the revision in the review never submits a write.

Both History views show stored descriptions as inert text and correlate
two or three distinct compatible events already loaded on their existing
cursors. History restores expanded evidence before restoring its scroll offsets
during paging and profile enrichment. Main Map carries the reading position
across store renders for the same contextual Job and Package, using the existing
keyboard focus recovery for the equivalent disclosure control. Assignment and
Main Map metadata guards compare ordered entries and raw projection values
alongside the wire timestamp. These updates preserve
the existing binding and map owners. See the
[Assignment README](../src/features/assignmentPage/README.md) for user-facing
draft and comparison behavior.

## WorkZone import in Package Creator

Live composition supplies the archive service beside manual creation. One
category request and one creation session serve both modes. The WorkZone
descriptor in `archiveDraft.js` defines the supported category, guidance
and preflight. New categories require separate verified mappings and tests.
The session retains the File, upload receipt, creation evidence and read
error in memory. A pending stage owns its continuation. Deactivation retires
unfinished archive work and disposal cancels reconciliation. A dispatched
write may still commit. Only explicit confirmation discards a dirty selection
or abandons uncertainty.

The shared client sends multipart or exact JSON. The archive service checks
receipts and normalizes Package data. The page renders text and sanitized
descriptions, disables Sketch and reuses the same basemap and stored
geometry overlay. No map readiness dependency applies to import. One
catalogue revision follows a confirmed or uncertain Package attempt.
Returned bindings drive membership invalidation, with conservative refresh
for incomplete evidence. Upload and recovery reads never increment it.

## DC-CREATOR-EDITOR-02 - Manual Package Creator

The shared navigation owner mounts Creator lazily and applies the existing
Back/Forward and leave-decision generation to all three live workflows.
Creator owns an in-memory draft and a single create/reconciliation session.
The map feature attaches the ArcGIS Sketch web component to the existing
Creator MapView and owns separate sketch, draft and committed graphics. The
shared API client owns credentials, redirect handling and exact JSON parsing.
Its dedicated create method emits only a validated unsigned integer as raw JSON.

The app increments a Package list revision for confirmed or uncertain
creation. Assignment consumes it only on a successful current list page, at
the existing filter and page. Creation with returned Process bindings and
unknown outcomes also invalidate the existing membership revision. Main Map
reuses its accepted return refresh and bounded Overview. A direct Creator
route defers Workspace startup until Main Map is opened. The first dirty return
can start with the fresh Overview in one generation. A clean return uses
normal startup. The Creator has no independent membership loader.

## DC-CREATOR-EDITOR-03 - Creator geometry and draft ownership

DC-CREATOR-DUAL-GEOMETRY-01 extends the CE-03 Sketch controller. The
Creator opens in Simplified AOI. An editing switch selects which draft
uses the editable GraphicsLayer and which tool set Sketch exposes. The
map draws separate, muted graphics for the other draft in a layer beneath
Sketch. Visibility affects the map and Fit. One controller owns both
accepted snapshots, operation settlement and draft validation. It restores
fresh editable graphic identities on layer changes and completed Undo/Redo
to isolate old events. The bounded histories belong to the controller and
are independent of each other and the native operation-local stack.

The map adapter prepares WGS 84 coverage and separate detail groups. The
request assembler sends the drawn Simplified AOI and optional details
regardless of the current editing layer. When manually drawn coverage is
absent, Creator automatically selects calculation using valid details and the
CE-03 nested fallback on the existing calculated request path. The map
renders the fallback on a separate read-only preview layer. The same create session and stored
geometry overlay handle the receipt and readback. The creation service
and repository select the supplied polygon or the explicit calculated
policy. The stored AOI drives Workspace membership.

The request assembler owns the fixed `GeneralSubmission` ID and checks it
against the existing complete category read. The page owns that read's
lifecycle, conditional field indicators and focus. The manual creation
service maps explicit validation paths from definite rejections. The page
shows known errors beside fields and keeps general messages in the
submission status.

## DC-CREATOR-EDITOR-04 - Coordinate entry

The Creator feature owns the text editor, explicit format/order selection,
field feedback and leave protection. Its dependency-free coordinate parser
validates bounded WGS 84 input and normalizes a single exterior ring. The map
feature constructs editable XY shapes in the actual view reference and owns a
separate transient coordinate preview layer with source-order labels. Preview
and Add use the same detailed adapter preparation and complete prospective
combination, including the existing response display budget. One token locks
native Sketch and the controller's competing mutations; no second draft or
history stack is introduced. Add records one accepted detailed change; preview
and rejection leave both accepted drafts unchanged. Fit may target the temporary
preview while it is present, and invalidation aborts its navigation. No coordinate
text, preview labels or unaccepted geometry enter the create request. Existing
manual coverage priority, calculated fallback and stored readback remain unchanged.

## OWNER-01 - Live Workspace responsibility

Eventuous owns Pipeline structure and Workspace coverage references. The
Dispatcher geodatabase stores current responsibility in `surface.locked_by`.
The ArcGIS STA dispatcher serializes conditional comparison and edits in one
transaction. Overview and detail can include ownership with existing geometry.
Membership-only reads do not request ownership. Legacy lock events replay
without supplying current ownership. See [the scoped contract](BACKEND_CONTRACTS.md#owner-01---workspace-responsibility).

The live Main Map injects the narrow catalogue lock service into a per-map
controller. Public ArcGIS popup visibility and selected Workspace scope drive
its read lifecycle. The controller schedules the next poll after each
completed read, and a successful explicit Package Refresh joins or starts the
active lock read. Closing, hiding, leaving Main Map or changing selection
retires reads, profile publication, polling and takeover confirmation.
CustomContent can be recreated without starting another read. The latest
content binding owns button input. Profile enrichment uses a bounded,
short-lived in-memory cache indexed by scope and owner. The fixed Calcite
confirmation is attached to the document body and references the CustomContent
action by element. The content binding owns the overlay and its listeners.
Recreation, detachment or an invalid anchor retires the exact confirmation
token without extending the lock-read lifecycle. Dismissal uses the event's
composed path and focus checks use the root of each control.

The controller keeps an in-flight write guard per scoped Workspace across
popup closure and MapView reset. It reconciles a settled write only if that
scope is active and retires older reads before writing. The app preserves
healthy geometry and selection during manual refresh. The lock resource is
independent of catalogue ownership summaries, Package History, Workspace
membership and the Assignment map.

## DC-MAIN-MAP-HOVER-01 - Transient Workspace highlight

The live Workspace renderer supplies its layer and current graphic membership
to the existing map hover controller. The live View appends ProductCatalogue's
named yellow highlight style to its built-in options. A coalesced frame queue
keeps one SDK hit test in flight. Work Scope, geometry replacement, catalogue
refresh, navigation and native popup selection retire obsolete results. The
first eligible hit defines the Workspace, and the same compound identity as
native selection suppresses hover at that position. The controller removes
only its own highlight handle, and hover has no catalogue service dependency.

## DC-MAIN-MAP-SYNC-01 - Binding invalidation and Main Map refresh

The live Assignment service reports binding write outcomes and differences
observed by authoritative binding preflight or readback. The session passes the
previous active Pipeline IDs when recovering saved state. Comment responses and
the confirmed Save indicator have their own lifecycles. The app connects the
service callback to the live Job store and starts a refresh only when an accepted
return has pending membership invalidation. Home keeps the existing panel
visibility. Explicit Packages navigation shares the active load and keeps its
existing panel-open behavior.

The store owns the pending membership revision, in-flight request and successful
acknowledgment. Invalidation cancels an older Jobs read. A dirty generation
bypasses the startup Overview snapshot and reuses the PERF-01 bounded loader,
even when it first has to join an in-flight startup catalogue prerequisite.
Only the successful current generation publishes fresh Workspaces and contextual
Jobs and acknowledges its revision. The app uses that publication for Work Scope,
counts and the existing geometry consumers. Failure, navigation cancellation
and disposal cannot acknowledge the revision. Manual Refresh and Retry use the
same path. Removed contextual selections clear when the new catalogue publishes.

A successful read reflects the available backend state at read time. A timed-out
binding mutation may still land later. Use Assignment's saved-change recovery
and the Main Map Refresh action to check again. Package History retains its
separate Refresh action when the same Package's Details stay mounted.

## COMMENT-03 - Direct Package decisions

The Package stream records Discard with its reason in one event and Reopen in
its own event. History and the read-only reasons popup use actual event IDs
for optional AD profiles. A Package decision and a Process binding comment
cannot reuse the same operation UUID. Both paths check the other kind under
the shared mutation gate. Expected-version writes and the retained-binding
guard protect the Discard decision even during concurrent bind attempts.

Assignment owns direct Discard/Reopen, binding Save and read-only recovery
through one session mutation slot. A clean, authoritatively unbound Package
can be discarded from its reason popup. Explicit Reopen is a direct action.
Selecting a Process for a Discarded Package still makes regular Save
verify Reopen before binding. Direct decisions confirm exact history evidence
and current status, update the list, and leave binding membership and
availability untouched. Uncertain decisions preserve the submitted reason and
operation UUID until readback or retry.

Synchronous, version-aware decision projection provides the status used by
filter, count and page. Active bindings still determine Main Map membership.

## COMMENT-02 - Main Map binding-comment reads

Live Packages uses an independent availability owner keyed by exact
`(packageId, pipelineId)`. An accepted Jobs publication supplies the loaded
binding pairs before Work Scope and list filters. Workspace contexts of the same
pair share availability. A visible list starts batches of up to 200 pairs with
at most two in flight. Hidden workflows defer reads. Jobs publication sequence
and binding revisions guard against stale batch and first-page responses.

Assignment reports confirmed, possibly committed and newly recovered comments
for the affected binding independently of membership and Save feedback.
Comment-only return refreshes dirty pairs in the accepted snapshot. Mixed
return follows the existing membership refresh and its new binding snapshot.
A late append can be rechecked through Assignment recovery or Main Map Refresh.

The read-only viewer uses one manual native popover positioned at the contextual
row's comment button. The stable host sits outside list replacement. The native
top layer lets the popover sit beyond panel overflow. Positioning follows the
anchor across scroll, resize and list replacement, and closes when the anchor is
no longer visible. The viewer loads one filtered page at a time. Scope and
profile requests have their own cancellation. Only a verified first page for
the selected binding can update its shared availability.

## COMMENT-01 - Binding comment ownership

`BindingCommentsController` uses the existing catalogue policy and captures the
actor through `PackageHistoryActor`. `PipelineAssignmentService` shares the
existing assignment mutation gate with bind/unbind and routes new comments
through `BindingCommandService`. The aggregate checks activity and uses
its expected stream version. Replay advances the version without changing
binding activity, membership or assignment timestamps. The in-memory store
indexes operation UUIDs to their binding streams for retries. The existing
Package history snapshot reads comment events alongside binding history and
supports the same event-scoped profile lookup.

`catalogueService` validates the wire payload. `liveAssignmentServices` owns
paged comment reads and independent binding/comment writes. The session owns
the Package selection, request lifetime, saved comments and draft state.
On a comment Save, explicit checkbox edits rebase onto current bindings so a
remote unbind cannot be reversed by typing a comment. New comments go only to
confirmed active bindings. Uncertain appends stop the batch and retain the
original UUID and text until read-only reconciliation or an explicit retry.
The row renders saved text through native text nodes and keeps its draft
textarea mounted. The comment state stays outside the binding record consumed
by the map and does not affect the Main Map startup lifecycle.

## DC-PACKAGE-TIMELINE-04 - Optional directory enrichment (2026-11-25)

`PackageHistoryController.GetProfile` authorizes the same read policy as History
and resolves an event via `PackageHistoryService.FindEvent`, including historical
binding streams. `ActorProfileService` owns a bounded, process-local cache and
same-account single-flight, and limits synchronous Windows directory operations.
`IActorProfileDirectory` isolates the AD implementation and permits deterministic
tests. `ActiveDirectoryActorProfileDirectory` resolves the recorded qualified
account to a SID and reads only `displayName`/`thumbnailPhoto`. No ambient request
identity flows into the directory worker. No profile enrichment at startup, during
history page reads, mutations or replay. No event changes or separate persistence.

`createCatalogueService.packageHistoryProfile` uses the existing API transport;
`actorProfile.js` validates the response. `createPackageHistoryLoader` owns both
history and profile generations; the history snapshot is published first, and
at most four asynchronous profile requests enrich distinct full accounts for
that selection. Refresh/older pages and selection/disposal invalidate obsolete
profile reads; profile updates do not publish Job/map state. `createPackageHistory`
renders text and a native image with a public Calcite icon fallback, preserving
its scroll region and existing keyboard controls. No external image origins or
browser persistent cache are used. Profiles are current directory data only.

---

## DC-PACKAGE-TIMELINE-03 - Actor capture at the mutation boundary (2026-11-25)

The API captures authenticated account names in `PackageHistoryActor` at
controller entry and passes a value explicitly through the owning application
services, commands and aggregates. The direct atomic creation/binding path uses
that same value. The optional event `Actor` is immutable history data, not
aggregate state or an ambient request identity consulted during replay. Known
startup initialization uses explicit internal controller entry points and the
`System` marker, not a fabricated Windows principal. No new auth flow or writes
are required. History maps actors from committed payloads only.

The existing frontend normalizer preserves `actor`; `createPackageHistoryLoader`
formats only its display label and keeps the original identity. The native
history component renders it as text and sets the original name as a tooltip
when shortened. The map, status actions, history request lifecycle and layout are
unchanged. The separate directory enrichment service introduced in TIMELINE-04 is optional,
bounded and cached; it does not block writes or alter historical identity. Retention remains
owned by the event store, not a parallel history repository.

---

## DC-PACKAGE-TIMELINE-02 - Authorized Package history read (2026-11-25)

The accepted timeline presentation in `features/jobs/ui/createPackageHistory.js`
now renders committed history, not the historical preview fixture. The existing
`jobList.js` Details owner supplies the canonical Package ID from its contextual
Job. `createApp.js` wires `catalogueService.packageHistory` only into the live
workflow through `createJobsOverlay.js`. The historical mock workflow is unchanged.
`shared/api/packageHistory.js` validates and normalizes the paged wire contract.
`features/jobs/services/createPackageHistoryLoader.js` owns history selection,
request generation, cancellation, single-flight loading, pagination and display
mapping. A same-Package contextual selection reuses the mounted history state.
Back, replacement of the Package, missing selection and teardown invalidate
obsolete reads. History responses update the history component only; they do
not emit Details/map changes or reload the metadata/assignment services.

The component uses a native read-only timeline, the accepted medium-weight
heading and bounded scroll area. An independent refresh and continuation/retry
control expose loading, empty, unavailable and failed states without inventing
entries. Loaded events can be retained with an explicit warning after failure.
The right information overlay, Package Assignment, mock status actions and
Compilation/QC preview remain unchanged.

The API `PackageHistoryController` delegates to `PackageHistoryService`.
`InMemoryEventStore` indexes historical Package-to-binding stream identities
under the existing append lock and snapshots the Package stream and related
binding events atomically. This is an index, not a separate event log or a scan
of all catalogue events. The service projects known events, orders by UTC domain
time, stream revision and event ID, and returns a bounded page. It optionally
resolves current Pipeline names through the existing projection, not as historical
names. The response is scoped to the existing catalogue access policy and excludes
raw payloads. The service intentionally targets the current in-memory store;
replace its read implementation when a durable store is adopted. TIMELINE-02
introduced no new writes; TIMELINE-03 adds attribution to the existing writes
without changing the store. See
[BACKEND_CONTRACTS.md](BACKEND_CONTRACTS.md) for the wire contract.

---

## DC-PACKAGE-TIMELINE-01 - Historical history design preview (2026-11-24; superseded by TIMELINE-02)

`features/jobs/ui/jobList.js` mounts `createPackageHistoryPreview` only in
live contextual Details, below the existing status actions and facts. The
preview uses `features/jobs/ui/createPackageHistory.js` for a semantic,
read-only list and `features/jobs/mock/packageHistoryPreviewData.js` for fixed
fictional display examples. The generic list accepts already ordered and
formatted presentation entries, not backend DTOs. It renders strings as text,
with optional context, and does not own requests, persistence or domain mapping.

The existing Job Details selection and render lifecycle remain authoritative.
The scroll viewport participates in existing `createJobsFocusRecovery` through
its contextual Job focus identity. Scroll position is restored only for the
same currently mounted contextual Job on rerender; navigation or unavailable
selection removes the preview. CSS in `styles/jobs.css` bounds the independent
history scroll viewport without changing the map or overlay layout owners.

No actual audit events are read, generated from current state, or written. The
preview explicitly identifies fictional examples and unavailable history. Future
integration must map verified canonical Package history through an owning
service/adapter, reuse the list presentation, provide truthful async states and
preserve the existing contextual Job identity. The right information panel,
Package Assignment, historical mock workflow and QC preview remain unchanged.

---

## Frontend presentation terminology (2026-12-14)

Process supersedes the live label introduced by DC-TERMINOLOGY-WORKSTREAM-01.

The user-facing Process/Processes concept maps to the existing backend
Pipeline. Workspaces remain Workspaces; the Main Map workflow is Packages and
its internal work items remain contextual Jobs. UI labels, ARIA names and
application-owned display/error messages use Process. The service/adapter
layer retains all Pipeline methods, route segments, query/payload fields and
identifiers, including the `(packageId, pipelineId, workspaceId)` tuple. No new
normalization, requests, layer ownership, persisted settings or filters are
introduced. Backend-supplied display names, IDs and diagnostic text stay verbatim.
The historical Feature/Work stream mock prototype and its `WorkStream` symbols
are not a live Pipeline and are intentionally preserved. Older dated entries
below may use their original UI vocabulary; technical Pipeline references
remain valid. See [FEATURE_WORKSPACE_SCOPE.md](FEATURE_WORKSPACE_SCOPE.md).

---

## DC-PACKAGE-QC-01 - Work mode design preview (2026-11-24)

`features/jobs/ui/createPackageScopeControls.js` owns the native Compilation/QC
radio group and its unavailable-filter notice as presentation-only state. The
controls remain mounted independently of the dynamic Pipeline/Workspace options;
`createJobsOverlay.js` already hides the entire scope section in Details. The
preview uses no store, preference, API request or persistence. `getScope()` and
`onChange` retain their existing Pipeline/Workspace/Show empty contracts; changing
the preview cannot initiate a new map scope or change contextual Job status.
Existing count, geometry, label and selection owners are unchanged. The preview
is live Main Map list-only; no mock data or Assignment changes are introduced.
The user accepted and committed the design preview (`d038defa009814f60e6c25c660f232a2dce6a722`),
subsequently merged at `d91b54b2a0cbe1ff00a60f483a5f0f39f5d3a3fc`.
The accepted QC frontend below supersedes the preview behavior.

### Accepted contextual QC backend

`WorkspaceService` runs both writes through the same geometry edit and assignment
mutation gates, in that order. It reads the stored AOI and Workspace on the
existing native dispatcher and captures the active binding position before
the intersection. The event store synchronously checks the round and shared
revision under its monitor, then appends one event with the current stream
version. Comments, independent contexts and Package edits do not affect that
revision. Each returned membership row performs a bounded projection lookup.

The binding stream's `JobQcChanged` event updates the same per-Workspace
projection as `JobStatusChanged`. An event captures both outcomes so
rejection and approval invalidation have a single commit boundary. QC-only
decisions retain the Compilation actor and timestamp. The accepted actor backend
projects the corresponding committed event ID alongside them, using the
original envelopes on replay. The latest shared workflow event still drives
the revision. Package History v5 reads both event types through the existing
retained binding stream index. The optional profile route stays separate from
the projection, membership and mutation paths.
The user reported local backend and frontend tests passed at
`3adb2ba92e764571e46b0eb29efde2b714fb23e0`. Deployment is unverified.

### Accepted functional QC frontend

Work Scope owns the mode alongside Process, Workspace and Show empty.
The existing Jobs snapshot drives list eligibility, counts, AOI union and
the contextual QC summary in the existing overview layer. Pending QC drives
coverage colors, the legend, scope counts and the Workspace popup. Count text
updates on the mounted popup without replacing its ownership controls or
starting a lock read. Mode switches keep the selected Process geometry
generation and issue no new data requests.

The Jobs list owns independent, in-memory Status selections for Compilation
and QC and publishes the active choice with Work Scope. The domain predicate
drives both list and map context eligibility. The list groups and pages the
projected rows at 25 unique Packages and keeps the Status and paging controls
mounted. The full projection drives Package AOIs and their QC popup contexts.
Workspace counts still come from the authoritative membership snapshot.
The catalogue service sends `includeAoi=false` for every Workspace overview
and membership page, including targeted reads. Both full and lean rows use
the same normalizer. Workspace polygons remain in the overview and the
Package geometry reader still owns map AOIs.
Explicit Details uses the existing selected context and geometry owner.
The Main Map metadata loader retains the complete assigned-list shortcut
for economical catalogues and a single Package GET for one authoritative
ID. Otherwise it reads exact canonical IDs from the PAGE-02A batch
endpoint, up to 200 per request with two concurrent requests per load.
The service validates the full response partition. The loader reconciles
metadata guards only after every batch succeeds. Dispatch order fences
receipts and later accepted reads. Guard retirement still requires exact
list agreement with a subsequent authoritative detail read. The store
owns refresh, cancellation and publication. Required missing metadata
fails the dependent load, preserving the last verified state.

The batch endpoint reads ordinary Package event state independently of the
list projection and Workspace membership. See PAGE-02 in the
[gap register](DC_API_BACKEND_GAPS.md) for remaining native measurements.

The live Main Map overlay owns one actor profile coordinator. The QC list
supplies only its rendered Compilation attributions while the panel is open
and Main Map is active. The current page, status, Work Scope, Details/List
mode and native Package group visibility govern automatic reads. The
coordinator uses canonical Package and Compilation event IDs with the
recorded Compilation account. It updates only the mounted attribution text
and avatar, with zero History pages, store or map publications for enrichment.

Main Map History, binding comments and QC feedback share the same validated
reader, in-flight work and positive cache. History and comments still own
selection-scoped display evidence for stable reading and explicit refresh.
The QC feedback disclosure uses the current rejection event and the shared
cache in place of its 24-entry cache. The existing Assignment History
lifecycle stays separate. Shared profile reuse keys on the full qualified
account, ignoring case for cache identity and retaining the recorded account
for route response validation. Cache entries live only in the current app
access context. This reuse follows the current catalogue access policy.

The coordinator allows four concurrent transports across Main Map profile
consumers. It queues up to 16 on-demand subscriptions and selects automatic
work from the current rendered rows. It retains up to 256 positive profiles
for 30 minutes and 256 failed Package/event/account references for two
minutes. A failed event leaves other references for that account eligible.
History and comment refresh can retry a failed reference. Cancellation has
subscriber scope, keeps the transport slot reserved until settlement and
never caches abort as an unavailable profile. There is no timer polling.
Shared timestamp presentation formats local labels while retaining the
original wire values for ordering, correlation and machine-readable times.

The catalogue adapter validates the shared status evidence and receipts.
Compilation and QC use the same Job store reservation, revision check,
in-flight Workspace barrier and targeted readback. The rejection dialog retains
its reason only while open. A different observed revision requires review
before another explicit confirmation. Both Package History views and
Assignment operation verification use the same exact v5 reader.

---

## DC-MAP-LABEL - Native labels on existing live Main Map geometry (2026-11-24)

`features/map/labels/createMapLabelLayers.js` is a presentation-only adapter.
`createWorkspaceGraphics` publishes labels from its prepared, visible Workspace
entries only in the count-colored Main Map mode. `createPackageAoiOverview`
publishes Package short IDs from its existing deduplicated and scoped AOI graphics.
Both retain their original GraphicsLayers, source requests and lifecycle owners.
The helper uses in-memory `FeatureLayer.source`, grouped by actual spatial
reference, with invisible geometry symbols, disabled popups and native
`LabelClass` placement and static deconfliction. Workspace polygon placement
uses the actual prepared polygon; Package point labels use the AOI extent
center, a presentation anchor only, never new displayed geographic data.
The existing hover handler explicitly includes only its original AOI/Job layers.
No independent selection, API request, map navigation, or asynchronous geometry
publication is introduced. The adapter replaces label layers only when visible
identity/text/geometry changes and destroys them when the parent clears or
replaces its view. Initial scale limits are 5,000,000 and 3,000,000, respectively;
font/halo colors are independent of application theme. Verify visual placement,
SDK font loading, collisions and popup behavior in the real 5.2.1 browser.

---

## DC-PACKAGE-DETAILS-PANEL-01 - Shared read-only Package metadata (2026-11-24)

The existing live contextual selection in `features/jobs/ui/jobList.js` is the
only selection owner. Its existing details-mode event also distinguishes an
explicit Details intent from a store-driven rerender. `app/ui/createJobsOverlay.js`
uses that event to pass the current Jobs snapshot to
`features/jobs/ui/createPackageInformationPanel.js`. The latter owns only
visibility, read-only presentation and focus recovery. It does not call a
catalogue service or keep an independent asynchronous selection/cache.

`loadLivePackageMetadata.js` and the Jobs store retain existing read and
cancellation ownership. Both metadata read paths use the same Package normalizer.
The panel selects by the exact contextual Job ID and renders canonical Package
metadata, using `packageTitle` instead of the contextual display title.
`assignmentPage/ui/renderInformationFields.js` exposes the common ordered live
metadata projection and renderer, including the unchanged description sanitizer.
Assignment-specific binding summaries remain owned by Package Assignment.
The normalizer, API requests, status identities and Work Scope are unchanged.

`createMapWorkspace.js` mounts the live information panel as a sibling of the
existing MapView and left panel. CSS positions both side panels as overlays;
opening or closing information leaves the MapView grid, dimensions and existing
left-panel shadow unchanged. Only the right-side map controls and legend move
clear of the overlay. Narrow windows use a lower-right overlay rather than
resizing the map.
The right panel's Close/Escape and left-header information action affect only
its disclosure state. Back and selection clearing invalidate the view. A store
refresh preserves the selected metadata only while that same context is present;
missing selections show an unavailable state and Retry uses the existing refresh.
The stable header Refresh button is hidden in Details and restored on Back;
error-only Retry remains available. Status-only changes retain the metadata DOM and its scroll/focus. No timeline or
history service is introduced by this candidate. Following local acceptance,
future Package history is assigned to the left contextual detail view; the
right information panel remains dedicated to Package metadata.

---

## DC-MAP-POPUP-05 - Main Map Workspace popup ownership (candidate, 2026-11-24)

`features/map/workspaces/createWorkspaceGraphics.js` owns the Main Map-only
Workspace `GraphicsLayer`, the selected-Workspace source fields and popup
lifetime. `features/map/popups/workspacePopupContent.js` supplies native ArcGIS
`PopupTemplate.title` and an application-owned, flat action/metadata content
subtree. `workspacePopupHeaderStyle.js` follows ProductCatalogue's native
header-color pattern and resets styling on popup replacement/disposal. No
second title/close element is created. The assignment map keeps `popupEnabled`
false. Count-colored header and Workspace fill read the same `workspaceJobColors`
source; unknown counts remain unknown, not fabricated zero.

The header-color adaptation is an SDK internal-DOM exception: no public ArcGIS
popup header background API is available in the currently used MapView widget.
The isolated adapter styles the existing native header and title, and applies
public Calcite header-action color tokens to its panel. Foreground contrast is
selected from the actual Workspace background, independent of the theme. All
changed inline values and priorities are restored when their owner changes.
It does not insert controls into Calcite internals, alter backend state or own
popup clicks. `CALCITE_USAGE_LOG.md` records the compatibility risk and
required browser verification. At this milestone the action row was disabled.
See the [current lock lifecycle](#owner-01---live-workspace-responsibility).

---

## DC-ASSIGN-AUTOMATCH — Binding-owned automatic Workspace display (2026-11-17)

The live `createPipelineRow` renders Workspace names exclusively from
`createAssignmentSession().snapshot().record.relations[pipelineId].workspaces`,
which is normalized from the verified Package binding read. Only Pipeline
selection and local comment drafts are editable. Newly added Pipeline bindings
have no derived membership until Save completes and authoritative bindings
are reloaded. Empty saved membership is a genuine zero-match state.

The UI no longer loads the complete Pipeline Workspace catalogue for every
selected Package, and has no local Workspace include/exclude preview controls.
`assignmentDraft.js` and `createAssignmentSession.js` own only Pipeline and comment
edits; `liveAssignmentServices` refuses any unsupported manual Workspace edit
payload before network operations. The saved-binding map and Jobs lifecycle are
independent of assignment drafts.

DC-ASSIGN-MATCH-PREVIEW-BE-01 provides an authorized read for prospective
matches. It returns the evaluated AOI and matching Workspace polygons using
the saved-binding intersection predicate on the ArcGIS STA. See the
[contract](BACKEND_CONTRACTS.md#dc-assign-match-preview-be-01---prospective-workspace-matches).

The FE-01 candidate uses the Assignment session's saved bindings and desired
Processes to derive unsaved additions. Its preview owner handles request
identity, cancellation, AOI evidence and explicit retries. The existing
selected-geometry overlay exposes raw AOI evidence from current authorized
reads or verified receipts, without another request. Geometry normalization
belongs to the catalogue adapter. The Assignment map owns per-Process
projection and atomic publication to its transient graphics layer. A local
label layer uses the same placed polygons and the Workspace names from the
preview response. Label failures stay within presentation. Saved coverage,
Editor receipts and binding reconciliation retain their own owners.

The older DC-UX-01 v2/v3 Workspace preview descriptions below are retained as
historical implementation evidence and are superseded for active behavior.
Native semantic `<ul>`/`<li>` text avoids pretending Workspace rows are
selectable controls.

---

## DC-PERF-02 — Main Map Package metadata read boundary (2026-11-13)

`features/jobs/services/liveJobServiceAdapter.js` retains ownership of the
Workspace membership read and contextual Job assembly. Metadata hydration is
isolated in `features/jobs/services/loadLivePackageMetadata.js`; it may use a
bounded, complete paginated Package summary from `shared/api/catalogueService.js`
or the original six-concurrent targeted details. The service verifies exact
Package IDs, retains per-Pipeline/Workspace contextual Jobs and mock statuses,
obeys the Job store's abort signal, and does not persist or cache API state.

The optimization does not change the separate Workspace geometry overlay or
package AOI layer. Incomplete or drifting list projections cannot be used as a
partial membership substitute. The live startup loader and Shell gate remain
unchanged; see `docs/DC_PERF_02_VALIDATION.md` for measured acceptance limits.

---

## Live Package Details and startup performance boundaries (2026-11-13)

This section supersedes only the long-Details disclosure behavior described in
DC-UX-03F below: `renderInformationFields.js` renders every live Package field
fully, including arbitrarily long sanitized descriptions. Its `<dl>`, `<dt>` and
`<dd>` semantics and `renderPackageDescriptions.js` HTML policy remain
unchanged. No field-level disclosure UI is introduced.

Live Main Map composes independent loaders: `createPipelineVisibility.js` owns
the shared Pipeline/Workspace catalogue read, `liveJobServiceAdapter.js` owns
Workspace membership and Package metadata, and `mapController.js` owns the
MapView and Workspace geometry overlay. `createApp.js` owns composition,
startup mode selection and the existing loader shell. The mock mode retains
`createStartupController.js`, while live mode presently releases the shell
before these independent loads complete. Future coordination must use one
lifecycle owner and must not move API contract normalization or ArcGIS layer
construction into the UI. See [DC_STARTUP_LOADING_REVIEW.md](DC_STARTUP_LOADING_REVIEW.md).

---

## DC-BE-FE-03 v2 — Main Map navigation and scope presentation (2026-11-13)

Live Main Map opens the Packages panel by default. The former read-only
Pipelines overview is no longer exposed as another navigation destination;
`createPipelineVisibility()` still provides the verified Pipeline/Workspace
catalogue to the existing service and map composition. This is not a new
filter or ownership path. The shared scope controls remain the one authority
for the Packages list, contextual Jobs and map layers.

`createPackageScopeControls.js` initially selects all verified Pipelines,
keeps the Pipeline and Workspace selectors in separate rows, and exposes a
persistent native checkbox with switch semantics for `Show empty Workspaces`
outside its dynamic option list. The scroll container uses CSS overscroll
containment and explicit scroll restoration during option rerenders. The
existing lifecycle, Package grouping and AOI data-access boundaries are
unchanged.

---

## Unified Main Map Work Scope (DC-BE-FE-03 candidate, 2026-11-13)

The live Packages panel owns **one** Pipeline/Workspace selection via
`features/jobs/ui/createPackageScopeControls.js`. Its normalized identity and
filtering functions live in `features/jobs/domain/packageScopeFilter.js`.
`app/ui/createJobsOverlay.js` publishes the scope to the contextual Jobs list
and `app/createApp.js` applies the same scope to Main Map visualization.

- `features/map/workspaces/createPipelineVisibility.js` still retrieves and
  groups the complete Pipeline/Workspace catalogue but renders a **read-only**
  overview on Main Map. It does not independently toggle Workspace layers.
- `mapController.setVisibleWorkspaces()` receives only the Workspace geometries
  allowed by Work Scope. Geometry remains owned by the existing Workspace
  overlay and is **not** reconstructed by UI controls. After the first
  successful contextual Jobs read, zero-open Workspaces are hidden unless the
  scope explicitly requests `Show empty Workspaces`.
- `features/map/packages/loadPackageAois.js` loads active Pipeline-bound
  geometry pages for each selected Pipeline with one abort owner, bounded pages
  and a union deduplicated by canonical Package ID. `createPackageAoiOverview.js`
  owns its own GraphicsLayer/generation lifecycle and accepts a separate
  local visible-Package set when Workspace selections narrow the contextual
  list. `All Workspaces` does **not** discard directly assigned Packages that
  happen to have no Workspace intersection.
- `features/jobs/ui/jobList.js` groups visible contextual Jobs by canonical
  Package identity while retaining distinct Job IDs and independent statuses.
  `countOpenJobsByWorkspace()` centralizes Workspace counts from the existing
  Job snapshot rather than adding N+1 count requests.
- Existing Job/AOI popup selection and map highlight ownership remain with
  `createApp.js`/`mapController.js`; grouping and Work Scope do not create a
  new API or write persisted Job status. The UI does not own backend contract
  normalization or ArcGIS layer construction.

The below DC-BE-FE-02 section documents the superseded single-Pipeline
behavior and independent Pipeline visibility controls for history.

---

## Main Map assigned-Pipeline AOI scope (DC-BE-FE-02 candidate)

The main map uses one selected Pipeline from the Packages panel to scope a
read-only background GraphicsLayer of generalized Package AOIs. The geometry
read requires an active Pipeline binding (`hasPipeline=true`, `pipelineId`)
and is separate from the contextual Workspace-membership Jobs service.
The optional Workspace selector narrows the Packages list without narrowing
the Pipeline AOI background. The user-facing Layers popup in the earlier
DC-BE-FE-01 candidate is removed. The overview's generation owner rejects
superseded requests and destroyed MapViews. See `PROJECT_TRACKER.md` and
`DC_BE_FE_02_VALIDATION.md` for the accepted requirements and remaining gaps.

---

## DC-BE-FE-01 — Package assignment summary and Main Map AOI overview (2026-11-12)

- `shared/api/packageAssignmentSummary.js` validates direct Pipeline assignment summaries before list UI receives `status` and `pipelineIds`.
- `shared/api/packageAoiPage.js` validates bulk geometry items through the existing `packageGeometry.js` Esri polygon boundary.
- `features/assignments/services/liveAssignmentServices.js` forwards authoritative server assignment status without deriving it from a request filter.
- `features/assignmentPage/ui/createAssignmentPage.js` retains selected-Package readback for Save/reconciliation. Pipeline name lookup is per visible assigned page, never per Package.
- `features/map/packages/loadPackageAois.js` owns bounded, cancellable cross-page geometry retrieval. `createPackageAoiOverview.js` owns the independent MapView GraphicsLayer and opt-in Layers UI; the app merely wires it to the ready live `MapView`, theme and teardown.
- Existing Workspace and selected-Package layers remain separate. The overview does **not** replace the contextual Jobs service, change job identities, or interpret direct Pipeline bindings as Workspace membership.

See [DC_BE_FE_01_VALIDATION.md](DC_BE_FE_01_VALIDATION.md) for constraints and browser checks.

---

## DC-UX-03F — Live Package Assignment Details presentation (2026-11-12)

`features/assignmentPage/ui/renderInformationFields.js` owns the small
read-only definition-list renderer for assignment details. It receives the
existing normalized display fields from `createAssignmentPage.js`; the latter
retains Package selection, session lifecycle and Severity formatting. Live
fields use theme-aware compact `<dt>`/`<dd>` rows. Only a long Details value
receives a native `<details>` disclosure, after `renderPackageDescriptions.js`
has already sanitized the source HTML. Disclosure state never affects saved
bindings or the map and does not persist across Package selections. Mock
Feature information continues to use the prior flat list.

---

## DC-UX-02 — Shared visual language without shared state (2026-11-09)

`public/components/navbar.html` and `src/styles/navbar.css` remain owned by
DataCatalogue. ProductCatalogue's `header.css` and `preferences.css` are
reference designs only: there is no runtime CSS import or state dependency
between the frontends.

`features/preferences/ui/createPreferencesPanel.js` owns a single stable,
application-owned panel instance, its open/close/focus lifecycle, fixed
positioning and direct public Calcite switch events. The existing
`features/preferences/state/createPreferencesSettings.js`, theme store and
basemap settings remain authoritative for their respective storage semantics.
The panel only converts user actions into existing service calls and subscribes
to the services for display; it never owns storage keys or ArcGIS MapViews.

`main.js` registers `calcite-switch` and navbar initialization waits for its
public custom element definition before constructing Preferences. Close/Escape
restore focus to the trigger, pointer dismissal leaves external pointer actions
alone, and AbortController tears down all event listeners. No private shadow
DOM or ProductCatalogue preference controllers are used.

---

## DC-UX-01 v5 — Selection-owned summaries and full-height map (2026-11-06)

The live Package list no longer performs a separate per-row bindings read.
`features/assignments/services/liveAssignmentServices.js` exposes only the
verified paged Package list and the selected Package's `assignments.load`, Save
and reconcile boundaries. The assignment page stores a small in-memory summary
indexed by canonical Package ID after the existing session publishes verified
saved bindings. Each entry contains confirmed assignment status and saved
Pipeline IDs, never Workspace draft checkboxes. Names use the Pipeline catalogue
already loaded in the selected Package workflow. The list renderer reads this
cache on page, filter and selection changes without additional API calls.

A successful Save/reconcile refreshes the selected summary; an uncertain write
invalidates it until authoritative readback. A failed or superseded Package
selection cannot publish a new entry. Cache entries last only while the page
is alive and may become stale if another user changes bindings; reselecting a
Package performs a new authoritative read. Backend batch/list summaries remain
an optional future optimization, not an active frontend read path.

The live assignment CSS places the existing MapView in the entire center column
(`grid-row: 1 / 3`); on narrower screens the prior stacked details/map layout
is retained. Both maps use the same scoped 10px bottom margin beneath their
native Zoom control before the public MapView.ui basemap host. No private
Calcite/ArcGIS shadow DOM, geometry lifecycle or SDK component API was changed.

The v4 description below documents superseded per-page hydration behavior.

---

## DC-UX-01 v4 — Page-summary read ownership and map-tool lifecycle (2026-11-06)

`liveAssignmentServices.features.bindingSummaries` owns the bounded read-only
hydration of a displayed Package page (Pipeline display names and Package-scoped
bindings, maximum four concurrent requests). The assignment UI owns only the
current page's summary presentation, separate from the authoritative selected
Package session. The page lifecycle aborts superseded/teardown reads and checks
its generation before publication. This temporary N+1 read path is isolated so
an eventual backend summary endpoint can replace it without changing the list UI.

The shared basemap control moves its application-owned host into each existing
`MapView.ui` top-right at index 1; assignment Retry is registered at index 2.
Native Zoom remains index 0. Hosts are removed before View replacement/disposal.
The public `MapView.ui.add` API owns alignment instead of absolute CSS offsets;
no MapView migration or private component DOM manipulation is required.

Browser document titles are coordinated with accepted navigation state and
selected Package short ID; discarded/superseded route intents cannot publish a
new title. Package details and saved-binding-map boundaries are unchanged.

---

## DC-UX-01 v3 — Layout and draft interaction boundaries (2026-11-06)

The live assignment page is a CSS three-column placement of the **existing**
Package list, Pipeline/Workspace rows, Package details and persistent MapView.
The empty center-top grid cell is not a new workflow or API surface.

`createPipelineRow` renders nested Workspace checkboxes automatically when their
Pipeline is selected; `createAssignmentSession` still owns all local draft
changes. Both automatic overlap and saved coverage come only from authoritative
binding records; checkbox drafts do not alter map graphics or backend.
At this milestone, a lightweight binding comment used `draft.comments` in the
same session and live Save was blocked with pending comments. See
[COMMENT-01](#comment-01---binding-comment-ownership) for current behavior.

Map actions use the public `MapView.ui.move("zoom", "top-right")` API and the
shared `arcgis-expand` basemap selector; no MapView re-creation or shadow DOM
manipulation was introduced. Headers and action icons remain application-owned
semantic elements. Do not infer backend status/assignment from a Package list
response that lacks binding details.

---

## DC-UX-01 v2 — Workspace preview owner (2026-11-06)

The live Package assignment rows lazy-load the existing Pipeline-scoped Workspace
catalogue through `liveAssignmentServices.workspaces.list`, which calls the existing
v1 Workspace list API via `collectPages`. `assignmentDraft.js` and
`workspacePreview.js` maintain explicit local deviations from saved auto-matched
Workspace IDs. `createAssignmentSession` owns that draft and guards selection,
Save, reset and stale publication. The Pipeline row is only presentation/lazy read;
its async generation/abort prevents a previous Package response from rendering in
a newer context. The existing `liveAssignmentServices.assignments.save` refuses
Workspace preview mutations even if a caller bypasses the UI. No Workspace
mutation endpoint has been invented. Saved record, authoritative map overlays,
and contextual Jobs remain unaffected by previews. Real persistence requires the
separately owned OVERRIDE-01 backend contract.

---

## DC-UX-01 — Presentation-only status and assignment layout (2026-11-06)

The internal Job domain/store continues to identify contextual work by
Package/Pipeline/Workspace. `jobStatus.js` owns the only two selectable
terminal actions, Done and No update; both map to the same completed
visibility/render class while their exact statuses remain distinct. The UI
maps older input statuses to Open. The overlay header owns a stable native
Refresh button so list and detail re-renders do not destroy it. Since
DC-PACKAGE-DETAILS-PANEL-01 v2 it is visible only in list mode.

`assignmentPage/state/matchesLoadedPackage.js` implements pure, local
matching for the fetched Package page. The verified live API adapter does not
receive a search term and remains the owner of server paging/filter contracts.
The assignment UI only displays the authoritative `record.relations` saved
Pipeline/Workspace names, not draft checkbox membership. Native layout and
CSS reorder panels without moving SDK layers or recreating maps. The live
map suppresses routine coverage summaries but retains actionable errors.

---

## DC-API-06 — Selected Package geometry boundary (2026-11-05)

- `shared/api/catalogueService.js` reads the verified
  `GET /api/v1/packages/{id}/geometry` route. `shared/api/packageGeometry.js`
  validates Esri JSON for the rectangular `aoi`, optional detailed
  point/multipoint/polyline/polygon groups, nullable detail, SR and bounded
  coordinate payloads. Backend normalization stays out of UI and map layers.
- `features/map/packages/` owns the 20-second cancellable read, a single
  generation-owner for selection/focus/render, and the ArcGIS GraphicsLayer
  (one per MapView). Polygon/curve/point graphics are separate and projected
  through the public SDK operator to the View SR. Only the latest prepared
  Package is published; the previous graphic remains during a pending change
  to prevent empty-map flashes, and is cleared on a genuine error/empty result.
- `createLiveCatalogueMap.js` displays the selected Package AOI and detailed
  Features alongside **saved** Workspace coverage. Draft Pipeline toggles
  do not synthesize geographic membership. Package focus is preferred with
  Workspace focus as a valid no-geometry fallback.
- `mapController.js` displays the selected Job's Package on the main live map;
  selection changes come from the existing Jobs detail event. No N-per-Job
  geometry reads at startup, no changes to mock Job geometry/status flows, and
  no replacement of the existing `Map`/`MapView` architecture.
- Map lifecycle, retries and errors remain independent of list/binding reads.
  No backend code or auth policy is changed. Real browser geometry rendering,
  projection and SSO require local acceptance.

DC-DETAILED-POINT-LABELS-01 extends the shared selected-Package renderer only.
The stored point collection determines one-based ordinals; multipoint label
anchors are independently projected from the normalized source members. The
local label-only FeatureLayer is owned by the same renderer and generation as
the existing geometry. Labels are separate from focus graphics and detail
counts. There is no new geometry read, map mode or backend contract. See the
[Package map README](../src/features/map/packages/README.md) for ordering,
coincident positions and local acceptance requirements.

---

## DC-MAP-01 — Shared MapView overview constraints

`features/map/config/mapConfig.js` composes the basemap with pure
`features/map/config/mapViewDefaults.js` options. Both the Jobs main map and
Package assignment map use `core/createBaseMapView.js`, so they share the
application-owned `constraints.minZoom: 0` global overview bound. The accepted
initial center and zoom (`[10.4, 56.15]`, `6`) remain unchanged. `MapView`
instances, basemaps, geometry overlays, visibility and position persistence are
not rebuilt or reloaded as part of a zoom-only navigation. Existing opt-in
per-map position persistence can restore lower zoom levels independently.

The effective zoom range also depends on each ArcGIS basemap's tile LODs, and
visual confirmation across supported basemaps requires the local SDK/browser.
No automatic fit of Denmark and Greenland is performed at startup; the user
can zoom out to the overview when needed.

## DC-STAB-02C v3 — Assignment selection publication

`features/assignments/state/createAssignmentSession.js` owns the committed
Package/Feature selection and its in-flight generation. A new selection does
not clear the previous `{ feature, record, draft }`: the replacement becomes
visible only after both the detail and saved binding reads succeed. Pending
edits are blocked. Superseded reads never publish; identical pending selections
share the same logical request. A failed new selection leaves the last verified
context in place with an explicit retryable selection error.

`features/assignmentPage/ui/createAssignmentPage.js` preserves the last
rendered Pipeline rows while their replacement catalogue request is pending;
retained rows are inaccessible (`inert`, `aria-busy`) until they match the
published Package and draft. A successful Pipeline response reconciles rows
without an intermediate "Select a Package" placeholder; an error cannot
expose the previous Package's bindings under the new identity. The saved
Workspace geometry map receives no `null` context while selecting a Package.
Actual clearing/reset remains a distinct, intentional transition. This does
not introduce a Pipeline cache, backend mutation, or new geometry contract.

## DC-STAB-02C v2 — Workspace Job-color publication

`features/map/workspaces/createWorkspaceJobColorSync.js` owns the bridge from
`jobStore` publications to the existing main-map `setWorkspaceJobCounts` boundary.
A pending/error Jobs snapshot is not an authoritative empty result: the bridge
keeps previously verified colors during normal refresh and publishes new counts
only after a successful load or status mutation. Unknown counts remain neutral
on initial startup and when Pipeline/Workspace **identity membership** changes.
Unchanged catalogue identities do not invalidate known colors; a successfully
loaded zero-Job catalogue publishes an empty `Map`, which means zero open Jobs
for each Workspace rather than unknown counts. The map renderer retains existing
Graphics and applies colors without new geometry reads or layer replacement.
The retained colors represent the last successful Jobs snapshot if the latest
refresh fails, and the existing Jobs error UI must still report that failure.

## DC-STAB-02C — Mock map async publication ownership

`features/map/layers/createHighlightLifetime.js` owns the invalidation token
and visible handle for both mock Job and AOI highlights. A public clear must
cancel outstanding query and LayerView awaits, not only remove the current
handle. `app/coordination/createMapSyncCoordinator.js` checks its own generation
again after scope errors before attempting any restored highlight.

`features/map/layers/createJobLayerUpdateQueue.js` owns **one** active writer
per mock map instance. New Job snapshots supersede waiting requests; a write
already submitted to ArcGIS is allowed to settle before the newest snapshot is
applied. `applyJobLayerData.js` awaits every sibling layer write (including
failures) before releasing the queue, and `replaceJobLayerFeatures.js` checks
freshness after `load()` and `queryFeatures()` and immediately before
`applyEdits()`. The queue is disposed before MapView teardown. This avoids
cross-generation edits without assuming `applyEdits` is cancelable. All three
mock geometry paths (required startup, best-effort startup and Jobs refresh)
share the same lifecycle. Live Workspace coverage does not use these mock
writers or highlights.

## DC-STAB-02B — Workflow navigation and main-map rendering feedback

`app/ui/createWorkflowNavigation.js` is the single owner of accepted history and
workflow visibility. History events and navigation buttons share a generation
and last-intent queue. A pending `allowLeave()` decision may complete its own
Save/Discard side effects, but only the latest intent may publish host
visibility, URL acceptance, focus and Jobs-opening callbacks. A later intent to
leave the same assignment can reuse the already completed decision. An invalid
history transition restores the accepted URL; teardown invalidates queued work.
The assignment page continues to own draft state and the confirmation dialog.

`features/map/workspaces/createWorkspaceCoverageStatus.js` owns the main-map
Workspace LayerView lifecycle feedback. It listens to public MapView
`layerview-create-error` and `layerview-create` events and receives the existing
geometry overlay's status. Both are reported through one deduplicated visible
coverage notice callback. A rendering error cannot be cleared by a successful
HTTP/projection status; only successful creation of the same LayerView clears it.
The main map keeps its hidden accessible status text; successful Jobs loading
is independent of Workspace rendering. The status subscriptions are destroyed
with MapView and do not change the assignment map renderer or mock map.

## DC-STAB-02A — Catalogue prerequisite ownership

The live Workspace/Pipeline catalogue has a single request owner:
`features/map/workspaces/createPipelineVisibility.js`. Its `ensureLoaded()` method
joins an active request, returns success for an already verified catalogue, and
retries an initial failed request when Jobs needs the catalogue. Error and pending
states are not represented as an empty Workspace list.

`features/jobs/services/liveJobServiceAdapter.js` consumes the prerequisite through
an injected callback without duplicating API fetches. The adapter's `scopes = null`
means _not yet verified_; `scopes = []` is a successful empty catalogue. It cannot
publish successful empty Jobs before an authoritative catalogue response.
`app/createApp.js` coordinates the first completed catalogue with `jobStore`: a
Jobs read already awaiting this prerequisite owns its load, while later explicit
catalogue reloads cancel older membership reads. Existing scoped mock status,
map-only visibility filters and geometry ownership are unchanged.
`features/jobs/ui/jobList.js` provides a visible initial-error Retry control in
both list and details mode through its existing refresh path.

## DC-API-05 — Jobs UI presentation boundary

`features/jobs/services/liveJobServiceAdapter.js` continues to own the contextual
Job identity and backend Package hydration. It carries the Package title separately
for optional display without changing the existing Job title used by map/popups.
`features/jobs/ui/liveJobPresentation.js` derives the visible `shortId` and compact
Pipeline / Workspace context for live Jobs without exposing internal composite keys.
`features/jobs/ui/jobList.js` renders lean live cards and details, while retaining
mock-only expansion, AOI, map-focus and deadline behavior. The shared Job store,
status mutations, filters and service boundaries are unchanged. UI copy uses safe
text content, not backend HTML insertion. `app/ui/createJobsOverlay.js` forwards
its existing source mode to the list so no mode is guessed from an empty result.

## DC-API-04 v3 — docked map panels, presentation and basemap settings

- `createMapWorkspace.js` now constructs public `calcite-shell`, `calcite-shell-panel`
  (`displayMode="dock"`), `calcite-action-bar` and `calcite-panel` components. The Shell
  default slot owns the MapView, so the action bar/panels reduce available map width rather
  than covering navigation controls. A single panel host switches between Jobs and
  Pipeline/Workspace visibility.
- `createPipelineVisibility.js` owns checkboxes for Pipeline gates and individual Workspaces;
  selections affect Workspace graphics only. The full Workspace catalogue is separately
  forwarded to the live Jobs adapter. Async catalogue reloads use an AbortController and
  generation guard; user exclusions survive reloads and new identities start visible.
- `workspaceJobColors.js` is the domain/presentation configuration for open Job counts.
  `jobStore` snapshots are reduced to per-Workspace counts; the map controller updates the
  existing `GraphicsLayer` symbols without re-requesting geometry or affecting Job statuses.
- `basemapSettings.js` is a single app-scoped owner of the map basemap choice and safe
  localStorage persistence. `createBaseMapView` registers each Map and cleans up on destroy.
  Current basemap selection uses public ArcGIS Basemap Gallery and Expand components
  connected to the retained `MapView` via `view`. Only basemap style requests receive
  the optional browser API key (`esriConfig.apiKeys.basemapStyles`). Per-map center
  and zoom persistence is implemented as an opt-in Preferences setting, disabled
  by default. The protected Human Geography Dark style is verified separately
  with the configured, public `BasemapStyle.apiKey`, only assigning it to
  `esriConfig.apiKeys.basemapStyles` after success and the app-scoped
  lifecycle accepts the result. Invalid keys cannot affect
  other default basemaps or unrelated ArcGIS services and the Catalogue API.
  A failed access probe excludes that style but never blocks MapView startup.
  The selector listens to settings' theme mode and applies public CSS
  `color-scheme` to its host, Expand and Gallery, including after View reparenting.
- Package descriptions are normalized as language-specific entries in the API adapter;
  `renderPackageDescriptions.js` parses inert HTML and copies only allowlisted nodes/attrs
  into the DOM, preserving simple tables and entities. Scripts, forms, SVG, event handler
  attributes, unsafe URLs and arbitrary styles are never copied.
- Manual Workspace assignment and Package/Feature AOI coordinate retrieval remain backend
  gaps `OVERRIDE-01`, `GEO-01` and `GEO-04`; no invented frontend persistence/geometry.

## DC-API-04 correction — default Pipeline coverage and navigation (2026-10-29)

This candidate supersedes the _selected Workspace_ main-map interaction in the original
DC-API-04 candidate. It retains the original ArcGIS `Map`/`MapView`, backend Esri JSON
validation, geometry projection, partial failure reports, map ownership and mock lifecycle.

- `features/map/workspaces/createPipelineVisibility.js` reads the complete Workspace catalogue
  and Pipeline catalogue through the live service adapter. All Pipelines start enabled; the
  user can toggle map coverage without selecting a Workspace. Previously disabled Pipelines
  remain disabled on Reload, while newly introduced Pipelines start enabled.
- `features/map/workspaces/pipelineVisibility.js` groups and sorts Pipeline/Workspace identities
  independently of backend result order; no name-only Workspace joins are introduced.
- `features/map/core/mapController.js` receives the enabled Workspace set and displays every
  supported Workspace polygon on the main map. The initial Denmark basemap view is retained;
  visibility changes never auto-fit, avoiding an unexpected geographic jump.
- All discovered Workspace memberships supply Jobs independently of Pipeline _map visibility_.
  The adapter hydrates Package details with bounded reads; status remains scoped to each
  Package/Pipeline/Workspace tuple and in memory only. Hiding a Pipeline on the map does not
  filter Jobs or reset their mock statuses.
- `app/ui/createMapWorkspace.js` owns the docked left `calcite-action-bar` with a Jobs action
  and a Pipelines action. The small Pipeline checklist is an application-owned panel using
  native checkboxes with visible focus. `Jobs` is no longer top-header page navigation.
- `public/components/navbar.html` owns the separate `Package assignment` page link.
  `app/ui/createWorkflowNavigation.js` owns page navigation, history and optional Package
  deep links (`/assignments/packages/{encodedPackageId}`) without a new router dependency.
  The shared `shared/navigation/workflowRoutes.js` helpers retain canonical Package
  identity and resolve the frontend mount prefix; the live Packages list renders a
  native new-tab deep link without controlling window navigation programmatically.
  Existing draft-navigation guards are preserved. Production host SPA fallback is not yet
  verified; local direct-link testing is required.
- The `assignmentPageContract.js` target list now includes `map-focus`, fixing the
  page-construction error reported in browser testing. The earlier live assignment map,
  saved-binding-only geography and independent retry lifecycle are unchanged.
- The main-map status element remains available to assistive technology but has no visible
  information box in live mode. Actual failure notices are still delivered through the
  existing notice service.
- Live Job Details omit Workspace-specific map actions, internal compound IDs and the
  empty Related AOIs section. Mock Job Details remain unchanged.

A Workspace polygon is not the same as a Package/Job AOI. Package geometry coordinates are
not provided by the verified backend read contract. This candidate does not claim to draw
Package/Job footprints, does not require a Feature Service and does not construct geometry
from references.

The shared ProductCatalogue URL supplied for visual comparison was not accessible in the
candidate environment. Header styling is isolated and needs local visual comparison against
that reference; no ProductCatalogue source was modified.

## DC-API-04 Workspace overlay architecture (2026-10-29)

Baseline `829bb6ee9ff9b6925431d5f040f9a1b55eba297d`. This section supersedes the
older live-geometry/Feature Service blockers below. The mock map path is preserved.

| Boundary                                                                   | Responsibility                                                                                                                                                                                                    |
| -------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `shared/api/catalogueService.js`                                           | Existing v1 Workspace detail read, normalized identity and exact returned Workspace ID check. Transport/credentials are unchanged.                                                                                |
| `shared/api/workspaceGeometry.js`                                          | Pure Esri JSON wire validation and horizontal footprint normalization; no ArcGIS instances, endpoint construction or inferred coordinates.                                                                        |
| `features/map/workspaces/createWorkspaceGeometrySource.js`                 | Detail reads through catalogue service, per-batch identity deduplication, four workers per map, 20-second read deadline, abort and per-Workspace errors.                                                          |
| `features/map/workspaces/createWorkspaceOverlay.js`                        | Sole map-context generation owner. Clears old graphics immediately, suppresses stale reads/projections/focus, reuses only the current context and publishes partial results.                                      |
| `features/map/workspaces/createWorkspaceGraphics.js`                       | Public SDK Polygon/Graphic/GraphicsLayer, projection to the actual view SR, topology/extent checks, graphics replacement, guarded instant goTo and disposal. Only SDK operator initialization is shared globally. |
| `features/map/assignment/liveAssignmentMapContext.js`                      | Extracts deduplicated `(pipelineId, workspaceId)` coverage from last loaded active bindings; rejects inconsistent ownership. Draft membership is never inferred.                                                  |
| `features/map/assignment/createLiveCatalogueMap.js`                        | Separate assignment MapView lifecycle, saved Workspace overlay and truthful Package AOI limitation.                                                                                                               |
| `features/map/core/mapController.js`                                       | Main-map live overlay lifecycle. Retains the complete Workspace context during startup, then applies it when the view is ready; mock orchestration stays separate.                                                |
| `features/map/workspaces/createPipelineVisibility.js` / `app/createApp.js` | All discovered Workspaces feed Jobs independently of map-only visibility toggles; the original selected-Workspace selector is no longer used by the live app.                                                     |

Live selection does not depend on Jobs loading successfully. Geometry failure does not change
Jobs data or binding results. Both maps retain basemaps, and successful assignment Workspace
polygons remain visible when other polygons fail. Main coverage uses a strong blue outline;
assignment coverage uses the same outline for all Workspaces in the selected Package context.
No Job/Package geometry, synthetic fallback, legacy service join or manual Workspace write is used.

The overlay key includes context ID, Pipeline/Workspace pair and geometry reference. Identical
rerenders retain current graphics without requests or goTo; selection changes clear the old
context before loading. Geometry is read again after leaving/reselecting a context, Workspace
Reload or assignment-map Retry. No ETag/freshness assumption or unbounded cache is introduced.
New saved membership after reconciliation changes the assignment context; draft-only changes
leave coverage untouched. Existing hidden workflow views remain retained by shell navigation.
Destroy aborts pending work, invalidates continuations and destroys layers before MapView.

See the map feature [README](../src/features/map/workspaces/README.md) and
[geometry browser checks](DC_API_GEOMETRY_VERIFICATION.md) for limits and acceptance steps.

## DC-API current integration architecture (2026-10-28)

Baseline `08d9281fe35b06012bda430c94767ef69a439d3e`; frontend-only candidate.
The sections below this current note describe the preserved demo/historical architecture.

- `shared/config/runtimeConfig` selects exactly `mock` or `live` and supplies a public API
  origin/prefix plus fetch credentials policy. Invalid modes fail rather than falling back.
- `shared/api/catalogueClient` owns native fetch, HTTP/ProblemDetails errors, cancellation,
  non-JSON/204 handling and exact integer token parsing. `catalogueService` owns v1 routes,
  zero/one-based pagination conversion and normalized Package/Pipeline/Workspace identities.
- `shared/domain/severity` validates uint64 strings and safe integers, labels null/sentinel
  separately and compares with BigInt. No BigInt reaches JSON serialization or UI state.
- `createApp` composes one live catalogue service and a live Job adapter when explicitly
  configured. Existing mock services remain the default; no silent network fallback exists.
- `features/assignments/services/liveAssignmentServices` adapts whole Package bindings to
  the existing session contract. Internal Feature/Work stream property names remain for
  compatibility; in live mode the entities are Packages/Pipelines. It owns preflight/deltas,
  per-Package save deduplication, independent writes and reconciliation. The session alone
  owns selection/save generation and publishes fresh records while preserving failed drafts.
- `assignmentPage` retains four panels and keyed controls; `createPipelineRow` shows only
  Pipeline checkboxes and derived, read-only Workspaces. Existing demo comment rows remain.
  List query lifecycles prevent stale reads from publishing; category loading is independent.
- `features/jobs/services/liveJobServiceAdapter` reads complete Workspace membership and
  hydrates Package details with bounded concurrency. It projects contextual Jobs without
  inventing a Job API aggregate. `scopedJobStatusAdapter` owns resettable in-memory mock status
  by the full Package/Pipeline/Workspace tuple. It never changes binding or lock data.
- `jobStore` owns Job read generation/abort and suppresses stale results after new requests,
  mutation or teardown. `jobList` suppresses stale refresh notices/map events. The existing
  list/details/filters consume contextual IDs; live Severity has no demo priority coercion.
- `createWorkspaceScope` reads all Workspace pages via the service boundary and composes
  selection with the existing Jobs store. It clears old context on scope change. Filters
  and counters are explicitly scoped; no local page filter is called a global search.
- Map/MapView and layer construction stay under `features/map`. Live mode skips the legacy
  AOI FeatureLayer and required-AOI startup gate, retaining the basemap and honest missing-
  geometry status. Demo layers, popups and map interactions remain unchanged. No approved
  geometry join has been fabricated. See GEO-01/GEO-02 before adding live layers.

No new dependency, backend mutation code, production proxy, credential storage or durable
status store is introduced. See [scope](FEATURE_WORKSPACE_SCOPE.md),
[gaps](DC_API_BACKEND_GAPS.md) and [verification](DC_API_LOCAL_VERIFICATION.md).

## Historical and preserved demo architecture

This document describes the frontend architecture for DataCatalogue.

The app should follow Product Manager patterns where useful. Preserve the current Jobs/AOI feature boundaries and keep the Feature/Work stream assessment workflow distinct from them.

Sections describing current flows refer to the existing Jobs/AOI implementation. Historical phase notes retain their original scope. The accepted DC-001 assignment-page scope is specified in `FEATURE_WORK_STREAM_SCOPE.md`, and the current implementation status is tracked in `PROJECT_TRACKER.md` section 20. The frontend candidate implements that workflow behind mock/service boundaries; backend integration remains deferred.

## 1. Architectural goals

DataCatalogue should be:

- easy to extend
- easy to connect to a future backend
- safe to develop with mock data
- structured enough to avoid large refactors later
- consistent with Product Manager UX patterns where relevant

## 2. High-level data flow

Current frontend flow:

```txt
AOI Feature Service
  -> ArcGIS FeatureLayer
  -> AOI readiness validation
  -> map AOI display, popup, hover and highlight

Mock Job backend
  -> mock Job service adapter
  -> Job service
  -> Job normalization
  -> Jobs store
  -> Jobs panel and app composition

Jobs store + Job filter state
  -> Job map FeatureLayers
  -> AOI popup summaries
  -> AOI renderer summaries
  -> AOI overview filters

Jobs + AOI identifiers
  -> relation service/domain helpers
  -> AOI summaries, scoped Jobs, related AOI highlights and map filters
```

Future backend flow should replace the mock backend behind the Job service without requiring UI components to change significantly.

AOI FeatureLayer ownership should remain in place until real AOI fields, auth requirements, geometry characteristics and service size are confirmed.

## 3. Folder ownership

```txt
src/
  app/
  features/
    aoi/
    jobs/
    relations/
    map/
    notices/
    theme/
  shared/
  styles/
```

## 4. `src/app`

Owns app composition and lifecycle wiring.

Allowed responsibilities:

- root layout
- feature initialization
- high-level event wiring
- app-level state composition

Avoid:

- backend calls
- mock data access
- AOI-specific business rules
- Job-specific business rules
- ArcGIS layer details

### App shell UI modules

Status: Done

`src/app` may contain small app-shell UI modules when the UI coordinates multiple features but does not own feature-domain logic.

Current modules:

```txt
app/ui/createNavbarController.js
  -> loads the static navbar template
  -> owns Filters popover UI rendering
  -> wires Job filter controls to Job filter state
  -> wires Job point clustering controls to map clustering state
  -> owns Filters popover open/close behavior

app/ui/createJobsOverlay.js
  -> creates the app-shell Jobs overlay panel
  -> owns sticky Jobs panel header sizing and full-height overlay shell behavior
  -> hosts `features/jobs/ui/jobList.js`

app/ui/createMapWorkspace.js
  -> creates the map workspace DOM container and map status region
```

Rules:

- App-shell UI modules may wire feature stores to controls, but must not own Job, AOI or map business rules.
- Job filter state remains owned by `features/jobs/state`.
- Job point clustering settings remain owned by `features/map/state`.
- ArcGIS-specific layer filtering and clustering application remain owned by `features/map`.
- `createApp.js` should stay focused on store creation, feature composition, high-level event wiring and lifecycle cleanup.

### Jobs overlay layout

Status: Done

The Jobs overlay is an app-shell panel hosted above the map workspace.

Current behavior:

- The Jobs panel starts closed and opens from the navbar, AOI popup flow or Job popup flow.
- The Jobs overlay fills the map workspace from top to bottom.
- The Jobs overlay uses `box-sizing: border-box` so panel padding does not reserve extra bottom space.
- The Jobs overlay keeps the panel header sticky while the list/details body scrolls.
- The generic overlay panel uses flex/gap layout, but the Jobs overlay opts out because sticky details/list modes need full-height layout control.

Rules:

- Keep Jobs overlay shell layout under `src/app/ui` and `src/styles/overlays.css`.
- Keep Jobs list and details rendering under `features/jobs/ui`.
- Layout fixes for the app-shell overlay should not change Job domain state, map state or backend assumptions.
- Verify list mode and details mode when changing panel sizing, padding or sticky header behavior.

### Startup coordination

Status: Done

Startup stage orchestration lives under `src/app/startup`.

Current module:

```txt
app/startup/createStartupController.js
  -> coordinates required startup stages
  -> keeps startup stage state across retry attempts
  -> updates startup loader text/progress for startup stages
  -> exposes injected dependencies for focused tests
```

Current startup stages:

```txt
map workspace
  -> mapController.start({ requireAois: true, deferJobGeometry: true, suppressStatus: true })

Jobs load
  -> jobStore.loadJobs()

Job map rendering
  -> mapController.refreshJobData({ jobs })
```

Rules:

- `createApp.js` owns app shell composition and shell blocking/unblocking.
- Startup controller owns startup stage orchestration, not app DOM composition.
- Startup controller should use injected dependencies in tests instead of ArcGIS runtime objects.
- Completed startup stages should be reused on later retry attempts where possible.
- Startup controller must not introduce backend endpoint, auth or AOI contract assumptions.

### Map refresh coordination

Status: Done

Map refresh and selection restore orchestration lives under `src/app/coordination`.

Current module:

```txt
app/coordination/createMapSyncCoordinator.js
  -> coordinates manual Jobs refresh to map refresh
  -> coordinates successful Job mutation to map sync
  -> restores selected AOI map scope and highlight after refresh
  -> restores selected Job focus and related AOI highlight after refresh
  -> guards stale refresh results from restoring old selection state
  -> exposes injected dependencies for focused tests
```

Current refresh inputs:

```txt
Jobs panel refresh event
  -> createMapSyncCoordinator.refreshMapAfterJobsRefresh({ jobs })

Jobs store mutation change
  -> createMapSyncCoordinator.syncMapAfterJobStoreChange(snapshot)
```

Rules:

- `createApp.js` owns feature event wiring and panel/map state transitions.
- Map sync coordinator owns refresh/restore orchestration, not app DOM composition.
- Map sync coordinator should use injected dependencies in tests instead of ArcGIS runtime objects.
- Selected AOI restore takes precedence over selected Job restore when both states exist.
- Stale refresh results must not restore old selected AOI or selected Job map state.
- Map sync coordination must not introduce backend endpoint, auth or AOI contract assumptions.

Phase 27 transition polish:

- User-driven map/list transitions cancel pending async map refresh restore work.
- This prevents older refresh or mutation-sync continuations from reapplying stale AOI scope, selected Job scope or highlights after the user has already changed context.
- The app composition still owns when context changes happen.
- The map sync coordinator still owns refresh/restore orchestration.
- The polish does not change Job filters, AOI overview filters, relation lookup, backend assumptions or AOI service assumptions.

## 5. `src/features/aoi`

Owns AOI-specific behavior.

Subfolders:

```txt
aoi/
  api/
  config/
  domain/
  services/
  state/
  ui/
```

Responsibilities:

- AOI Feature Service integration
- AOI frontend model normalization
- AOI state
- AOI display metadata
- AOI UI components
- AOI-specific filtering helpers

Rules:

- AOI UI should not directly know raw Feature Service response shapes.
- AOI geometry handling should stay out of generic shared utilities.
- Required AOI source fields must be documented once known.

### Current test AOI field configuration

Status: In progress

The current test AOI Feature Service fields are centralized in `features/aoi/config/aoiFieldConfig.js`.

Current provisional field decisions:

- `GlobalID` is used as the provisional frontend AOI identifier.
- `PRODUCTNAME` is used as the provisional AOI display name.
- `PRODUCTID`, `SERIES`, `EDITION`, `ISSUEDATE`, `LOCKED`, `IS_TECHNICAL` and `UPDT` are treated as metadata.
- `OBJECTID` is preserved for ArcGIS/service mechanics, but should not be treated as the long-term AOI/Job relation id.

Current validation behavior:

- AOI FeatureLayer readiness is validated through `features/aoi/services/aoiService.js`.
- Missing configuration returns a stable missing-config result and is shown as a map warning.
- AOI layer load failure is surfaced as an AOI-specific notice while keeping the map usable.
- Required provisional fields are validated after the FeatureLayer loads.
- Recommended metadata fields are reported as warnings, not hard failures.
- AOI feature count is checked best-effort.
- Empty AOI sources are shown as warnings.
- AOI popup field rows are filtered to fields available in the loaded Feature Service.
- AOI `outFields` uses `*` while the service contract is provisional.

Rules:

- Keep test-service field names centralized.
- Do not spread raw field names across UI components.
- Do not treat the test-service field mapping as final backend contract.
- Keep AOI readiness validation in the AOI feature boundary.
- Keep ArcGIS layer lifecycle and map status in the map feature boundary.
- Update this section when the real AOI Feature Service is created.

### AOI service direction after Phase 10

Status: Reviewed

Decision:

Keep the ArcGIS `FeatureLayer` as the owner of AOI map display for now.

The AOI service should continue to own readiness validation and future AOI normalization helpers, but it should not eagerly query all AOIs into canonical frontend state until the real AOI service is confirmed.

Rationale:

- The map already needs the FeatureLayer for display, popup, hover and highlight.
- Real AOI geometry type, density, service size and auth are still open.
- Eager AOI querying could introduce unnecessary startup cost before the backend/AOI contract is known.
- Current UI workflows use stable selected AOI values from popup graphics and relation lookups, not a canonical AOI list.

Rules:

- Keep test-service field names centralized.
- Keep AOI readiness validation in `features/aoi/services`.
- Keep ArcGIS layer lifecycle in `features/map`.
- Introduce canonical AOI state only when a concrete UI/backend need appears.

Phase 19 review:

- Keep the ArcGIS `FeatureLayer` as the owner of AOI map display.
- Keep AOI readiness validation in `features/aoi/services/aoiService.js`.
- Keep AOI FeatureLayer construction in `features/map/layers/createAoiLayer.js`.
- Keep `loadAois()` as a stable service facade skeleton until a concrete UI/backend need requires queried canonical AOI state.
- Do not introduce canonical queried AOI state before final AOI fields, auth requirements, geometry characteristics and service size are known.
- Do not introduce AOI details, AOI clustering or final relation-id ownership from the current test Feature Service.
- Continue treating `GlobalID` and `PRODUCTNAME` as provisional test-service assumptions only.

### Current selected AOI state

Status: Done

Selected AOI state lives under `features/aoi/state`.

Current behavior:

- selected AOI state stores the selected AOI id, display name and object id
- map popup actions can update selected AOI state through app-level wiring
- Jobs UI can consume selected AOI scope without owning map state

Rules:

- selected AOI state must not depend on mock Jobs
- selected AOI state must not contain raw ArcGIS Graphic objects
- selection should store stable frontend values, not full Feature Service responses

## 6. `src/features/jobs`

Owns Job-specific behavior.

Subfolders:

```txt
jobs/
  api/
  domain/
  mock/
  services/
  state/
  ui/
```

Responsibilities:

- Job domain constants
- Job normalization
- Job service facade
- mock Job backend
- Job state
- Job list UI
- Job detail UI
- Job status mutations

Rules:

- UI must not import from `features/jobs/mock`.
- Mock behavior must be accessed through services.
- Cyclic mock Job creation must stay isolated from UI logic.
- Backend-specific fields must be normalized before UI use.

### Job service adapter boundary

Status: Done

Current flow:

```txt
Jobs store / UI callers
  -> jobs/services/jobService.js
  -> selected Job service adapter
  -> mock backend for current development
```

Current adapter files:

```txt
jobs/services/jobService.js
  -> wraps adapter calls in API result objects
  -> preserves current service-facing methods

jobs/services/jobServiceAdapter.js
  -> selects adapter implementations by source id

jobs/services/jobServiceAdapterSource.js
  -> centralizes supported source ids

jobs/services/mockJobServiceAdapter.js
  -> adapts the current mock backend to the service adapter shape

jobs/services/unavailableHttpJobServiceAdapter.js
  -> placeholder seam for future backend work
```

Rules:

- `jobService.js` should not import mock backend functions directly.
- The mock backend remains isolated under `features/jobs/mock`.
- The default Job service adapter is still `mock`.
- Future HTTP adapter work should use the same service-facing methods before changing UI or store code.
- Do not add backend endpoint paths, API base URLs or auth behavior until the real backend exists.
- UI components and Jobs store should continue consuming service functions and must not choose adapter implementations directly.

### Job details view

Status: Done

The Jobs panel supports two UI modes:

```txt
Jobs list mode
  -> scan and filter Jobs
  -> expand compact card summary
  -> open dedicated Job details

Job details mode
  -> inspect one selected Job
  -> update Job status
  -> return to Jobs list
```

Current behavior:

- Job details mode is part of `features/jobs/ui`.
- Job details mode uses the normalized frontend Job model.
- Job details mode does not import mock data directly.
- Job details mode reuses existing status mutation service/store behavior.
- Job details mode is read-only except for existing status buttons.
- Deadline editing is not implemented.
- Opening Job details from a map popup opens details mode and keeps selected Job map highlight behavior.
- Opening Job details from a list card is local panel navigation and does not force map selection.
- Returning from map-opened Job details clears selected Job map highlights through app-level selection cleanup.
- Details mode keeps `Back to Jobs` and `Close` available in the sticky Jobs panel header.
- Details mode keeps selected Job context sticky below the panel header.
- Details content uses one main details surface with section dividers instead of nested card boxes.
- Status mutation controls are placed near the top of details mode.
- Details recovery uses the shared all-Jobs refresh flow through error-only Retry.
  DC-PACKAGE-DETAILS-PANEL-01 v2 supersedes the earlier always-visible header Refresh.

Rules:

- Job details must not add deadline editing until workflow and backend ownership are confirmed.
- Job details must not introduce a single-Job refresh contract before a real backend endpoint exists.
- Job details should keep status mutation behavior aligned with the Jobs list.
- Job details should suppress pointer/click focus outlines on non-interactive surfaces while preserving keyboard focus on controls.
- AOI details remain deferred until real AOI fields, auth and geometry are confirmed.

### Mock backend behavior

Status: Done

Current flow:

```txt
Jobs UI / startup / refresh
  -> jobs/state/jobStore.js
  -> jobs/services/jobService.js
  -> jobs/mock/mockJobBackend.js
  -> normalized frontend Job models
```

Current mock behavior:

- `loadJobs()` simulates latency before returning Jobs.
- `loadJobs()` can fail with a mock backend error.
- `updateJobStatus(jobId, status)` simulates latency before applying the mutation.
- `updateJobStatus(jobId, status)` can fail with a mock backend error.
- Completing a Job can create a generated Job.
- Generated Jobs can be follow-up Jobs based on the completed Job or separate Jobs from rotating templates.
- Generated Jobs are written to the mock backend's internal Job list immediately.
- Generated Jobs are returned in the mutation result as `createdJobs`.
- The Jobs store only updates the mutated Job in the visible current state.
- Generated Jobs become visible after a later Jobs load, such as manual refresh or panel reopen.

Current default mock configuration:

```txt
latencyMinMs: 250
latencyMaxMs: 1000
loadFailureRate: 0.05
mutationFailureRate: 0.15
cyclicJobCreationRate: 0.85
```

Rules:

- UI code must use `jobs/services/jobService.js`, not `jobs/mock`.
- Mock-only cyclic behavior must stay isolated in `jobs/mock`.
- Mock errors should continue to use the shared API result/error normalization path.
- Generated Jobs should not be inserted directly into the visible Jobs list unless the product decision changes.
- Mock data should remain realistic enough to exercise map, clustering, filters, popup summaries and relation flows.
- Mock behavior must remain easy to remove when a real backend adapter is introduced.

### Jobs filter ownership

Job filter rules and filter state are owned by `src/features/jobs`.

Current ownership:

```txt
jobs/domain/jobFilters.js
  -> normalize Job filters
  -> apply Job filter predicates
  -> build shared visible Job sets for map-derived features
  -> summarize active Job filters

jobs/state/jobFilterStore.js
  -> own current frontend Job filter state
  -> notify Jobs UI, map UI and app composition when filters change

jobs/ui/jobList.js
  -> consume Job filter state
  -> render filtered Jobs

map/filters/applyJobLayerFilters.js
  -> translate Job filter state into ArcGIS layer definition expressions

map/layers/applyAoiRenderer.js
  -> apply AOI renderer summaries from filtered relation snapshots

relations/services/relationService.js
  -> optionally build AOI/Job relation snapshots from filtered Job sets
```

Rules:

- Job filter predicates belong in `features/jobs/domain` because status, priority and related AOI rules are Job-domain rules.
- Job filter state belongs in `features/jobs/state` while the filters only describe Jobs.
- Map-specific application of Job filters must live under `features/map/filters`.
- Done Jobs are hidden by default in the Jobs panel, but the explicit `Done` status filter reveals matching Done Jobs.
- Map Job layers use shared Job filter state and hide Done Jobs by default, matching the Jobs panel.
- Map Job layers reveal Done Jobs when the explicit `Done` status filter is active.
- AOI renderer summaries must use the same shared visible Job set as map filtering.
- Do not introduce a generic top-level `features/filters` folder unless filters become truly cross-domain app state.

## 6.1 `src/features/relations`

Owns AOI/Job relation behavior.

Subfolders:

```txt
relations/
  domain/
  services/
```

Responsibilities:

- relation frontend model
- relation source values
- relation lookup helpers
- deriving mock relations from Job `relatedAoiIds`
- deriving AOI Job summaries
- resolving Jobs for an AOI
- resolving AOIs for a Job

Rules:

- relation code must not import from `features/jobs/mock`.
- relation code may use Job service functions.
- relation code must not own canonical Job or AOI state.
- UI must consume relation helpers/services without knowing whether relation data is mocked, geometry-derived or backend-provided.

## 7. `src/features/map`

Owns ArcGIS map behavior.

Subfolders:

```txt
map/
  config/
  core/
  filters/
  layers/
  popups/
```

Responsibilities:

- ArcGIS Map creation
- ArcGIS MapView lifecycle
- AOI layer creation
- clustering configuration
- layer filters
- map selection and hover behavior
- popup integration

Rules:

- Map code may render AOI/Job summaries, but must not own canonical Job state.
- Map layer code should receive prepared data/configuration where practical.
- Popup action flows should be documented when they become non-trivial.
- Clustering decisions must be documented because AOI polygons can be misleading if clustered incorrectly.

### AOI map overview filters

Status: Done for initial implementation

AOI map overview filtering is map presentation state.

Current flow:

```txt
Filters popover
  -> map/state/aoiMapFilterStore.js
  -> app-level store subscription
  -> map/core/mapController.js
  -> map/filters/applyAoiLayerFilters.js
  -> relation service snapshot
  -> AOI FeatureLayer definitionExpression
```

Current modes:

```txt
All AOIs
AOIs with visible Jobs
AOIs with active Jobs
AOIs with high-priority Jobs
```

Current behavior:

- The default mode shows all AOIs.
- The Filters popover exposes AOI overview modes as explicit buttons.
- The Filters action indicator is active when either Job filters or AOI map filters are active.
- `Clear filters` clears both Job filters and AOI map filters.
- AOI membership is derived from relation service snapshots.
- Current Job filters are applied before AOI filter membership is calculated, so AOI overview follows the same visible Job set as the map/list workflow.
- Manual Jobs refresh reapplies active AOI map filters.
- Changing Job filters reapplies active AOI map filters.
- AOI filtering uses the AOI FeatureLayer `definitionExpression`.
- AOI filtering applies a `definitionExpression` only when relation AOI ids look compatible with the provisional AOI `GlobalID` field.
- Incompatible relation ids fall back to showing all AOIs instead of hiding the AOI layer.
- AOI overview filtering does not validate generated expressions through ArcGIS `queryFeatures`.

Rules:

- AOI map filters must not introduce canonical queried AOI state.
- AOI map filters must not import mock Jobs directly.
- AOI membership must be derived through relation service snapshots.
- Filtering currently uses provisional AOI `GlobalID` matching. This must remain documented as provisional until real AOI fields and backend relation ownership are confirmed.
- AOI overview filtering must be non-destructive: uncertain relation matching should not hide all AOIs.
- AOI details panel remains deferred.
- AOI clustering remains deferred until real AOI geometry density and shape are confirmed.
- AOI overview UI may explain map filter behavior, but the filtering rules must remain in map/domain and map/filter modules.
- AOI overview warnings should be non-blocking map status messages, not startup failures.
- AOI overview no-match states are allowed to hide all AOIs only when relation ids are compatible with the AOI FeatureLayer identifier field.
- AOI overview fallback states must show all AOIs when relation ids cannot be matched safely.

Phase 17 polish behavior:

- Filters popover shows AOI overview state separately from Job filter state in the combined summary.
- `Clear AOI overview` clears only AOI overview mode and leaves Job filters unchanged.
- Global `Clear filters` clears both Job filters and AOI overview filters.
- `Clear filters` is available from the filter popover header instead of a sticky bottom footer.
- Combined filter summary prefixes Job filters and AOI overview filters separately.
- Filter summary remains visible even when no filters are active, using `No filters active` to avoid layout pop-in when filters are toggled.
- Filter popover uses a fixed header and stable summary with a scrollable body so global actions remain available in smaller viewports.
- The scrollable body contains AOI overview controls, Job filters and Job point clustering controls.
- Filter popover controls use compact button groups for short known option sets.
- Quick filters, Job status and Job priority are still multi-select filter state even though they are rendered as toggle buttons instead of checkboxes.
- Compact filter sections expose explanations through header hover hints instead of visible helper text, keeping the popover lightweight.
- AOI overview mode descriptions remain available as button titles/header hints, but duplicate visible status/hint text is intentionally avoided.
- Pointer activation should not leave persistent focus highlight on filter buttons, while keyboard focus remains visible through `:focus-visible`.
- If an active AOI overview mode produces no matching AOIs, the map status explains that the active AOI overview and Job filters match no AOIs.
- If relation AOI ids are incompatible with the current AOI FeatureLayer identifier field, the map status explains that the filter could not be safely applied and all AOIs are shown.
- Clearing or successfully applying AOI overview filters restores the normal AOI readiness status.
- The layout and interaction polish does not move filter ownership into app-shell UI; `createNavbarController` still only composes controls and forwards changes to feature stores.

Phase 26 small viewport polish:

- Filters popover sizing uses dynamic viewport height with a viewport fallback.
- The header and active-filter summary remain outside the scroll body.
- The scroll body owns filter-section scrolling and uses contained overscroll behavior.
- Button grids collapse earlier on narrow viewports so short filter labels remain readable on laptop/desktop widths.
- Escape closes the Filters popover.
- Very narrow/mobile layout is not a primary target for the current app because the expected runtime is laptop/desktop.
- The polish does not change Job filter state, AOI overview state, Job point clustering state or map filter application.

### Job point clustering

Job point clustering is owned by `src/features/map`.

Current flow:

```txt
Navbar popover
  -> map/state/jobClusterSettingsStore.js
  -> map/core/mapController.js
  -> map/layers/jobClustering.js
  -> point FeatureLayer.featureReduction
```

Responsibilities:

- `map/domain/jobClusterSettings.js` owns clustering radius presets, cluster style values and normalization.
- `map/state/jobClusterSettingsStore.js` owns selected clustering settings.
- `map/layers/jobClustering.js` translates clustering settings into ArcGIS `featureReduction` configuration and layer visibility.
- `map/core/mapController.js` applies clustering settings to Job point layers.
- `src/app/ui/createNavbarController.js` wires navbar UI controls to the clustering settings store.

Cluster styles:

- `Count` uses the main Job point layer with count-based clustering.
- `Priority pie` uses the main Job point layer with ArcGIS smart mapping pie-chart cluster rendering.
- `Priority groups` uses separate Low, Medium and High Job point layers so clusters do not mix priority values.

Rules:

- Job point clustering may be enabled directly on the Job point `FeatureLayer`.
- Job clustering settings are map presentation state, not Job filter state.
- Priority-separated clustering must use separate point layers unless ArcGIS later supports category-constrained clustering directly.
- Job polygon clustering must not be enabled casually, because centroid-based clustering can hide the actual polygon footprint.
- AOI clustering or AOI cluster-like overview must be designed separately from Job point clustering.
- Cluster configuration belongs in `features/map`, not in Jobs UI or relation services.
- Cluster behavior must continue to respect shared Job layer filters.

### Job cluster picker

Status: Done

Current flow:

```txt
Job point cluster popup
  -> cluster custom popup content
  -> FeatureLayerView query using aggregateIds
  -> cluster member Job features
  -> compact Job picker
  -> selected picker item opens the normal Job feature popup
  -> normal Job popup can trigger Show Job details
```

Rules:

- Job cluster picker is owned by `features/map/popups/jobClusterPopupContent.js`.
- Cluster configuration remains owned by `features/map/layers/jobClustering.js`.
- Cluster picker must use ArcGIS cluster aggregate queries, not mock Job data.
- Cluster picker must open the normal Job feature popup when a Job is selected.
- Cluster picker must not bypass the normal `Show Job details` popup action.
- Cluster picker popup content should stay compact and Product Manager-like.
- Cluster picker should not include internal headers, explanatory text, chart content or duplicated actions.
- Default popup actions such as `Zoom to` and `Browse features` should stay disabled.
- Cluster picker applies only to Job point clusters.
- Job polygon Jobs remain unclustered.
- Existing Job filters and AOI-scoped Job map filtering must continue to affect cluster membership through layer filtering.

Phase 24 popup-state polish:

- Aggregate popup detection is isolated in `features/map/core/mapPopupState.js`.
- Map controller still decides when popup cleanup happens.
- Open cluster picker popups are closed before Job filters, AOI-scoped Job map filters, cluster settings or refreshed Job data can make the picker stale.
- Aggregate detection checks popup selected feature, popup view model selected feature and popup feature collections.
- Detection supports ArcGIS aggregate graphics through `isAggregate`, `cluster_count` attributes and cluster popup template titles.
- Normal Job popups should remain open when they are not aggregate/cluster popups.

### Current MapView foundation

Status: Done

ArcGIS `Map` and `MapView` creation is isolated under `features/map/core`.

Current responsibilities:

- `features/map/core/createMapView.js` creates the ArcGIS `Map`, operational layers and `MapView`.
- `features/map/core/mapController.js` owns map startup, loading/error status, renderer enrichment, Job layer data enrichment, popup action wiring and cleanup.
- `features/map/layers/createAoiLayer.js` owns AOI `FeatureLayer` construction and connects popup/outFields/actions to AOI field config and popup helpers.
- `features/map/layers/createJobLayers.js` owns read-only Job geometry layer construction.
- `features/map/layers/applyJobLayerData.js` loads Job service data into the Job geometry layers.
- `features/map/layers/aoiRenderer.js` owns AOI renderer configuration.
- `features/map/layers/mapHover.js` owns map pointer hit testing and transient Job/AOI hover highlight.
- `features/map/layers/jobRenderer.js` owns Job geometry renderer configuration.
- `features/map/layers/applyAoiRenderer.js` applies AOI renderer enrichment from relation summaries without blocking map startup.
- `features/map/popups/aoiPopupActions.js` owns AOI popup action definitions and selected AOI extraction from popup graphics.
- `src/app/createApp.js` creates app-level stores, composes app-shell UI modules, wires feature callbacks and owns lifecycle cleanup.
- `src/app/ui/createMapWorkspace.js` creates the map workspace DOM container used by the map controller.

Rules:

- Do not add ArcGIS layer construction directly to `src/app`.
- Do not put AOI field normalization in map layer code.
- Do not make map code the canonical owner of AOI or Job state.
- Keep future AOI popup content, filter and clustering logic under `features/map`.

## 8. `src/features/notices`

Owns user-facing notices.

Subfolders:

```txt
notices/
  services/
  ui/
```

Responsibilities:

- notice state/queue
- rendering success/error/info messages
- exposing service functions for other features
- mapping operation results to user-facing messages where useful

Rules:

- Do not scatter ad hoc error message DOM updates across the app.
- User-facing notice text must be English.
- Notices should be used for important mutation and loading outcomes.

## 9. `src/features/theme`

Owns dark/light mode behavior.

Current flow:

```txt
createApp
  -> createThemeStore()
  -> apply theme mode to html element
  -> createNavbarController({ themeStore })
  -> navbar theme toggle
  -> themeStore.toggleThemeMode()
  -> persisted theme preference
  -> html.calcite-mode-light / html.calcite-mode-dark
  -> Calcite components and DataCatalogue CSS tokens
```

Responsibilities:

- theme state
- theme preference persistence
- system color-scheme fallback
- Calcite mode integration
- app CSS theme hooks
- navbar theme toggle UI

Rules:

- Theme behavior is frontend UI state.
- Theme state must stay under `features/theme`.
- Theme code must not depend on Jobs, AOIs, relations or map data.
- The root `html` element is the source of truth for active Calcite mode.
- Custom CSS should use semantic `--dc-*` tokens instead of hardcoded light-mode colors.
- Theme preference persistence must not block app startup if browser storage is unavailable.
- Map and custom popup content should remain readable in both modes.

## 10. `src/shared`

Owns generic utilities with no domain ownership.

Subfolders:

```txt
shared/
  api/
  config/
  dom/
  errors/
  events/
  utils/
```

Allowed responsibilities:

- API result wrappers
- generic error normalization
- safe config helpers
- DOM helpers
- event utilities
- small pure helpers

Avoid:

- AOI domain logic
- Job domain logic
- map-specific behavior
- vague catch-all files

If a helper starts depending on AOI, Job or map concepts, it belongs in that feature instead.

## 11. State principles

State is lightweight JavaScript state and should be introduced only where it solves coordination between UI, map, services and filters.

Current state ownership:

- Jobs store owns the visible frontend Jobs snapshot and Job mutation change metadata.
- Job filter store owns shared Job-domain filter state.
- AOI map filter store owns AOI overview map presentation state.
- Job cluster settings store owns Job point clustering presentation state.
- Selected AOI store owns selected AOI frontend values.
- Selected Job store owns selected Job frontend values.
- Theme store owns light/dark mode state.

Rules:

- Keep canonical Jobs state in `features/jobs/state`.
- Keep selected AOI state in `features/aoi/state`.
- Keep selected Job state in `features/jobs/state`.
- Keep Job filter rules and Job filter state in `features/jobs` while they only describe Jobs.
- Keep map-specific application of filters in `features/map/filters`.
- Keep AOI overview filtering state in `features/map/state` because it is map presentation state.
- Introduce a broader app-level filter state only if filters become truly cross-domain.
- Avoid hidden global mutable state unless documented.
- Preserve selected AOI/Job across refresh where practical.
- App composition may coordinate stores, but should not become the owner of feature-domain rules.

## 12. Service principles

Services isolate data source details from UI.

Expected service boundaries:

```txt
features/jobs/services
  loadJobs
  updateJobStatus
  getJobById
  getJobsByStatus

features/aoi/services
  loadAois
  getAoiById

features/relations/services
  loadAoiJobRelations
  loadAoiJobRelationSnapshot
  getJobsForAoi
  getAoisForJob

features/relations/domain
  buildRelationsFromJobs
  buildAoiJobSummaries
```

The exact APIs can change as implementation matures, but UI must not depend on mock/backend details directly.

Current relation service behavior:

- derives initial mock relations from normalized Job `relatedAoiIds`
- returns relation source metadata
- supports AOI summary derivation for future map renderer and popup use
- supports lookup from AOI to Jobs and from Job to AOIs

Current AOI service behavior:

- `features/aoi/services/aoiService.js` exposes AOI readiness validation for the configured ArcGIS FeatureLayer.
- `loadAois()` is intentionally still a facade skeleton while FeatureLayer owns current AOI display.
- AOI service does not own canonical AOI state yet.
- AOI service does not query all AOIs eagerly.
- AOI service should not become a backend contract layer before the real AOI Feature Service is confirmed.

Rules:

- Keep AOI readiness validation in the AOI feature boundary.
- Keep ArcGIS FeatureLayer lifecycle and display in the map feature boundary.
- Introduce canonical AOI state only when there is a confirmed UI/backend requirement.
- Keep test-service field mapping provisional until final AOI Feature Service inputs are known.

### Backend/AOI readiness input gate

Status: Documented

Backend/AOI-dependent implementation remains gated until the required external inputs are available.

Current readiness checklist ownership:

```txt
docs/BACKEND_CONTRACTS.md
  -> Job backend input checklist
  -> AOI Feature Service input checklist
  -> AOI/Job relation ownership inputs
  -> unblock criteria for backend/AOI implementation
```

Rules:

- Do not wire a Job HTTP adapter to runtime config before endpoint shape and auth behavior are confirmed.
- Do not add endpoint paths or backend API environment variables before they are confirmed.
- Do not introduce canonical queried AOI state before final AOI fields, auth behavior, geometry characteristics and service size are known.
- Do not implement AOI details before stable display fields and user-relevant AOI metadata are confirmed.
- Do not implement AOI clustering or representative-point layers before AOI geometry density, spatial reference and scale behavior are known.
- Do not treat provisional `GlobalID` relation matching as final until relation identifier ownership is confirmed.
- If a concrete frontend issue is found during manual testing, it can still be handled as a focused UI/UX phase without changing the backend/AOI gate.

## 13. Map and clustering architecture

Clustering must be treated as an explicit design decision.

Important constraints:

- AOIs are expected to be polygons.
- Polygon clustering can be misleading if AOIs are large or irregular.
- The app may need both an AOI polygon layer and a derived representative-point layer for clustering.
- The cluster strategy must be based on actual AOI geometry characteristics.

Preferred initial direction:

```txt
Detailed AOI polygon layer
  -> used for inspection, selection and popup

Derived AOI overview layer
  -> used for clustering or high-density overview if needed

Do not finalize clustering implementation before real AOI geometry or representative sample data has been inspected.

Current implementation status:

ArcGIS Map and MapView lifecycle is implemented under features/map/core.
AOI layer creation is isolated under features/map/layers.
AOI layer creation can use a configured Feature Service URL, but renderer, popup content and clustering are intentionally not finalized.
The app shows an initial map status warning when AOI Feature Service configuration is missing.

Do not finalize clustering implementation before real AOI geometry or representative sample data has been inspected.
```

### Job geometry layer architecture

Status: Done

Job geometry is displayed through read-only client-side ArcGIS FeatureLayers.

Current layer split:

```txt
Job polygon layer
  -> displays Jobs with polygon geometry

Job point layer
  -> displays Jobs with point geometry
```

Current behavior:

- Job geometry layers are created under `features/map/layers`.
- Job layer source data is loaded from `jobs/services`.
- Job layer source data is not loaded directly from `jobs/mock`.
- Job geometry renderer distinguishes active priority and Done status.
- Job geometry popup shows basic Job metadata.
- Job geometry selection and highlight are implemented through map controller highlight flows and app-level selected Job wiring.
- Job geometry popup actions open the dedicated Jobs panel details mode.

Rules:

- Keep point and polygon Jobs in separate layers because client-side FeatureLayers are geometry-type specific.
- Keep Job geometry display read-only until editing/selection workflows are explicitly introduced.
- Keep Job layer data refresh replaceable so it can later consume central Job state or backend data instead of a separate service snapshot.

### Job selection flow

Status: Done

Current flow:

```txt
Job geometry popup action
  -> app-level selected Job callback
  -> selected Job state
  -> Jobs panel opens in Job details mode
  -> selected Job geometry is highlighted on the map
  -> related AOIs are highlighted on the map
```

Rules:

- Job details should use feature-scoped custom popup content so the selected Job is derived from the popup content graphic rather than ambiguous popup ViewModel state.
- Job popup action wiring should wait for `view.popup.viewModel` with `reactiveUtils.whenOnce`.
- Selected Job state should live outside map layer construction.
- Map highlight should be owned by map layer/controller code.
- Jobs panel focus/expanded state should be owned by Jobs UI code.
- Selecting a Job from the map clears AOI-scoped list mode.
- Closing the Jobs panel or returning to the normal Jobs list clears selected Job highlight.
- Related AOI highlight for selected Job is handled through selected Job state and map controller highlight flows.
- Jobs panel details mode is the primary selected Job detail surface; compact card expansion remains a list-scanning aid.

Implementation note:

Job details uses a `PopupTemplate` action for action bar placement. A hidden Esri `CustomContent` item captures the feature-scoped Job selection from the rendered popup graphic, because `PopupViewModel` selected feature state can be ambiguous for point Jobs when multiple popup features are present.

Phase 25 popup/panel polish:

- Normal Job popups may remain open while the selected Job details panel is active.
- Leaving selected-Job context from the Jobs panel closes stale Job popup state.
- `createApp.js` owns the decision about when selected-Job context is left.
- `mapController.js` exposes a focused `closeJobPopup` method instead of making app composition inspect ArcGIS popup state.
- `mapPopupState.js` owns pure Job popup detection and close fallback behavior.
- Job popup detection should not close aggregate/cluster popups, because cluster cleanup is handled separately.
- The Phase 25 layout follow-up keeps the Jobs overlay pinned from top to bottom so list/details mode does not leave a bottom gap.

### Selected Job related AOI highlight

Status: Done

Current flow:

```txt
Selected Job
  -> relatedAoiIds from Job layer popup attributes
  -> app-level selected Job state
  -> map controller AOI highlight request
  -> AOI FeatureLayerView query by GlobalID
  -> AOI FeatureLayerView highlight returned graphics
```

Rules:

- Related AOI highlight should use selected Job state, not direct mock imports.
- Related AOI ids should come from normalized Job data carried through the Job map layer attributes.
- AOI matching currently uses `GlobalID`, matching the provisional frontend AOI id strategy.
- Clearing selected Job should clear related AOI highlight.
- Related AOI highlight is visual only; it does not change the AOI layer source or apply a permanent filter.
- Clustering and de-emphasis effects remain separate future map presentation decisions.

### Selected Job map focus

Status: Done

Selected Job map focus is an explicit Job details workflow.

Current flow:

```txt
Job details
  -> Focus map
  -> app-level selected Job event
  -> selected Job state
  -> Job layer scope filtered to selected Job id
  -> selected Job geometry highlight
  -> related AOI highlight
```

Clear flow:

```txt
Job details
  -> Clear map focus
  -> clear selected Job map scope
  -> clear selected Job highlight
  -> clear related AOI highlight
  -> restore normal Job layer filtering
```

Back flow:

```txt
Focused Job details
  -> Back to Jobs
  -> clear selected Job map scope
  -> clear selected Job highlight
  -> clear related AOI highlight
  -> show normal Jobs list
```

Rules:

- Selected Job map focus is initiated from Job details UI but coordinated by app composition.
- Job details UI must not import map controller code or relation backend details directly.
- Map focus uses the existing Job layer filtering path so shared Job filters and point clustering continue to work.
- Related AOIs are highlighted, not permanently filtered, until real AOI identifiers, geometry behavior and UX expectations are confirmed.
- Clearing selected Job map focus restores the normal map context without closing Job details.
- Backing out of focused Job details clears the selected Job map context because the user is leaving that focused details workflow.
- This flow must not introduce a final backend/AOI relation contract.

Implementation note:

`Focus map` is explicit rather than automatic. This avoids surprising map context changes when Job details is opened from the list, while still supporting a clear demo flow from Job details to focused map context.

### Map hover feedback

Status: Done

Current flow:

```txt
MapView pointer-move
  -> frame-throttled hitTest against registered Job/AOI layers
  -> first supported Job or AOI graphic
  -> cached FeatureLayerView highlight
  -> transient hover highlight
```

Rules:

- Map hover feedback is owned by `features/map/layers/mapHover.js`.
- Job geometry has hover priority over AOIs below it in the hit test result order.
- Hover state must remain transient map presentation state.
- Hovering an AOI must not update selected AOI state.
- Hovering a Job must not update selected Job state.
- Hover highlight must use a separate highlight handle from selected AOI, selected Job and related AOI highlights.
- Hover hit testing should be limited to registered Job/AOI layers.
- Hover layer views should be warmed and cached so normal pointer movement does not wait on layer-view resolution.
- Hover hit testing should be frame-throttled and coalesce pointer moves.
- Hover highlight should clear when the pointer leaves the map, when the window loses focus, when the document is hidden, when the user drags the map, when a map click begins or when the map controller is destroyed.
- Stale asynchronous hit-test results must not re-apply hover highlight after the pointer has left the map.
- Cursor styling is left to the default map cursor for now because the pointer cursor made hover feedback feel visually delayed.

### AOI popup action flow

Status: Done

Current flow:

```txt
AOI PopupTemplate action
  -> PopupViewModel trigger-action event
  -> app-level selected AOI callback
  -> selected AOI state
  -> selected AOI highlight
  -> Jobs panel scoped to selected AOI
```

Rules:

- Popup actions should be defined on the AOI `PopupTemplate`.
- Popup action wiring should wait for `view.popup.viewModel` with `reactiveUtils.whenOnce` because popup internals can be created lazily.
- Popup action handlers should extract stable AOI values from the selected popup feature.
- Popup action handlers should not load mock Jobs directly.
- Jobs panel filtering should use relation service/domain helpers.
- App-level composition should wire map events to Jobs UI behavior.
- Selecting `Show related Jobs` highlights the selected AOI on the map.
- Selected AOI highlight is visual only; relation filtering remains owned by the Jobs panel/relation flow.
- Closing the Jobs panel, reopening the normal Jobs list or selecting a Job clears the selected AOI highlight.
- Temporary popup debug logging should not remain in production-ready code.

Current action:

```txt
Show related Jobs
```

The action opens the Jobs panel, scopes it to Jobs related to the selected AOI and highlights the selected AOI.

Accessibility note:

When closing the Jobs panel, focus is moved back to the navbar Jobs control before the panel is hidden. This avoids hiding focused descendants from assistive technology.

### AOI-scoped Job map filtering

Status: Done

Current flow:

```txt
AOI PopupTemplate action
  -> selected AOI state
  -> Jobs panel scoped to selected AOI
  -> relation service resolves related Job ids
  -> map Job layer definition expressions include related Job ids
  -> Job point clustering follows the scoped visible Job set
```

Rules:

- AOI-scoped Job map filtering is map presentation state.
- The selected AOI state remains owned by `features/aoi/state`.
- AOI-to-Job relation lookup remains owned by `features/relations`.
- Map Job layer filtering remains owned by `features/map/filters`.
- Existing Job filters and AOI scope must be combined, not treated as competing filter modes.
- Done Jobs remain hidden by default inside an AOI scope unless the `Done` filter is explicitly active.
- Job point clustering should naturally reflect AOI scope through layer `definitionExpression` filtering.
- AOI scope must be cleared when the user returns to the normal Jobs list, closes the Jobs panel or selects a specific Job.
- If AOI scope resolution fails, the map must not leave a stale previous AOI Job scope active.

### Manual refresh flow

Status: Done

Current flow:

```txt
Jobs panel Refresh button or panel reopen
  -> Jobs store reloads through jobs/services
  -> Jobs panel rerenders
  -> data-catalogue:jobs-refreshed custom event with refreshed Jobs
  -> app-level refresh coordinator
  -> mapController.refreshJobData({ jobs })
  -> Job map layers repopulate from the same refreshed Jobs snapshot
  -> current Job filters reapplied
  -> current Job clustering settings reapplied
  -> AOI renderer summaries rebuilt
  -> active AOI scope or selected Job highlight reapplied best-effort
```

Mutation consistency flow:

```txt
Job status mutation
  -> Jobs store updates shared Jobs state
  -> Jobs panel rerenders
  -> open AOI popup summary re-renders from shared Jobs state
  -> app-level Jobs store subscription sees successful mutation change
  -> mapController.refreshJobData({ jobs })
  -> Job map layers repopulate from the shared Jobs store snapshot
  -> current Job filters reapplied
  -> current Job clustering settings reapplied
  -> active AOI map filters reapplied
  -> AOI renderer summaries rebuilt
  -> active AOI scope or selected Job focus/highlight reapplied best-effort
```

Rules:

- Job UI owns status button clicks and calls the Jobs store.
- Job UI must not import map controller code.
- The Jobs store may expose change metadata, but it does not own map behavior.
- App composition owns mutation-to-map synchronization because it coordinates Jobs state, map controller, selected AOI state and selected Job state.
- Map controller owns refreshing ArcGIS Job layer data and reapplying map-specific presentation state.
- Generated mock Jobs remain queued in the mock backend and should not appear on the map until they become part of the visible Jobs store after refresh or panel reopen.
- If map sync fails after a successful Job mutation, the mutation remains successful and a non-blocking map sync notice can be shown.
- AOI renderer refresh should not reset the AOI layer to the neutral default renderer before relation summaries are ready. Keep the previous renderer visible until the replacement renderer can be applied.
- AOI renderer summaries should use the shared Jobs store snapshot when available, so generated mock Jobs do not affect map-derived summaries before refresh or panel reopen.

Implementation note:

Mutation-to-map sync uses the same `mapController.refreshJobData({ jobs })` path as manual refresh, but it is triggered from app composition when `jobStore` reports a successful `jobStatusUpdated` change.

The Jobs UI remains unaware of the map. Status buttons call the Jobs store only. App composition coordinates the map update because it owns access to the Jobs store snapshot, selected AOI state, selected Job state and map controller.

The AOI renderer keeps the previous renderer active while relation summaries are rebuilt. This avoids a short neutral-color flash on AOIs that are colored because they have related Jobs.

Phase 22 test hardening:

- Manual refresh and mutation-to-map sync orchestration is isolated in `app/coordination/createMapSyncCoordinator.js`.
- The coordinator refreshes Job map data before attempting to restore selected AOI or selected Job map context.
- Selected AOI restore reapplies AOI Job scope and selected AOI highlight.
- Selected Job restore can reselect the refreshed Job model before reapplying map focus and related AOI highlight.
- Startup-time mutation changes remain recorded even when map sync is skipped before startup completion.
- Stale refresh results are ignored so older async refreshes cannot restore old selection state.
- Tests use injected map controller, selected-state stores and notice stubs to avoid ArcGIS-heavy integration tests.

### Startup loader and required data gate

Status: Done

Current startup flow:

```txt
createApp
  -> render app shell behind startup loader
  -> make app shell inert
  -> show transparent startup loader
  -> start map workspace behind loader
  -> validate AOI FeatureLayer readiness
  -> load Jobs through shared Jobs store
  -> populate Job map layers from loaded Jobs snapshot
  -> initialize map popup, hover, highlight, filters and clustering
  -> hide loader
  -> release app shell
```

Retry behavior:

```txt
Map/AOI startup fails
  -> startup loader shows map workspace retry countdown
  -> retry only map/AOI startup

Jobs load fails
  -> keep the ready map/AOI workspace
  -> startup loader shows Jobs load retry countdown
  -> retry only Jobs load

Job map rendering fails
  -> keep the ready map/AOI workspace
  -> keep the loaded Jobs snapshot
  -> startup loader shows Job map rendering retry countdown
  -> retry only Job layer population
```

Rules:

- Initial app access requires both AOIs and Jobs.
- Startup must not expose a partially usable app when AOIs or Jobs cannot load.
- Jobs initial load belongs to app startup, not to the Jobs panel.
- The Jobs panel should consume the shared startup-loaded Jobs store.
- Startup map layer population should use the Jobs snapshot already loaded by startup.
- AOI missing configuration is a startup blocker.
- AOI load failure is a startup blocker.
- AOI readiness states that indicate unusable AOI data are startup blockers.
- Post-startup manual refresh remains non-blocking when stale Jobs are still available.
- Notices are appropriate for post-startup outcomes, but startup failures should primarily be visible in the loader.
- Startup retry UI must not introduce backend-specific assumptions.
- The map workspace should start behind the loader, matching the Product Manager startup pattern.
- The startup loader is the only visible startup status surface.
- Map status messages must be suppressed during startup.
- Startup retry should resume from the failed stage where possible.
- A completed map/AOI startup stage must not be repeated just because Jobs loading failed.
- A completed Jobs load stage must not be repeated just because Job map layer rendering failed.

Cleanup notes:

- Startup retry is owned by the startup loader, not by map status or Jobs panel UI.
- Map status can still show post-startup map warnings, but it should not be used as the initial app retry surface.
- Jobs panel inline retry is reserved for post-startup refresh failures with stale Jobs still available.
- Initial Jobs loading must remain owned by app startup.
- Stale map status retry styling was removed after startup retry became loader-owned.
- Startup loader destroy cleanup now removes the loader element directly.
- Retry delay cleanup removes abort listeners after both abort and normal timeout.

Phase 21 test hardening:

- Startup stage orchestration is isolated in `app/startup/createStartupController.js`.
- The startup controller keeps stage readiness state across retry attempts.
- Retry after Jobs load failure should not recreate the map workspace.
- Retry after Job map rendering failure should not reload the map workspace or Jobs.
- Invalid Jobs load results fail startup before Job map rendering starts.
- Tests use injected stubs for map controller, job store and startup loader to avoid ArcGIS-heavy integration tests.

### AOI popup Job summary content

Status: Done

Current flow:

```txt
AOI PopupTemplate custom content
  -> selected AOI id from popup graphic attributes
  -> current shared Jobs store snapshot, when available
  -> current Job filters
  -> relation service snapshot
  -> AOI Job summary lookup
  -> popup summary metrics
```

Live-refresh flow:

```txt
Job filters change
  -> map controller reapplies Job layer filters
  -> AOI renderer refresh starts
  -> open AOI popup summary content re-renders

Jobs store changes
  -> app-level Jobs store subscription
  -> map controller asks open AOI popup summary content to re-render

Jobs refresh succeeds
  -> Jobs store changes
  -> Job map layers refresh
  -> open AOI popup summary content re-renders

Job status mutation succeeds
  -> Jobs store changes
  -> open AOI popup summary content re-renders
```

Current popup summary metrics:

- Related Jobs
- Active Jobs
- High-priority active Jobs

Rules:

- AOI popup summary content lives under `features/map/popups`.
- Popup summary content may use relation service snapshots, but must not know whether relations are mocked, geometry-derived or backend-provided.
- Popup summary content must not import from `features/jobs/mock`.
- Popup summary counts should reflect current Job filters where available.
- If the selected AOI id does not match relation summaries, the popup should show a neutral empty summary instead of failing.
- `Show related Jobs` remains a popup action and continues to open the Jobs panel scoped to the selected AOI.
- Open AOI popup summaries should refresh from current shared Jobs state when available.
- Popup summary live-refresh is best-effort and must not close/reopen the ArcGIS popup.
- Popup summary refresh must not block Job filter application, AOI renderer updates or manual refresh.
- Closed popup custom content can be cleaned up lazily on later refresh attempts.

Implementation note:

AOI popup live-refresh intentionally uses the shared Jobs store snapshot when available. This means popup summaries can reflect individual Job status mutations before the map Job layers are refreshed.

## 14. UI composition direction

Expected initial layout:

```txt
App shell
  Header / toolbar
  Main content
    Map area
    Job panel / list panel
  Notices
```

The layout should support both:

- map-first workflow
- list-first workflow

Current responsive scope:

- DataCatalogue is currently optimized for laptop/desktop browser use.
- Low-height desktop viewports should remain usable through internal panel/popover scrolling.
- Very narrow/mobile layouts are not a primary target unless this becomes an explicit product requirement.
- Panel and popover minimum widths may define the practical lower bound for supported browser width.

The exact responsive behavior can be refined later if the usage target changes.

### Original Jobs/AOI implementation gate

Status: Historical Phase 28 decision; applies to final Jobs/AOI integration, not a veto on the accepted new assignment-page scope.

Current decision:

The frontend UI-polish baseline is stable enough to pause open-ended polish work. New frontend implementation should be driven by one of these inputs:

- real backend information for Job loading, mutation, errors, authentication and guaranteed fields
- real AOI Feature Service information for fields, auth, geometry, spatial reference, service size and relation identifier ownership
- a concrete reproducible manual frontend issue found during testing

Rules:

- Do not add new backend endpoint paths, API base URLs or auth behavior without confirmed backend inputs.
- Do not add canonical queried AOI state, AOI details or AOI clustering without confirmed AOI inputs.
- Do not continue UI polish just to look for possible issues; use manual findings as the trigger.
- Keep docs/status reviews docs-only unless a specific runtime issue is identified.

## 15. Calcite-first UI principle

DataCatalogue should use Calcite and Calcite Components where they fit the UI need.

Default approach:

- use Calcite for interactive UI controls
- use Calcite for forms and filter controls where practical
- use Calcite for popovers, dropdowns, panels and actions where practical
- keep semantic HTML for layout and document structure
- follow Product Manager patterns when they are already established

When Calcite is actively not used for a UI element where a relevant Calcite component was considered, log the decision in `docs/CALCITE_USAGE_LOG.md`.

This log is intended to preserve project reasoning and provide useful feedback to Esri.

## 16. Validation principles

For implementation changes, validate relevant flows:

- app builds
- app loads
- no console errors
- loading states are visible
- error states are visible
- notices appear for important outcomes
- map interactions do not break list state
- list interactions can affect map state
- user-facing text is English
- no secrets are committed

Phase 20 test hardening:

- Service boundary tests should prefer injected adapters/services instead of reaching into mock internals.
- Store tests should verify externally visible state snapshots and change metadata.
- AOI readiness tests should use lightweight FeatureLayer-compatible stubs instead of ArcGIS runtime objects.
- AOI overview filter tests should cover both safe no-match filtering and non-destructive fallback when relation ids are incompatible with the AOI identifier field.
- Tests should not introduce backend endpoint, auth or environment assumptions.

Phase 21 startup coordination tests:

- Startup coordination tests should use injected map/job/loader dependencies.
- Tests should verify stage order and retry reuse through externally visible calls.
- Tests should avoid ArcGIS runtime objects unless a later integration-test setup is explicitly introduced.
- Startup tests must not introduce backend endpoint, auth or AOI contract assumptions.

Phase 22 map refresh coordination tests:

- Map refresh coordination tests should use injected map controller and selected-state stores.
- Tests should verify externally visible map controller calls instead of ArcGIS runtime objects.
- Tests should cover selected AOI restore, selected Job restore, mutation sync gating, stale refresh guards and refresh failure notices.
- Tests must not introduce backend endpoint, auth or AOI contract assumptions.

Phase 23 baseline review:

- Docs/status cleanup should not introduce runtime behavior changes.
- Backend and final AOI blockers should remain explicit when selecting the next work item.
- Next feature work should prefer existing UI/UX polish unless real backend or AOI Feature Service inputs are available.
- Documentation should avoid duplicating identical architecture sections during wrap-up updates.

Phase 24 cluster picker popup-state tests:

- Popup-state tests should stay pure and avoid ArcGIS runtime objects.
- Tests should cover aggregate popup detection through selected feature, view model selected feature and popup feature collections.
- Tests should verify that normal Job popups are not closed by aggregate popup cleanup.

Phase 25 Job popup/panel tests:

- Popup-state tests should stay pure and avoid ArcGIS runtime objects.
- Tests should cover normal Job popup detection, specific Job id matching and close behavior.
- Tests should verify that aggregate/cluster popup detection remains separate from normal Job popup detection.
- Manual layout validation should include Jobs panel list mode, details mode, sticky header behavior and full-height bottom alignment.

Phase 26 Filters popover validation:

- Validate the Filters popover on normal laptop/desktop viewports.
- Validate low-height behavior so the header and active-filter summary remain visible while filter sections scroll.
- Verify that Escape closes the popover.
- Verify that Job filters, AOI overview filters and Job point clustering controls still update map/list behavior as before.
- Very narrow/mobile layouts do not need pixel-perfect validation unless the app target changes.

Phase 27 map/list transition validation:

- Validate AOI popup -> Show related Jobs -> Clear AOI filter.
- Validate AOI popup -> Show related Jobs -> change Job filters -> Clear filters.
- Validate Job popup -> Show Job details -> Back to Jobs.
- Validate Job details -> Focus map -> Clear map focus.
- Validate Job details -> Focus map -> panel close.
- Validate manual refresh while changing AOI/Job context where practical.
- Verify that stale AOI/Job scope or highlights do not come back after context changes.

Phase 28 baseline readiness review:

- Docs/status reviews should not introduce runtime behavior changes.
- Do not start additional UI-polish work without a concrete reproducible manual issue.
- Do not start backend adapter implementation before real endpoint shape, authentication behavior and guaranteed Job fields are known.
- Do not start final AOI implementation before real AOI fields, auth requirements, geometry characteristics, spatial reference, service size and relation identifier ownership are confirmed.
- Use `npm run format:check` for docs-only packages; use `npm run check` or `npm run rdy` for runtime implementation packages.

## 17. Documentation rules

Update documentation when:

- a new feature boundary is introduced
- a backend assumption changes
- a mock behavior is added or removed
- a clustering decision is made
- a new important UI flow is implemented
- a known limitation is discovered

Avoid duplicating large sections between docs. Keep:

- roadmap and status in `PROJECT_TRACKER.md`
- backend contract notes in `BACKEND_CONTRACTS.md`
- architecture and folder ownership in `ARCHITECTURE.md`

## 18. DataCatalogue rename and assessment boundary

### Implemented by the rename candidate

- Frontend root: `src/DataCatalogue`.
- Display name: DataCatalogue. Package identity: `data-catalogue`.
- App-owned classes, DOM identifiers, custom events and map layer identifiers use `data-catalogue` prefixes. CSS variables use `--dc-*`.
- Existing Jobs, AOI, relation, map, notice and theme ownership stays in place.
- `features/theme/state/themeStorage.js` isolates new-key persistence and the legacy preference fallback. A valid DataCatalogue preference takes precedence; otherwise a valid pre-rename preference is copied best-effort without deleting the old value. Failed property access, reads and writes do not block theme application.
- Theme migration is same-origin only; it does not copy storage across hosts or ports.
- Package scripts, dependency versions, environment variable names and Vite configuration are unchanged.

### Assessment source boundaries

The assignment page has its own composition and service boundaries. Its UI consumes normalized Feature information, Work stream metadata, assignment state and comment history, not raw API responses or mock storage.

Keep source seams separate: Feature reads, Work stream/work-area reads, assignment/comment persistence and live map context. Expected API ownership is documented in `BACKEND_CONTRACTS.md`; do not guess unresolved routes or schemas. The external Workspace API name remains an integration-contract name until that owner changes it; frontend Work stream terminology does not rename backend contracts.

Represent Work stream map context through configurable bindings that can reference multiple layers. Work stream identity must not be a layer ID. Optional geography and future regrouping must not change the assignment UI model.

The direct-browser map adapter is a temporary test integration with live service data, not mock geography. Runtime authentication must be isolated from assignment persistence. Later backend-mediated access should replace the source boundary without moving auth into UI components.

Use paged bounded rendering for Features. Feature discovery retains type/status/name filtering. The Work stream UI intentionally has neither name search nor pagination; its service returns the complete applicable catalogue or active-ID subset, and the existing panel scroll region bounds rendering. Keep drafts separate from committed assignments and preserve Feature selection across list changes.

The application shell owns navbar navigation, while Jobs/AOI owns its startup gate. `createApp.js` places the blocked map workspace and interactive startup loader inside one Jobs workflow host as sibling surfaces. Only the map workspace becomes inert/aria-hidden while startup is blocked, so Retry remains usable and the navbar can open Feature assignment. Workflow navigation hides or reveals the whole Jobs host without changing startup truth; returning before startup succeeds therefore exposes the same blocked state again. No navbar-height offset, loader pointer-event bypass or startup-disable path is used.

Backend projects and the Product Manager sibling are outside this implementation boundary. Root metadata changes must be restricted to references needed for this frontend.

### DC-001 implementation ownership

| Boundary                                              | Ownership                                                                                                                                                                    |
| ----------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `app/ui/createWorkflowNavigation.js`                  | Lazy in-shell navigation; consults the page before leaving, hides/reveals the Jobs workflow host and retains the main-map/startup state. No router or domain persistence.    |
| `features/assignmentPage/createAssignmentWorkflow.js` | Composition root selecting prototype services and the assignment map implementation.                                                                                         |
| `features/features`                                   | Deterministic NM/KP mock summaries/details; combined name/type/status filters and paged Feature reads.                                                                       |
| `features/workStreams`                                | Complete applicable Work stream catalogue lists and zero-to-many geography bindings. No assignment overlap rule, user-facing name search or pagination.                      |
| `features/assignments/domain`                         | Active-relation status, draft comparison and append-only comment application.                                                                                                |
| `features/assignments/mock`                           | Versioned local persistence, deterministic saved-history fixtures, structural validation, immutable returned snapshots and prototype-only reset.                             |
| `features/assignments/services`                       | Replaceable Feature/Work stream/assignment service composition; deterministic delay and one-shot failure injection.                                                          |
| `features/assignments/state`                          | One authoritative selected-Feature generation; draft/save lifecycle, deduplicated Save, refusal to switch while dirty or saving, stale completion suppression.               |
| `features/assignmentPage/ui`                          | Four accessible panel regions without visible headings, compact Work stream rows, stable draft controls, Save/Discard/Cancel navigation dialog and render-target validation. |
| `features/assignmentPage/state`                       | Independent latest-request owners plus pure Work stream Show active/Show all mode rules.                                                                                     |
| `features/map/core/createBaseMapView.js`              | Shared SDK Map/MapView foundation with existing runtime configuration and defaults. Jobs retains its layer and popup composition.                                            |
| `features/map/assignment`                             | Direct-browser Work stream source seam, metadata/sample checks, layer/rendering ownership, selected Feature graphics and selection-only map focus.                           |

The Feature list has 25 rows per page. Work streams are not paged: `Show active` requests only current active IDs and `Show all` requests the complete applicable catalogue, which renders inside the panel's internal scroll region. If a selected Feature has zero active assignments, active-only mode normalizes to all; an assigned Feature does not override an existing all-mode preference. Saved history and drafts remain within their Work stream row, and expanded history renders at most 20 comments at once.

The session freezes edits and context switches during Save. Repeated Save calls share the same Promise. A failed mutation leaves the original draft intact; a completed mutation replaces the saved snapshot and draft together. New comments require an active relation in the current draft. Unassigning does not delete existing comment drafts, but domain validation blocks Save until the relation is reactivated or those drafts are removed. UI components patch comment textareas rather than replacing them on keystrokes. Browser unload uses `beforeunload`; in-app transitions use a native modal dialog with Save, Discard and Cancel.

App-shell workflow navigation preserves the intent of navbar controls after dirty-state resolution. Returning through `Jobs` invokes an explicit open action once after the assignment page has allowed the transition, so a panel that was already open before entering assignment is not toggled closed. The normal main-workflow Jobs control still uses the separate toggle action. Both actions share the same app-shell context reset and open/close branches; title navigation only restores the main workflow. Assignment domain/session code does not own these actions.

Map selection has its own generation within the map boundary. Assignment/comment changes update renderers without `goTo`. Shared layers are styled assigned when any bound Work stream is assigned; all successfully loaded unassigned layers remain visible. Selected Feature, assigned Work stream and context use distinct shapes/line styles as well as color, mirrored by application-owned legend swatches. The source checks metadata and a bounded geometry query through public SDK APIs, with a 20-second abort deadline. Failure does not manufacture Work stream geography. A small application-owned top-right Retry action with a public Calcite refresh icon explicitly recreates that map instance without adding a dedicated toolbar row.

### DC-API-04 v4 map and preferences boundaries (2026-10-29)

The existing ArcGIS `Map`/`MapView` instances remain authoritative. The shared
`createBaseMapView` adapter registers optional main/assignment viewpoint persistence;
`createBasemapSettings` owns the light/dark basemap choice and applies it to registered
maps. `createBasemapSelector` lazy-loads public ArcGIS `arcgis-expand` and
`arcgis-basemap-gallery` components and connects them via `view`, without moving to
`arcgis-map`. Browser API keys remain optional and must be restricted on the server side.

The main-map `calcite-shell-panel` uses `float-content`: its Action Bar consumes layout
width while one mutually exclusive content panel floats over the map. `createPipelineVisibility`
separates catalogue availability from per-user visibility; `mapController` loads the
complete Workspace geometry context only when the catalogue is reloaded. The renderer
updates existing `Graphic.visible` and symbol attributes on checkbox/status changes
without clearing the `GraphicsLayer` or requesting geometry again.

For the live Main Map, `shared/api/loadWorkspaceOverview` is the bounded read
coordinator: it fetches the Pipeline catalogue followed by at most two concurrent
Pipeline overview reads, with a maximum of 20 Workspaces per page. It publishes
one complete startup catalogue to `createPipelineVisibility`. The app passes
that catalogue to `liveJobServiceAdapter` and the map controller. The first Jobs
load consumes the embedded membership once and joins in-flight startup catalogue
work. API normalization remains in `shared/api`.

For subsequent live loads, including manual Refresh, panel opens that need a
read and scheduled Main Map refresh, the Jobs adapter calls the same bounded
loader for a new catalogue. An
embedded membership page covers up to 200 members. A null page falls back to
the existing membership route, and overflow continues from page two. The Job
store cancels superseded reads and publishes the fresh catalogue alongside the
successful Jobs result. App composition adopts that catalogue without reentering
the startup callback, preserves valid Work Scope choices, updates counts and
requests one AOI reload for the current Process union. Uncommitted live
refreshes are canceled on leaving Main Map. The initial catalogue read can
still finish in the background. On return, a dirty membership revision owns
the next read. Otherwise the panel reuse policy and the automatic due time
continue from the last successful catalogue read.

The Workspace geometry source reads matching polygons from that catalogue and
falls back to Workspace detail independently for missing polygons or mismatched
references. The map keeps healthy, identical coverage and its popup through
membership-only changes. The existing Workspace and Package AOI overlays own
geometry cancellation, rendering and disposal. Package Assignment remains a
separate workflow.

The Main Map refresh coordinator adapts ProductCatalogue's active 120-second
schedule. It arms after the first catalogue attempt settles and pauses while
hidden or outside Main Map. One overdue read can run on return. The Store
coalesces equivalent catalogue requests and retires older reads for navigation,
membership invalidation or a contextual status write. The overlay's existing
completion event carries explicit Refresh feedback when a user joins a read.
The navbar reports the last successful catalogue read in local time and
retains that time when a later read fails.

The timer skips while its catalogue read, a user status operation, Workspace
coverage or the Package AOI overview is still loading. Equivalent AOI reads
share one operation and keep healthy, identical graphics and labels. Valid
coverage remains mounted when an unrelated Workspace changes. Scheduled
catalogue reads use the existing visible-list comment availability path.
Details, History and the active popup's 30-second lock reads keep their
independent lifecycles.

Preferences are application-owned (`features/preferences/state` and `ui`), with
independent localStorage permissions for theme, basemap selection, and map position.
Map position uses separate `main` and `assignment` slots and is disabled by default.
On disable, persisted values are removed. `shortId` is the user-facing Package identity,
whereas `packageId` stays stable for API operations and deep links.

A real Package AOI and manual Workspace overrides require backend-owned verified
contracts; frontend controls may not fabricate coordinates or persistence.

### DC-API-04 v5 map shell and preferences correction (2026-10-30)

The v4 `calcite-shell-panel` display mode was insufficient in local browser testing:
opening Pipelines or Jobs still resized the map. `createMapWorkspace` now owns a fixed
CSS grid with a public Calcite Action Bar in the first column, MapView in the second,
and one application-owned absolutely positioned panel host over the map. The panel
host never participates in grid sizing; the MapView is not recreated on panel toggles.
The live MapView zoom UI moves to bottom-right using the public `view.ui.move` API.

The main workflow enables the Jobs action immediately in live mode, independently
of optional Workspace geometry requests. Existing mock startup gates remain. The
Preferences gear opens an application-owned non-modal header panel with native
Theme and persistence controls; outside click and Escape close it, and Escape
restores trigger focus. This replaces the unreliable v4 Calcite Popover hookup
without accessing component internals.

The shared basemap settings service provides four allowed basemaps to both ArcGIS
Basemap Galleries. Automatic theme defaults apply until an explicit gallery
selection; a manual selection takes priority over future theme changes and can be
reset in Preferences. Only an explicitly selected basemap is persisted. Legacy v4
nondefault selections are migrated. Workspace visibility remains an in-place
`Graphic.visible` change without geometry refetch or MapView reset.

### DC-STAB-02D — Binding deadlines and Jobs focus continuity (candidate, 2026-11-04)

Binding reads, preflight, independent POST/DELETE operations, and reconciliation are
bounded individually by a 30-second frontend deadline in
`features/assignments/services/withBindingRequestDeadline.js`. Each request receives
an `AbortSignal`; the deadline also settles when transport or HTTP-body consumption
ignores cancellation. An aborted mutation is **not** evidence that the backend rolled
it back. The live assignment service stops the remaining batch after a timeout,
network failure, or ambiguous server error instead of blindly replaying writes.
Ordinary definitive independent mutation failures still produce per-Pipeline outcomes
and authoritative reconciliation.

`createAssignmentSession` remains the sole owner of the draft and Save lifecycle.
An uncertain write or a failed post-write reconciliation sets
`reconciliationRequired`, retains the desired draft, and prevents another Save or
Package navigation until an explicit read-only **Check saved bindings** succeeds.
That action updates only the authoritative saved record, not the desired draft.
An explicit **Discard local draft** confirmation is an escape hatch that clears the
local selection; it does not undo or verify a server mutation. The backend still lacks
operation IDs, idempotency keys, versions, and an authoritative operation-completion
contract, so a late server-side write after verification remains possible.

`features/jobs/ui/createJobsFocusRecovery.js` maintains logical focus by Job identity
and public action name when list/details subtrees are re-rendered. Keyboard-triggered
status and Refresh actions restore focus to their replacement control or to a stable
fallback if the original disappears or becomes temporarily disabled. External pointer
interaction invalidates pending restoration. The implementation uses DOM focus
operations and public Calcite component hosts only, never shadow-DOM internals.
