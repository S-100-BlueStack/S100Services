# Creator map

A separate MapView uses shared basemap settings, default view constraints
and a Creator-specific position slot. One public `arcgis-sketch` component
owns the editable GraphicsLayer. Creator allocates 16 rem for AOI (Simple)
and 22 rem for AOI (Detailed) in the native docked, horizontal
toolbar. Each allocation stays fixed across native operation states in
that mode. The visible controls share a bottom edge and the groups wrap
on narrow maps. The Sketch host shrinks only when its own row is too narrow.
Native overflow remains available when controls cannot fit. Check both modes
while idle and during creation and update at desktop widths. The bottom inset leaves space for wrapped attribution. Simplified AOI starts with Rectangle, Polygon and
Circle. Detailed geometry enables Point, Polyline, Polygon, Rectangle and
Circle. Select active graphics to edit or delete them. Escape cancels the
current operation. One Calcite Undo/Redo pair remains in place.
It uses Sketch's native history during a known active create or update
and the draft history between operations. The native Undo/Redo menu stays
hidden. Availability comes from the public asynchronous Sketch methods
and is discarded when it no longer belongs to the current operation.
Cancellation and unsettled states keep both actions disabled.

The controller owns independent accepted snapshots. The map shows copies of
the inactive snapshot in a muted display layer below the editable one.
Only active graphics are in Sketch's layer. Visibility affects the display
layer and Fit. Fit uses a usable scale for a single point. Switching layers
restores the new active draft using fresh editable graphic identities.
Start/complete ownership for multipart creation remains tied to the native
graphic, and Point retains its single-click completion. Rectangle and
Circle are tracked from the native tool arm. A new replacement or
completion-only graphic needs the public current create graphic or the
result in Sketch's own layer when that same operation settles. A rejected
or incomplete operation leaves the accepted geometry and feedback intact. Operations settle
before switching or submitting. Pending, unknown and confirmed creation
lock Sketch and its map-click update path. Clear removes the active draft.
Reset cancels an active edit, clears both drafts and restores Simplified AOI
with inactive visibility enabled.

Each draft has its own in-memory history of up to 25 completed changes.
Successful create, reshape, move, delete and Clear changes record the
previous accepted snapshot. A new accepted change drops redo for that
draft. Cancellations, invalid edits and unchanged updates add no entry.
History replay restores the accepted result and fresh editable graphic
identities together, preserving order and avoiding stale event ownership.
Layer switching retains both histories. Reset clears them. Submission locks
disable draft history actions.

Both drafts validate XY in WGS 84 or Web Mercator and reject world copies,
continuous date-line spans and invalid geometry. True curves are densified
with 2-degree angular subdivision and a deviation setting in source units.
Polylines and polygons use shape-preserving projection to WGS 84 with target
deviation 0.0000001°. The adapter revalidates output and adds no rounding.
Polygon grouping uses planar union in the view reference to dissolve overlap
while preserving disjoint parts and unfilled holes.

Simplified AOI produces the explicit coverage polygon. Detailed geometry
iterates point members in creation order, preserves duplicate coordinates
and keeps separate line paths. Polygon union may dissolve overlaps in the
surface group. The request assembler uses the explicit polygon in both
coverage fields when details are present. When the manual draft is empty, the detail adapter's CE-03 WGS 84
envelope is used for the nested fallback. It pads only collapsed axes
by 0.000005° on each side, within geographic bounds. The dashed envelope
preview uses a separate display layer. Fit includes it while displayed,
independently of inactive draft visibility. After an invalid detailed edit
the previous accepted snapshot remains visible and the draft reports a
validation error until a valid edit or Clear.

CE-04 coordinate entry uses the same controller and accepted snapshots. The
pure parser yields ordered WGS 84 rows and (for polygons) a closed, clockwise
ring. The map constructs fresh graphics in the actual WGS 84 or Web Mercator
view reference; it rejects unrepresentable positions before projection rather
than clamping. The existing detailed adapter prepares them and combines the
complete prospective draft, including drawn shapes. The combined result is also
checked against the existing Package geometry display budget (conservatively
counting individual point features). Preview and Add repeat this validation.

The controller accepts one owner token only when Detailed geometry is editable
and native Sketch is settled. It disables native controls and click updates,
blocks competing draft mutations and ignores obsolete native events until the
editor closes. Preview uses its own GraphicsLayer and source-order text symbols;
coincident anchors share the ordinal list. Neither candidate shapes nor labels
enter Sketch's layer or accepted snapshots. Add appends fresh graphics through
the existing prepared snapshot/history path, records one change and clears only
the detailed redo stack. Failed preparation, combination or insertion does not
publish a draft change. Reset, lock and disposal retire the token and preview.
The map operators are loaded at readiness; parsing, preparation and publication
are synchronous. Explicit preview Fit is cancellable on invalidation via the
public MapView.goTo signal option. The accepted calculated envelope and existing
stored preview remain separate.

The confirmed preview reuses the selected-Package source, overlay and
renderer and displays only stored shapes, including ordered point labels.
A preview failure has its own read-only retry. Native persistence and
Workspace gaps require local acceptance.
