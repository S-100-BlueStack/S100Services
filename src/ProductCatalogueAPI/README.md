# ProductCatalogue API

## Production model

A Package coordinates a permanent set of nautical Product identities observed in S-128. Its name is the S-101 dataset name for an ENC or the S-102 dataset name for a surface. The ENC may include one S-57 peer linked through ProductMapping. An unlinked S-57 cannot establish a package. A Product keeps its own published edition and update. Each export reservation gets a distinct CandidateId, even when two attempts request the same version.

The API reads the S-128 Surface on a CoreHost STA lane at startup and refreshes the managed cache hourly. The age limit is 65 minutes. `Services/PackageManagement/MembershipService.cs` reconciles SQL membership on startup and periodic refresh. Conflicting changes to busy packages are deferred. An idle S-57 move preserves the same ProductId. Check catalogueConflict before diagnosing unexpected action restrictions.

`Models/PackageSnapshot.cs` computes status and availableActions from one observation. Registration, export, validation and transfer jobs take precedence over inactive progress. A rejected or failed member remains visible individually. An accepted member plus a ready peer can be ready for partial publication. Only unanimous acceptance in the same mode permits registration. A hold prevents new production and preserves outstanding observations.

## Where to make changes

- Controllers own HTTP binding, authorization, status codes and response headers. PackageController groups all operator package commands; DashboardController handles reporting across packages. JobUpload reads bounded multipart data in a deterministic order.
- Services/PackageManagement handles membership and commands. The package snapshot evaluates the same rules for AvailableActions and command admission. Services/Detection and Services/Export preserve pending observations, share ENC source snapshots and reserve candidates.
- Services/Scheduling owns claim verification, receipt replay, follow-up work and recovery. Services/Distribution separates handoff and decision evidence from authoritative registration. Services/Artifacts handles worker inputs and operator files.
- Data/Repositories owns System SQL. WorkflowDatabase opens one transaction per read or write. All participating repositories share it. Pass the transaction to nested service operations so that reservations, receipts and dependent jobs commit together.
- Catalogue owns the native reader and cache. Keep native calls and external validation outside SQL transactions. After external work, verify the lease and exact identities again before recording the result.

## Installation

Follow Data/Migrations/README.md for the System database. Use the same build of ProductCatalogue.Contracts for the API, Scheduler and any external producer. This is a breaking cutover. Configure Windows authentication and the access, manage, distribute and execute policies for their respective callers. Keep the read-only API identity separate from the Scheduler's S-128 publication identity. Start the API first and inspect the resulting membership before enabling Scheduler capabilities.

## Operator API

| Request | Scope |
| --- | --- |
| GET /packages or /packages/{packageName} | Current products, candidates, delivery evidence, hold, actions, profile |
| GET /packages/map?productSpecification=S-101 or S-102 | Compact package map projection with cached primary AOI and published member metadata |
| GET /products/{datasetName} | Individual product and current attempt |
| GET /products/{datasetName}/history or /artifacts under the same product | Candidate history with transfer decisions and events, or artifact metadata |
| GET /artifacts/{artifactId}/download | Exact stored file |
| GET /products/aois?productSpecification=S-101 or S-102 | Cached AOIs |
| GET /products/{datasetName}/aoi | Single boundary, using the mapped source for S-57 |
| PUT or DELETE /packages/{packageName}/hold | Hold or release the whole package |
| PUT /packages/{packageName}/discard | Retire unprotected work while retaining history and pending observations |
| POST /packages/{packageName}/export/dry-run | Development-only test production |
| POST /packages/{packageName}/validate | Enqueue validation for an eligible S-101 candidate |
| POST /packages/{packageName}/publish | Reserve transfers only for unaccepted eligible members |
| PUT /packages/{packageName}/acknowledge | Submit one verified live notice, or acknowledge current rejection with an empty body |
| POST /packages/{packageName}/catalogue | Enqueue catalogue registration for accepted candidates |
| GET /jobs or /jobs/{id} | Inspect attempts and delivery identities |
| GET /dashboard | Reporting and local-time filters |

