# Package Assignment search and information

Live Assignment lists authorized retained Packages through the configured
catalogue API. The existing Search packages input submits literal text after
the typing delay or immediately on Enter. Category and assignment status use
the same read. Search and filter changes start at page one. Refresh and
pagination keep the current filters. Previous recovers from an empty page
after the catalogue changes. The same list owner invalidates out-of-date reads
on input, reactivation and saved changes. The mock Feature search keeps its
own criteria and persistence.

The server supplies counts, matches and assignment summaries. The list passes
an explicit `q` on all reads, including empty browse, and needs its exact
acknowledgment. This check is part of the list request. See
[backend contracts](../../../docs/BACKEND_CONTRACTS.md#page-01---retained-package-search).

The selected Package retains its map and draft while the list changes. A
Package absent from the returned page is only known to be absent from that
page. Selecting another Package uses the existing leave guard and canonical
read. The default Details panel continues to display sanitized metadata and
saved Process/Workspace information. History is an explicit tab read of
recorded Package events, using the existing continuation and optional profile
loader. Leaving the tab or workflow, selecting another Package, or disposing
the page retires its work. A mutation attempt flags open History for refresh
because authoritative events may have changed, including partial success.

The tab strip accepts visibility predicates over the committed Package for
future category-specific views. Details and History apply to all retained live
categories. Original appears between them when the authoritative comparison
lists changed fields. When Original becomes unavailable, Details becomes
active and focus returns to a visible control if Original was selected.
The Assignment map provides geography inspection.

Both live History surfaces use the shared version 3 Package History
validation, loader and renderer, retaining version 2 description evidence. Description events show exact stored Before
and After values in order, preserving language, whitespace and literal HTML
as text. A relationship appears for two or three distinct compatible events
already loaded with the same operation ID, recorded actor and full-precision
UTC instant. Paging and optional profile enrichment retain their existing
request owners.

## Package editor

The pencil next to the Short ID opens Edit package. It remains focusable
when editing is unavailable so the tooltip can explain eligibility. Opening
an eligible editor reads a fresh version 2 context. The wider dialog keeps
the Details labels and replaces editable values in place. Eligible
GeneralSubmission Packages, including ZIP imports, can edit descriptions.
Professional import categories keep Title and Severity editing and display
descriptions as read-only Details. Chart and protected source information
remain read-only.

Existing descriptions open in prefilled plain-text controls. Language changes
and reordering preserve the retained markup. A text change warns when it
replaces stored formatting. Returning to the initial displayed value
preserves the original content. Use Reorder to show the movement controls
for the list. When the original differs, Restore original descriptions stages
the exact creation order and can be undone before saving. Valid larger legacy
lists remain readable and comparable within a disclosure. Malformed snapshots
can make descriptions unavailable while metadata and Severity remain editable.

Original shows the available raw metadata, Severity and ordered descriptions.
The Modified label reflects the authoritative comparison scope and clears when
the last change is reverted. Review stored descriptions in a scrollable
disclosure. They are the recorded text, including any markup. Original needs
no additional read.

An editor save updates the selected Package in place. Binding drafts, map
selection and server-owned search pages retain their existing lifecycles.
Assignment and Main Map freshness protection checks ordered description
values as well as scalar values and the exact timestamp. An affected listed
Package uses at most one verification detail read during a guarded refresh.

After a conflict or interrupted response, review the base, current values
and intended draft. Matching readback values cannot identify the writer.
Reapply is explicit and requires a separate Save. A dirty description draft
can be reapplied only if the fresh current and original snapshots match its
preimages. Confirm Discard description changes to keep scalar drafts and
continue the review when descriptions have changed.

The Editor and both History views are locally accepted. Use isolated data
pending compatible deployment and retirement of incompatible clients.

### Geometry and Details

The integrated Editor keeps the geometry map and tools beside Details on
desktop and provides Geometry and Details panel controls at narrow widths.
Each panel has its own Save. Both use the paired Package revision and stay
open after a successful Save. Close covers both drafts and unfinished map
interactions. Escape dismisses coordinate entry or cancels an active Sketch
operation before closing the Editor.

Simplified AOI remains mandatory. Draw a replacement or explicitly stage
Calculate AOI. Detailed Points, Curves and Surfaces have scoped tools and
More actions lists the permitted Clear all and Restore original actions for
each geometry type. Enter X/Y through the ordered WGS 84 coordinate entry
in decimal degrees or degrees and decimal minutes. Use View original for the read-only coordinate overlay. It performs
one explicit opt-in read for the current revision, then reuses that result.
The saved Modified comparison is distinct from the pending draft.

Editor drawing and draft preview actions perform no DataCatalogue requests. A valid
geometry receipt updates the selected overlay without an ordinary geometry
read. Detailed-only changes invalidate History and leave Workspace matches
alone. Actual AOI changes trigger a saved match read while preserving the
binding draft. A lagging or failed projection is visible and can be retried.
Both History views read v3, with before and after geometry summaries for
new sparse geometry events and generic rows for legacy geometry events.

## Expected Workspace matches

Checking an unsaved Process on a retained live Package requests its
expected automatic matches after the selected Package AOI is verified.
The row shows loading, complete names, a verified empty response or a failure
with Retry. The server recalculates the binding on Save. Saved coverage stays
solid orange through pending removal and is replaced through authoritative
binding reconciliation. The separate gray dashed layer uses the same swatch
as the map legend and labels the returned Workspace names in that color using
native polygon placement and collision handling. Labels follow the preview
polygons and are optional when the map cannot render them. The Assignment map
does not navigate on preview changes.

The preview owner allows two concurrent reads. Preview work is cancelled when
its Process is unchecked, the selection changes, the workflow leaves, the
stored AOI changes or binding outcomes become uncertain. Current geometry
reads, accepted Editor receipts and coherent Editor context reads supply
independent AOI evidence. Opening the Editor can reveal an external AOI change.
Assignment retires previous previews immediately and evaluates again after
the map displays the updated AOI. An equivalent AOI keeps the existing preview,
including after metadata and Detailed-only changes. Matching requires equal
horizontal reference, coordinates and ordered rings or curve segments. The
browser does not calculate intersections. Retry the Assignment map when
current AOI evidence is unavailable or the response disagrees. A map retry can
reuse a ready result after verifying equivalent AOI evidence.

The preview accepts complete responses within an 8-million-character JSON and
150,000-coordinate display budget, with at most 10,000 rings per polygon.
Mixed geometry forms, inconsistent references and malformed rings are rejected.
Multipart rings and holes retain their order. Valid Z/M ordinates can be omitted
for a horizontal display. The adapter recognizes the declared Web Mercator
aliases and compares custom WKT literally. Native ArcGIS tolerances and unit
scales must be finite and positive, and false origins must be finite. These
optional precision fields are omitted from the horizontal comparison. Received
XY coordinates and ring or curve order remain exact. True curves are displayed
only when the view already uses a compatible reference and the public SDK
round-trips the curve structure. Projection of native curves would densify them. Unsupported
geometry fails the affected Process without clipping the list or drawing
partial results. Mock Assignment has no prospective preview.

## Package references

Details shows immutable outgoing references in the existing definition list.
One metadata batch (up to 200 IDs) resolves Short ID hyperlinks and titles in
stored order. Missing targets are shown as unavailable; failed reads offer
Retry references. Selection changes and workflow retirement cancel obsolete
reads. Following a Short ID in the current tab uses the established guarded
Package selection, including off-page targets. Modified clicks retain native
link behavior and the correct application mount path.

The Back and Forward actions next to the Short ID traverse an in-memory
Package-only selection trail. Successful new selections extend it and truncate
the forward branch; a cancelled, failed or superseded selection does not
move its cursor. In-panel navigation uses the same Save/Discard/Cancel guard,
canonical selection and route notification as list selection. The existing
workflow navigation remains the only browser-history writer; browser
popstate selections synchronize the trail without writing a second route.
Filters, map, bindings and History retain their established lifecycle.
Target references are not eagerly followed. Mock Assignment is unchanged.
