# Frontend hardening tracker

**Original documentation baseline:** `b52a4ac0833edac94b466176f3f7c6154090f502` (2026-10-26).
**Current documentation-audit snapshot:** `7898a0b110e9e7ff7d67d9127bec82ed849979f1` (2026-12-03; verified committed documentation, SevenCs stylesheet and path inventory; developer-reported acceptance).
**Purpose:** Current frontend status, outstanding decisions and links to the authoritative feature contracts. This is a planning record, **not** evidence that the current build or demo environment passed a new smoke test.

This compact tracker replaces the accumulated implementation diary. For historical status descriptions and commit-by-commit acceptance notes, consult the Git history of this file before this consolidation. A completed task is not reopened merely because its earlier implementation report was removed from the active branch.

## Documentation and source-of-truth boundaries

- The task's explicitly selected baseline commit and its actual source files remain authoritative. Do not infer the current code from tracker entries or an older branch.
- [Development rules](../AGENTS.md), [architecture invariants](INVARIANTS.md), [module map](MODULE_MAP.md) and feature READMEs describe current preservation requirements and implementation boundaries.
- [Demo readiness](demo-readiness-plan.md) defines the required manual checks and known demonstration limitations. [Release readiness review](frontend-release-readiness-review.md) contains the wider release audit.
- [Normalized frontend workflow](normalized-workflow-frontend-adaptation.md) records the accepted S-57/S-101 integration. [Popup contracts](../src/features/map/popups/README.md), [data sources](../src/features/dataSources/README.md), [Product identity](../src/features/products/README.md) and [Review](../src/features/review/README.md) provide domain details.
- [UI/UX backlog](ui-ux-design-backlog.md) records **accepted interaction behavior** and remaining design decisions. It is not a second implementation tracker.
- Runtime assertions, backend responses and current tests take precedence over historical assumptions. Report verification results only when actually run or explicitly reported by the developer.

## Package contract reconciliation

PC-CONTRACT-MAP-01 is developer-accepted (commits `340ead87080218f18cae8745ee5ef72af538cdca`
and `fa8529dfe80bdeb7a89f8e4c6d53c18f51d21a16`). PC-CONTRACT-WORKFLOW-01 restores canonical
ENC popup commands and is developer-accepted at `9d06628cebc96d4b89326ca198c1f43a44dadda6`.
The same export confirms the locally accepted membership bootstrap fix and SQL regression.
PC-CONTRACT-JOBS-01 CORRECTION-01 v2 is developer-accepted at
`f70038ce790aba2c98353f676ecd22ee81ad36e4`, included in merge
`a10e8c5a5ca07e77cce0c0e68bba32e3230254fe`.
HISTORY-01A was accepted at developer-reported commit
`030d19ebd414ec144e014e25fbc90dd66ae04506`, merged at
`d611e5349933b59ef86362e4959155194620ac70`.
HISTORY-01B was accepted at developer-reported commit
`8f0ca33066e1be373f2fe40d96f8aaaff118d72c`, merged at
`9c7ba4d6c3bf161e6dcd9883296bcdb6aece40ce`. It groups production steps
in Main Map and Dashboard and adds historical candidate files to Main Map.
Dashboard historical artifact actions are deferred to PC-SCHEDULER-DASHBOARD-01.
Actor identity discovery remains open for backend SID display-name resolution.
HISTORY-01C adds recorded delivery attempts to both History panels and candidate-level
IC-ENC report preview to Main Map. The developer accepted HISTORY-01C at
`3e7044cda6dac0591e31f824035c9088d9e50f27`, merged at
`5879bfc342cac7f8d1edf742d7a6cf5005c619e9`. Live IC-ENC testing remains outstanding.
Automated report production and exact delivery-to-report evidence remain backend follow-ups.

