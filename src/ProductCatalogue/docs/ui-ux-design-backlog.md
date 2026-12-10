# Product Catalogue UI/UX design backlog

**Original documentation baseline:** `b52a4ac0833edac94b466176f3f7c6154090f502` (2026-10-26).
**Current documentation-audit snapshot:** `7898a0b110e9e7ff7d67d9127bec82ed849979f1` (2026-12-03; documentation reconciliation, not new browser acceptance).
**Purpose:** A compact index of _current UX decisions, accepted behavior and outstanding design work_. This is not a new manual acceptance report or an instruction to reopen completed tasks. Historical per-iteration plans and detailed original requirements are available in the Git history of this file.

Candidate sections for R01A, R01C, R03A, R04 and R05 retain their historical
proposal and acceptance-at-the-time wording; they are not a current pending-task list.
Do not infer new acceptance or reopen a task solely from those notes.

For current task status see the [frontend tracker](frontend-hardening-tracker.md); for the actual demonstration test matrix see [demo readiness](demo-readiness-plan.md); for preserved technical contracts see [invariants](INVARIANTS.md), [module ownership](MODULE_MAP.md) and the relevant feature README.

### PC-UX-POLISH-01A – Typography and shared controls (accepted)

The developer accepted v2 at `c09b636fcd7a876270fb43b798240c38ab4733ef`, corroborated by the
committed source export. The app uses shared text roles, higher-emphasis secondary text, compact
navbar groups and common control feedback. The v2 correction keeps the Dashboard Activity status
on one line at default settings and removes the leading utility separator on non-map routes.

### PC-UX-POLISH-01B – Product popup and Collection (accepted)

The developer accepted v2 at `fe608a1e78ebbcb23aae94ee7af93bdae704bd22`. The architect
compared the committed export against v2: 15 byte matches and one test formatting-only
difference. The Product popup keeps its status-tinted header and square workflow controls. A separate Package
summary precedes the comparison table, and validation downloads use the same compact control
treatment as the preview. The Main Map Collection presents a count in its heading, an explicit
Clear action, and a locate marker on the existing Product name button. Main Map and Analyze
continue to own their respective four- and three-slot action rows.

### PC-UX-POLISH-01C – Main Map tool panels (accepted)

Filters use a square panel, provider dividers and aligned contextual counts. Overlaps use a
flat Product list with wrapping identity and status text. Product results share the input's
surface, the native geographic Locator keeps the matching popover frame, and Sources use
wrapping labels with readable status and independently aligned switches. Basemap and Zoom
retain their native presentation. The developer accepted 01C at
`db14a692dd0a7330ca93797d96edc10e1c628903`. The architect confirmed all ten replacement
files match the committed export byte for byte.

### PC-UX-POLISH-01D – Dashboard visual refinement (accepted)

The six KPIs share one compact surface. Responsive filters and a sticky native table header
keep Activity first, with horizontal scrolling within the table. The reporting column uses
section dividers, readable counters and a shorter sparse trend plot with exact daily values.
The Dashboard-owned detail panels keep existing artifact actions and Activity scroll/focus
retention. The developer accepted 01D at `5695be6db30a6f49e8858bfb9aed99daf8bbff5c`, including
the local Activity Product-column width adjustment. FI-010 manual verification remains open.

### PC-UX-POLISH-01E – Analyze and Review visual refinement (accepted)

Analyze keeps the map and uses a wider responsive sidebar with clear separators and
wrapping identities, statuses and file names. Review gives one to three columns more room
when space permits and retains horizontal scrolling for larger comparisons. Text weights
distinguish headings, History events and metadata at the established sizes. Review exposes
Sync scrolling before Product loading completes. The developer accepted v2 and committed it
at `31ac28d0e3424394b81a6f35075d591c90504a3b`.

### PC-UX-POLISH-01F – Report viewers and confirmation popover (accepted)

