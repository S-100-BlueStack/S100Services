# Package Creator

The live `packages/create` route offers manual Package creation in the same
shell as Main Map and Package Assignment. **General submission** is fixed.
Creation requires its exact catalogue ID, an absolute Source URI and valid
geometry in the active mode. Retry the category read if General submission
is missing or the catalogue is unavailable. The server owns category
eligibility, identifiers and automatic Workstream binding.

Title, Source name, Source type, Case / reference number and Description text
are optional. Choosing Danish, English or Other makes Description text
required. Other also requires a language code. Description text is encoded at
submission for existing HTML-capable readers. **Not prioritized** uses the
server default. **Highest priority** sends zero. **Custom severity** requires
a whole uint64 and sends it as an exact decimal integer token. Known structured
rejections appear next to their fields. Other messages appear in the create
status. The Source URI accepts the same absolute references as before.

**Detailed geometry** is the default and uses native Point, Polyline, Polygon,
Rectangle and Circle. **AOI only** uses Rectangle, Polygon and Circle for
explicit simplified coverage. Select individual graphics to edit or delete
them. Native Undo/Redo works within the active Sketch operation. Escape
cancels the operation. Both drafts stay in memory when switching. The
submission summary shows the active counts and flags geometry kept in the
inactive draft. Clear affects only the active draft. Fit shows the active
draft or confirmed geometry. Reset draft confirms before clearing the form
and both drafts and returning to Detailed geometry.

The [map adapter](../map/packageCreator/README.md) prepares XY WGS 84
groups. AOI only sends one multipart polygon. Detailed geometry sends points
in creation order, separate line paths and one surface group. The backend
computes an enclosing AOI, which can include gaps between details. Stored
geometry is authoritative after creation. The
[v1 contract](../../../docs/BACKEND_CONTRACTS.md#dc-creator-editor-02---manual-package-creation)
describes the write and readback.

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
