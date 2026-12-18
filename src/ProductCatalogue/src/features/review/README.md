# Product Review

Product Review is a workspace for comparing product-specific data that does not belong directly in main map feature attributes.

It currently supports:

- Multiple products in one Review page
- Workspace and per-product content toggles
- Product History cards
- Backend-classified IC-ENC report attachments for supported electronic Products
- Public validation diagnostic downloads for supported electronic Products
- Fixed content ordering and bounded content heights for comparison
- Opening new Review tabs from the Product Collection tray

The existing floating Product History panel is still the quick-view workflow for one selected product on the main map.

Product Review is the multi-product and multi-content workspace.

## ENC packages (PC-CONTRACT-WORKSPACES-01)

The [current workspace contract](../../../BACKEND_CONTRACTS.md#enc-workspaces-pc-contract-workspaces-01)
supersedes older ENC endpoint and version descriptions below. One read-only column
contains the verified members, their individual status, edition and update, and
the aggregate Package status. History groups production steps, expands failures,
and shows candidate downloads and report actions. Current
report cards stay separate from historical attempts. A failed History request
does not by itself suppress current reports. Review does not request the exact
boundary, start job polling or issue commands.

Manual Refresh keeps the existing content visible while requests are in flight.
Both workspaces use the shared validation file list. Files are grouped by candidate
within a Product. File count is independent of the number of validation runs.
Recorded deliveries appear with IC-ENC reports. History retains the original
candidate evidence and hides the Update field in the presentation.

## PC-UX-R04 Review information hierarchy (candidate)

The Review column shows its Product name once without restating the selected content
sections. Verified ENC Package members show their own dataset name directly to the
right of the S-101/S-57 label, even when the name repeats the Product column title.
ProductState and Edition stay as separate compact chips below that identity line.
The Edition chip first uses the member's top-level Product detail; if absent, it
uses only the same identity-verified member's nested detail metadata, then verified
AOI metadata when provided. A missing version stays unknown, and zero is preserved.
The redundant source/status prose and Update field are omitted from the header;
underlying backend member metadata is unchanged. Unknown statuses stay neutral.

Content-type checkbox labels and section headings use a lighter text weight. Review
History continues to show the existing event timestamp and normalized event details, but
omits repetitive `From`, `To`, `Owner` and `Update` rows from its compact event display.
The full normalized event remains available to other owners; explicit backend audit and
History record contracts are unchanged. Marker icons follow the normalized
`presentationType` when present, so failed/unknown outcomes do not receive success
icons. Legacy status events use the resulting backend ProductState from normalized
History details when a known state ID can be resolved (for example Error versus Ready),
with a neutral information marker otherwise; they are no longer presented as Refresh
actions. This is presentation-only; the existing History, IC-ENC and Validation loaders,
manual Refresh, source-aware Product resolution and incremental DOM reuse are preserved.

## PC-UX-POLISH-01E comparison presentation (accepted)

The sidebar uses fewer frames. Review gives one, two or three Products wider equal columns
when space permits and keeps horizontal overflow in the comparison board. History timestamps
sit below their wrapping titles. Product, member and artifact names can wrap, and bounded
History/report scroll regions retain their existing owners. The developer accepted v2 and committed
it at `31ac28d0e3424394b81a6f35075d591c90504a3b`.

## Terminology

User-facing Review UI should use `Product` and `Products`, not `Dataset` or `Datasets`.

Code can keep technical identifiers such as `datasetName` where required by backend contracts or normalized product attributes, but labels, buttons, empty states and help text should use product terminology.

## Collection workflow

The Product Collection tray can open a new Review tab with the current collection. Review pages are intentionally independent once opened. Users can adjust the product list and content toggles directly on each Review page.

This keeps the workflow predictable and avoids hidden cross-tab synchronization. Future work can reintroduce live Review sessions if there is a clear need for it.

## Cross-workspace navigation (R07)

The Products list offers an **Analyze** link per item and **Open all in Analyze** for the
entire current composition, including hidden Products. A Package remains one canonical
work unit and ordering is retained. Native links use the existing canonical workspace URL;
Analyze resolves the names through its own source-aware loader. Destination defaults apply:
Review visibility, content-type selections, report expansion and pending operations do not
transfer. Empty lists offer no bulk link, and an unrepresentable name disables the affected
link rather than silently transferring a subset. The navbar and Product Collection retain
their existing navigation policy.

## Shared workspace Product picker

Review uses the same source-aware workspace catalog/resolver as Analyze:

```txt
src/features/products/services/workspaceProductService.js
```

The picker loads the lightweight `GET electronicproducts` dataset-name list. Review resolves only each
selected Product through `GET electronicproducts/{datasetName}/aoi`; the targeted response supplies the
authoritative `ProductSpecification` used to select the registry source. Review therefore does not load
the complete S57 and S101 AOI catalogs during workspace startup.

Workspace resolution is not tied to Main-map enabled-source localStorage and does not infer source from
dataset-name conventions. Backend identity conflicts, malformed targeted responses and unavailable
deployment-configured sources fail closed rather than falling through another source.

## DSA-08 direct-route startup and picker ownership

An explicit Analyze/Review route composition starts its targeted, source-aware Product resolution
without waiting for the lightweight `GET electronicproducts` picker catalogue. The picker owns
its independent loading/error state; a late response only updates the picker and does not
reselect Products, replace canonical package identities or hide an active workspace load.

Route replacements and existing Product refreshes use the targeted resolver as the authority.
New picker additions must wait while the catalogue is loading; after it loads, the existing
catalogue validation still applies. If the catalogue fails, typed-name fallback continues to
use the source-aware resolver and may show a real resolution failure, never a synthetic success.
Catalog completion after page teardown is ignored. No global request timeout is introduced.

## FI-036 compact sidebar presentation

The route already identifies Product Review, so the sidebar omits the repeated visible workspace
eyebrow, title, and explanatory description while retaining an accessible `Product Review workspace
controls` landmark name. The shared Product picker keeps its accessible `Add product` name but suppresses
its normal visible label and instructional help for Review. Loading, catalog failure, invalid Product,
and already-selected Product messages remain visible when relevant.

Review explicitly opts the shared Product picker into its anchored results-overlay presentation. The
listbox is positioned relative to the picker control and overlays the `Products` section without
changing sidebar layout. Analyze now uses the same overlay presentation; the shared picker retains
its default in-flow option for other consumers.

The existing manual Refresh action is an icon-only native button in the `Products` header immediately
before the counter. Its event, accessible name, title, loading/disabled rules, and FI-022 full-refresh
lifecycle are unchanged. The sidebar retains the shared `pc-scrollbar` contract and does not change
Product composition, content toggles, targeted source resolution, automatic freshness, routing, or
independent content failures.

## FI-041 Product-list interaction preservation

REG-03 picker input preservation: when the sidebar is synchronously reconstructed while
its Product picker input is active, Review retains the in-progress text, caret range
and keyboard focus on the replacement input without scrolling. A suggestion selection
continues to transfer focus but does not revive an obsolete query. After a valid
Product selection, its replacement input stays focused while suggestions remain closed
through subsequent sidebar renders. Clicking the already focused input reopens suggestions
on the first click; typing or pressing ArrowDown also resumes the picker. Pointer selection
and keyboard focus restoration do not require an extra blur/refocus. Focus outside the picker
is never redirected to it. Escape now closes an open suggestion list without committing or clearing
the draft. Review retains that dismissal, draft and caret through synchronous sidebar replacement
using its existing interaction snapshot. Click, typing or ArrowDown resumes suggestions normally.
See the [shared picker keyboard contract](../products/README.md#workspace-picker-keyboard-dismissal).

Per-Product History, IC-ENC, and Validation toggles still update the authoritative Review state and
rerender the board and sidebar. Before that specific synchronous render, Review captures the Product
list's `scrollTop` plus the focused Product/content-type identity. The accepted replacement DOM restores
the scroll offset and focuses the corresponding toggle with `preventScroll` immediately after render.

### PC-FE-048 Show and Remove focus retention

Developer-tested, accepted and committed at `bd5af3a2f0d2b21dbb82cf6d591b70410aa4c2d9`.

Show and Remove participate in the same Product-list snapshot using the existing canonical
Review item ID and distinct control identities. A surviving Show, Remove, or content toggle
retains focus without scrolling the page. Only the synchronous render for an explicit removal
of the focused Remove control may transfer focus to a different row: the next surviving
Product's Remove button, then the preceding surviving Product's Remove button. When the list
becomes empty, focus returns to Add product with its suggestions closed; typing, clicking or
ArrowDown reopens the existing picker. Incidental row disappearance, route replacement or
non-list focus does not trigger a removal fallback.

Snapshots are call-local. The coordinator captures the current list scroll and focus before
composition renders and immediately before asynchronous publications. It never retains a
removal intent across an await. Picker, workspace-content and transfer-link focus retain their
existing owners, and newly acquired focus is not overridden. Review composition, source
resolution, board behavior, request lifecycles and API contracts remain unchanged.

## Content model

Review content types should stay dynamic.

The current frontend content types are:

1. History
2. IC-ENC reports
3. Internal validation reports

The ordering is fixed so product columns remain comparable even when individual products have different content toggles enabled.

## FI-038 content defaults and workspace controls

New Review Product state enables History, IC-ENC, and Internal validation by default. The compact
`Content` controls apply one content type at a time to every composed Product and expose native checked,
unchecked, or indeterminate state from the current per-Product selections. The controls are disabled
when the Review composition is empty.

Each content type also has a session-local workspace intent. It starts enabled and changes only when
the corresponding workspace control is used. A subsequently added Product inherits those three current
intent values; an individual Product override does not change them. Product visibility remains a
separate state and is never inferred from content selection.

Manual Refresh, FI-022 targeted freshness, and content payload replacement retain Product selection
and workspace intent. Adding or removing Products preserves surviving Product selections; only new
Products are initialized from workspace intent. Authoritative route/composition replacement starts a
new Review state and resets the intent to the all-enabled default. Bulk rerenders retain the Product-list
scroll offset and return focus to the initiating workspace control without delayed restoration or
`scrollIntoView()`.

## FI-037 content layout and states

History cards use their natural content height up to a viewport-aware `clamp(240px, 50dvh, 500px)`
maximum. Short histories no longer reserve a fixed-height region. Internal validation cards with more
than five available artifacts now have their own viewport-aware maximum height and a keyboard-focusable
inner scrollbar; shorter lists and unavailable/failed/empty states keep their natural height. IC-ENC
cards remain at natural height. The Product-column content container continues to own vertical overflow
for other content.

Each content-card header remains the state discriminator: `Unavailable`, `Failed`, an empty count, or
an available content count. The body adds one concise message for states without content instead of a
second heading/message pair. The earlier IC-ENC unavailable state is superseded for electronic Products whose artifact-history
endpoint returns `Kind: IcEncReport`. Those files use the same compact report card,
independent `Unavailable`/`Failed`/empty/content states, member identity and historical
revision metadata as internal validation. Request failures retain their safe error text,
and downloads retain verified artifact URLs. Both report types share the existing artifact
loader and refresh lifecycle.

Long Internal validation lists retain accessible region names by referencing their visible card headings rather than producing hover tooltips. Available artifact downloads use `calcite-link` with the existing URLs and filename hints. History scrolling is unchanged.

Future report cards should use the same pattern.

## Backend integration

Review reads Product History and validation artifact history independently. A failed History request
retains resolved Product context and successful diagnostics; failed artifacts do not discard History.
IC-ENC attachments and internal diagnostics are separated by the backend's explicit artifact `Kind`.
Their download URLs come from the artifact-history normalizer and configured API base; no
provider acceptance or rejection decision is inferred from the file. See
[PC-ICENC-02](../../../docs/pc-icenc-02-report-integration.md).

Content loaders remain capability-gated. No unsupported source may call an electronic backend route.

## FI-011D source-aware Review content

Review uses the same workspace Product resolver/catalog as Analyze. S57/S101 Product History
loads through the existing history endpoint with explicit source permission. Paper Charts and S-102 resolve as real
workspace Products but History, IC-ENC reports, and Internal validation render declarative unavailable
states without compatibility backend requests. Per-Product load state distinguishes `loaded`,
`unavailable`, and `failed`, so mixed Review columns remain independent. Product removal invalidates its request ownership; disabling retains its session payload without rendering a column. Full-generation and record-ownership guards prevent stale publication. Main-map source visibility does not
control an already opened Review workspace.

## Public route

The empty workspace uses `/Review`; selected Products use
`/Review?Datasets=ProductA,ProductB`. See
[workspace routing](../../shared/routing/README.md) for the shared URL boundary, local picker
synchronization, and temporary legacy-path compatibility. Content toggles remain local state.

## FI-039 incremental reconciliation

Status: **Accepted** at `1a77af904ec1a41726bcec357b72610c74e793ca` (FI-039 manual acceptance).

`core/reviewProductSession.js` now owns the single authoritative Review data generation. The page
coordinator supplies the latest Product items and receives render snapshots; it has no separate full
or automatic-refresh publication counter. The catalog request counter remains scoped to picker data.
The existing FI-022 monitor owns revision observations only, not Review content publication.

Ordinary composition edits reconcile records by the normalized route/picker dataset-name alias. Once
FI-024 resolves that alias, payload storage uses `serializeProductIdentity(productContext)` (sourceId
and productKey). The targeted AOI response remains authoritative for ProductSpecification and registry
capabilities. No array-position identity, source-name branching, bulk AOI fallback, or cross-source
payload merge is introduced. Source changes discovered during a changed-Product reload replace only
that record. The baseline exposes metadata invalidation through the opaque FI-022 revision; no
additional metadata comparison or speculative reload contract is invented.

- Add creates records only for genuinely new Products. Multiple new loads run concurrently, each
  with one targeted AOI resolution and the existing independent History/artifact requests. Existing
  pending records are retained, so rapid additions cannot start another load for the same Product.
- Remove discards that record, its payload and revision bookkeeping. Remaining records preserve their
  payload references and current ordering. Late removed-record completions cannot publish.
- Disable hides the column but retains its payload and pending ownership. Re-enable reuses it; only
  an enabled record without a payload/request needs an initial load. The monitor retains disabled
  Products' revision baselines so a later observed change still refreshes them when enabled.
- Manual Refresh remains a full load of all currently enabled Products. It clears cached payloads,
  invalidates pending operations and primes a full revision baseline. Disabled Products retain their
  selection state but need a new payload on subsequent enable, matching the full-load boundary.
- Direct initial loading and authoritative route replacement create a full generation. Route replacement
  resets FI-038 intent/selections through the existing domain functions. Manual Refresh preserves them.
- FI-022 loads only changed enabled Products through the same session owner. Additional Products prime
  only their own lightweight revisions before payload loading, without resetting survivors' baselines.
  No polling loop is added. Concurrent revision checks and overlapping additional primes are coalesced.
  A changed-Product request already being loaded is declined for retry at the next normal check.
- Publication requires the current generation, the same retained record and that record's current
  operation. Checks run before requests start and after completion, including error/finally paths.
  Full replacement, remove/re-add and teardown therefore suppress stale data, errors and loading state.

FI-038 state still comes exclusively from `reviewProductList.js` and the page's workspace intent.
Payload reconciliation never reconstructs selections or updates workspace intent. FI-041 interaction
snapshots remain local to each synchronous render, including those triggered by fresh async
publications. Loaded columns stay present while
new columns show loading; the existing icon-only Refresh remains disabled during visible loading.
Independent Product/History/artifact failures and FI-037 content-state distinctions remain intact.

Behavior tests cover exact loader counts, independent failure, mixed content intent, ordering, enable/
disable, full Refresh, changed-only freshness, removal/re-add, overlapping refresh/add/remove, route
replacement, teardown and out-of-order completions using deferred promises. Page-event tests exercise
the actual coordinator with explicit browser/API test boundaries. See
[the implementation and manual verification record](../../../docs/fi-039-incremental-review.md).

## F6C package-aware Review

Status: **F6C v2 accepted** at `906a7e2dd4527408dcb6617b644fc49edbc326c5` (developer-reported). The earlier `462776d5aef68cf71cb784506c580b82c97f1dcc` commit is the historical F6C implementation baseline, not the current repository baseline.

`reviewProductSession.js` remains the sole content/publication owner. Its composition version guards
async canonicalization inside that same session; no page generation counter, member session or
freshness timer is introduced. Before list, route, records or freshness priming are committed,
`resolveReviewComposition()` uses F6A's `resolveWorkUnit()` and shared resolution-claim reconciliation.
Either mapped member resolves to the canonical representative. Complete proof replaces an earlier
failed alias at its first logical occurrence; conflicting complete claims fail closed. Independent
Products keep their relative order. Pending additions retain their requested composition and share
in-flight resolution reads. Removal and package disable revoke operation ownership at input time.

The session retains resolved proofs only for composition/alias reuse. Full generations and targeted
loads resolve current ownership; a failed resolution cannot authorize an ordinary package fallback.
The flat picker catalog validates the requested name. A canonical representative already proven by
an S-57 entry is not rejected later merely because only that alias appeared in the catalog. An alias
cannot re-add or reactivate an already selected package.

Each package record uses `workUnit.identityKey` and a signature of ordered member identities,
source/Product keys and authoritative specifications. A complete outer payload contains S-101 first,
S-57 second, with exact ProductContexts, current member metadata and independent content states.
Member detail reads run after FI-022 priming and optional member work, immediately before
publication, and validate both concrete mappings. Each member's chip reads the exact nested
`Package.S101` or `Package.S57` Product status from that member's detail response. The board displays
a same-member public message as plain text below the member header. Missing or unsupported member
status displays as neutral `Unknown`. Edition and Update continue to use verified published
metadata. F6A's request-local
`assertCurrent()` checks the source snapshot before and after optional content reads. Structural
failure, changed identity/mapping or source replacement cannot publish a half-package. A rejected
targeted replacement retains the last complete members, displays a separate refresh failure and
returns false to FI-022 so that its revision remains unacknowledged. Full Refresh keeps its existing
full-generation semantics, clearing payloads and rebuilding currently selected enabled records.

History and artifacts use the existing capability-gated APIs with each member's own context. Optional
failures remain per member and content type. The historical IC-ENC unavailable state now
applies only where the current source lacks the electronic artifact-history capability.
The shared `products/domain/packageValidationArtifacts.js` contains the unchanged F6B ownership
algorithm. Analyze retains its original import through a compatibility re-export. Review filters the
normalized combined response before member publication using both exact concrete name and
ProductSpecification, preserves original secure owner download URLs and historical revisions, and
shows a warning for omitted missing/ambiguous ownership. Ordinary artifacts remain unfiltered.

The board renders one outer column and two vertical member sections with one package-level content
selection. Existing defaults, workspace intent, individual overrides, indeterminate bulk controls and
disabled composition stay in the existing domain layer. Async publications capture fresh FI-041
snapshots immediately before rendering; they never restore a snapshot retained across an await.
Unchanged columns retain their application-owned DOM, History disclosures and scroll state, and the
board restores horizontal scroll and surviving control focus. Member sections inherit theme tokens
and use the same card height/overflow states; no private ArcGIS/Calcite internals are accessed.

The v2 presentation correction groups each member title and unchanged summary in an application-owned
`pc-review-member__header` using `--pc-surface-alt`. Compact member content header strips use a softer
mix of existing surface tokens, with the same 10px horizontal inset as the member header and content
states. Ordinary Product headers, controls, focus rules and scroll owners remain unchanged.

One canonical representative is observed by FI-022. Both member operation notifications request the
existing coalesced monitor check rather than creating separate package refreshes. Changed-only loads
run under one record operation and publish the full member payload atomically. Removing/re-adding,
disable, full refresh, route replacement and destroy invalidate stale package member results.

Registry-owned package navigation enables Analyze, Review and the separate floating History
workflow (F6D). The Main-map Tools menu and Product Collection preserve capability-gated
navigation; Collection retains its current shape and Analyze/Review-only destinations.
Review does not own popup mutations, export or scheduling. The older F6C v1/v2 delivery
reports are retained in Git history, while the current member presentation, identity,
request lifecycle and focus/scroll contracts are maintained in this README.

## FI-043 selection visibility

The Review sidebar displays accepted local Product selections immediately while the existing Product session resolves canonical work units and loads content. Pending rows are provisional UI composition, not synthetic successful backend payloads. Previous canonical content overrides and workspace-wide content intent must survive alias resolution, intermediate interactions, superseded requests and Refresh. The picker remains keyboard-usable after a selection-triggered render.

## FI-016B Package status and validation availability

The outer ENC Package column shows `Package status` from the canonical member's existing
identity-matched detail response. It uses the aggregate palette and vocabulary, including
`Idle` for ID 0. Missing, unsupported or conflicting canonical observations display as
`Unknown`. Each member keeps its own Product status and content; a failed refresh keeps the
previous accepted column with its warning.

Internal validation distinguishes source-level unavailability from a successful empty read.
Unsupported sources display `Validation reports are not available for this Product source.`
Successful empty results show `0 files`; request failures show `Failed` with the safe request
error. Available files retain their member, revision, preview and download behavior.

## FI-016 presentation-only status and error polish

Review content cards retain their existing presentation state contract (`content`, `empty`,
`unavailable`, `failed`). The renderer exposes that state on the card's application-owned
`data-review-content-state` attribute. Only `failed` receives a subdued error treatment;
unknown, empty, and unavailable states must not be styled as failed.

The shared notice center uses Calcite notice severity `danger` for errors. The Dashboard
last-successful-result refresh error uses the existing light/dark notice error background.
These are visual-only changes: do not change ProductState/EncPackageStatus palettes, source
identity, backend error classification, workflow permissions or the deferred error-only filter.

## PC-UX-R05 tooltip follow-up (candidate)

Product names and visible History/IC-ENC/Validation content toggles no longer
display duplicate hover text. Checkbox accessible names remain intact; the
Refresh icon and Remove Product actions retain help. The approved short
Refresh tooltip is included in R05 v2. Introduction suppresses
application-owned hover help while its highlights are shown, without changing
Review's data loading or Product selection lifecycle.

## PC-UX-R08 scroll synchronization (candidate)

Review exposes **Sync scrolling** in Preferences under Display. The setting defaults to off.
Enabling it leaves existing positions unchanged until the next outer-column scroll. Compatible
visible columns follow the matching member and content section, using the relative position within
that section. Missing matching sections, unresolved identities and retained refresh errors are not
forced to an unrelated position. Nested History and report scroll areas remain independent.
Retained DOM nodes restore their scroll offsets after board reconciliation.

The Review session owns the runtime value and its scroll listeners. Shared Preferences receives
only the Review scroll-settings capability. The Saved preferences Auto-save switch independently
controls browser persistence (`pc.review.syncScrolling.v1`). Turning Auto-save off clears only
that saved value, while keeping the current runtime value. Turning it on saves the current value.
Restore defaults turns synchronization off and removes its saved value without changing Auto-save.
The setting is not shown on other routes and makes no API calls or changes to Product selection,
metadata, content visibility, navigation or backend state.

Review registers the session's Sync scrolling preference before the initial Product load.
The comparison uses changes made during loading as soon as columns connect. The setting
also remains available for an empty or failed Product list. Leaving Review retires the
settings registration and the session subscriptions.

## PC-UX-R10 - SevenCs validation report viewer

Verified VLD artifacts expose a **View report** action beside their existing download. The
[shared validation viewer](../validationViewer/README.md) owns on-demand byte retrieval, structured findings, raw
text, filtering, and modal lifecycle. The current Product/member and artifact identities,
report availability, download behavior and the underlying view's lifecycle are preserved.
ZIP files and other report formats remain download-only.

### Structured IC-ENC report preview

Each Product or Package member's IC-ENC report card can open its verified historical artifact in
the [shared viewer](../icEncReportViewer/README.md). The existing download and revision evidence
remain attached to the same report row.