The shared report header keeps the full artifact and Product identity with Download and Close.
SevenCs uses a compact severity overview and keeps the checks list and detail independently
scrollable. IC-ENC uses a narrower reading width and lighter metadata and table separators.
The existing confirmation popover wraps long Product names and can scroll its message on small
screens while keeping the actions visible. Developer-accepted at
`7898a0b110e9e7ff7d67d9127bec82ed849979f1`, including the committed SevenCs split-sizing
correction. PC-UX-POLISH-01A–01F are complete.

### PC-TOOLTIP-REVIEW-01 – Focused hover guidance (accepted)

Visible labels carry ordinary control names. Icon-only actions, contextual help,
unavailable-action reasons and explicit metric help remain available. Click focus
leaves native control focus intact without pinning hover help on pointer leave.
Developer-tested, accepted and committed at `56b883895f1b78254de5db40ef8623df377819d1`.
See the [tooltip contract](../src/shared/ui/tooltips/README.md).

### Historical PC-UX-R04 – Analyze/Review information hierarchy (candidate record)

This candidate keeps the accepted R01–R03 workflows and changes only presentation:
Analyze panel spacing, uniform surfaces, right-aligned Refresh/Open all/Collapse all,
leaf-Product status colors/error hover and omission of the retired Update metadata row.
Review shows both S-101 and S-57 names inline beside their member labels and renders
member-specific ProductState/Edition chips, including a verified nested Edition fallback.
History markers distinguish recognized resulting ProductStates rather than showing
Refresh for every status transition; record bounds/Update are omitted from Review's
compact History display. Aggregate ENC Package headings remain neutral. No backend,
API, map-layer, action, focus or refresh contracts are changed.

The latest accepted R03C commit is `1fe4d24a55b1900883a6ae2fbfbe6ccec7183ef3`.
Source for this candidate was reconstructed from the verified earlier Git archive and
accepted R03C replacement files; the exact commit snapshot was not available in this
environment. Check the candidate's original Git blob preimages against that commit
before applying. Browser acceptance and local format/check remain outstanding.

### PC-UX-R03C – Empty workspace URL canonicalization (accepted)

`/Analyze` and `/Review` are the canonical empty-workspace URLs; `Datasets=` is retained
only when selected Products exist. Existing direct Product links, legacy empty-query parsing,
unrelated query state, hashes and browser-history behavior are preserved. Candidate based on
`540141e0eb4e29e56590acd60a5d3bb853ed2048`; user-tested and committed at
`1fe4d24a55b1900883a6ae2fbfbe6ccec7183ef3`.

### PC-UX-R03B – Search and Locator navbar composition (accepted)

Accepted and committed at `540141e0eb4e29e56590acd60a5d3bb853ed2048`. Two icon-only
Search and Locator (`pin-tear`) actions open mutually exclusive compact surfaces below the
Main-map navbar, coordinated with existing Filters/Sources/Preferences panels. Product lookup
and geographic provider contracts are unchanged.

## Demo-first decision (2026-10-26)

The demo branch prioritizes the accepted application, targeted regression fixes and truthful unavailable states. The planned general November UI-polish work is complete; new work is driven by observed browser usage and feedback. Do **not** introduce SDK/Calcite upgrades, map labels, Linked Annotations, Sonda, Vitest/Playwright migration, FeatureEffect, React or broad UI refactors as prerequisites for the demonstration.

- **Current follow-up (2026-12-09):** PC-ONBOARDING-REVIEW-01 v2 is developer-accepted at `00d8550aca2bf456c27207c28374da7c10069f77`. PC-ANALYZE-PICKER-OVERLAY-01 addresses the reported Analyze suggestion-list layout shift and the post-selection reopening of the overlay during Introduction; local acceptance is pending. The demo regression matrix remains available for targeted checks.
- **Preserve:** the accepted interaction contracts below, separate search workflows, Product identity, backend-owned status, generation-safe state, keyboard/focus/Escape and light/dark mode.
- **Do not overstate:** FI-029 icon-row parity does not mean non-package Product mutations are operational. Mutations remain disabled when a source-owned authorization/dispatch contract is missing.
- **Separate work:** FI-030 progress/chunk discovery, FI-016 error-classification palette, FI-020 related Product relationships, FI-023 mutation capabilities, remaining report-to-activity attribution/live verification and FI-018 cross-repository deployment review.