PC-CONTRACT-WORKSPACES-01 CORRECTION-01 is pending local acceptance. Analyze and Review use
Package membership, named lifecycle values, candidate files and grouped History.
Analyze observes jobs for a selected Package. Review and S-102 remain read-only.
See [workspace contracts](../BACKEND_CONTRACTS.md#enc-workspaces-pc-contract-workspaces-01).
Dashboard functional acceptance remains outstanding. Cleanup stays parked.

## Demo stabilization snapshot

| Area                               | Accepted/current position                                                                                                                                                          | Demo acceptance or limitation                                                                                                                                                                                                             |
| ---------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| FI-027 / FI-012 search and Locator | FI-027 accepted at `a0fde73c`; light-theme hover correction at `c4b0f7e1`. R03B (`540141e0`) supersedes the persistent input with separate Search/Locator actions.                 | Product search and geographic Locator are separate workflows. Verify hover, keyboard/focus, Escape, light/dark and geographic navigation.                                                                                                 |
| FI-029 popup presentation          | Shared Pause/Resume, Discard, Send/Accept and Tools icon row committed at `dbc1466400d18b92d5589d8d7392bd27ae6be86c`; owner reported the ENC-package UI regression looked correct. | **Presentation is accepted, not universal mutation dispatch.** Ordinary non-package Product mutations remain disabled absent a verified source-owned backend eligibility/dispatcher contract. No legacy Freeze/Export route substitution. |
| FI-043 Introduction                | Route onboarding accepted at `9280c650`; Back/Forward replay correction accepted at `69b0d329` (developer-reported).                                                               | Previously accepted tour interactions remain intact. PC-ONBOARDING-REVIEW-01 v2 is developer-accepted; full-system demo smoke is not documented.                                                                                          |
| Existing routes / workspaces       | Dashboard, Analyze, Review, Product Collection and History features have accepted implementations with independent refresh and source-aware ownership.                             | Retain the regression matrix for future use; no separate full-system demo-verification task is scheduled. Node checks alone do not establish demo readiness.                                                                              |
| Deployment and branding            | FI-017 environment-configurable logo/favicon is accepted; neutral repository fallback remains.                                                                                     | Local ignored `public/branding/` asset or reachable deployment URL may serve development branding. Never commit organization-specific assets or secrets inadvertently.                                                                    |
| Demo-only scope                    | Stable existing functionality; **no new SDK, labels, Linked Annotations, Sonda, Vitest, FeatureEffect, React or broad refactoring**.                                               | Explore separately after freezing an accepted demonstration baseline.                                                                                                                                                                     |

**PC-SCHEDULER-STATUS-01 (accepted).** The ENC Main Map filter
now separates In production from Idle. Popup and overlap activity leave aggregate labels and
colors intact. See [filter migration](../src/features/map/filters/README.md#supported-dimensions).

**November 2026 reconciliation:** Aggregate `Package.Status` controls package AOI symbols,
filters, popup header/overlap status and the Package-status row (`54436f7`); S-101/S-57
Export Candidate statuses remain separate. Subsequent frontend work added Basemap Gallery
(`d09a1db`), initial Main-map and Analyze readiness (`d400be0`, `1065291`),
shared Preferences polish (`1ac36e4`), focus/reduced-motion (`6f38fdb`), responsive
navbar/Dashboard calendar (`dfd38de`) and confirmation/Notice Center accessibility
(`63c89ff0`). The planned general UI-polish sequence is complete; accept only
concrete real-usage findings and demo regressions as new frontend work.

**No new full-system demo smoke pass is asserted by this documentation update.** Record exact commit, test environment, supported Products, pass/fail/skipped items, and backend caveats in [the demo plan](demo-readiness-plan.md).

### Post-R06 reconciliation (2026-11-24)

The developer accepted and committed the R06 visual baseline at `48e8fa39`,
Dashboard reporting backend at `dca718363ec901add42985e4da1755fecf409a31`, and
final reporting frontend (including v5.1 onboarding and v5.2 Links corrections)
at `c382d760f2f137974eaade673e5029112b288cc4`; the frontend is merged at
`c45a1255ea9a7138cc5045de0bc8ec90d39d48dd`. R06 is complete; its earlier
candidate entries are historical, not pending tasks.

- The developer reported a successful API build and targeted Dashboard .NET tests.
  The November 17 API samples returned 80 unfiltered activities, 18 activities after
  the IC-ENC report filter, two simulated accepted revision deliveries, zero live
  accepted deliveries and 16 stored report files. These samples validate the observed
  aggregate relationships, not full SQL or live IC-ENC integration.
- PC-ICENC-02 artifact presentation was accepted at `655b0c428d28b85fd9770693897e9585d8fdec62`.
  The earlier [integration report](pc-icenc-02-report-integration.md) predates R06:
  Dashboard report counts and Product-level availability filtering are now implemented.
  The Product/revision artifact metadata is not a unique event-to-report association.
  On-demand artifact-history retrieval and authorized downloads still need real-data
  verification; the previously observed successful but empty history response is a
  separate backend/runtime issue, not a reason to reimplement the frontend panels.
- The accepted Dashboard shows recorded `Distributed` decisions, including demo records.
  Keep live/simulation provenance in the backend; do not treat the combined number as
  verified external delivery. Current workflow health counts tracks as of now; historical
  Activity counts follow the selected filters. Stored report counts describe files.
- The final UI is developer-accepted and merged. This documentation snapshot contains
  no application source or test run from the merged commit. Full post-merge smoke,
  deployment behavior and production-scale performance remain unverified here.

### Post-R10 reconciliation (2026-11-25)

PC-UX-R10 (Shared SevenCs Validation Viewer), including the v2 compact Main Map
member rows and responsive Dashboard report tiles, was reviewed, accepted and
committed by the developer at `ff807a4923fcef01dccae85d2e8db5c594eb612a`.
The committed scoped delta contains the shared feature, integrations in Main Map,
Dashboard, Analyze and Review, styles, tests and owning feature documentation.
The 26 committed changed/new files match the combined v1/v2 replacement files
byte-for-byte in this export. See the [validation viewer contract](../src/features/validationViewer/README.md).

- Existing, verified internal VLD artifacts now support on-demand structured preview,
  Raw file and original download. ZIP diagnostics, IC-ENC attachments and other
  artifact formats remain download-only. The viewer is read-only and uses the
  exact existing artifact identity and download route; it does not validate a Product,
  change workflow state or establish an IC-ENC verdict.
- Reported finding totals are not stored occurrence counts. Unsupported/malformed
  formats use a Raw file fallback; oversized reports remain downloadable. The
  initial verified Analyzer format is S-101; general S-57 coverage is unverified.
- R10 implementation and developer acceptance are complete. This reconciliation
  verified committed source and documentation, not a new browser test or deployed
  artifact read. Full demo smoke, real-data downloads and exact report-to-activity
  attribution remain separate verification/contract boundaries.
- The later PC-ICENC-03 integration adds a separate structured viewer for verified IC-ENC
  artifacts. The R10 download-only boundary above describes its original scope.
- Geographic findings, shapes ZIP processing/map integration, AI interpretation and
  Encoding Guide integration are possible follow-ups. No implementation is approved
  or scheduled by this record.

## Current open, blocked and deferred work

PC-SCHEDULER-JOBS-01 was developer-accepted and committed at
`246f158abe8c3f4192c8e18ad471f01e10f896f9` (2026-12-15). The developer reported a full
ENC export with S-101 validation on the updated backend. Selected Package and standalone
Dataset sessions observe API-owned Scheduler jobs independently of Product status.
STATUS-01 remains accepted. See the [Product job owner](../src/features/products/README.md)
for the read lifecycle.

PC-SCHEDULER-JOBS-01-UI-FINAL was developer-accepted and committed at
`a0cca3cd610a04302c7cc19c905ec83421697b0b`. Routine job rows are hidden. Activity
and Job issue follow the Package status summary layout with refined typography
and public failure-code context. Manual refresh retains a fixed timestamp slot
with CSS-only progress dots.

PC-SCHEDULER-CAPABILITIES-01-CORRECTION-01 (v2) was developer-accepted and merged at
`40c0f135d4d467ea3349d855add4c2067d335a3e` (developer-reported).
ENC source snapshot jobs with a null PackageId are observed by canonical PackageName
in the selected Main Map or Analyze popup, including before Package receipt.
Package action authority and bound job ownership remain unchanged. The existing
Job issue row shows server-reported overdue Pending jobs and expired Running leases.
Claim observations never determine Scheduler availability or gate admission.
Polling, action authority and backend contracts are unchanged. DASHBOARD-01 is a
candidate for local verification. Dashboard History and Product-scoped report retrieval are
aligned with the persisted contracts; Analyze/Review Activity links remain disabled because
their workspace AOI and package-detail contracts are not aligned. CLEANUP-01 remains deferred.

**PC-TOOLTIP-REVIEW-01** was developer-tested, accepted and committed at
`56b883895f1b78254de5db40ef8623df377819d1`. See the [tooltip contract](../src/shared/ui/tooltips/README.md).

**PC-ONBOARDING-REVIEW-01** v2 was developer-accepted and committed at
`00d8550aca2bf456c27207c28374da7c10069f77`. The 35-step guidance retains the existing replay
and welcome state. See [current Introduction scope](fi-043-onboarding-refresh.md#pc-onboarding-review-01-current-guidance).

**PC-ANALYZE-PICKER-OVERLAY-01** addresses a developer-reported layout shift in the
Analyze Product picker by enabling its existing shared suggestion overlay. The v2 correction
keeps suggestions closed after selection and through focused sidebar replacement, so Introduction
can advance to Manage Products without obscuring it. Selection validation and source resolution
remain unchanged; local acceptance of the fix is pending.
See the [Analyze picker contract](../src/features/analyze/README.md#shared-workspace-product-picker).

| ID                   | Status                                                                              | Next action or blocker                                                                                                                                                                                                                                                                                      |
| -------------------- | ----------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **FI-043**           | Accepted; PC-ONBOARDING-REVIEW-01 v2 closed                                         | Preserve the accepted route onboarding and updated guidance. See [FI-043 contract](fi-043-onboarding-refresh.md).                                                                                                                                                                                           |
| **FI-029**           | UI complete; non-package dispatch unverified                                        | Obtain authoritative source-owned mutation eligibility/dispatch and test non-package Products before claiming identical functionality. Popup controls must fail closed.                                                                                                                                     |
| **FI-010**           | Implemented; local verification pending in the recorded tracker                     | Confirm Dashboard Time/Product/Activity/Status server-side sorting, stable cursor/paging and the actual local acceptance record before marking fully accepted.                                                                                                                                              |
| **FI-011**           | Source-aware foundation and production transport integrated; dependent parts open   | Keep independently scoped S-57 and S-101 sources, stable `{ sourceId, productKey }`, central context, source lifecycle and mock-source fail-closed boundaries. Do not revive historical combined-AOI assumptions. Final error classification/related-Product and mutation contracts are separately blocked. |
| **FI-016A**          | Accepted at `ab6c19f18c7aa2b689d3c6bc0d0547f8ac8789a5`                              | Developer tested and committed exact member status and diagnostics, current popup AOI precedence and identity-matched refresh.                                                                                                                                                                              |
| **FI-016B**          | Accepted at `76f7c182e67621e953626ed65372c431eb4f560a`                              | Developer tested and committed separate aggregate Package status, public diagnostic presentation, neutral Unknown states and Review validation availability.                                                                                                                                                |
| **FI-016**           | Backend-dependent                                                                   | Obtain authoritative stable status/error classification for final map palette and error-only initial filter preset. Normalized state rendering already exists; this is the final classification/preset decision.                                                                                            |
| **FI-018**           | Future cross-repository audit                                                       | Review third-party deployment assumptions, configuration, licensing, secrets, documentation and open-source readiness without changing a stable demo. Existing FI-017 branding is not the whole audit.                                                                                                      |
| **FI-019**           | Canonical URL contract established                                                  | Keep `/Analyze?Datasets=...` and `/Review?Datasets=...` composition; no manual path concatenation or implied source identity from dataset name.                                                                                                                                                             |
| **FI-020**           | Blocked by backend relationship contract                                            | Show only explicit backend-defined related Products with identity, relation type and display metadata. Do not infer source pairs.                                                                                                                                                                           |
| **FI-023**           | Blocked by backend mutation-capability projection                                   | Do not infer candidate presence or dispatch permission from a different source or status track.                                                                                                                                                                                                             |
| **FI-030**           | Loader hold accepted; Main-map and Analyze readiness committed                      | Main-map readiness (`d400be0`) and Analyze direct-route loading (`1065291`) are implementation records. The 300 ms hold remains; full browser acceptance is not documented here. Backend phase/chunk progress remains deferred. [FI-030B](fi-030b-initial-map-readiness.md).                                |
| **BE-003 / BE-005**  | Global timeline deferred; report UI, aggregates and VLD viewer integrated           | Verify artifact-history retrieval/downloads with actual available files and live IC-ENC processing. Exact report-to-event attribution and historical map reconstruction remain separate backend contracts.                                                                                                  |
| **BE-006**           | Historical plan; current approval must be re-established                            | Atomic job claims and ownership/recovery were previously discussed, but that experimental track was set aside. Do not treat the older tracker label as authorization to implement it.                                                                                                                       |
| **BE-008 / BE-108A** | Batch 2 manual Export/recovery reported accepted at `0cab4e4f`; later smoke unknown | The 2026-10-15 backend acceptance does not verify current Product History UI, package/Discard event coverage or cross-system demo behavior. Check the current backend owner before any new implementation.                                                                                                  |

**PC-UX-POLISH-01A — Typography and shared controls:** Developer accepted v2 at
`c09b636fcd7a876270fb43b798240c38ab4733ef`. The current committed export matches the accepted
candidate's source blobs. This includes the shared type roles, navbar grouping, single-line
Dashboard Activity status labels and the non-map navbar separator correction.

**PC-UX-POLISH-01B — Product popup and Main Map Collection:** Developer accepted v2 at
`fe608a1e78ebbcb23aae94ee7af93bdae704bd22`. The architect compared all 16 v2 replacement
files against the committed export: 15 byte matches and one test formatting-only difference.
The Product popup refines the distinction between Package and per-member states and aligns
validation actions with their owning column. Collection uses an inline count, an explicit Clear
label and a compact work list. See the [design backlog](ui-ux-design-backlog.md) for scope.

**PC-UX-POLISH-01C — Main Map tool panels:** Developer accepted and committed at
`db14a692dd0a7330ca93797d96edc10e1c628903`. The architect confirmed all ten replacement files
match the committed export byte for byte.
Filters and the overlap picker use flatter rows, and Search, Locator and Sources share the
compact panel treatment. See the [design backlog](ui-ux-design-backlog.md) for scope.

**PC-UX-POLISH-01D — Dashboard visual refinement:** The developer accepted and committed
01D at `5695be6db30a6f49e8858bfb9aed99daf8bbff5c`, including the local Activity Product-column
width adjustment. FI-010 manual verification remains open.

**PC-UX-POLISH-01E — Analyze and Review visual refinement:** The developer accepted v2 and
committed it at `31ac28d0e3424394b81a6f35075d591c90504a3b`. The architect compared all 12 v2 replacement
files against the committed export: 11 byte matches and one test formatting-only difference.
Analyze uses flatter disclosures with wrapping Product, report and History titles in a wider
responsive sidebar. Review gives one to three columns more room and exposes Sync scrolling
during initial Product loading.

**PC-UX-POLISH-01F — Report viewers and confirmation popover:** Developer-accepted and
committed at `7898a0b110e9e7ff7d67d9127bec82ed849979f1`. The committed
SevenCs stylesheet includes the local `contain: size;` correction on `.pc-vld-split`. The [SevenCs viewer](../src/features/validationViewer/README.md) keeps the checks
and detail panes with responsive scrolling. The [IC-ENC viewer](../src/features/icEncReportViewer/README.md)
uses the same report header and a narrower reading surface. The anchored confirmation popover
fits long messages within the viewport and keeps its existing actions.

### Demo stability audit follow-up

Developer-reported commits after FI-043: DSA-01/02 `914c57a9`, DSA-03 `20cb5c60`, DSA-04 `69b0d329`, DSA-05/06 `12a6e084`, DSA-07 v2 `bfcb5ecc`, and DSA-08 `2d8c1637`. These focused API, search, status, onboarding, Dashboard, Collection and workspace-loading corrections are accepted, but **the complete browser/deployment demo smoke and freeze decision remain outstanding**. DSA-09/10 is a separate test/documentation cleanup task, not evidence of a runtime smoke pass.

### Current priorities (2026-12-09)

PC-UX-POLISH-01A–01F are complete. No further general UI redesign or standalone
full-system demo-verification task is scheduled. The tooltip review is accepted.
Validate the focused Introduction candidate for route copy, conditional targets,
placement and preserved welcome and replay behavior.

ProductCatalogue backend development is parked because job execution is moving to a
separate project. PC-BACKEND-READINESS-01 is a completed read-only investigation;
its findings are migration reference material. BE-109 is closed. FI-030, S-102 D1/D8,
production activation of S-102, and owner-dependent contracts remain parked.

### Retained verification gaps (not scheduled tasks)

The independent
Main-map startup performance investigation identified after the R06 merge remains
open and requires a built/deployed frontend. The previous read-only
November investigation measured 1,878 requests in Vite development mode, including
1,652 Vite module/dependency requests; the observed electronic-products API request
was approximately 123 ms. Those historical measurements do not establish production
startup time or identify a production bottleneck. The production-style capture remains
outstanding. Use sanitized timing CSVs and real first-basemap, first-Product-geometry
and first-successful-interaction milestones before proposing an optimization.

The full-system browser/deployment smoke remains unverified, not a new task. Keep
[demo readiness](demo-readiness-plan.md) as a regression reference. Keep live IC-ENC
retrieval/attribution checks separate until suitable data is available. Production
performance capture remains an unscheduled verification gap; optimize only after
measuring a reproducible bottleneck.

## Accepted feature index

This index records _status_, not a complete specification or new acceptance. Detailed design and regression requirements belong to current feature README/docs and tests. The original long acceptance descriptions and full commit history remain accessible with `git show` at the earlier accepted commits.

| ID(s)           | Accepted outcome / boundary                                                                                                                                                                                          |
| --------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| FI-001–FI-008   | Dashboard, Review MVP, Analyze diagnostics foundation, structured Product selection, Collection, Product picker/search and route onboarding. Live report ingestion/download verification remains backend-dependent.  |
| FI-009          | Dashboard page-size preference: `25/50/100/200`, default `50`, storage/reset and cursor invalidation; accepted at `e4caa4d29c46083605beac10400876af6bf38d1c`.                                                        |
| FI-010          | Server-side Dashboard sorting implemented; **recorded manual verification still pending**.                                                                                                                           |
| FI-011A–D       | Generic source registry/capabilities, source-aware filters/search, central Product context, Collection and Analyze/Review integration; integration transport accepted at `aaf635571503c780517cfc3a76a4fa5e4894f447`. |
| FI-012–FI-015   | Locator; Product-specific S-101 terminology; Cancel Export wording; Collection icon. FI-014's legacy operation name is an internal historical contract, **not** a current separate popup action row.                 |
| FI-017          | Neutral, configurable logo/favicon via `VITE_APP_LOGO_URL`, `VITE_APP_LOGO_ALT`, `VITE_APP_FAVICON_URL`; accepted at `8e375296a286e3228fa8a6f7111769715038b320`. Values are public build inputs.                     |
| FI-019          | Canonical Analyze/Review query routes and source-aware runtime resolution.                                                                                                                                           |
| FI-021 / FI-040 | Ctrl/Cmd-click selects a current highlighted Product; normal click retains overlap picker. Keyboard equivalent and guidance accepted at `33f0089810b1ba8c8a053727e8828f5b519e66c9`.                                  |
| FI-022 / FI-024 | Targeted Analyze/Review Product resolution and freshness; no whole-source AOI loading for workspace Product changes, no stale publication.                                                                           |
| FI-025          | Interactive API and serialized ProductCatalogueWorker Background ArcGIS execution are process-isolated; accepted at `aaf635571503c780517cfc3a76a4fa5e4894f447`. BE-106 JobPlatform proposal is historical.           |
| FI-026–FI-028   | Shared navigation/Preferences, navbar Product search/Locator and opt-in Scale hiding (OFF by default). Locator hover fix: `c4b0f7e1`.                                                                                |
| FI-029          | Shared icon-only popup actions; UI accepted at `dbc14664`, runtime dispatch restriction remains open.                                                                                                                |
| FI-030          | Loader completion hold accepted; initial Main-map rendering wait and Analyze direct-route readiness committed in November 2026; full browser/deployment smoke remains pending.                                       |
| FI-031–FI-034   | Source activation fallback, Main-map navigation/new-tab policy, compact Dashboard toolbar and automatic committed filter application with input focus safety.                                                        |
| FI-035–FI-037   | Analyze/Review compaction, shared neutral scrollbar, Review content scrolling and empty states.                                                                                                                      |
| FI-038–FI-039   | Review content defaults/bulk controls and incremental Product reconciliation with one lifecycle owner. See [FI-039](fi-039-incremental-review.md).                                                                   |
| FI-041–FI-042   | Review list-scroll preservation and shared Filter scrollbar.                                                                                                                                                         |
| FI-044          | Shared Preferences information architecture; Theme, Scale hiding, Auto-save/Reset and route-specific semantics accepted. See [FI-044](fi-044-verification.md).                                                       |

PC-UX-R10 is accepted at `ff807a49`; see the post-R10 reconciliation above for its
implementation and remaining verification boundaries.

**PC-FE-045 — Dashboard Activity scroll retention:** Developer-tested and committed at
`111557e4bd8e56efd7f8b86207b6676b322ec2b6`. History and report panel-only renders retain the current
Activity viewport, including asynchronous publication and panel switching. Normal
Dashboard query renders are unchanged. See the [Dashboard contract](../src/features/dashboard/README.md).

**PC-FE-046 — Analyze reading continuity:** Developer-tested and committed at
`21120fa2992e9d49620cbf39dd62dc74f313b0b3`. Retains the reading state of surviving source-qualified Products, Package members,
and exactly identified report sections across sidebar refreshes; unchanged accepted Product
cards stay connected. Manual loading retains presentation state without retaining old content.
Explicit workspace replacement starts a fresh reading owner. See the
[Analyze contract](../src/features/analyze/README.md).

**PC-FE-047 — Collection map navigation:** Developer-tested and committed at
`cbf4a1c32594b6a4f692994f6c92d74a9f954d80`.
Collection Product names locate the exact active, committed Product and open its ordinary popup.
Collection, Product search and map selection share one Main-map selection lifecycle. Retiring an
overlap selection also dismisses its exact picker. See the
[Collection contract](../src/features/productCollection/README.md).

**PC-FE-048 — Review focus retention:** Developer-tested and committed at
`bd5af3a2f0d2b21dbb82cf6d591b70410aa4c2d9`.
Show and Remove participate in the existing Review Product-list focus/scroll snapshot. Explicit
removal of the focused control transfers focus to a surviving neighbor or the Add product input
when the list is empty. Asynchronous publications capture current focus; removal intent is never
replayed. See the [Review contract](../src/features/review/README.md).

**PC-REVIEW-PICKER-ESCAPE-01 — Shared workspace picker dismissal:** Developer-tested and
committed at `f9f76d3178c6af06ce45c0b4cc525da2752ace26`. Escape from open suggestions closes the list, retains
the draft and returns focus to the input without reopening. Analyze and Review preserve the
explicit dismissal through their existing focused picker interaction snapshots. Subsequent click,
typing or ArrowDown reopens suggestions; selection and request contracts are unchanged. See the
[shared picker contract](../src/features/products/README.md#workspace-picker-keyboard-dismissal).

### FH hardening history

FH-001–FH-049 are the earlier frontend-hardening implementation register. In the recorded tracker, **FH-031 was rejected** and all other FH items were marked Done. This historical status is retained here as an index, not a new verification claim. Critical invariants still include refresh and popup reconciliation (FH-048), async operation visibility (FH-046/047), and general focus, accessibility and error handling. For per-item descriptions and original commits, consult the predecessor of this document in Git history and [the dated release review](frontend-release-readiness-review.md).

## Preservation and release boundaries

1. **Source and identity:** Keep the registry/capability model and `{ sourceId, productKey }` stable. Missing/ambiguous identity fails closed. Development mock sources are not production APIs. One source may not borrow another source's transport or mutation contract.
2. **Product workflows:** Product search owns Product lookup. The Main map owns Product selection and popup publication. Locator owns place search and geographic navigation. Analyze, Review, Product Collection, Timeline/History, filters, notices and popup actions retain their separate state owners.
3. **Async ownership:** One logical request has one generation/session owner. On source deactivation, popup close, route teardown or refresh, superseded work cannot publish stale Product, focus or status state. A failed refresh of an already active source should preserve the last successful representation where the accepted contract requires it.
4. **Presentation versus authority:** The map AOI source owns geometry and status. Product-detail enrichment must not silently rewrite AOI truth. Backend job/status/mutation/report contracts remain authoritative. Do not expose dispatch or artifacts without verification.
5. **Interaction:** Preserve UI behavior in light/dark mode, keyboard/Enter/Escape/focus, tooltip identity, accessible names, and reduced-motion behavior. Native input must not lose focus from incidental rerenders. Prefer public ArcGIS/Calcite APIs.
6. **Delivery:** Run `cd src/ProductCatalogue; npm run format; npm run check` locally before commit and a separate browser/deployment smoke pass before demo acceptance. Do not claim a check was executed merely because this tracker was updated.

## Future exploration (not demo scope)

After a stable demo baseline is accepted, a separate experiment branch may investigate ArcGIS SDK/Calcite upgrades, Product polygon labels or Linked Annotations, Sonda bundle inspection, browser tests with Vitest/Playwright, FeatureEffect and optional isolated UI framework pilots. None is required to demonstrate the current app.

The viewer-specific follow-ups listed under PC-UX-R10 are also deferred pending a
separate scope decision. Diagnostic ZIP mapping requires a verified shapes/CRS and
feature-identity contract; AI explanations and Encoding Guide integration require
separate provenance and content decisions.

## Historical provenance

- The accepted normalized frontend workflow is recorded in `345b79eef2a9225473d57db80243e731739cbc3a` and integration commit `aaf635571503c780517cfc3a76a4fa5e4894f447`; see [workflow adaptation](normalized-workflow-frontend-adaptation.md).
- Earlier accepted UI-specific commits documented here include FI-027 `a0fde73c58a554c58028c2220399e3ae1691121b`, FI-029 `dbc1466400d18b92d5589d8d7392bd27ae6be86c`, and Locator correction `c4b0f7e1108b40b2cb4f4b40f0ac95e2280d906c`.
- The AI contract/demo planning documentation was added at `0feba3a0a75d1617d6b7f778b0588088c17387a8`; historical implementation/correction reports were consolidated by `b52a4ac0833edac94b466176f3f7c6154090f502`.
- See Git history for the full 2026-era FI/FH acceptance log; its omission from the active tracker is intentional to avoid competing status descriptions and unmaintainable duplication.

### PC-ICENC-03 — structured IC-ENC report viewer

User accepted `13c3098026ac0d0054604bb1b6221c71f876511a`. The user reported four
passing browser tests after correcting the API base and strengthening the trigger assertion.
The [shared viewer](../src/features/icEncReportViewer/README.md) covers verified reports in Product
History, Dashboard's Product fallback, Analyze and Review. End-to-end validation with a real
report and exact npm audit output remain open evidence.

### PC-S102-01 — read-only S-102 Main Map source

The read-only integration is part of the accepted frontend baseline. The documented
[source contract](../src/features/dataSources/README.md) covers explicit
deployment opt-in, source-qualified map/search/Collection identity, the external status filter
and a single bulk AOI GET per source load or refresh. Production activation awaits owner
verification of nonempty AOI data, identity and geometry integrity, and delivery mode isolation. Keep S-102 default-off; D1/D8 and production activation remain parked.

**PC-S102-POPUP-01:** The owner observed that the live S-102 Idle popup header used the neutral
fallback instead of the shared Idle tone. The focused correction provides source-owned header
tones through the existing presentation resolver; external status semantics, neutral footprint,
filters, overlap picker and read-only capabilities are unchanged. Local acceptance in both themes
is required; this correction does not authorize production activation.
