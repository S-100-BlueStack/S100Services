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
future category-specific views. The current two tabs apply to all retained
categories. The existing Assignment map provides geography inspection.