## Open UX and demo items

| ID                  | Recorded status                                                        | Next acceptance boundary                                                                                                                                                                                                                                                                              |
| ------------------- | ---------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **FI-043**          | Accepted at `9280c650`; Back/Forward correction accepted at `69b0d329` | Preserve accepted onboarding; review step wording, target placement, route replay and focus/Escape against the current design. [Detailed onboarding contract](fi-043-onboarding-refresh.md).                                                                                                          |
| **FI-029**          | Shared UI committed (`dbc14664`); non-package dispatch unverified      | Same action presentation on all Products; disable unsupported operations, do not send them through package-only or historical Freeze/Export routes. [Popup workflow contract](../src/features/map/popups/README.md).                                                                                  |
| **FI-030**          | Completion hold accepted; readiness implementation committed           | The 300 ms completion hold is accepted at `ddfb26bb`. Main-map readiness (`d400be0`) and Analyze direct-route readiness (`1065291`) are committed; full browser/deployment verification remains separate. Backend chunk progress still needs a contract. [FI-030B](fi-030b-initial-map-readiness.md). |
| **FI-016A**         | Accepted at `ab6c19f18c7aa2b689d3c6bc0d0547f8ac8789a5`                 | Developer tested and committed exact member status and diagnostics, current popup AOI precedence and identity-matched refresh.                                                                                                                                                                        |
| **FI-016B**         | Accepted at `76f7c182e67621e953626ed65372c431eb4f560a`                 | Developer tested and committed separate aggregate Package status, public diagnostic presentation, neutral Unknown states and Review validation availability.                                                                                                                                          |
| **FI-016**          | Backend-dependent                                                      | Obtain authoritative status/error definitions before changing the final symbology or enabling an error-only first-visit filter preset.                                                                                                                                                                |
| **FI-020 / FI-023** | Backend-dependent                                                      | Explicit cross-source Product relationships and authoritative mutation capabilities. No inferred relationships, candidate state or backend dispatch.                                                                                                                                                  |
| **FI-018**          | Future deployment review                                               | Third-party deployability, environment assumptions, secrets, links, branding and licenses; not a demo UI redesign.                                                                                                                                                                                    |

## PC-UX-02 — focus and reduced-motion consistency (implemented)

The focused accessibility and animation correction was committed at `6f38fdb`
(2026-11-09). Shared `--pc-focus-ring` tokens, keyboard-only focus affordances
and reduced-motion handling apply without changing Product selection, filtering,
source enabling, loaders, or request ownership.

The commit proves an implementation snapshot, **not** complete real-browser acceptance.
For regression checks, compare both themes, Tab/Shift+Tab, Enter/Escape,
`prefers-reduced-motion`, and 100%/125%/150% zoom.

## PC-UX-02B — Dashboard calendar and responsive navbar (implemented)

The calendar and responsive navbar changes were committed at `dfd38de`
(2026-11-09). At widths up to 820px, non-map route links and actions use a
compact two-row layout; Main Map retains its separate search-aware layout.
Dashboard date navigation preserves its focused buttons, and day controls expose
complete English date labels without changing the committed-filter lifecycle.

Browser regression checks remain: 320/390/500/650/820px on Dashboard and Review,
From/To keyboard navigation, 100%/125%/150% zoom, both themes, and Main-map
navbar behavior. Do not classify this committed work as an unimplemented candidate.

## Final general accessibility polish (2026-11-10)

The final confirmation and Notice Center polish was committed at `63c89ff0`.
The confirmation dialog exposes an accessible dialog name and description,
the notification close action is labeled `Close notifications`, and the dialog
divider uses theme-aware CSS instead of hardcoded inline styling. Preserve
Cancel-first focus, Escape/return focus, and light/dark presentation.

