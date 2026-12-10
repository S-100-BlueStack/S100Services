# Product Collection

FI-011D makes Product Collection source-aware while keeping it session-only, in-memory state.

Each item stores:

```js
{
  id,
  sourceId,
  sourceLabel,
  productKey,
  datasetName,
  productType,
  navigationCapabilities, // Immutable Analyze/Review permissions from ProductContext.
  addedAt,
}
```

`id` is the deterministic serialized `[sourceId, productKey]` Product identity. Registry-backed
Products therefore cannot collide across sources. The compatibility adapter preserves the historical
case-insensitive dataset-name behavior for transitional string callers, but ProductContext objects are
the primary mutation contract. `snapshot.datasetNames` remains a data projection, not authorization
for navigation. No persistence is introduced. Only the `analyze` and `review` booleans are copied from
ProductContext capabilities; absent permissions fail closed. Legacy compatibility string callers
retain both permissions. Full contexts, Graphics and package member lists are not stored.

Authoritative Main-map source deactivation removes only Collection items owned by that source. A
successful guarded activation/refresh reconciles existing items against the committed source Product
set, updates the display name for a surviving identity and prunes stale references. It never
auto-adds Products. Failed activation, failed refresh, and
filter changes do not remove Collection state. Workspace windows are independent after opening.

Main-map Collection actions require every current item to explicitly permit the destination before
resolving a canonical Analyze/Review URL. Unsupported actions remain visible and disabled with truthful
help text. A mixed collection is blocked as a whole; no supported subset is silently launched.
Dispatch re-reads current state, protecting against stale enabled callbacks. Package work units can
navigate to Analyze/Review when the registry and authoritative Product context grant those
capabilities (including the accepted package-aware workspaces). Unsupported or mixed collections
remain blocked; this policy consumes permissions, not source names, labels or an inferred member
identity. Direct product-based workspace routes are unchanged.

For supported collections, the
shared workspace navigation policy uses the actual `window.open` result: an accepted open leaves the
Collection unchanged and emits no blocked-popup notice, while a null or failed open reports the
existing notice without retrying or falling back to same-tab navigation.

S-102 Products are eligible for collection through their exact source-qualified identity. A
Collection containing any S-102 Product cannot launch Analyze or Review. An ENC Product with the
same name can be collected and removed independently. Bare-name removal is reserved for legacy
compatibility entries.

## Locate on the Main map

Activate a Product name with a click, Enter or Space to navigate to its exact committed map Graphic
and open the ordinary Product popup through the shared [Product navigation lifecycle](../map/search/README.md).
Same-name rows display the source label, and both Locate and Remove include the source in their
accessible names. Locate uses the current Collection identity and the Product's own active provider.
A filtered Product shows the existing filter warning. Products outside the viewport or hidden only
by automatic scale visibility are eligible. Unavailable, ambiguous and unlocatable Products show
an appropriate notice.

Locate leaves the Collection, search query, source selection, filters and scale preference intact.
It uses loaded data up to the normal popup boundary. Removal, clear and source pruning retire
pending navigation for an affected item, including removal followed by re-addition of the same identity.

The tray heading includes the current Product count. **Clear** empties the Collection.
The decorative map pin belongs to the existing Product name button, and Remove is a separate
control. Same-name source labels appear below the name. The list scrolls within the tray, with
equally weighted Review and Analyze controls below it.

## FI-032 manual acceptance

FI-032 was manually accepted in the browser on 2026-09-17 and committed at `11491d15272b165b63da58dece83cb0c0776077b`. Main-map Product Collection Analyze/Review actions open the canonical workspace URL in a new tab, keep the Collection and Main-map state intact, and emit the blocked-popup notice only when the browser open actually fails. Successful action-based launches detach `window.opener`; workspace-to-workspace navigation remains same-tab through the shared navigation policy. The local frontend check passed and formatting was run before commit.

## DSA-07 focus behavior

The Main-map Collection tray retains keyboard focus across synchronous store
publications using the focused control's semantic identity, not the previous DOM
node. Surviving Product-name and Remove controls are resolved by source-aware item ID.
When a row is removed, focus transfers to the same control in an adjacent surviving row. Review/Analyze focus
is retained only if the current collection still permits the destination;
otherwise focus moves to the visible Clear control.

When the final item disappears, focus leaves the hidden tray. The Main map
prefers the visible popup Collection control, then the map surface as a
neutral fallback. Product search is not focused, so its suggestions do not
open. External inputs and panels keep their focus when Collection state
changes in the background. Restoration is
synchronous and does not change Collection identity, authorization, actions,
navigation or source-reconciliation behavior.

## Collection action help

Locate and Remove include the source-qualified Product identity in their help.
Clear and enabled Analyze and Review actions rely on their visible labels.
Unavailable workspace actions retain their existing explanatory text.
