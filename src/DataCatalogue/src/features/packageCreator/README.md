# Package Creator

The live `packages/create` route offers manual Package creation in the same
shell as Main Map and Package Assignment. Category, absolute Source URI and
valid geometry in the active creation mode are required. The form groups
Package details, Source, Description and Geometry. Optional inputs include Title, Source name, Source type and
Case / reference number. Use the latter for a WorkZone case number alongside
the required Source URI. The description can omit its language, use Danish
or English, or carry a user-entered code.
Description text is encoded at submission for existing HTML-capable readers.
The form leaves source timestamps, source-provided short IDs, charts,
display scale and coordinate entry to future slices.

**AOI** uses native Rectangle, Polygon and Circle. **Detailed geometry**
uses Point, Polyline and Polygon. Select individual graphics to edit or
delete them. Native Undo/Redo works within the active Sketch operation.
Escape cancels the operation. Both drafts stay in memory when switching.
The submission summary shows which geometry will be sent and how many
graphics are in the active mode. Clear affects only the active draft.
Fit shows the active draft or confirmed geometry. Reset draft confirms
before clearing the form and both drafts.

The [map adapter](../map/packageCreator/README.md) prepares XY WGS 84
groups. Manual AOI sends one multipart polygon. Detailed geometry sends
points in creation order, separate line paths and one surface group.
The backend computes an enclosing AOI, which can include gaps between
details. Stored geometry is authoritative after creation.

The [v1 contract](../../../docs/BACKEND_CONTRACTS.md#dc-creator-editor-02---manual-package-creation)
provides categories and the write. The Creator excludes only ENC, Landdata and
CoastAndRock, the exact archive-only IDs in API validation. The API decides
whether the selected category is active and has a valid prefix. WorkZone and
MarineAggregateExtraction can use explicit geometry. The server allocates
both identifiers and owns automatic Workstream binding. **Not prioritized**
omits Severity and uses the server default. **Highest priority** sends zero
and **Custom severity** sends the whole uint64 as an exact decimal integer token.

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
