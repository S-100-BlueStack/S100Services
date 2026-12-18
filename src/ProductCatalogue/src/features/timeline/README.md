# Timeline and product history

This feature area contains two related but separate concepts:

- Product history: history for one selected Product or one resolved package work unit.
- Map timeline: global map-level timeline state, snapshots, or time stops.

The current UI implements product history content. The global map timeline is intentionally not implemented until the backend and database model are defined.

BE-108A Batch 1 is ported to workflow-redesign baseline `2ec17a5c47aa353256d0a3445620bebe83e6eecf`. The History endpoint and shared frontend normalizer now support additive explicit audit events while retaining state-history-only payload compatibility.

## Naming conventions

Use `productHistory` for logic that belongs to one selected product.

Examples:

- `fetchProductHistory(datasetName)`
- `productHistoryPanel`
- `PRODUCT_HISTORY_OPEN_EVENT`

Use `mapTimeline` for global map timeline behavior.

Examples:

- `fetchMapTimelineMetadata()`
- `fetchMapSnapshotAtTime(timestamp)`

Avoid generic `timeline` names in new UI code when the code only handles product history. The folder is named `timeline` because it is expected to contain both product history and map timeline functionality.

## Current decision

No folder split is needed while the global map timeline is only a placeholder. Product history files must continue to use explicit `productHistory` naming. Global map timeline files must use explicit `mapTimeline` or timeline metadata/snapshot naming.

Do not move product history into a separate feature folder unless the product history UI grows into a larger standalone feature or the global map timeline backend contract introduces enough code to make this folder ambiguous.

## Canonical ENC History (HISTORY-01B)

The Main Map panel owns cancellation, selection and pinning. For canonical
Package graphics it uses `services/canonicalHistory.js` to validate the current
Product set in registry order, including a primary-only Package. It reads
each member once, then checks membership again before publishing. Failed member
reads are isolated. Only members with attempts and artifact support need an
artifact list. Attachment errors preserve events. The shared production projection retains raw events and groups export and validation
steps by verified candidate in event ID order. Failures remain expanded across retries.
Unlinked requests stay separate. SID values are suppressed in presentation only.
Files appear once on the latest matching production row. Unmatched candidates
remain accessible as individual export records. SevenCs
preview requires an eligible file and exact authorized URL.

Dashboard uses the same `api/canonicalProductHistory.js` event adapter with its
own request lifecycle and no extra file reads. The compatibility path below
continues to serve existing legacy consumers. The global timeline is unchanged.

## Canonical deliveries and IC-ENC reports (HISTORY-01C)

Main Map and Dashboard share a collapsed list of delivery attempts below the
timeline. Each row uses the owning candidate's edition and update, the persisted
Live or Simulation mode, transport state and separate decision. Expand a row
for UTC times and any recorded decision reason. Attempts remain available without
events and never change event counts or the latest event timestamp. Invalid
delivery evidence makes only the delivery list unavailable for that Product.
An empty list adds no controls.

Main Map reuses the member artifact list. A typed `IcEncReport` can open the shared
viewer from the matching export record while retaining its download. No canonical
file identifies a delivery, mode or decision email. The legacy BE-109C relationships
described below apply only to the compatibility response.

## Compatibility product history contract

`fetchProductHistory(datasetName)` with no ProductContext is the retained compatibility adapter. It calls the backend product history endpoint directly and returns normalized frontend history data. Legacy callers keep this one-argument boundary.

Current frontend shape:

```js
{
  endpointAvailable: true,
  datasetName,
  source: "backend",
  isDemo: false,
  generatedAt: "2026-07-09T13:20:00+02:00",
  warnings: [],
  events: [
    {
      id: "stable-event-id",
      timestamp: "2026-07-09T10:15:00+02:00",
      title: "Product frozen",
      description: "The product changed from Idle to Frozen.",
      actor: "DOMAIN\\user",
      source: "backend",
      type: "freeze",
      details: [
        { label: "Previous status", value: "Idle" },
        { label: "New status", value: "Frozen" }
      ]
    }
  ]
}
```