No full Product Catalogue application or screen-reader verification is implied
by this commit. Future corrections should be specific, reproduced real-usage findings.

## PC-UX-R01C - Analyze actions and report-state consistency (candidate)

Proposed on merge baseline `1bfcd2c134b4f8d81e444db4072b985175d00840`.
The Analyze **map Product popup** gains Package-scoped Pause/Resume, Discard and Send/Accept
controls, reusing the shared popup action presentation and an Analyze-owned verified
session without inheriting Main Map popup lifetime. The sidebar stays read-only;
no Tools button is added to Analyze. Non-Package/unsupported mutations fail closed.
The History, IC-ENC and Internal validation empty states share a neutral presentation.
IC-ENC reports with no payload display `No IC-ENC reports found`, not technical
backend-unavailability copy; this does not invent report data or a download endpoint. See
[Analyze](../src/features/analyze/README.md). Browser validation and developer
acceptance remain pending; this note does not mark R01C complete.

## PC-UX-R01A - real-usage stability corrections (candidate, local acceptance pending)

The November 10 real-usage walkthrough identified accidental Discard, concurrent Main-map
navbar panels and a Review picker that reopened suggestions after selection. The R01A
implementation candidate adds an app-owned confirmation for verified package Discard,
registers Main-map Preferences with the existing navbar popover coordinator, and preserves
Review's focused-but-closed picker state through asynchronous sidebar rerenders.

Browser feedback on candidate v1 accepted the Discard confirmation and Preferences exclusion,
but identified two follow-up focus issues: Cancel left the Discard tooltip pinned, and Review
required a blur/refocus before opening the picker after a committed selection. Candidate v2
keeps pointer-restored focus without a persistent tooltip, preserves keyboard-visible help,
and allows the already focused Review picker to reopen by one click or ArrowDown.

This section records a proposed correction, **not** a committed change or a complete browser pass.
Verify Cancel/Confirm and worker outcome independently, Sources/Filters/Preferences
mutual exclusion, pointer/keyboard focus and Escape, Review repeat-selection without blur,
and rapid status updates in both themes. SDK 6.0 readiness and Calcite version changes are a
separate branch/workstream and must not be mixed into the R01A acceptance.

## PC-UX-R03A - map control alignment and compact Preferences (candidate)

Candidate based on `e4a40dd51f7f1c8aaa5c81d1e85a2aadfc56c78c`. Main Map and
Analyze place Zoom and Basemap Gallery together at the top right, including the
built-in Zoom fallback while the component loads. Preferences places Start
introduction alongside Restore defaults in a responsive action row, and Main Map
Product-search suggestions use normal font weight. The existing behavior,
keyboard focus, independent Product search/Locator ownership and route navigation
remain unchanged. Local browser acceptance and developer commit are pending.

## Accepted interaction boundaries

The details below are preservation constraints. A new task must use current code and feature tests from its explicit commit before modifying them.

### FI-021 - modifier-click direct Product selection

Accepted at `32efa496f978e20baee834f0becdb95bdadadd98`. Ctrl-click on Windows/Linux and Cmd-click on macOS may open only the _currently highlighted_ valid Product after post-hitTest source/Graphic/generation revalidation. Normal click retains the overlap picker; Shift-click and Product Collection are unchanged. Modifier-click is **not** a Product Collection toggle.

### FI-026 - shared navigation and Preferences consolidation

Accepted at `6bc8d1181beabda254ba19dd483d29ec41cadf41`. Shared navbar owns route/current-page state, compact refresh feedback and entry to Preferences/Theme. Do not recreate page-specific Help/Theme controls or duplicate route state. `aria-current="page"` remains the semantic active-route signal; underline feedback for hover/focus must not falsely mark a route active.

### FI-027 - navbar search consolidation

