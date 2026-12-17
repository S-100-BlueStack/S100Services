# Production readiness after Batch 6

Implemented / verification pending means code and/or regression coverage exists, not that tests have passed. Batch 6 uses a new empty System database; never reset authoritative S-128 or source databases. The API and Scheduler must be deployed together because the ENC detection contract changed.

| ID | Status | Batch 6 evidence and remaining work |
| --- | --- | --- |
| PC-001 | Implemented, verification pending | Mixed or unanimous rejection closes the entire ENC pair only after outstanding transfers resolve; historical acceptance is protected. SQL regressions cover mixed decisions and uncertain transfers. Verify real distributor reconciliation. |
| PC-002 | Partial | External S-102 producer integration and positive/negative receipts remain to be verified. |
| PC-003 | Pending | Read back issue date, navigation flag, edition and attachment digest from an actual isolated S-102 registration. |
| PC-004 | Implemented, verification pending | Exact candidate evidence and bounded/manual recovery retained; added accepted-ENC exhausted-registration regression. Verify lost native commit response, including consecutive package editions, against isolated S-128. |
| PC-005 | Partial | Explicit authorized delivery notices retained. Automatic distributor ingestion and corrective task creation explicitly out of scope. |
| PC-006 | Regression added, verification pending | SQL test expires registration leases across all attempts. Verify independent lease expiry on two API hosts, cancellation, and failover. |
| PC-007 | Implemented, verification pending | Persist admitted ENC cutoff and eligible scan cursor; skip locked packages, replay skipped edits, replace both candidates only for newer relevant changes, preserve simulated Live replay. SQL regressions cover these paths and API restart. |
| PC-008 | Regression added, verification pending | Incomplete ENC mappings are visible but unproducible; stale mappings do not consume unrelated windows. SQL regressions cover membership moves, blocked remaps and authoritative versions. Verify concurrent native catalogue refreshes. |
| PC-009 | Regression added, verification pending | Compiler and validation failure tests, bounded registration retries, and manual recovery tests. Verify actual compiler, validator and publication writer behavior. |
| PC-010 | Open, frontend | Verify integrated Windows authentication and access-denied behavior with the updated consumers. |
| PC-011 | Regression added, verification pending | Shared SQL workflow lock, active-job and current-identity fences, concurrent export and duplicate receipt tests. Exercise simultaneous HTTP commands and profile changes. |
| PC-012 | Implemented, verification pending | Simulation preserves admitted cutoff and does not advance published versions; Live mode replays unpublished archive history. SQL regression includes restart. Verify external side-effect isolation on Windows. |
| PC-013 | Partial | Delivery mode remains pinned per handoff and registration. Verify independent profiles and configuration changes during handoff/recovery. |
| PC-014 | Partial | Trusted S-102 verifier must bind exchange set and report to the reservation; missing verifier blocks positive admission. |
| PC-015 | Open, frontend | Consume package status, catalogue conflict, hold and AvailableActions; handle PackageRejected historical outcome. GUI deliberately untouched. |
| PC-016 | Open, bathymetric detection owner | Assess historical identity and footprint comparisons. Bathymetric change detection implementation and dedicated tests untouched. |
| PC-017 | Open | Measure memory and lock times for concurrent large uploads, receipts, and registration bundles. |
| PC-018 | Open, frontend | Present worker completion, provider receipt, acceptance and registration as separate facts. |
| PC-019 | Deferred | Scheduler uses authenticated HTTP; plan versioned contracts for separate repositories. |
| PC-020 | Blocked by test environment | Portable API/Scheduler tests, SQL integration tests and solution build were attempted but did not start: dotnet CLI unavailable. No authorized SQL test connection or Windows/ArcGIS runtime was available. No C# test result claimed. |
| PC-021 | Implemented, verification pending | Removed selective member rebuild/repair flags, obsolete tests and unused rowversion; simplified ENC scan observations and paired registration. Verify clean solution build and deployment. |
| PC-022 | Pending | Verify S-102 holds against fresh catalogue observations, including edition zero, nonzero update, unavailable catalogue and release. |
| PC-023 | Regression covered, verification pending | Existing lost-handoff test and new mixed rejected/uncertain ENC transfer test require independent reconciliation before closure or another handoff. |
| PC-024 | Build check pending | Detached ValidationEmailReplay executable previously removed. Confirm deployment does not invoke it. |
| PC-025 | Regression covered, HTTP check pending | Explicit named delivery decision and exact edition/update remain required. Verify malformed requests fail binding over HTTP. |

The retained PackageId spans many attempts. ENC native evidence identifies the exact S-101 and S-57 candidates and source, index and signature digests. Source snapshots are current-source reads; the admitted timestamp is the DPC observation cutoff, not a guarantee of an archive-as-of compiler read. Edits after that cutoff remain eligible for a later scan even if they were incidentally present in the earlier current-source snapshot.
