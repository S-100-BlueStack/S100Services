# DataCatalogue backend gaps

Use the [tracker](PROJECT_TRACKER.md) for current priorities and acceptance,
and [backend contracts](BACKEND_CONTRACTS.md) for source-verified resources.
Current follow-ups include Compilation actor deployment, verification of
coordinated History v5 rollout, archived Package
discovery, deployed search verification, broader binding concurrency and
Workspace lock deployment verification. The tracker records local acceptance of COMMENT-01.
Earlier candidate notes preserve the gaps known at delivery. Later entries
record the verified geometry and binding reads that superseded the original
proposals.

> Terminology (2026-12-14): the live frontend calls Pipeline a Process.
> Pipeline remains the technical backend entity and API terminology throughout
> this gap register. Workspace remains a distinct entity. No backend gap is
> resolved by the display terminology change.

## Package reference rollout (2026-12-15)

Verify the [creation contract](BACKEND_CONTRACTS.md#dc-package-references-01-be---package-references)
on Windows with retained targets, including manual and archive creation with
automatic bindings. Before client adoption, confirm ordered ID readback from
the deployed API. A successful POST alone cannot prove support. A client
must not retry an uncertain create just to add missing links.

Reference availability follows event retention. Independent target reads
provide no cross-stream snapshot or durability across store resets.
Source Data Management and production API readiness remain separate work.
The Notice to Mariners viewer is parked pending source from the backend
owner. Generic links require no Notice-specific interpretation.

## WorkZone ZIP operating limits (2026-12-14)

The existing DataCatalogue import endpoints support local testing with
fictional records. Before processing confidential documents, review group
access, attachment ownership and WorkZone permissions with the backend owner.
The upload buffers bytes before import validation. Check multipart overhead
and actual proxy, IIS, Kestrel and form limits. Review orphan detection,
cleanup, retention and durable event storage. Separate attachment, geometry
and event writes can survive interruption. No idempotency key or unique
case lookup can resolve a missing receipt. Keep STORE-01, Source URI,
BIND-02 and direct external integrations separate.

## Membership response size (2026-12-14)

The backend supports lean reads. Verify deployment before relying on omitted
member AOIs. Native hydration counts and timing remain an optional evidence
gap. The [tracker](PROJECT_TRACKER.md) records the local HTTP comparison.

## JOB-01 - Backend acceptance, frontend rollout and durability

JOB-01-BE-01 is accepted at `9505e0145dce1dc41d5dcd2ae1bff350c9fc44d6`.
JOB-01-FE-01 was accepted locally and committed at
`0e7c7c7e9f19c60c0265f0b64489ee27a628ece4`. It reconciles status conflict
and uncertain outcomes against the affected Workspace. Deployment remains
unverified. History v5 supersedes the earlier v4 deployment target.

The contextual QC backend was accepted at
`3adb2ba92e764571e46b0eb29efde2b714fb23e0` with local backend and frontend
tests passing as reported by the user. The user accepted the QC frontend and
committed it at `748b019f412cf36c6a28130d93ad75b76ba5b7f1`, including shared
History v5 readers and Discard/Reopen verification. Verify compatible rollout
across the backend and all v5 readers before shared use. Whole-Package completion and archival remain
separate. QC role separation is deferred. `DC-QC-REWORK-PACKAGE-01` tracks
future related-Package creation on rejection, including decisions on copied
content, references, assignment, source lifecycle and atomic retry safety.

Restart loss in `InMemoryEventStore` is accepted for current development.
STORE-01 remains separate. It must preserve committed event identities and
versions, assignment-round boundaries, actors and contextual Compilation/QC evidence during
a future provider migration. The existing legacy geometry PUT revision gap
remains independent.

## Main Map presentation follow-ups

- **DC-QC-ACTOR-01.** The user locally accepted Compilation attribution in
  the QC list and committed FE-01 at `58cfd5605fd5304ba5eccd8533796c36577b52a7`.
  The accepted BE-01 files were verified at their canonical paths in
  `a9da629d`. Deployment is pending. Corrected backend Windows checks and
  the distinct compiler/reviewer account scenario remain unconfirmed.
- **PAGE-02.** Discovery is complete and the A/B/C direction is approved.
  The user locally accepted and committed BE-01 at
  `8faeebd054163c97a768d28513b754a15d51ecee`. The accepted PAGE-02A frontend uses the
  [exact-ID metadata contract](BACKEND_CONTRACTS.md#page-02a-be-01---exact-id-package-metadata)
  for authoritative multi-ID reads, preserving the bounded list shortcut
  and independent full Workspace membership. In controlled transport
  fixtures, 250 and 2,500 metadata requests became 2 and 13 batches,
  respectively. Native browser, IIS and CoreHost performance remains
  unmeasured. The user reported FE acceptance at
  `a43331d447d8f77cb7e7faa97481074a926b10b2`. Deployment is unverified.
  The accepted B backend skips response AOI hydration on explicit opt-out.
  The user locally accepted and committed PAGE-02B-FE-01 (`4b6873d1`).
  Both membership paths request `includeAoi=false` in the verified merge
  export at `4b199ab248cecb6141907acff6a56f1d4fd29b3e`. Deployment remains
  unverified.
  C remains parked and would consider
  server-side filtering and complete-group pagination if measurements
  justify it. Preserve all matching map contexts and independent Workspace
  counts. See the [tracker](PROJECT_TRACKER.md) for fixture evidence.

## PAGE-01 - Retained search and historical lifecycle (2026-12-01)

PAGE-01-BE-01 was accepted locally at `968c7a95a9631659e095f522aec9b7c2bb954efb`.
The revised FE-01 was accepted locally and committed at
`1487857f0c4d3b0993db302eb3442b7cc17043b3` per the user. It uses the existing
`GET /v1/packages` query and required acknowledgment in Package Assignment
with read-only individual History. Deployed API/performance checks remain pending. Existing Assignment map inspection supersedes the proposed
standalone FE-02 map preview. A category-specific Notice to Mariners viewer
would require separate relation contract discovery. Older PAGE-01 and
PAGE-02 notes below describe their original deliveries.

DC-PACKAGE-HISTORY-01 is part of PAGE-01. Retained searches include discarded
Packages and use canonical detail and individual History reads. Current
assignment and contextual Compilation status do not establish an
authoritative completed or archived Package. Durable Package identity,
retention and history across restarts remain tied to STORE-01 and an agreed
lifecycle and retention policy.

## DC-PACKAGE-EDITOR-BE-01 - Edit deployment and original source retention

The [accepted backend contract](BACKEND_CONTRACTS.md#dc-package-editor-be-01---edit-package-metadata-and-severity)
compares original/current metadata and Severity and records committed deltas.
The user reported acceptance of EDITOR-FE-01 at
`db1564183e0dd7d390e68c3be13856ccf3d04271`, including both metadata/Severity
History consumers. Shared writes require compatible deployments, which remain
unverified. The accepted Geometry Editor contract and open rollout conditions are documented below.

STORE-01 must supply restart-safe event persistence, including committed versions,
event IDs, creation-batch evidence, and actor/time/correlation data under an
agreed retention policy. Attachment-backed imports and reference-only sources
need an immutable source retention and authorized retrieval policy, including
source bytes, version/identity, access and availability guarantees. A reference
may point outside retained storage. The edit API preserves existing references
and attachments and performs no access or retention probe.

## DC-PACKAGE-EDITOR-DESCRIPTIONS-BE-01 - Rollout and retained data

The [version 2 contract](BACKEND_CONTRACTS.md#dc-package-editor-descriptions-be-01---version-2)
was locally accepted and committed at
`7ba2e9a412b61c42a41a7f4cf556cf7dab06c96c`. Deployment remains unverified.
The user reported local visual acceptance and commit of DESCRIPTIONS-FE-01
Correction 02 v3 at `32d85c612fab18d7f9a59181fc7172a06bbbea33`. Shared
description writes still require coordinated backend/client rollout and
retirement of incompatible clients.
Once a description edit is retained, version 1 History explicitly returns
409 on every valid page for that Package. Version 1 edits retain the
metadata/Severity scope with the same revision mechanism.

Structurally valid legacy lists beyond 16 entries or 8,192 default Web JSON
bytes remain readable and comparable. Their description writes are disabled.
Malformed descriptions are unavailable for comparison and description
writes. Existing metadata/Severity permissions apply to both cases. The
prevalence of larger or malformed stored values remains unmeasured. Editing
them requires a separate bounded audit contract. STORE-01 and immutable
source retention and authorized retrieval remain independent requirements.

## DC-PACKAGE-EDITOR-BE-02 - Legacy geometry writes and native/event-store boundary

The [geometry Editor contract](BACKEND_CONTRACTS.md#dc-package-editor-be-02---sparse-geometry-editing)
uses a revision-protected PATCH for active GeneralSubmission Packages with
verified Original evidence. Legacy PUT retains its request fingerprint,
replacement policy and tests. Its external consumers and intended use are
unknown. An intervening legacy event invalidates the revision used by PATCH.
A later unguarded legacy PUT can overwrite a successful PATCH or change
geometry outside the new Editor category/discarded policy. Coordinate any
future revision protection or migration with the backend owner.

Native geodatabase writes and the event store have separate transaction
boundaries. Known append rejection after native commit may leave unreferenced
new rows. Server logs identify only the bounded newly allocated set along
with correlation and phase. Retain all potentially referenced rows on
uncertain native or append outcomes. An operator must establish that rows
are newly allocated and unreferenced by any current or historical consumer
under guarded or quiesced writes before separately authorized cleanup.
Missing durable retention evidence blocks deletion. STORE-01 still owns
durable event, creation-batch, head and historical reference retention.
Original Package geometry is the normalized stored creation geometry.
Original source bytes and authorized access remain separate dependencies.

The user reported local Windows x64/CoreHost acceptance of BE-02 v3 at
`f309b6f4` (52 focused geometry and 563 backend tests). FE-02 v5 was locally
accepted and committed at `5e290ba6f7f7df665631f5d879b5f7bcb099b2c1`, as
reported by the user. Local npm gate acceptance follows the commit convention;
exact logs and coordinated deployment remain unverified.
Staged native writes are limited to local geodatabases and reject changes
whose persisted precision or structure differs from the prepared shape.
Readable unsupported or oversized groups can be retained or edited by
permitted reference-only operations. History v3 is explicit opt-in.
Coordinates, storage references and private source URIs are outside History
evidence. Coordinate client rollout for History v3 and preserve existing
description deployment gates before using either workflow on shared data.

## DC-CREATOR-EDITOR-02 - Create verification and reconciliation

An absolute source reference remains required. A case-number-only workflow
would require a different source contract. The current response may omit
the original scheme and authority. No exact-source lookup, create receipt
or idempotency key exists. A non-201 or incomplete outcome after dispatch
may leave a recorded Package or persisted AOI. Without sufficient canonical
ID evidence, retain uncertainty and review the operation with the backend
operator. Absence from a projected list cannot prove a create failed.

Confirm deployed category routing and SSO. DC-CREATOR-DUAL-GEOMETRY-01 projects
explicit coverage with or without details and matches target dimensions.
Verify the native target with the Creator's WGS 84 XY polygon, including
multipart coverage and holes. If the target rejects valid geometry, capture
the API error and native class spatial reference and dimensions. Projection
lag may require normal list or Main Map Refresh, including when an ambiguous
write completes after the first return read. The metadata and Severity edit candidate is described above. Version-guarded
AOI editing remains separate.

## DC-CREATOR-EDITOR-03 - Native round-trip acceptance

Verify Rectangle and Circle as detailed polygon surfaces, repeated point
members in order and Workspace membership for an explicitly drawn polygon
with a gap or hole. For opted-in creation, samples, imports and replacement,
verify the projected envelope and collapsed-axis fallback against the native
target's reference and tolerance. Record submitted geometry, stored readback
or errors for any discrepancy.

The existing absolute Source URI contract applies while the backend owners
review source-file locations. Creator requires description text when a
language is selected. The backend accepts an omitted description array.
The reported deployed rejection remains unverified. If it persists with
language set to Not specified and no description, capture the HTTP status
and sanitized response, including structured errors.

## OWNER-01 - Workspace responsibility actions

OWNER-01-BE-01 is the accepted backend for direct, advisory Workspace responsibility.
Any caller with current catalogue access and a mapped B-number can take over.
Only the owner can release. The lock is independent of Package assignment,
Job progress and QC. The API uses a single-host ArcGIS transaction for
conditional takeover and release. Same-account release and reacquire cannot
be distinguished by an owner-only precondition. Multi-writer deployment
requires a verified provider-level conditional write.

Backend local acceptance is user-reported in the tracker. Deployments still
need their own Windows/CoreHost, retained-row migration, Negotiate and AD
checks. Externally managed schemas require reviewed preparation and an
edit-transaction check. The user reports deployment and acceptance of
OWNER-01-FE-01. The tracker records the accepted commit and follow-up
browser acceptance for the hover and confirmation candidate.
STORE-01, History Manager, lock enforcement and the ArcGIS Pro plugin remain
separate.

## COMMENT-02 - Binding-scoped Main Map read contracts

Accepted COMMENT-02 v2 supplies binding-pair availability and filtered comment pages
with the actual History event UUID. An older API without the pair contract or
the scoped response cannot establish presence or absence for Main Map. A
scoped comment page without the optional event UUID can still show text and
the recorded account. COMMENT-03 v2 adds editable Discarded and read-only
reason history in its candidate. The new runtime paths require local
Windows and browser acceptance. Durable retention remains an event-store concern.

## COMMENT-01 - Binding comments

The [authorized read/append and history contract](BACKEND_CONTRACTS.md#comment-01---process-binding-comments)
was accepted locally at `18c29ff4aa34dfcc72fbdb7924a20540ee178581` as reported
by the user. The current store retains comments across unbind/restore for the
lifetime of its events.
Future store migration must retain the binding history and the retry identity
lookup. BIND-02 still covers stronger concurrency for multi-binding updates.

## DC-PACKAGE-TIMELINE-03 - Package history actor attribution (2026-11-25)

TIMELINE-02's authorized paged read was accepted and committed at
`d453900ffe342354aaf52a628f0b085fd905d6e7`. TIMELINE-03 adds write-time Windows
actor attribution to the existing Package and binding events; the user reports
passing local checks and browser acceptance at `c0e9497d81fc3e2b4acc70416e501117c401b3c3`. Legacy events remain unattributed;
explicit startup sample operations record `System`. Request-triggered automatic
assignments inherit the initiating principal. Never infer an actor from the
history reader or current locks.

- **Retention decision:** no separate permanent history work item. The active
  Eventuous store remains in-memory until the planned durable store is adopted.
  History retention follows that store. Adapt the history read to the future
  store and historical binding streams during that migration.
- **`DC-PACKAGE-TIMELINE-04` (deployment verification):** the user accepted the
  separate authorized event-scoped AD name and photo read locally. See the
  [TIMELINE-04 acceptance record](PROJECT_TRACKER.md#dc-package-timeline-04---active-directory-actor-profiles-2026-11-25).
  Verify the deployed IIS process identity, default naming context,
  cross-account reads, photo visibility and browser CSP. A missing or failed
  profile falls back to the recorded account and neutral icon. Mutations and
  history pages perform no AD reads. Names and photos are current directory
  attributes and stay outside events and persistent browser storage.
- Historical Workspace context and persistent Job status/history are not
  supplied by this read. `DC-PACKAGE-HISTORY-01`, `JOB-01`, `PAGE-01`, and functional
  QC remain separate. Do not turn current bindings, temporary Job status or QC
  into audit events.

See [BACKEND_CONTRACTS.md](BACKEND_CONTRACTS.md) for the history contract.

---

## DC-MEETING-02 - Package history and quality control (2026-11-24; historical requirements)

Recorded from the 2026-11-23 internal meeting. The user reports that the history and QC backend capabilities are not yet available. This is a requirements/gap entry, not independent verification of the latest backend implementation or a proposed executable API contract. See [PROJECT_TRACKER.md](PROJECT_TRACKER.md) for UI requirements and priorities.

- **`DC-PACKAGE-TIMELINE-01` - individual Package history:** Agree authorized, read-only history retrieval using the canonical Package identity, including event identity, time and ordering, actor visibility, event semantics, optional contextual scope, version/retention, bounded paging or continuation, consistency, and absent/error states as applicable. Decide which events must actually be recorded and persisted before the frontend can display them. Distinguish a valid empty history from unsupported or unavailable history. Do not infer an audit trail from temporary frontend status or current bindings. Related but distinct: `DC-PACKAGE-HISTORY-01` historical Package discovery, `JOB-01` persistent contextual Job status/history and `PAGE-01` global Package search.
- **`DC-PACKAGE-QC-01` - Compilation/QC workflow:** Define whether working/QC state belongs to the Package or a Pipeline/Workspace-specific work item; authoritative state values, eligibility, permitted transitions, ownership/authorization, persistence, concurrent transition protection, and how the state is returned and filtered for list/map queries. Agree how mode filtering affects Workspace counts and Package visibility, including unknown state and context-specific duplicates. `OWNER-01` Workspace locking and existing Severity or `Done` / `No update` statuses do not establish this lifecycle. The accepted design-only frontend preview (user-reported commit `d038defa009814f60e6c25c660f232a2dce6a722`, merged at `d91b54b2a0cbe1ff00a60f483a5f0f39f5d3a3fc`) exposes Compilation/QC selection in the live Main Map list with an explicit unavailable-filter notice. It does not publish a scope change, filter data, persist workflow state or perform mutations. This backend gap remains open until the contract is verified.
- **`DC-PACKAGE-DETAILS-PANEL-01`:** Frontend-only reuse of the existing authorized Package details read and normalized metadata is the intended scope. Verify that read on the implementation baseline; do not request a new endpoint merely to reproduce existing Package Assignment information. History and QC integration remain independent.

The historical DC-PACKAGE-TIMELINE-01 design-preview candidate provided the
left Details presentation using explicitly fictional, fixed examples. It makes
no history request and does not infer events from current metadata, bindings or
temporary status. Real history is explicitly unavailable, not an empty result.
No event types, field names or ordering contract are asserted by the example
list. At that stage the history read remained open. See the history entry above
for the implemented read, actor attribution and profile deployment checks.

## DC-ASSIGN-MATCH-PREVIEW-01 - Deployment and frontend acceptance

BE-01 supplies an authorized, read-only snapshot for one Package/Pipeline
pair. See the [backend contract](BACKEND_CONTRACTS.md#dc-assign-match-preview-be-01---prospective-workspace-matches)
for exact input, output and failures. The user accepted BE-01 after a Windows
x64 build, 10 focused endpoint tests and 573 full backend tests. The known
test-identity correction is included in `7fb5a3e2`. Compatible deployment
remains unverified.

The user reported local FE-01 acceptance and commit at `425170a1`.
The live Assignment page renders prospective matches for unsaved additions
in an independent layer.
A missing or incompatible evaluated AOI, an unsupported display geometry or
an unavailable API produces a visible preview state. Save still depends on
authoritative binding readback.

---

## DC-FIRST-LOOK-01 — Backend-dependent demo requests (recorded 2026-11-23; not implemented)

- **`DC-ASSIGN-MATCH-PREVIEW-01`:** Preview prospective automatic Workspace
  intersections for an **unsaved** Package/Pipeline binding, without a write.
  Saved bindings currently provide authoritative post-Save matches; they do not
  establish a verified pre-Save prediction read. Check existing authorized API
  operations before proposing a new contract. A preview must be clearly
  distinguished from saved membership, including gray/dashed map treatment;
  stale requests must not publish. This is **not** the retired `OVERRIDE-01`
  manual Workspace include/exclude proposal.
- **`DC-PACKAGE-HISTORY-01`:** The Package list and temporary contextual Job
  statuses do not by themselves establish historical/archived Package
  discovery. Define what counts as historical; verify server-side search,
  pagination, ordering, stable identity, authorization, retention and read-only
  detail access. This complements but does not silently close `JOB-01`
  persistent Job status/history or `PAGE-01` global Package search.

No backend endpoint, schema, persistence or authorization change is implied by
this planning note. UI-only legend and symbology follow-ups are tracked in
[DC_FIRST_LOOK_BACKLOG.md](DC_FIRST_LOOK_BACKLOG.md).

---

## DC-ASSIGN-AUTOMATCH — Active scope supersedes manual override proposal (2026-11-17)

The latest Package Assignment requirement is **automatic geographic Workspace
membership only**. Live rows now display only the saved Pipeline binding's
backend-derived Workspace list, without local include/exclude drafts. No new
Workspace write API is requested or assumed. The historical OVERRIDE-01
contract proposal below documents an earlier design direction and must not be
treated as active scope unless explicitly re-approved. Backend ownership of
membership intersection and readback is unchanged.

---

## DC-PERF-FE-01 — Combined Workspace overview status (2026-11-16)

DC-PERF-BE-02 now supplies a bounded, Pipeline-scoped combined Workspace
geometry and first-200 Package membership read. The frontend candidate consumes
this route on live Main Map startup. DC-MAIN-MAP-PERF-01 also consumes a fresh
overview on manual Refresh and other live reads after startup reuse expires.
The earlier individual-read fan-out in DC-PERF-02 and DC-BE-FE-02 describes
pre-integration behavior. Null geometry/membership components and membership
pages beyond the first 200 still use individual endpoints. Package Assignment
continues to use its own reads.

**Still open:** no atomic multi-request snapshot/version token, no bulk Package
_metadata_ in the Workspace overview, and no controlled browser timing or
response-size comparison for DC-MAIN-MAP-PERF-01 in the browser. The
PAGE-02B local HTTP comparison covers membership AOI omission only.
Verify actual SSO/deployment and concurrent backend updates before closing
PAGE-02.

---

## DC-PERF-02 — Remaining startup read contracts (2026-11-13)

The existing verified `GET /v1/packages` contract now supports a bounded
frontend Package metadata shortcut when a complete assigned Package page
covers all requested Workspace members. This reduces N individual reads in
small/medium catalogues without modifying the backend. It does **not** expose
Workspace membership; `/v1/packages/geometry` also does not establish membership.

**Still open with the backend owner:** an efficient read which can supply
Pipeline/Workspace membership plus the required Package summary data for a
specified work scope, with stable contextual identities, bounded pagination,
server-side authorization, explicit consistency/version semantics, and no
per-Workspace request fan-out. The exact endpoint and schema must be agreed,
not presumed. Workspace geometry remains an individual-detail read without a
verified batch/revision contract. Reassess after production-like cold/warm HAR
measurements, not from source-level request counts alone.

---

## DC-BE-FE-02 — Follow-ups after Pipeline-scoped AOI correction

The selected Pipeline geometry read is available in the backend and now
used by the frontend candidate, but a Workspace-scoped **bulk geometry**
contract is not verified. Do not infer Workspace intersections from direct
Pipeline assignment or send an invented Workspace query parameter to
`/v1/packages/geometry`. The separate contextual Jobs loader still performs
one membership read per Workspace and Package metadata hydration per unique
Package; optimize only with a verified aggregate/batch backend contract.
Workspace auto-match display is derived from saved Pipeline bindings and
spatial intersection; manually assigning individual Workspaces has been
disallowed by the latest meeting requirement. Creator/Editor mutations and
external NM/WorkZone integration contracts are **not yet verified**.

---

## DC-BE-FE-01 — Backend read gaps reclassified (2026-11-12)

Source verified at backend commit `313ea65a4fc07276da587a3f0acb038b72190e66`. The earlier missing list-summary and bulk Package AOI read prerequisites have been supplied in backend source and are now integrated in a frontend candidate:

- **PAGE-01 assignment summary:** `GET /v1/packages` now returns direct `hasPipeline` and `pipelineBindings`, without per-row binding fan-out. Full-text search and historical Job status discovery are still unsupported.
- **GEO-01 bulk Package AOI:** `GET /v1/packages/geometry` now supplies paged stored Esri AOIs. The candidate's opt-in overview is not a Feature Service and does not alter selected Package geometry.
- **PAGE-02 follow-up:** the Main Map still loads full Workspace membership.
  PAGE-02A batches authoritative multi-ID metadata reads. The geometry
  page supplies no membership and remains a separate read.

Manual Workspace overrides, persistent comments and real Job workflow status remain independent backend gaps. Do not mark either newly available endpoint as deployed/accepted without live testing. Earlier statements below reflect the contracts available at their recorded dates. See [DC_BE_FE_01_VALIDATION.md](DC_BE_FE_01_VALIDATION.md).

---

## DC-UX-01 v5 — Per-page binding fan-out removed (2026-11-06)

`PAGE-01`: The live Package listing still does not provide authoritative saved
Pipeline names per row. V4 read every Package's bindings separately, causing
unacceptable browser performance. V5 returns to reading only a selected
Package and caching its confirmed status and Pipeline IDs for the lifetime of
the assignment page. Unselected/uninspected Packages remain without extra
saved-binding details. Cached data may be stale after concurrent changes by
other users and is refreshed on a new selection or confirmed readback. If full
page-wide details become necessary again, the backend owner should supply an
efficient, paginated/batch summary contract with identity and snapshot semantics.
No undocumented endpoint, persistence behavior or status inference was added.

Earlier v4 fan-out descriptions below are historical, not active behavior.

---

## DC-UX-01 v4 — Per-page Package binding summary fallback (2026-11-06)

`PAGE-01` / list-summary follow-up: the current `GET /api/v1/packages` page
response does not include assigned Pipeline names or an authoritative per-item
assignment flag. V4 shows these facts **before Package selection** by calling
existing `GET /api/v1/dispatcher/bindings?packageId=...` for each Package on the
current page, with at most four concurrent reads and cancellation on navigation.
It resolves user-facing Pipeline names through existing `GET /api/v1/pipelines`.
Binding read failures do not become `Not assigned` or silent partial success.

This is intentionally an interim frontend workaround; a 25-item page may need
up to 25 binding GETs plus its list and Pipeline catalogue GETs. Backend owners
should provide an authorized paged/batched summary with stable Package identity,
assignment status, Pipeline display names, consistent paging/snapshot semantics
and filtering, so large catalogues do not depend on per-row intersection reads.
No new endpoint is assumed and no global historical result is fabricated.

`OVERRIDE-01`, `COMMENT-01` and durable Package completion/history remain open.
Local editable Workspace/comment drafts still cannot be saved by the verified v1
API; the editor does not claim otherwise. V4 does not change those contracts.

---

## DC-UX-01 v3 — Editable previews and comment drafts remain backend gaps (2026-11-06)

`OVERRIDE-01`: selected Pipeline rows now render scoped Workspace checkboxes
without an extra expansion action. The initial checked set comes from saved
automatic overlap. Differences are only draft previews, with no API write,
saved-summary change or map update. Reverting a checkbox to its original value
clears that override. The backend override contract is still missing.

`COMMENT-01`: each Pipeline has a `speech-bubble` editor for a local binding
comment. Live draft comments are protected by navigation and block Save; no
backend comment endpoint is called and no comment is represented as persisted.
The backend owner must provide verified binding-comment persistence, readback,
identity, author/time, update/cancel semantics and authorization before the
frontend can implement durable Save. Previous “no comment editor” notes below
refer to older candidates, not v3.

`PAGE-01`: the Package list response does not supply a collection of assigned
Pipeline names; v3 shows a selected Package's saved names after its binding
read, not fabricated names in all rows or an N+1 list-read pattern. A future
list summary or efficient batch read is required to show all Pipeline names
and precise assignment statuses across paginated results.

---

## DC-UX-01 v2 — OVERRIDE-01 UI preview, persistence still blocked (2026-11-06)

**OVERRIDE-01 remains blocked by backend**, but the frontend now lets users
try manually adding/removing Workspaces within an active Pipeline. Lazy catalogue
reads use existing `GET /api/v1/workspaces?pipelineId=...` paging; saved binding
Workspaces establish the initially checked automatic result. Manual choices are
kept only in the active browser draft, visibly marked `Preview change` and
resettable. They cannot be saved or reflected in the saved binding summary,
assignment map or Jobs. The Save operation rejects any outstanding manual
Workspace changes rather than silently persisting Pipelines alone. Backend
contract requirements below remain unchanged. The earlier statement that
there is no editable manual Workspace UI applies to older candidates.

---

## DC-UX-01 — Search and completed Package history gaps (2026-11-06)

`PAGE-01` remains open: v1 Package listing has no free-text query parameter
or content search. DC-UX-01 explicitly labels its client-side matching
**Search this page**; matching only covers the current server page's name,
short ID and title. Previous PAGE-01 notes saying “search disabled” document
older frontend behavior, not this candidate. Global title/details search needs
backend-supported query semantics and pagination-aware results.

`JOB-01` remains open: Done/No update are mutually exclusive, reversible
**temporary** statuses keyed by `(packageId, pipelineId, workspaceId)`, not
backend Package state. There is no verified durable completion history or
status-search/pagination contract. A backend owner must define lifecycle,
identity, persistence and ordering before frontend history queries can be
implemented. Until then, no UI may claim that old completed Packages are
retrievable after leaving the current loaded membership snapshot.

`PAGE-02` still applies: current live Packages in the main map expand all
Workspace membership pages, then hydrate individual Packages. That read path
is not a stable, globally searchable historical feed. Do not implement
client-only pagination of that snapshot as authoritative history.

---

## DC-API-06 geometry integration update (2026-11-05)

The previous read-contract blockers **GEO-01 and GEO-04 are resolved in source**.
Verified backend commit `58264e4297872b356001611473d7090bd1b5102d`
(introduced in snapshot `8960c5f815d4a4bb3a1af6733406250d024b2334`)
provides `GET /api/v1/packages/{id}/geometry` with actual Esri JSON fields
`aoi` and nullable `detailedGeometry` (`points`, `curves`, `surfaces`).

The DC-API-06 frontend candidate reads that **existing** route and renders
only the selected Package on the assignment map or the selected Job's Package
on the main map. Nullable detail groups are supported, geometry is projected,
and stale selections cannot replace later geometry. This change does **not**
implement automatic loading of every Package's AOI at startup, publish a
Feature Service, or change geometry persistence/authentication.

**GEO-01/GEO-04 state:** Backend implemented / frontend implemented in DC-API-06
candidate; **real browser/API and performance acceptance pending**. The
existing source provides no geometry version or paging and reads all detailed
coordinates at once. Large Package payloads, actual SR/datum projections,
replacements made by other users, permission failures and IIS/SSO remain
runtime verification items. The frontend uses an 8-million-character / 150,000
coordinate display budget and a 20-second geometry-read deadline (not an API
contract). No cross-selection cache is used because version/ETag is absent.

**OVERRIDE-01 remains blocked**: manual effective Workspace membership still
needs separate backend read/write/concurrency semantics. Workspace coverage
and Package AOI are separate geographical entities and must not be conflated.
Historical “GEO-01 remains unresolved” statements below apply only to earlier
backend snapshots.

---

## DC-API-04 v3 browser-feedback follow-up (2026-10-29)

- **OVERRIDE-01 is now a confirmed requirement:** a user must be able to add/remove
  Workspace membership after automatic AOI intersection, including Workspaces outside the
  Package AOI. The current v1 API cannot persist this choice. This frontend candidate
  intentionally does not show editable manual membership controls until the backend supports
  a verified mutation and effective-membership read. This is not a denial of the requirement.
- **GEO-01 (generalized) and GEO-04 (detailed Features):** neither Package AOI coordinates nor
  detailed Feature coordinates are exposed through the verified v1 Package reads. A basemap
  plus Workspace polygons must not be confused with either geometry. No Feature Service is
  required for the proposed backend read APIs.
- **STORAGE-01 (frontend preferences):** basemap choice is now stored in browser localStorage
  as `dataCatalogue.basemap.v1`; persisting each map's last extent/center/zoom, reset UI and
  migration/validation rules remain a documented frontend follow-up. Storage contains no key.

### OVERRIDE-01 — required backend decision and contract

Agree a Package/Pipeline/Workspace identity and durable override representation with API owners.
The effective membership must combine auto-intersections with explicit inclusions and
exclusions, without turning the geographically automatic result into an immutable limit.
The backend must own all of the following, rather than the frontend guessing:

1. A read returning auto-matched IDs, explicit includes/excludes, effective Workspace IDs,
   their scope (`packageId`, `pipelineId`), and a version or precondition token.
2. Authorized create/update/delete or desired-set mutation semantics with validation and
   concurrency handling, plus defined behavior when a Pipeline binding is removed or restored.
3. The same **effective** membership in binding responses and in Workspace `packages` paging;
   otherwise the selected Package appears in assignment but not in Jobs.
4. Correct handling of stale workspace IDs, renames/deletions, no-overlap manual inclusions,
   removed auto-overlap, conflict responses and restart persistence (temporary event store
   during demo is acknowledged).
5. Exact reconciliation after every write, including partial and failed results, before a
   frontend draft may claim Saved. No fabricated local-only membership records.

The current `POST /api/v1/dispatcher/bindings` accepts only `packageId` and `pipelineId`;
`GET /api/v1/dispatcher/bindings?packageId=...` recomputes intersections. Neither is a
confirmed manual Workspace assignment contract. Backend teams choose the actual route and
response shapes before frontend work begins.

---

## Historical DC-API gap register (2026-10-29)

### Correction notes at delivery

- **GEO-01 remains unresolved:** rendering all Workspaces cannot supply separate Package or
  Job AOI coordinates. A verified, read-only geometry contract is still required before
  drawing those footprints; a published ArcGIS Feature Service is not a prerequisite.
- **GEO-02 remains frontend-implemented, browser-verification pending:** main-map coverage
  now requests every available Workspace for enabled Pipelines, rather than a selected
  Workspace. Failed individual polygons must remain visible in notices; list/binding flows
  must continue independently. Verify performance against the actual Workspace catalogue.
- **PAGE-02 performance follow-up:** showing all Jobs by default reads all Workspace package
  memberships, then hydrates each unique Package. Requests are bounded but can be numerous.
  Measure real-world API volume and latency; batch/snapshot API extensions remain backend-owned.
- **DEPLOY-01 (hosting):** direct `GET /assignments` and Package deep-link URLs need the
  production host to serve the application entry page for client routes. Vite local SPA
  fallback is not production proof. No IIS/router changes are included here.

This is a frontend correction. No backend endpoints, contracts or auth rules have changed.

Baseline: `829bb6ee9ff9b6925431d5f040f9a1b55eba297d`. Updated: 2026-10-29.
Historical snapshot. Use the current sections above for PAGE-01, OWNER-01 and JOB-01.

| ID          | Status                                            | Evidence / precise gap                                                                                                                                                                                                                                             | Candidate behavior / verification needed                                                                                                                                                                                                                                                              |
| ----------- | ------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| API-01      | Blocked runtime verification                      | Program.cs configures Windows Negotiate and the access policy. No approved deployment origin, SSO session, rights, proxy/CORS setup or representative live response capture is supplied.                                                                           | Configurable native-fetch client; same-origin credentials default; explicit `include` opt-in. Validate GETs and one controlled POST/DELETE with the real permitted user. No mock fallback or login invention.                                                                                         |
| GEO-01      | Blocked Package/Job generalized AOI coordinates   | Package GET returns stored geometry references, not coordinates; `{id}/geometry` is PUT only. No verified read-only AOI route in bundled executable v1 controller source.                                                                                          | Workspace geography is implemented independently. No Package/Job footprint or Feature Service dependency. See the actionable read-only proposal below.                                                                                                                                                |
| GEO-04      | Blocked detailed Feature geometry coordinates     | PackageResponse.DetailedGeometry exposes metadata/references but no verified browser-readable detailed Feature coordinates or SR. A generalized rectangular Package AOI is not a substitute for its detailed Features.                                             | Backend owners define read-only authorized geometry access for Feature identities and a bounded browser-friendly response. No synthetic detail AOIs or Feature Service dependency is introduced.                                                                                                      |
| GEO-02      | Frontend implemented; browser acceptance pending  | Existing Workspace detail route returns actual stored Esri JSON. Coverage SR is determined by the geodatabase, not assumed to be WGS84.                                                                                                                            | Both maps consume v1 detail via shared validation and GraphicsLayer overlays. Four concurrent reads per map; scoped errors and lifecycle guards. No service mapping required. Verify actual SR/projection and rendering locally.                                                                      |
| SEV-01      | Source verified; wire test pending                | `PackageResponse.Severity` is `ulong?`; ApplicationServicesConfiguration adds enum conversion only, with no uint64 string converter. OpenAPI represents Severity numerically. Deployed bytes have not been captured.                                               | Raw decimal JSON integers are preserved before normalization; decimal strings also work. Test `0`, `9007199254740993` and `18446744073709551615` from real response text. A proxy that already rounded a number cannot be repaired by the browser. Unsafe numeric/exponent encodings fail explicitly. |
| SEV-02      | Deferred business detail                          | Numeric priority bands are not agreed.                                                                                                                                                                                                                             | Exact numeric labels/order only. No High/Medium/Low live thresholds. Null is visibly unspecified, separate from the sentinel.                                                                                                                                                                         |
| JOB-01      | Intentionally mock-only                           | No v1 Job aggregate or workflow status persistence. Temporary labels are accepted; final lifecycle remains undecided.                                                                                                                                              | In-memory status keyed by the full three-part tuple; resettable, visible mock notice; no API status writes. Final lifecycle/storage requires a backend contract.                                                                                                                                      |
| JOB-02      | Deferred unsupported live fields                  | No proven deadline or automatic follow-up contract.                                                                                                                                                                                                                | Deadline marked unavailable; no generated live follow-up Jobs. Demo behavior remains separate.                                                                                                                                                                                                        |
| BIND-01     | Source verified; live write acceptance pending    | DispatcherController and PipelineAssignmentService implement independent POST/DELETE, active binding GET and intersection-derived Workspaces. Conflicts return 409; no transaction endpoint.                                                                       | Sequential independent mutations with individual outcomes and authoritative reconciliation. Validate mixed 201/204/403/409/network outcomes locally. A browser abort is not treated as rollback.                                                                                                      |
| BIND-02     | Deferred concurrency extension                    | Binding responses expose update time but no ETag/precondition or atomic desired-set update.                                                                                                                                                                        | Re-read before every save/retry, avoid duplicate local Save, reconcile after writes. Concurrent users can still change bindings between reads; no lost-update guarantee is claimed. Require agreed version/precondition semantics for stronger concurrency.                                           |
| PAGE-01     | Deferred search extension                         | Package GET supports category, geometry, hasPipeline, pipelineId and paging, not name search or Severity sort.                                                                                                                                                     | Package list uses server filters and paging; name search disabled. No page-only filter masquerades as global search. Jobs sort complete membership across all discovered Workspaces, independent of map visibility.                                                                                   |
| PAGE-02     | Performance / snapshot follow-up                  | Bounded Workspace overview supplies the first membership page. The metadata list shortcut and targeted reads remain separate. No cross-page snapshot token.                                                                                                        | Null or overflow pages read individually. Duplicate identities, changing totals and incomplete pages fail visibly. Concurrent changes preserving totals cannot always be detected. Compare local browser performance before proposing a new contract.                                                 |
| COMMENT-01  | Candidate; local acceptance pending               | Authorized Package-scoped read and append use retained binding events.                                                                                                                                                                                             | Verify Save, retries, inactive history and the Windows actor locally. Current store retention and BIND-02 remain separate.                                                                                                                                                                            |
| STORE-01    | Accepted for testing only                         | Source uses temporary in-memory event storage.                                                                                                                                                                                                                     | Integration tests may lose API data on restart. No claim of durable binding/Package/Workspace storage. Production persistence remains backend-owned.                                                                                                                                                  |
| OWNER-01    | Out of current scope                              | Workspace owner/lockedAtUtc and claim/release routes exist; they describe responsibility, not progress.                                                                                                                                                            | Fields retained in normalized Workspace values, never mapped to Job status. Claim/release mutations are not implemented.                                                                                                                                                                              |
| OVERRIDE-01 | Confirmed requirement; backend contract missing   | Manual Workspace inclusions and exclusions per bound Package/Pipeline must coexist with automatic AOI overlap. Current BindRequest has only PackageId/PipelineId; GET bindings and Workspace package queries calculate intersections without override persistence. | No misleading manual Workspace editor until an authorized read/write/reconciliation contract is agreed and implemented by backend owners. See proposal below.                                                                                                                                         |
| V2-01       | Excluded                                          | DataCatalogueAPI.csproj excludes ProductsController.cs and related v2 product files.                                                                                                                                                                               | Only executable v1 routes are used. No v2 dependency.                                                                                                                                                                                                                                                 |
| QA-01       | Pending local quality gate and browser acceptance | The verified DC-STAB-01 source handoff included `src/styles/tokens.css`. Offline `npm run check` stopped at missing Prettier; three test-file imports failed without installed `@arcgis/core`.                                                                     | There was no baseline CSS-token import failure in that audit. Run the full local `npm run check` and authenticated browser/ArcGIS/SSO tests. Offline syntax and test counts do not establish browser acceptance.                                                                                      |

## Confirmed decisions

Package-level assignment, multiple Pipelines, overlap-derived Workspaces, Workspace-backed
Jobs, context-scoped mock status and lower-is-higher Severity including the `Not prioritized`
sentinel are confirmed. Historical v4 uncertainty about these points is superseded.

## GEO-01 — read-only generalized Package AOI retrieval proposal

This is a backend follow-up proposal, **not** an implemented or assumed endpoint.
A published Feature Service and direct browser geodatabase access are not prerequisites.

1. Expose actual generalized rectangular AOI coordinates through an authorized read-only
   Package read extension or dedicated GET chosen by the API owner. Do not return only a
   featureClass/GlobalID reference, detailed Features or a browser-calculated envelope.
2. Include the canonical Package ID, current generalized geometry reference and a geometry
   revision/updated timestamp. Return Esri JSON polygon with an explicit valid horizontal
   spatial reference (WKID/latestWKID or WKT), either as a documented string or object.
   Define null/no-geometry separately from missing Package and unavailable storage.
3. Apply the existing catalogue authorization and visibility rules. No extra browser ArcGIS
   credentials or new authentication/CORS model should be needed. Do not expose storage paths.
4. Define 400 invalid identity/input, 401/403 authorization, 404 missing Package, and a clear
   error for unavailable geometry storage. Specify whether absent geometry is a nullable 200
   or a separate response. Return user-safe ProblemDetails, never a successful empty polygon.
5. Define payload/vertex limits and cancellation behavior. Jobs can include many Packages;
   agree a bounded batch/scoped response or efficient on-demand detail policy before broad
   Job footprint loading. A revision/ETag permits conditional reads and safe bounded caching;
   do not claim geometryRef alone changes whenever coordinates change.
6. Verify exact Package-to-reference identity; correct rectangular generalized AOI even where
   detailed Features differ; null/missing/forbidden/storage-error responses; multipart/holes
   only if permitted by the generalized contract; finite coordinates and SR preservation;
   changes/revision invalidation; paging/batch identity isolation; large payloads and aborts.
   Add API integration tests plus browser overlay alignment and stale-selection tests.

Until supplied, both live maps show Workspace coverage only. Job status, Severity and binding
operations remain independent and available. No proposed route is called by this candidate.

## GEO-03 — geometry format and projection acceptance

Frontend limitation / runtime verification, not a required backend implementation change.
The source accepts curve polygons; this adapter deliberately rejects `curveRings` with a scoped
message. Straight rings with holes/multipart are supported. Supporting curves later requires
validated public SDK conversion/densification and fixtures; no silent linearization is used.
WKID/latestWKID and WKT are passed to SDK projection. Unknown/unsupported references, unavailable
projection assets and non-simple projected polygons fail visibly. Client projection uses SDK
default equation-based transformations; grid-based transformations/vertical projection are not
provided. Validate alignment with actual Denmark/Greenland coverage and datum requirements.
The 2 MB / 100,000-vertex limits are frontend display bounds, not new backend contracts.

### DC-API-04 v4 — confirmed backend dependencies and shortId identity (2026-10-29)

- **OVERRIDE-01 remains backend-owned.** Users must be able to add and exclude
  individual Workspaces for a Package/Pipeline even outside automatic AOI overlap.
  Automatic membership remains the default. Backend must define authoritative
  effective-membership read, explicit override mutation(s), authorization,
  conflict handling, and persistence before editable UI can be implemented.
- **GEO-01 and GEO-04 remain backend-owned.** The assignment map must render the
  currently selected Package's generalized and, when requested, detailed geometry.
  Both require actual Esri JSON coordinates and spatial references in verified
  read-only API contracts. A Feature Service is not required. Do not draw all
  Packages on assignment, infer coordinates from a Workspace polygon, or dereference
  `geometryRef` directly from the browser. Jobs-map Package geometry is also pending.
- **PAGE-01 identity clarification:** there is no Package name or name-search
  contract. The frontend uses `shortId` for user-facing list identity, with
  canonical Package ID reserved for API reads, mutations and deep links.

There are no backend changes or invented routes in this frontend candidate.

### DC-STAB-02D binding outcome limitation (2026-11-04)

Frontend request deadlines and read-only reconciliation improve recovery, but a
client-side timeout or abort does not prove that a Package–Pipeline binding write
was rejected or rolled back. A mutation may complete on the backend after a
subsequent GET. `BIND-02` therefore remains open: a server operation identifier,
idempotent mutation semantics and/or version preconditions are needed to guarantee
that the authoritative read and later writes cannot race a previously timed-out
mutation. Do not represent an unknown outcome as a successful rollback or invent
an API status endpoint.
