# Creator map

A separate MapView uses shared basemap settings, the default view constraints
and a Creator-specific position slot. The sketch owner attaches one public
`arcgis-sketch` component to an editable GraphicsLayer. The toolbar sits
inside the map above attribution. Detailed geometry starts with Point,
Polyline, Polygon, Rectangle and Circle. Rectangle and Circle produce
polygon surfaces. AOI only offers Rectangle, Polygon and Circle.
Select graphics to edit or delete them. Native Undo/Redo is available during
the current operation. Escape cancels the operation.

The sketch controller keeps independent accepted snapshots for both modes.
Only the active draft's graphics are attached to the editable layer. The
controller restores the accepted snapshot after cancellation or invalid
geometry. Submission and mode switch are blocked during active or unsettled
operations. Pending, unknown and confirmed creation lock Sketch and its
map-click update path. Clear removes the active draft. Fit uses all accepted
graphics in the active draft, with a usable scale for a single point.
Reset cancels an active edit, clears both drafts and restores Detailed
geometry. A create operation remains tied to its own graphic when the same
tool is used again. The single-click Point path retains its accepted behavior.

Both modes validate XY in WGS 84 or Web Mercator and reject world copies,
continuous date-line spans and invalid geometry. True curves are densified
with 2-degree angular subdivision and a deviation setting in source units.
Polylines and polygons use shape-preserving projection to WGS 84 with target
deviation 0.0000001°. The adapter revalidates output and adds no rounding.
Polygon grouping uses planar union in the view reference to dissolve overlap
while preserving disjoint parts and unfilled holes.

AOI only sends the combined polygon as the manual stored coverage geometry.
Detailed geometry mode iterates accepted point members in creation order,
preserves duplicate coordinates and copies line paths separately. The surface
group is one polygon. Union can dissolve boundaries between drawn objects
in that group. Independent draft graphics stay editable before submission. The input
rectangle encloses the converted groups and expands only collapsed axes.
The backend computes the saved AOI from projected detail extents. That AOI
can cover spaces between the details.

The confirmed preview reuses the selected-Package source, overlay and
renderer and displays only stored shapes, including ordered point labels.
A preview failure has its own read-only retry. Native persistence and
Workspace gaps require local acceptance.