FI-027 originally kept Product search visible beside the Locator icon; the accepted R03B composition above supersedes that layout with separate icon-only actions. The original FI-027 change was accepted at `a0fde73c58a554c58028c2220399e3ae1691121b`, with light-theme Locator hover correction at `c4b0f7e1108b40b2cb4f4b40f0ac95e2280d906c`. Product selection/popup belongs exclusively to Product search; Locator only navigates geographically. Recheck focus, Escape and contrast after navbar changes. [Search](../src/features/map/search/README.md) and [Locator](../src/features/map/locator/README.md).

### FI-028 - Scale hiding as an opt-in preference

Accepted at `fce91ee3ee54361f3a0fe79e3dd95c8c1905a718`. Scale hiding is Main-map Preferences state, OFF by default for missing/invalid persisted values. User choices and reset remain independent of source refresh and filters. Non-map routes do not expose the setting.

### FI-029 - unified popup action density

UI accepted at `dbc1466400d18b92d5589d8d7392bd27ae6be86c`. One compact icon-only row has Pause/Resume, Discard, Send/Accept and Tools. Preserve accessible labels, tooltips, disabled reasons, confirmation presentation, focus/Escape and active popup reconciliation. Package actions use existing verified gating; no non-package backend permission or route may be inferred from the common UI. This supersedes the earlier text-heavy Freeze/Export popup design, without changing the underlying legacy API contracts. [Popup documentation](../src/features/map/popups/README.md).

### FI-030 - loading completion and real-progress discovery

Accepted at `ddfb26bb143c52ac80f1277bbe1de1ad8e87800c`: the shared loader supports an opt-in 300 ms completion hold on Main Map and Analyze. The hold is skipped for fast hidden loads and reduced-motion users. An older completion timer cannot dismiss a newer loader session. FI-030B initial Main-map rendering readiness was subsequently committed at `d400be0`, with a separate Analyze direct-route readiness correction at `1065291`. The original determinate bar stays visible at its last source-owned value through rendering, followed by a 500 ms stable frame and bounded fallback. Backend phase/chunk progress remains separate work; full browser smoke remains pending. See [initial readiness](fi-030b-initial-map-readiness.md) and [accepted completion background](pc-th-01-fi-030-follow-up.md).

### FI-031 - non-empty source startup invariant

Accepted at `c1ed794374e56383a7362f3eadb2d16b07dfdb17`. If a previously saved source selection restores to zero and an eligible persistable source exists, recover exactly one eligible source. Preserve deliberate in-session all-off, valid initial defaults and source-generation/persistence guards; do not force-enable a synthetic session-only source.

### FI-032 - Main-map workspace navigation

Accepted at `11491d15272b165b63da58dece83cb0c0776077b`. Main-map Dashboard/Analyze/Review launches open a new tab through the shared base-aware navigation policy; navigation between workspaces stays same-tab. Product Collection, popup Analyze links, keyboard modifiers and truthful blocked-popup feedback preserve route and map state.

### FI-033 - Dashboard visual compaction

Accepted at `01f22a605e8e4d29a8da187306af1dc04b8540ef`. Compact range toolbar and 30x30 icon-only Refresh retain accessible help and keyboard behavior. Last-successful `HH:MM` advances only on successful accepted Dashboard loads; invalid/failed/stale requests do not replace it.

### FI-034 - Dashboard automatic filtering

Accepted at `6a29ee5abee23b5ce741a69732d9f67ad805b95d`. Remove Apply. Committed valid filter/range changes update the results; incomplete time drafts such as `15:--` do **not** auto-complete or dispatch. Native time input, focus transitions, one logical request per commit, cursor reset, sort/page-size and last-successful-result retention remain intact.

### FI-035 - Analyze sidebar compaction

Accepted at `ec11aa1fdbd732eca651cdc2a265657405ec80f0`. Compact accessible Product picker/sidebar and shared neutral `pc-scrollbar`; retain source-aware targeted resolution, auto/manual freshness, independent failures and keyboard/focus behavior.

