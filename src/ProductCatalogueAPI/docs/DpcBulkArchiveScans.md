# DPC bulk archive scans

DPC first performs the existing bounded all-product detection. If package,
replay or failed-attempt comparisons need other lower boundaries, it lazily
loads one reusable archive history from the oldest required boundary through
the same invocation cutoff. There are at most two archive detection passes per
connection per invocation, rather than one per distinct package timestamp.
Incoming binding resolution still performs its own bounded owner queries.

The reusable history stores archived versions and the existing scale,
DataCoverage and AOI matches. Product indexes allow each subsequent comparison
to inspect only that source's candidate feature identities. Net changes are
recomposed against the exact requested boundary. Reusing a net diff by filtering
its timestamps would lose intermediate changes and reversions and is not used.
Incoming owners at every required endpoint are retained, including versions
that exist only at an intermediate package boundary. Native rows, cursors,
tables and connections are disposed during loading. Geometry comparisons stay
on the product manager's ArcGIS execution lane. The reader is sequential and
invocation-scoped; it is disposed on completion, failure or cancellation.

## Incoming archive-owner identity

Incoming binding resolution consumes each matching spatial archive version in
one sequential cursor pass per class. It does not key or batch-fetch owners by
Row.GetObjectID(), a feature GUID, or an assumed archive-specific field. Multiple
versions and unavailable/repeated SDK ObjectIDs therefore remain independent.
This removes the duplicate-key -1 failure before exports and checkpoint updates.

Full owner rows are requested so geometry and scale can be consumed while the
recycling cursor is on that row. Geometry matching runs only for versions that
reference changed targets at required endpoints. This can transfer more data
than the former lightweight binding scan, but removes its subsequent batch
queries and its unsupported identity assumption. No native row or row callback
is retained after cursor advancement; reusable history receives managed matches.
Malformed relevant bindings, invalid geometry/scale and cancellation still fail
without advancing the scan checkpoint. Existing scan reuse remains enabled.
