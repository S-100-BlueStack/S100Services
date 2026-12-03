# Package Creator

The live `packages/create` route offers manual Package creation in the same
shell as Main Map and Package Assignment. **General submission** is fixed.
Creation requires its exact catalogue ID, an absolute Source URI and valid
coverage. Draw Simplified AOI or supply valid detailed geometry for
automatic calculation. Retry the category read if General submission is missing
or the catalogue is unavailable. The server owns category eligibility,
identifiers and automatic Workstream binding.

Title, Source name, Source type, Case / reference number and Description
text are optional. Choosing Danish, English or Other makes Description text
required. Other also requires a language code. Description text is encoded
at submission for existing HTML-capable readers. **Not prioritized** uses
the server default. **Highest priority** sends zero. **Custom severity**
requires a whole uint64 and sends an exact decimal integer token. Known
structured rejections appear beside their fields. Other messages appear in
the create status. Source URI continues to accept absolute references,
including rooted DOS and UNC paths. Source timestamps, source-provided
short IDs, charts and display scale remain separate.

**Simplified AOI** opens first and uses Rectangle (including square),
Polygon and Circle. Use Rectangle for straightforward manual coverage. **Detailed geometry** is optional and uses Point, Polyline,
Polygon, Rectangle and Circle. Use the editing switch to choose a draft.
Both are visible by default. The other draft is muted and can be hidden
with the visibility button. Each draft has its own counts. Clear affects
the active draft. Fit uses visible drafts or the confirmed geometry. Reset
confirms before clearing the form and both drafts and restores Simplified
AOI and inactive visibility. Select graphics to edit or delete them. Use
native Undo/Redo during an operation and Escape to cancel. Between operations,
the toolbar's Undo and Redo apply to completed changes in the active draft,
including Clear. Both histories are held in memory and Reset discards them.

### Enter coordinates (CE-04)

In Detailed geometry, open **Enter coordinates** when Sketch is idle. Choose
Points (default), Polyline or Polygon and a coordinate format. All input is
WGS 84 (EPSG:4326), two-dimensional. Decimal degrees defaults to Latitude,
longitude; select Longitude, latitude explicitly when appropriate. For example,
`55.7246167, 12.6333833`. DD accepts comma, semicolon, tab or whitespace as the
pair separator; use semicolon or tab for decimal-comma tokens, e.g.
`55,7246167; 12,6333833`. Degrees and decimal minutes uses explicit degree and
prime/apostrophe marks and N/S and E/W hemispheres in either order. For example,
`55° 43.477'N - 012° 38.003'E`. DDM accepts a hyphen, semicolon or whitespace
between the coordinates and decimal commas in minutes. Signs and scientific
notation are not accepted in DDM; signed DD is supported. Input must contain
one complete pair per nonblank line, with no headers or extra columns. Errors
identify physical line numbers. No automatic axis swapping, clamping or rounding
is applied. JavaScript and native projection still have finite precision.

Each batch is limited to 1,000 nonblank pairs and 131,072 UTF-16 code units
(including whitespace). Points preserve repetitions and row order; a line has
one path and at least two distinct positions. A polygon has one simple exterior
ring with at least three distinct noncollinear positions; an open ring is closed
and exterior winding is normalized to clockwise, with feedback. Unsupported
world/date-line spans and locations outside the map's representable WGS 84 or
Web Mercator extent are rejected. The complete combined draft must pass the
existing geometry and readback display checks. No new server limit is implied.

**Preview** shows the candidate only, with source-order numbers; **Fit** targets
that preview while it is displayed. Input or setting changes clear the preview.
**Add geometry** validates again and appends the batch as one completed detailed
history change, then closes the editor. Preview, Cancel and Escape do not modify
accepted geometry or history. While the editor is open, native Sketch edits,
layer switching, inactive visibility, Clear, Undo/Redo and Create Package are
locked; map navigation remains available. Reset and confirmed departure discard
input and preview. Unsaved text participates in the existing leave protection.
No coordinate text is persisted or submitted separately. Repeat Add for further
groups. DMS, other CRS, Z/M, file import, holes/multipart paste grammar and editing
existing Packages remain deferred; existing drawn multipart/hole geometry remains
supported.

The [map adapter](../map/packageCreator/README.md) prepares XY WGS 84
coverage and groups. **Create Package** submits the actual simplified
polygon, including multipart coverage, along with any populated detailed
groups regardless of the current editing layer or visibility. Automatic AOI
calculation is selected whenever the draft lacks valid manual coverage.
The geometry status displays the current source. Automatic calculation
requires valid details and shows a read-only, dashed envelope preview.
Fit includes that preview even when the inactive draft is hidden. Restoring
or drawing manual coverage hides the preview and uses the manual polygon
on submission. The backend returns the final stored coverage. Drawing rejection feedback remains
visible in the relevant draft until a valid edit, Clear or Reset. An invalid
detailed draft requires a valid edit or Clear before submission. The
[v1 contract](../../../docs/BACKEND_CONTRACTS.md#dc-creator-editor-02---manual-package-creation)
describes the request and authoritative stored readback.

The result uses the 201 response for metadata and active Workstream IDs and
reads stored geometry by canonical ID. It shows the submitted Source URI
alongside the server's source projection. A preview failure leaves the create
confirmed and **Retry stored geometry** repeats only the geometry read.

Definite rejection keeps the form editable. Pending and unknown outcomes block
workflow departure and a new submission. Drawing is locked while pending,
unknown or confirmed. An incomplete 201 with one trusted identity can be
checked using the direct Package read. Conflicting receipt identities leave
the result unknown with no reconciliation ID. The draft stays in memory for review when evidence is
insufficient. **Abandon reconciliation** requires confirmation that the Package
may exist. An aborted or lost response may arrive after the server has written
geometry or committed the event. See the [gap register](../../../docs/DC_API_BACKEND_GAPS.md)
for operating limits and the delivered Review for acceptance steps.