Public `ErrorCode` and `ErrorMessage` from a legacy state record appear as `Error code` and
`Error message` on that record's expandable details when supplied. The existing state
reconciliation, explicit operation events and outcome ownership continue to apply.

## Current rendering behavior

The shared product history renderer is used by both:

- the main map floating Product History panel
- the Dashboard route-local Product History panel

In the floating Main map History panel, each resolved package member has its own
collapsible section header (for example, S-101 and S-57). Sections start expanded
to preserve the existing History overview. Selecting a header collapses only that
member's summary, notices and events, making later members easier to reach.
The same header can be selected again to expand its content. Headers are native
buttons with expanded state and controlled content exposed to assistive technology.
Collapse state belongs to the currently rendered panel snapshot; a new History
request starts with expanded member sections. Pin/Unpin preserves the visible
snapshot and its current collapse state. Standalone Product History and Dashboard
History retain their existing presentation.

History event rows are collapsed by default.

Collapsed rows show only:

- event title
- timestamp
- short description

Expandable details show technical/event details such as previous status, new status, edition/update changes, source state, or other backend-provided metadata. This keeps history panels compact during smoke testing and prevents detailed attributes from dominating the panel.

Each event expands independently. Do not expand all events by default unless a future workflow specifically requires detailed audit comparison.

## History summary interpretation

History summaries are derived from adjacent backend records. Status changes take priority, but edition/update changes are also surfaced. This avoids collapsed rows saying that a product remained in the same status when the actual record change was an edition or update change.

Examples:

- `Status` changed: show a status/freeze/unfreeze summary.
- `Edition` or `Update` increased while status stayed the same: show a version increase summary.
- `Edition` or `Update` decreased while status stayed the same: show a version decrease summary.

The frontend may display negative edition/update values if the backend returns them, but those values should be treated as backend data issues. The frontend should still describe the actual change instead of hiding it behind an unchanged-status summary.

## BE-108A Batch 1 Product History contract

The approved design is documented in:

```text
src/ProductCatalogue/docs/be-108a-product-history-event-design.md
```

The workflow redesign stores Product state history in `dbo.ProductStateHistory`. Its `product_state_history_id` is exposed by the backend as `ProductRecord.Id` / `ProductHistoryResponse.Id` and becomes the frontend `stateRecordId` for inferred state-history events.

### Endpoint envelope

The existing Product History route preserves:

```text
Data: ProductHistoryResponse[]
TotalHits: state-history count
```

and adds:

```text
Events: ProductHistoryEventResponse[]
EventTotalHits: finalized explicit-event count
```

The endpoint uses a dedicated response type and does not change the global generic API envelope. Existing payloads without `Events`/`EventTotalHits` remain supported.

### Normalized sources

The frontend normalizes two distinct sources:

- inferred state-history events from `Data`;
- explicit operation audit events from `Events`.

The normalized UI model preserves source, raw type/outcome values, and identifiers needed for deterministic association.

### Identity and deterministic association

The audit contract preserves:

```text
OperationId
JobId
CorrelationId
StateRecordId
```

An inferred state-history entry may be suppressed only when every condition below is true:

```text
Explicit event type is Export or Rollback
Explicit outcome is Succeeded or SucceededWithWarning
Explicit StateRecordId is present and matches the state-history row Id
Exactly one Data row in the current History payload has that StateRecordId
Normalized inferred operation type matches the explicit event type
```

The normalized operation types must agree. An explicit Export event cannot suppress a Rollback, status, note, Freeze/Unfreeze, or another inferred entry merely because an ID matches.

Duplicate IDs fail closed. If more than one state-history row in the current payload has the same non-empty `StateRecordId`, that ID suppresses no inferred event. Both elements also remain visible for failed/manual-review outcomes, missing or mismatched IDs, type mismatches, status/note entries, and other non-Export/non-Rollback state transitions.

