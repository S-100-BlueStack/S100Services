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
saved Workstream/Workspace information. History is an explicit tab read of
recorded Package events, using the existing continuation and optional profile
loader. Leaving the tab or workflow, selecting another Package, or disposing
the page retires its work. A mutation attempt flags open History for refresh
because authoritative events may have changed, including partial success.

The tab strip accepts visibility predicates over the committed Package for
future category-specific views. Details and History apply to all retained live
categories. Original appears between them when the authoritative metadata and
Severity comparison lists changed fields. When Original becomes unavailable,
focus remains on a visible control and Details becomes the active tab if
Original had been selected. The Assignment map provides geography inspection.

Both live History surfaces use the shared Package History validation, loader
and renderer. Metadata and Severity changes display recorded before/after
values. A relationship appears when both compatible events with the same edit
operation ID are present in the loaded pages. Paging and optional profile
enrichment keep their existing request owners.

## Package metadata editor

The pencil at the right of the Package Short ID opens Edit package. It stays
focusable in read-only states so its tooltip can explain eligibility. An
eligible editor reads fresh edit context and uses the fields returned by the
server. The dialog also shows available Package descriptions, chart details
and protected source metadata as read-only context. The source file label
uses the projected file name and the dialog omits source paths and links.

Original shows the raw original and current metadata and Severity, creation
time and recorded original source reference. The header's Modified label
explains on hover or focus that metadata or Severity differs from the
original Package. The header distinguishes an unavailable comparison from
verified unchanged values.

The binding draft, selection and map context remain in place after an editor
save. Search continues to display the server's actual count and page; an
edited Package can remain selected after leaving the displayed page. If
metadata protection is active, a successful selection can advance it after
the detail and bindings are accepted together. If a later list verification
fails, the row retains that accepted metadata. If a later list verification
accepts newer metadata while selection is waiting for bindings, selection
uses those values even if verification has retired the guard.

A revision conflict preserves the draft for explicit reapplication and a
separate Save. An interrupted write calls for read-only review because the
resulting state cannot establish who saved the change.

Use isolated data pending acceptance of both History consumers and
coordinated deployment. Source references are displayed as recorded text.