The map projection reuses the current package status rules and one cached S-128 observation. It reads System snapshots in one repository round trip, without candidate history, file contents or native geometry scans. Membership that has not yet reconciled fails the read (503); a recorded catalogue conflict retains persisted members, with metadata only for exact cached members. Packages without a matching primary AOI are not mappable. The existing detail endpoint supplies targeted status reads.

Package commands use the package name and evaluate current eligibility inside the System database write transaction. No specification, internal key or version argument is required for ordinary commands. AvailableActions is a UI hint; it is recomputed when admitting each command. A synchronous change returns 204. A queued operation returns 202 and its job location. An unavailable action returns 409. Commands apply to the currently eligible package, even when the caller last read an older state. Export is not an operator command and is never advertised in AvailableActions. The detector admits production from source observations. The Development-only POST /packages/{packageName}/export/dry-run bypasses the observation requirement and creates real work. Use an isolated environment.

An operator supporting file uses POST /products/{datasetName}/artifacts/supporting-file with multipart field file and X-Content-SHA256. DELETE /products/{datasetName}/artifacts/{artifactId} removes only a supporting file of the current candidate. Only supporting files can be removed, before any handoff.

## Execution and recovery

Scheduler sends recurring detector requests, claims jobs and renews leases through HTTP. The API commits each checkpoint with its observations and eligible jobs. An ENC package requires exactly one S-101 and its mapped S-57. Incomplete mappings remain discoverable but cannot export or publish. Both members share every admitted source snapshot and its exact scan cutoff. Each eligible scan advances a separate inspected cursor; locked packages retain the cursor and reread the archive when eligible. Simulation preserves the admitted timestamp without advancing published versions and retains an unpublished replay boundary for Live mode. After an ENC compiler or validation failure, a newer relevant archive edit automatically replaces both candidates from a shared snapshot; an unchanged source does not initiate a new export. Each S-101 compile queues validation. S-57 skips technical validation. The external S-102 producer must prove validation as described in ../Scheduler/README.md.

A receipt confirms the worker result. A delivered exchange set still needs a decision. For live decisions supply deliveryId, edition, update, decision (Accepted or Rejected), a unique noticeReference and optional reason. Keep the source notice independently. Automatic mailbox ingestion is unavailable. After all delivery decisions are resolved, an empty acknowledgement closes both current ENC candidates and returns the package to Idle. Both delivery histories remain intact. No partial package is catalogued; only newer relevant source edits trigger the next paired production. Live distributor edition history constrains the next reservation independently of authoritative S-128 versions.

If transfer preparation or the receipt was lost, stop the worker and verify intake before PUT /jobs/{id}/transfers/{deliveryId}/reconcile. Supply workerStopped set to true, a verified received boolean and evidenceReference. Leave the transfer uncertain when evidence is unavailable. Only confirmed absence permits resend. Simulated delivery is Development-only, skips the provider and never advances S-128.

The last acceptance queues registration. Scheduler writes the authoritative store separately. The API checks the target versions and exact attachment evidence before completing SQL. After a lost receipt retry registration with the same candidates. Never resend accepted data to recover registration. The hosted lease recovery service runs independently of worker polling. Publication handoff has one preparation. Other transient failures use bounded retries.

## Shared development log

With the `Development` host environment, the API writes its bootstrap and runtime Serilog events to `%LOCALAPPDATA%\ProductCatalogue\Logs\Developer-YYYYMMDD.log`, alongside the Scheduler when both use the same Windows account. The shared file identifies the producing application and includes HTTP method, request path, response status and duration for API requests. It rolls daily or at 50 MiB and retains 14 files. Existing API file/central logging is preserved. The additional shared sink and request timing middleware are development-only; no configuration settings are required. The log contains internal diagnostic information and should not be shared publicly.