### FI-036 - Review sidebar compaction

Accepted at `9c07f8a7fb93cd80bbbab59a3d47719e3667863c`. Compact Product picker with anchored suggestion overlay; manual Refresh is in the `Products` header. Preserve existing Product and content-toggle state, source identity and scroll/focus handling.

### FI-037 - Review Product-content layout and empty states

Accepted at `ee37173e31525d990412b3dff7205ec5af4371e8`. History is the intentionally height-bounded scrolling content; IC-ENC and Validation bodies render at natural height so the Product column owns overflow. Differentiate unavailable, failed and empty states without inventing report results.

### FI-038 - Review content defaults and bulk toggles

Accepted at `54a3f89e83ad18c18875921f562f81c58b9d3d8d`. History, IC-ENC and Validation default enabled; per-content workspace bulk controls support checked/unchecked/indeterminate. Workspace-level intent is session-local and remains separate from per-Product overrides and Product enablement.

### FI-039 - incremental Review composition loading

Accepted at `1a77af904ec1a41726bcec357b72610c74e793ca`. A single Review Product session owns payload generations: add genuinely new Products, retain surviving payloads after removal/visibility changes, use full manual Refresh, and refresh only changed eligible Products from FI-022 observations. Superseded operations cannot publish. [Detailed lifecycle](fi-039-incremental-review.md).

### FI-040 - modifier-selection keyboard equivalent and discoverability

Accepted at `33f0089810b1ba8c8a053727e8828f5b519e66c9`. The existing map-focused Ctrl/Cmd+Enter equivalent and visible shortcut guidance must revalidate the current highlighted Product and respect public MapView keyboard events, selection generations and normal overlap/Collection behavior.

### FI-041 - preserve Review Product-list scroll position

Accepted with FI-036 at `9c07f8a7fb93cd80bbbab59a3d47719e3667863c`. Toggling History, IC-ENC or Validation must not reset Product-list scroll or steal focus. Preserve native interaction across rerenders.

### FI-042 - Filter panel scrollbar consistency

Accepted at `e235a15b6d86dc3c5313a4a151fa8c5146612a3a`. Reuse `pc-scrollbar` in Filter-panel scroll surfaces. Do not replace the filter draft/applied state, section ownership or existing overflow behavior.

### FI-043 - onboarding refresh after the UI/UX redesign