Do not deduplicate through timestamps, dataset/version combinations, array indexes, titles/messages, or rounded dates.

### Outcome handling

Canonical outcomes:

```text
Succeeded
Failed
SucceededWithWarning
RequiresManualReview
```

`RequiresManualReview` represents an operation whose irreversible side effects began but whose final state cannot be proven. Unknown event types/outcomes remain visible with neutral fallback presentation and raw values retained for diagnosis.

Known Product presentation keeps `S101` as `S-101`. Rollback audit events use the established user-facing `Cancel Export` terminology where operation presentation is shown.

### Rendering responsibilities

Collapsed explicit event rows show derived title, timestamp, safe message, and outcome indication. Expanded details may include:

```text
Code
OperationId
JobId
CorrelationId
StateRecordId
structured operation metadata
```

All text continues through safe text APIs; backend content is never rendered as HTML.

### Batch boundary

Batch 1 implements the persistence/read/normalization foundation only. Export and Rollback/Cancel Export are not connected as audit producers, so an empty `Events` array is normal in ordinary runtime use.

Producer-side capture of newly written `ProductStateHistory` IDs, Hangfire recovery metadata, audit finalization recovery, and reconciliation belong to Batch 2 and must be designed against the normalized Product workflow repository. `IProductRepository.AppendAsync` is not changed to return a state ID.

Internal validation, IC-ENC report processing, Send to IC-ENC, report content/storage, Dashboard event-source integration, and external worker extraction remain outside BE-108A.

## Current map timeline contract

`fetchMapTimelineMetadata()` currently returns a placeholder response:

```js
{
  endpointAvailable: false,
  mode: "snapshot",
  fullTimeExtent: null,
  stops: []
}
```

Expected future responsibilities:

- Describe the available time range.
- Provide timeline stops or intervals.
- Let the map request a snapshot for a selected timestamp.
- Define whether the map should replace all graphics or only apply deltas.

## Backend questions to resolve before global map timeline

Before implementing the global map timeline, clarify:

1. Are map timeline snapshots full payloads or incremental changes?
2. Should timeline state include frozen/sent/exported status?
3. Should timeline requests respect the same filters as the live map?
4. What timestamp format is guaranteed by the API?
5. Can timeline events arrive out of order, or should the frontend sort them?

## FI-011D source-aware History surfaces

History deliberately distinguishes the legacy compatibility adapter from source-aware consumers:

```txt
fetchProductHistory(datasetName)
  -> direct compatibility History request

fetchProductHistory(datasetName, { productContext })
  -> explicit source-aware decision
```

The one-argument call is retained for compatibility/backend consumers such as Dashboard and does not
resolve through the workspace catalog. Source-aware Main map, Analyze, and Review flows resolve Product
identity before the History call and pass the resulting `ProductContext` explicitly.

A resolved electronic-history ProductContext (S57/S101) or explicit compatibility context uses the
established History endpoint. Requested dataset identity must match the context. Paper
Charts and S-102 return `endpointAvailable: false` plus their source-specific unavailable reason and make
no compatibility History request. An explicitly supplied `null`, invalid, unknown, or unresolved source
context fails closed; it must never be treated as permission to fall back to compatibility History.

Unsupported History is an `unavailable` source/content state, not a failed request. Actual compatibility
backend failures remain `failed`. Main map History carries the selected Graphic's validated ProductContext
through the History event, so a source switch cannot reinterpret stale mock content as compatibility
content. Source deactivation closes an affected non-pinned source History panel, while unrelated pinned
compatibility History remains independent.

## F6D package-aware floating Product History

The Main-map Tools/History action captures the clicked ProductContext and Graphic before any async
work. The existing floating panel remains the sole generation owner. Its package loader resolves the
F6A work unit first and proves the requested source identity, canonical S-101 representative and
ordered S-101/S-57 member contexts. Names and workflow statuses never determine membership.

