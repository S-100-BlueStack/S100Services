# Source-aware Main map Product search

Main map Product search indexes only Product graphics currently committed in active frontend
providers.

This workflow remains separate from Locator/FI-012 and from backend or connected-data search.

## Shared Main-map search controls

R03B replaces the old permanently visible Product input and expanding inline Locator with two
icon-only navbar actions: Product search (`search`) and Locator (`pin-tear`). Both controls mount
before Filters, use the same Calcite action styling as the other navbar actions, and expose accessible
names and application tooltips. A selected action opens a small, square-edged search surface below
the navbar. The controls are deliberately optimized for desktop; neither the navbar nor its width
changes when a search opens.

`mainMapSearchControls.js` owns only the shared layout and popover registration. The existing
`navbarPopoverCoordinator` enforces mutual exclusion with each other and with Filters, Sources and
Preferences. A Search action reopens its last query where relevant; Locator still creates and retires
a fresh ArcGIS Search session per open. Escape returns focus to the owning action. Outside clicks close
the search and retire any pending Product navigation or Locator session, so stale work cannot act on
the map. Repositioning uses the navbar's public bounding rectangle on resize/scroll rather than
private ArcGIS or Calcite layout internals. Onboarding highlights the two action buttons.

The Product search index, source-aware identity, filter gating, selected-Product popup and request
generations remain owned by `mainMapProductSearch.js`. Locator retains its independent geographic
provider and MapView navigation lifecycle. The common layout never dispatches search requests.

The earlier FI-027 permanently visible Product search was accepted at
`a0fde73c58a554c58028c2220399e3ae1691121b` and its Locator contrast fix at
`c4b0f7e1108b40b2cb4f4b40f0ac95e2280d906c`. R03B deliberately supersedes **only the
presentation and opening behavior**, not those workflows' source and navigation contracts.

## Index provider contract

`sourceAwareProductSearchIndex.replaceProvider()` receives:

```js
{
  providerId,
  sourceId,
  sourceLabel,
  generation,
  layers,
  searchFields,
}
```

The registry declares runtime-source search capability and searchable normalized fields. The
compatibility AOI adapter publishes the committed Product-corrections layer through the same
contract without creating a permanent combined source.

The index reads source and layer metadata, not layer title or DOM state.

## Identity and results

Each entry retains:

- provider and source identity;
- stable Product key;
- representative layer identity as navigation metadata;
- display label;
- source operation generation;
- the current representative committed ArcGIS Graphic.

The serialized logical result ID is `[providerId, productKey]`. `layerId` is navigation metadata for
the current representative Graphic and is not part of Product identity. Multiple source-owned layers
that represent the same Product therefore produce one suggestion. Equal labels with different
Product keys remain separate, and the same Product key in different providers remains source-aware.

The representative navigation target is selected deterministically by stable layer ID. Within that
layer, candidates with an authoritative object ID rank before candidates without one. Object IDs are
then compared deterministically, and committed Graphic collection order is used only when no more
stable identity is available. Layer or Graphic ordering therefore cannot override an available object
ID or change the logical result ID. Refresh atomically replaces the representative Graphic while
preserving that ID, and `resolve()` always returns the current committed representation. Ambiguous
exact text requires an explicit suggestion selection rather than guessing.

## Atomic lifecycle

Provider replacement builds a complete new entry map and publishes it atomically. Refresh and
reactivation cannot append duplicate suggestions.

Provider removal deletes all results for that source. A temporary first-activation failure uses the
same runtime removal and generation tombstone because search has no persisted provider intent. A
stale activation or refresh therefore cannot publish Products after a newer failure, removal, or
replacement. Other providers remain unchanged.

Search suggestions update after activation, successful refresh, layer replacement, deactivation,
local reset, and global reset through the committed source lifecycle. A failed refresh keeps the last
successful committed provider entries. A failed first activation publishes no entries.

## Selection flow

REG-01 filter visibility: the source-aware index still covers committed Products from
active providers, even when a map attribute filter hides their representative Graphic.
Filtered matching Products are omitted from the selectable suggestions. The dropdown
shows a subtle count of `N filtered out` below the visible results; the count includes
all matching hidden Products, not only the first ten results. The visible-result limit
is applied after filtering, and an entirely hidden match set displays a clear empty
state. A typed exact name that is filtered out receives a warning to adjust the map
filters rather than opening an empty popup. Filter changes update open suggestions
and the count without clearing the input; selection also revalidates visibility after
asynchronous map navigation and immediately before popup publication. This is map-filter gating, not source activation or backend
mutation permission. Display-scale visibility continues to be owned by the map.

Selecting a result resolves the exact current entry, navigates to its Graphic, updates the existing
selected-Graphic state, and opens the normal Product popup.

The flow reuses popup capability gating. The deployment-enabled S-102 provider indexes canonical
dataset names and keeps them separate from identically named ENC results. Selecting S-102 opens
its read-only popup with the Product Collection control. The selection uses the committed WGS84
footprint and makes no per-Product backend request.

Search never activates a disabled source. If a suggestion becomes stale before selection, the UI
clears the stale result and reports that it is no longer available without throwing.

The Main map owns one selection lifecycle for search, [Product Collection](../../productCollection/README.md),
map clicks, overlap choices and direct keyboard selection. Each new intent retires pending work before
resolving its target, including an empty, ambiguous or unsuccessful submission. Search owns its query,
suggestions and success dismissal. Input edits, explicit search dismissal and index removal retire
pending search work. Closing suggestions alone preserves the query and any pending selection. A trailing
outside-click close cannot retire a Collection selection that started from that click.

Search and Collection navigate to the committed Graphic, then revalidate identity, membership and
attribute-filter eligibility before opening the ordinary popup. If the selection is still current, an
index replacement can navigate to one replacement Graphic. A subsequent replacement suppresses popup
publication. Filter notifications (including provider replacement), source selection changes, Locator
opening, Product Escape dismissal and teardown retire affected pending work. A Product intent closes
any older Locator session through the existing surface lifecycle. The popup retains its existing read
and capability boundaries.

A visible overlap picker belongs to its map intent. When that intent is retired, the Main map
dismisses the picker only if it still displays that exact content. A committed provider refresh,
filter change or newer intent can dismiss a picker even when its previous choices still match.
A fresh map click can reopen the picker for the current Products. A newer picker or Product popup
keeps its own presentation and focus.

## Future extension

A later backend/database search provider may implement the same source-aware result identity and
selection boundary. FI-011B intentionally performs no Product catalog or backend search.

## Main Map panel presentation

Product suggestions use the search panel surface, with a scrollable list, wrapped result labels
and a separate filtered count. The geographic Locator shares the panel frame and keeps its
native input and results. The overlap picker uses dividing rules and wraps Product identity and
status text within the ArcGIS popup content.