Implemented and developer-accepted at `9280c650` (with Back/Forward lifecycle correction accepted at `69b0d329`). Introduction is independently persisted per route, can be replayed from Preferences, skips missing targets safely and restores tour-owned panel/focus state. Its steps must reflect Product search versus Locator, shared Preferences, Dashboard and Analyze/Review content. The [current guidance](fi-043-onboarding-refresh.md#pc-onboarding-review-01-current-guidance) was developer-accepted at `00d8550aca2bf456c27207c28374da7c10069f77`; acceptance of FI-043 does not imply a complete deployment verification.

### FI-044 - Preferences information architecture and usability

Accepted at `79616f8af0cda91db8e4b1fa90c0248aef4fef41`. Theme uses Light/Dark with sun/moon endpoints. Scale hiding is Main-map-only. Auto-save persists saved preferences. Restore defaults restores the declarative defaults, including conservative Idle filter exclusion, independently of Auto-save. Start introduction is a separate secondary action. [Verification contract](fi-044-verification.md).

## Cross-cutting UI rules

- **Source and context:** UI never chooses a backend contract based on displayed source name or guesses across S-57/S-101. Resolve stable Product/source identity and capabilities before rendering or invoking actions.
- **One lifecycle owner:** Each interaction has one authoritative generation owner. Do not publish stale status, filters, search results, route state or popup content after a newer action or teardown.
- **Focus and native controls:** Rerenders must preserve keyboard and native pointer input. Use accessible labels/help, visible focus, Escape/outside-click priority, public Calcite/ArcGIS contracts and light/dark tokens.
- **Truthful progress and errors:** Do not claim complete export, report availability, authorized dispatch or backend progress without authoritative evidence. Preserve independent workflow failure states and honest last-successful-result presentation.
- **Scope:** Product actions belong in popup, Product Collection and Analyzer/Reviewer remain separate workflows, and Product search/Locator have separate owners.

## Deferred experiment branch

Only after the demonstration baseline is accepted, evaluate SDK/Calcite updates, client-side Product labels/Linked Annotations, Sonda, browser testing with Vitest/Playwright, FeatureEffect and optional UI framework changes. This is an exploration queue, **not** an approved implementation scope in the current branch.

## Historical provenance

The older design matrix, original alternatives, detailed FI-021/FI-026–FI-044 implementation notes and acceptance descriptions were deliberately consolidated. Their original text remains retrievable from Git history before documentation-cleanup v2. Where a current feature README or tests differ from this summary, investigate the explicit task baseline rather than reconstructing behavior from historical tracker prose.

## Historical PC-UX-R05 - Onboarding and tooltip corrections (v2 candidate record)

Source baseline: `a036b6a50dfcd55deaedd4dc01924f7ac5078868`.
R05 v2 supersedes v1. It positions the Main Map search tour beside its
actual navbar controls or opened panels, combines direct-selection guidance
into the map step with OS-specific modifier text and keeps popup-action
guidance visible while a late action row is mounted. The highlight follows
only the verified action row, never the entire popup. Redundant Dashboard and
Review hover surfaces stay removed, Filters initial focus stays corrected,
and the user-approved shortened tooltip copy is applied. Backend-specific
permission/disabled reasons, Product workflows, data loading and R01-R04
behavior remain unchanged. No new dependencies. At the time of this candidate,
local browser acceptance was pending. The later accepted FI-043 and DSA-04
records govern current onboarding status; this note does not establish a separate
R05 browser acceptance result.

## PC-UX-R06 – Dashboard operational reporting (accepted)

**Final state (developer-reported, 2026-11-23):** backend reporting committed at
`dca718363ec901add42985e4da1755fecf409a31`; final frontend committed at
`c382d760f2f137974eaade673e5029112b288cc4` and merged at
`c45a1255ea9a7138cc5045de0bc8ec90d39d48dd`.

The accepted reporting layout retains compact KPI cards and the activity list,
with Status and Operation summaries together, followed by IC-ENC distribution,
Activity over time and Additional insights. `Distributed` replaces the ambiguous
Accepted UI label; the demo presentation combines recorded live and simulated
acceptance decisions without changing the backend provenance. The combined count
is not proof of external distribution. Date labels use day/month presentation.
Current workflow track counts remain distinct from historical activity counts.
Validation diagnostics and formal validation reports contribute to `Validation files`.

History, IC-ENC and Validation remain direct panel toggles; the compact `Links`
dropdown contains Review and Analyze only. The final correction restores the stable
onboarding target, constrains the menu width and suppresses redundant hover help
while the menu is open. No new chart library, dependency or backend mutation is
introduced by the frontend integration.

The following v1–v3 design records describe earlier proposals. Their pending
acceptance and unavailable-distribution statements are historical and superseded
by the developer-accepted R06 reporting implementation. Full post-merge smoke and
real external report-download verification remain separate; see the
[frontend tracker](frontend-hardening-tracker.md) and [demo plan](demo-readiness-plan.md).

### Historical R06 v1 – Dashboard visual hierarchy

Implementation-review baseline: `f85d5a5d41d7b2b0dd61fa2279bfd6f1cc39e1fa`.
This targeted presentation candidate compacts existing KPI cards, makes
`Activity list` visible, gives the table more horizontal space and reduces
filter wrapping. All existing Dashboard controls remain directly accessible;
server filtering, sorting, cursor paging, load lifecycle, status/operation
summary filter actions and right-hand History/IC-ENC/Validation panels remain
unchanged. See [Dashboard](../src/features/dashboard/README.md). Browser design
acceptance and local `npm run check` are pending; do not mark R06 complete.

### Historical R06 v2 – Operational reporting dashboard

R06 v2 supersedes the v1 presentation proposal while retaining its accepted
filter layout, visible activity heading and backend-independent interactions.
It adds an operational KPI strip and dependency-free Status/Operation distribution
bars, narrows the Activity text presentation without discarding metadata and
allows active History/IC-ENC/Validation buttons to toggle their panels closed.
The Dashboard endpoint does **not** provide an accepted-for-distribution total;
the dedicated positive KPI is visibly unavailable until a verified backend
aggregate exists. It must not be guessed from Ready-for-distribution or other
completed activity records or from a paginated response. No server changes are
part of this candidate. Browser review and the local `npm run check` gate remain
pending; do not mark R06 accepted before those checks.

### Historical R06 v3 – Reporting layout and activity scanability

R06 v3 supersedes the visual treatment of v2 while preserving its report-panel
toggles, backend summaries, empty states, filters and safe Accepted-for-distribution
placeholder. The six KPI cards are grouped 3 × 2 above the activity list rather
than spanning the whole page. The right side expands into a status donut with
clickable legend and a vertical operation bar chart, both derived exclusively
from complete filtered backend totals. The table constrains Time/Product/Status/
Links widths in its headers so Activity does not leave unused space. All existing
row actions remain available, with operation-type markers and readable status
pills for quick scanning. Failed KPI clicks toggle the existing failed-importance
server filter and restore keyboard focus. No backend or dependency changes.

This is not yet accepted. Browser validation must cover responsive layouts,
status colors in both themes, chart interactions, keyboard/focus restoration,
existing History/IC-ENC/Validation panel lifecycle, and report/Activity filtering.
Distribution acceptance requires a separate verified backend aggregate.

## PC-UX-R10 – Shared SevenCs validation report viewer (accepted)

**Final state (developer-reported, 2026-11-25):** reviewed and committed at
`ff807a4923fcef01dccae85d2e8db5c594eb612a` after the v2 presentation corrections.

The existing report download remains available. Eligible internal VLD files open one
shared read-only native modal across Main Map, Dashboard, Analyze and Review. Findings
provide severity filters, search, grouped checks and actual available occurrences;
reported totals are not treated as occurrence counts. Raw file and original download
remain distinct. ZIP diagnostics and other report formats remain download-only.

Main Map uses compact member-specific rows with **View report**, an accessible icon-only
original download, and **Download ZIP** for a single ZIP. Multiple same-format files
retain visible filenames. Dashboard uses wrapping report tiles with title, timestamp
when available and grouped actions, below the selected activity context card. Analyze
and Review retain their existing report-card presentations with the shared viewer action.

Preserve the exact selected artifact and Product/member identity, one on-demand byte
request per active modal session, truthful unavailable/error states, focus containment
and restoration, Escape, backdrop click and late-response protection. The viewer does
not start a validation or mutate workflow state. See the
[feature contract](../src/features/validationViewer/README.md) and
[demo regression matrix](demo-readiness-plan.md). The developer accepted the feature;
full deployed smoke and general S-57 format compatibility are not established by
this documentation reconciliation.

### Viewer follow-up ideas (not scheduled)

- Map actual reported coordinates and related objects only with a verified spatial
  reference and feature-identity contract; never infer geometry from display strings.
- Investigate the validation shapes ZIP as a separate diagnostic map integration;
  the accepted viewer leaves it download-only.
- Consider AI-supported explanations that preserve the original Analyzer finding and
  suggested solution, distinguish interpretation from verified report facts, and
  use separately approved data handling.
- Consider Encoding Guide references/integration using an authoritative, maintained
  guide source and explicit mapping to validation findings.

These ideas are not defects in the accepted R10 implementation, committed work or
approval to extend the current demo scope. Prioritize them separately with the
project owner.