One package header contains the canonical dataset name. Two accessible compact member sections show
both specification labels and real dataset names. Each reuses the existing summary, event list,
banner and state renderers. Events, counts, latest timestamps and expanded details remain independent;
there is no merged chronological feed, total, synthetic event or package backend endpoint.

Each member receives exactly one explicit source-aware History read. `validateOwnership: true` is an
additive package-only API option that checks concrete raw dataset names before normalization and audit
association. The loader also checks normalized result/event ownership. Missing names in empty payloads
are not manufactured as backend evidence. Contradictory concrete ownership produces that member's
error state. Ordinary explicit History and Dashboard's one-argument compatibility adapter retain their
existing API behavior and audit association rules.

Resolution, declaration/source validation and final Product metadata mapping checks are mandatory.
A structural failure rejects the whole package, with no ordinary Product fallback. Optional History
failure, unavailable content or empty history affects only its own section. Both member results are
published together after ownership checks. The existing Product-level endpoints cannot provide a
transactional package snapshot; a later backend change remains possible after the final checks.

Every new open increments the panel generation before resolution. Close, Escape, destroy and newer
opens revoke older work, including old errors/notices. Existing popup watchers close an unpinned panel
on close or unrelated source-aware selection. A legitimate same-identity rerender is retained. The
original source definition/layer, map membership, Graphic identity/mapping and runtime source generation
are revalidated at async boundaries. A refreshed, replaced or disabled source invalidates pending
publication for pinned and unpinned panels. No polling or additional observers are introduced.

Pinning retains already accepted content as a snapshot even if its popup/source disappears; it does
not authorize new reads from a removed source. A pinned pending request may complete after an unrelated
popup selection only while its original source snapshot remains valid. A new open always supersedes it.

Only package `navigationCapabilities.history` is enabled. Analyze/Review remain enabled, collection
navigation remains Analyze/Review only, and package mutation/export/scheduling capabilities remain
unavailable. Dashboard's route-local panel, map timeline and backend contracts are unchanged.

## BE-109C IC-ENC deliveries

The floating History panel requests the optional delivery projection on the existing
History read for each exact S-57 or S-101 Product context with registry-owned History
and IC-ENC report capabilities. An ordinary registered electronic Product uses the
same section without the member wrapper. Compatibility contexts without an exact
specification retain legacy History. A missing or contradictory declared Package
mapping remains a structural failure. Dashboard, Analyze and Review direct History
callers keep the legacy request.

The collapsed section follows the state/audit timeline and remains available when
that timeline has no events. The server selects the persisted history for the
configured workflow. It lists up to 50 recent delivery attempts with their
Edition/Update, reservation and optional completion/reconciliation times, recorded
transport or final decision, source and recording time as applicable. A nonfinal attempt shows
“No recorded decision” alongside its transport status. Partial
reports or unavailable data use neutral messages. Report details are bounded to 20
exact links per attempt. Expanding a disclosure uses the content already loaded.

The UI includes no visible internal delivery, receipt or artifact identifiers in
this section. Product Catalogue uses release-ready business presentation in every
environment. The section uses the same labels everywhere and omits synthetic
source details without claiming external provenance. GUID-shaped portions of filenames are omitted in presentation.
The existing owner download returns the original filename and bytes. “From decision
email” means that the original Live receipt and current match corroborate the
recorded Email decision. Other exact links show “Stored for this delivery”. A
changed inbox match does not move the report to a different attempt.
See the [backend History contract](../../../BACKEND_CONTRACTS.md#ic-enc-delivery-history-be-109c).

## IC-ENC report preview

The floating Product History panel offers **View report** beside each verified stored report in
the IC-ENC deliveries section, including eligible mapped Package members. It opens the exact
artifact already associated with the selected delivery through the
[shared viewer](../icEncReportViewer/README.md). The delivery decision, stored timestamp,
relationship evidence and original link remain in History.
