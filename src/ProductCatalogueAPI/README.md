# ProductCatalogue API

## Production model

A Package coordinates a permanent set of nautical Product identities observed in S-128. Its name is the S-101 dataset name for an ENC or the S-102 dataset name for a surface. The ENC may include one S-57 peer linked through ProductMapping. An unlinked S-57 cannot establish a package. A Product keeps its own published edition and update. Each export reservation gets a distinct CandidateId, even when two attempts request the same version.

The API reads the S-128 Surface on a CoreHost STA lane at startup and refreshes the managed cache hourly. The age limit is 65 minutes. Catalogue/Membership.cs reconciles SQL membership on startup and periodic refresh. Conflicting changes to busy packages are deferred. An idle S-57 move preserves the same ProductId. Check catalogueConflict before diagnosing unexpected action restrictions.

Production/PackageRules.cs computes status and availableActions from one observation. Registration, export, validation and transfer jobs take precedence over inactive progress. A rejected or failed member remains visible individually. An accepted member plus a ready peer can be ready for partial publication. Only unanimous acceptance in the same mode permits registration. A hold prevents new production and preserves outstanding observations.

## Installation

Follow Data/Migrations/README.md for the System database. Use the same build of ProductCatalogue.Contracts for the API, Scheduler and any external producer. This is a breaking cutover. Configure Windows authentication and the access, manage, distribute and execute policies for their respective callers. Keep the read-only API identity separate from the Scheduler's S-128 publication identity. Start the API first and inspect the resulting membership before enabling Scheduler capabilities.

## Operator API

| Request | Scope |
| --- | --- |
| GET /packages or /packages/{packageName} | Current products, candidates, delivery evidence, hold, actions, profile and actionSnapshot |
| GET /products/{datasetName} | Individual product and current attempt |
| GET /products/{datasetName}/history or /artifacts under the same product | Candidate history with transfer decisions and events, or artifact metadata |
| GET /artifacts/{artifactId}/download | Exact stored file |
| GET /products/aois?productSpecification=S-101 or S-102 | Cached AOIs |
| GET /products/{datasetName}/aoi | Single boundary, using the mapped source for S-57 |
| PUT or DELETE /packages/{packageName}/hold | Hold or release the whole package |
| PUT /packages/{packageName}/discard | Retire unprotected work while retaining history and pending observations |
| POST /export/{packageName} | Reserve eligible production |
| POST /validation/{packageName} | Retry an interrupted S-101 validation against the existing exchange set |
| POST /publication/{packageName} | Reserve transfers only for unaccepted eligible members |
| PUT /publication/{packageName}/acknowledge | Submit one verified live notice, or acknowledge current rejection with an empty body |
| POST /catalogue/{packageName} | Recover accepted work after automatic registration has stopped |
| GET /jobs or /jobs/{id} | Inspect attempts and delivery identities |
| GET /dashboard | Reporting and local-time filters |

Read the package first. Send the reviewed actionSnapshot unchanged as X-Action-Snapshot for every package command. No specification, internal key or version argument is required for ordinary commands. A synchronous change returns 204. A queued operation returns 202 and its job location. After 409 fetch the package and review again. Never silently replace the precondition. The Development-only POST /export/{packageName}/dry-run bypasses normal detection eligibility and creates real work. Use an isolated environment.

An operator supporting file uses POST /products/{datasetName}/artifacts/supporting-file with multipart field file, X-Content-SHA256 and the package snapshot. DELETE /products/{datasetName}/artifacts/{artifactId} also requires the snapshot. Only supporting files can be removed, before any handoff.

## Execution and recovery

Scheduler sends recurring detector requests, claims jobs and renews leases through HTTP. The API commits each checkpoint with its observations and eligible jobs. Related ENC members initially share a source snapshot. Each S-101 compile queues validation. S-57 skips technical validation. The external S-102 producer must prove validation as described in ../Scheduler/README.md.

A receipt confirms the worker result. A delivered exchange set still needs a decision. For live decisions supply deliveryId, edition, update, decision (Accepted or Rejected), a unique noticeReference and optional reason. Keep the source notice independently. Automatic mailbox ingestion is unavailable. After acknowledging a rejection, repair the failed product. An accepted peer stays protected.

If transfer preparation or the receipt was lost, stop the worker and verify intake before PUT /jobs/{id}/transfers/{deliveryId}/reconcile. Supply workerStopped set to true, a verified received boolean and evidenceReference. Leave the transfer uncertain when evidence is unavailable. Only confirmed absence permits resend. Simulated delivery is Development-only, skips the provider and never advances S-128.

The last acceptance queues registration. Scheduler writes the authoritative store separately. The API checks the target versions and exact attachment evidence before completing SQL. After a lost receipt retry registration with the same candidates. Never resend accepted data to repair registration. The hosted lease recovery service runs independently of worker polling. Publication handoff has one preparation. Other transient failures use bounded retries.

## Shared development log

With the `Development` host environment, the API writes its bootstrap and runtime Serilog events to `%LOCALAPPDATA%\ProductCatalogue\Logs\Developer-YYYYMMDD.log`, alongside the Scheduler when both use the same Windows account. The shared file identifies the producing application and includes HTTP method, request path, response status and duration for API requests. It rolls daily or at 50 MiB and retains 14 files. Existing API file/central logging is preserved. The additional shared sink and request timing middleware are development-only; no configuration settings are required. The log contains internal diagnostic information and should not be shared publicly.
