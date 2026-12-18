# Product Catalogue module map

This map gives AI-assisted contributors a **navigation starting point**. The paths below reflect known architecture and earlier verified source snapshots; the task's explicit baseline and current file tree remain authoritative. Feature READMEs and tests carry the detailed contracts.

| Area                              | Responsibility                                                                                     | Entry points / representative files                                                                                              | Verification focus                                                                                    |
| --------------------------------- | -------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------- |
| App bootstrap and map lifecycle   | Initialize routes, `Map`/`MapView`, loading and teardown                                           | `src/app/bootstrap.js`, `src/app/initMap.js`, `src/features/map/`                                                                | Route/view cleanup, repeated initialization, stale map work                                           |
| Data-source registry and adapters | Source definitions, capabilities, active source selection and AOI reconciliation                   | `src/features/dataSources/config/dataSourceRegistry.js`, `src/features/dataSources/`                                             | Stable identity, no cross-source fallback, refresh generations                                        |
| Product domain                    | Authoritative normalized Product context and operation eligibility                                 | `src/features/products/domain/productContext.js`, `productActionAvailability.js`, `productExternalExportState.js`                | Source-aware identity, unknown capabilities, conflict/fail-closed                                     |
| Product API and jobs              | REST adapters, job/polling state, capability projections                                           | `src/features/data/api/productApi.js`, `productJobApi.js`, `exportApi.js`; `src/features/products/services/productJobService.js` | Exact backend contract, cancellation, duplicate-request prevention                                    |
| Popup lifecycle                   | Popup construction, state reconciliation, action gating, refresh                                   | `src/features/map/popups/createPopup.js`, `popupActionConfig.js`, `popupWorkflowActions.js`, `packageActionSession.js`           | Current selection, dispatch authorization, teardown, keyboard/tooltip                                 |
| Map interaction                   | Graphics, overlap selection, highlighting and status presentation                                  | `src/features/map/`, `src/features/map/state/featureState.js`                                                                    | Geometry/status ownership, hover-hitTest races, layer replacement                                     |
| Main-map Product navigation       | Resolve committed Products and publish selection and popups for search, Collection and map input   | `src/features/map/interactions/`, `src/features/map/search/`                                                                     | Shared selection lifecycle, source identity, filter eligibility, stale popup guards                   |
| Locator                           | Geographic search and navigation                                                                   | `src/features/map/locator/`                                                                                                      | Independent search session, coordinated Main-map navigation and focus                                 |
| Product Collection                | Multi-Product selection and workspace launch                                                       | Product Collection feature and popup header integration                                                                          | Identity revalidation, retained selection, URL composition                                            |
| Dashboard                         | Activity summaries, range/filter/sort/paging and navigation                                        | `src/features/dashboard/`                                                                                                        | Draft/applied state, focus, async cursor/sort requests                                                |
| Analyze and Review                | Source-aware workspace Product loading and diagnostics                                             | `src/features/analyze/`, `src/features/review/`                                                                                  | Independent failures, targeted AOI, stale session, content selection                                  |
| Validation report viewer          | Shared read-only VLD modal, authenticated artifact byte retrieval and Analyzer findings projection | `src/features/validationViewer/`                                                                                                 | Exact artifact identity, XML/count contracts, raw fallback, bounded rendering, abort and focus return |
| History / Timeline                | Product history presentation and events                                                            | `src/features/timeline/`, `src/features/timeline/events/productHistoryEvents.js`                                                 | Source identity, refresh, lifecycle, date/status semantics                                            |
| Onboarding / Preferences          | Route-specific guidance and saved settings                                                         | `src/features/onboarding/config/onboardingSteps.js`, shared UI/preferences features                                              | Reopen, missing targets, focus/Escape, route-specific state                                           |
| Shared user interaction           | Confirmation, tooltip and focus helpers                                                            | `src/shared/ui/confirm/`, `src/shared/ui/focus/`, `src/shared/ui/tooltips/`                                                      | Cleanup, accessibility, avoid duplicate help surfaces                                                 |
| Global styling                    | Theme, map and popup presentation                                                                  | `src/styles/`                                                                                                                    | Light/dark contrast, public Calcite tokens, responsiveness                                            |

## ENC workspace integration

`src/features/products/services/packageWorkspace.js` owns the page-scoped catalogue,
member resolution, Analyze boundary reuse, canonical content and detail observations.
The existing Analyze and Review page sessions own publication and cancellation.
`src/features/analyze/services/analyzePackageActions.js` connects the selected Graphic
to the canonical popup session. `src/features/timeline/ui/workspaceHistory.js` appends
recorded deliveries and files without a matched event to both workspace histories.
See [workspace contracts](../BACKEND_CONTRACTS.md#enc-workspaces-pc-contract-workspaces-01).

## Application typography and controls

`src/styles/base.css` defines the app-owned text roles at the default browser font setting:
caption (12 px), label (13 px), body (14 px), subheading (15 px) and heading (16 px).
Use the role that fits the content. Root sizing keeps the existing 14 px narrow and 16 px desktop
defaults. The role scale respects the user's default font size across both breakpoints.
`theme.css` supplies semantic secondary text, focus and control surfaces. Feature styles own
wrapping and scrolling. Keep Calcite controls at native scales and use their public style
properties for presentation. Check settings, pointer and keyboard states together in both themes.

## Canonical ENC Main Map job observation

`canonicalPackageActionSession.js` owns the verified Package detail and mutation
preflight. `sessionJobs.js` connects it to `schedulerObservation.js` using the
explicit persistent-Package job contract in `schedulerJob.js`. Admission and
active discovery share one job lifecycle per current popup. Newly discovered identity
survives failed detail reconciliation; only verified current job state feeds the
separate Job status and Job issue rows. Terminal evidence
serializes targeted detail refresh through the existing source coordinator;
the ordinary popup refresh and source/layer ownership remain unchanged.
Legacy workspace sessions retain their own contract and are not migrated here.

## Canonical ENC Main Map artifacts

`canonicalPackageArtifacts.js` owns the current popup's member artifact lists.
Verified detail from the canonical action session provides the exact candidate
identity and state. The canonical adapter in `productArtifactApi.js` and
`productArtifact.js` uses the persistent Product/Candidate contract. Independent
artifact rendering preserves the metadata and job rows. Same-state observations
reuse the list; changed state, terminal job reconciliation or invalidated detail
retires the old read. The
existing validation viewer is reused. Historical and legacy workspace adapters
remain unchanged.

## ENC read-side status

`src/features/data/normalizers/productResponse.js` projects each exact nested member status and
public diagnostic separately from published metadata and the compatibility status. Analyze and
Review use that matched observation for member presentation. Main Map continues to use the
AOI-owned status normalized by `src/features/dataSources/services/dataSourceNormalizer.js`.
`src/features/map/popups/popupSourceStatusDrift.js` compares those observations and delegates any
refresh to the existing source lifecycle. Analyze and Review derive their outer `Package status`
indicator from the identity-matched canonical detail observation. A conflicting known member-detail
aggregate yields neutral `Unknown`. The existing Analyze map status and workflow action projection
have their own owners.

## Shared validation viewer ownership

Main Map popup, Dashboard, Analyze and Review delegate eligible VLD preview actions
to [validationViewer](../src/features/validationViewer/README.md), while retaining
their own report discovery, member selection, existing downloads and route state.
The viewer's `domain/validationViewerArtifact.js` verifies identity and route;
`api/validationReportApi.js` owns bounded credentialed byte reads;
`domain/sevenCsValidationReport.js` owns parsing and findings projection;
`ui/validationViewerAction.js` lazily activates `ui/validationViewer.js`, which owns
the modal request/session and focus lifecycle. These paths are relative to
`src/features/validationViewer/`. The viewer does not own report storage, validation
jobs, Product mutation, or the underlying workspace.

## Shared IC-ENC viewer ownership

Product History, Dashboard's Product fallback, Analyze and Review delegate typed and exactly
owned reports to [icEncReportViewer](../src/features/icEncReportViewer/README.md).
Its domain owns route verification, bounded ZIP/XML extraction and the read-only presentation
model. Its API module owns the artifact byte read and its UI owns dialog and session teardown.

## How to locate a change

1. Start from the requested user behavior and identify the owning feature, not a similarly named button in another workflow.
2. Read that feature's README, source module, direct imports and nearby `*.test.js` or `tests/` files from the task's explicit commit.
3. Follow source/identity/capability ownership into domain or service modules before modifying UI authorization.
4. Check every async producer and consumer for cancellation, generation, cleanup, and duplicate-request behavior.
5. For a UI edit, verify keyboard/focus/Escape and light/dark state; for a backend-affecting edit, verify precise endpoint and failure restrictions.

## Document boundaries

- `AGENTS.md` governs the **development procedure**.
- `INVARIANTS.md` records **preservation constraints**.
- This file maps **navigation and ownership**, not an exhaustive implementation specification.
- Feature READMEs, verified baseline code and current backend contracts explain **actual behavior**.
- `frontend-hardening-tracker.md`, `ui-ux-design-backlog.md` and `frontend-release-readiness-review.md` track **status and acceptance**. Reconcile them against the accepted commit; do not rewrite historical acceptance notes.

## Canonical Product History

`src/features/timeline/api/canonicalProductHistory.js` owns the shared event
and candidate projection for Main Map and Dashboard, including delivery attempts.
`timeline/ui/icEncDeliveryHistoryView.js` renders these separately from events.
The Main Map uses
`timeline/services/canonicalHistory.js` for current membership and historical
files, and `timeline/ui/historyAttempts.js` for attempt-level controls.
The popup continues to own current-candidate observation independently.
