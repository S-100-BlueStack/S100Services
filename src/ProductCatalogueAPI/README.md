# ProductCatalogue API

ProductCatalogue owns the System database and reads S-128. The Scheduler prepares source snapshots, compiles, validates, transfers exchange sets and writes accepted metadata to S-128.

## Catalogue an accepted dataset

Acceptance queues `CatalogueDataset` (job type 6) in the same SQL transaction. The Scheduler writes S-128 and the API verifies the result before finalizing SQL.
Managers can also use `POST /catalogue/{datasetName}?productSpecification=S-101` for the whole ENC package, including its mapped S-57 member. This requires access permission as well. Use `S-102` for a standalone surface. Both requests have an empty body. The API resolves the current build when called and rechecks it under SQL locks. A request cannot select a historical package. A popup left open across builds targets the current eligible build.

Each member must be `AcceptedForDistribution` with an accepted delivery for its exact current revision. The Scheduler requests another check after downloading input and before writing S-128. A changed revision or missing acceptance prevents verification.

The API returns 202 and the new or existing job location. A replay after successful finalization returns 204 when SQL still shows the same accepted revisions as current and published. This acknowledges the verified completion and does not check for subsequent external S-128 edits. Conflicting work or stale candidates return 409. Only an explicit operator request can restart exhausted work. Clients should offer the action only when `availableActions` includes `CatalogueDataset`.

Deploy the API, Scheduler and GUI together. The former registration retry routes and job name are retired.

## Shared development log

With the `Development` host environment, the API writes its bootstrap and runtime Serilog events to `%LOCALAPPDATA%\ProductCatalogue\Logs\Developer-YYYYMMDD.log`, alongside the Scheduler when both use the same Windows account. The shared file identifies the producing application and includes HTTP method, request path, response status and duration for API requests. It rolls daily or at 50 MiB and retains 14 files. Existing API file/central logging is preserved. The additional shared sink and request timing middleware are development-only; no configuration settings are required. The log contains internal diagnostic information and should not be shared publicly.

## S-128 in-memory catalogue

Before listening for HTTP requests, the API loads the read-only S-128 surface into a single managed snapshot. It indexes exact dataset/specification identities, independent published editions and updates, S-101/S-57 ProductMapping bindings, AOI rectangles and S-101 footprints. No ArcGIS rows or geometry handles are retained. The API does not write S-128.

A hosted service refreshes the snapshot once an hour, retrying after 30 seconds if a scan fails. A successful complete scan atomically replaces the previous generation. A failed or cancelled scan leaves the last complete generation untouched. Normal lookups do not queue native calls or wait for an in-progress refresh. The maximum usable observation age is 65 minutes, measured from the start of the scan. After this age, new job claims return HTTP 503 rather than consuming attempts; catalogue-dependent operations fail closed instead of treating unavailable data as missing products. Existing lease renewal and failure reporting remain SQL-only.

The snapshot is bounded-age, not a transactional replica: independent external edits can remain invisible until the next successful refresh. Normal export admission, verification, input and artifact receipt checks use the cached mapping and versions alongside SQL-owned leases and revisions. Publication verifies a newly read S-128 observation before reserving one-time distributor deliveries, and again before each irreversible handoff. Completion of `CatalogueDataset` also forces a fresh read to confirm the exact versions written by Scheduler before finalizing SQL. Neither operation treats the cache as evidence that the S-128 write or distributor transfer succeeded. The existing AOI response geometry cache can retain its prior geometry list for up to two minutes; the shared snapshot removes its native read cost.

Startup and refresh logs include product and ENC pair counts and total refresh time. Detailed refresh stages, successful heartbeats and fast empty claim polls are logged at Debug; failures and slow requests remain visible. Job verification logs separately report SQL lease and cached catalogue check time. Export admission logs SQL preparation and total duration. Cache and refresh ownership are local to each API process; no additional SQL tables or services are required.

## Job flow

1. An operator requests an export or publication. Validation is automatic after S-101 compilation, with a guarded manual admission after exhausted infrastructure failures. Scheduler requests recurring ENC scan work through `POST /jobs`.
2. Scheduler claims work with `PUT /jobs/claim` and verifies or renews its exact lease with `PUT /jobs/{id}/verify`.
3. Scheduler downloads immutable input through `POST /jobs/{id}/input` when needed. It submits the result using `PUT /jobs/{id}/receipt` or reports execution failure using `PUT /jobs/{id}/fail`.
4. The ENC and bathymetric detector receipts commit eligible ChangesDetected transitions, retained observations, export jobs and the checkpoint together. A successful S-101 compile queues validation; S-57 skips validation. Final acceptance for the current ENC members queues application to S-128.

ENC source preparation uses the export job type. One preparation receipt freezes the shared YAML and creates the exact S-101 and optional S-57 compiler reservations. A compiler receives the fixed revision and published and candidate versions. A validation job pins the exchange-set artifact from that revision.

## Public workflow requests

| Operation | Request |
| --- | --- |
| Export | `POST /datasets/{datasetName}/exports?productSpecification=S-101` (canonical ENC package name) or `S-102` (standalone dataset). |
| Development test export | Use `POST /datasets/{datasetName}/exports/dry-run?productSpecification=S-101` or `S-102`. Creates real test candidates without requiring detector evidence. Holds, pending detected work and protected candidates still apply. |
| Validate | Automatic after S-101 compilation; S-57 skips validation. `POST /datasets/{datasetName}/validations?productSpecification=S-101` is available only after exhausted transient validation failures. |
| Publish | `POST /datasets/{datasetName}/publications?productSpecification=S-101` or `S-102`. Requires eligible ready members or a ready standalone candidate; accepted members are not retransmitted. |
| Distributor decision | `PUT /datasets/{datasetName}/publications/acknowledge?productSpecification=S-101` with `deliveryId`, `edition`, `update`, `decision`, `noticeReference` and optional `reason`. |
| Uncertain transfer resolution | `PUT /jobs/{jobId}/transfers/{deliveryId}/reconcile?datasetName=...&productSpecification=S-101` with `received`, `workerStopped` and `evidenceReference`. The API reads the delivered revision from the delivery record. |
| Hold or release | `PUT /products/{name}/hold` or `DELETE /products/{name}/hold`, with `productSpecification=S-101` for the whole ENC package or `S-102` for a standalone dataset. Individual S-57 holds are rejected. |
| Discard | `PUT /products/{name}/discard?productSpecification=S-101` for the whole ENC package or `S-102` for a standalone candidate. For rejection acknowledgement, supply only the exact `rejectedDeliveryIds`. |
| Artifact history | `GET /artifact/{name}/history` with optional `productSpecification`. |
| Add a supporting file | `POST /datasets/{datasetName}/artifacts/supporting-file?productSpecification={productSpecification}` with the multipart file and its `X-Content-SHA256` digest. |

A package name stays stable across builds. The API resolves the current package or dataset candidate when admitting a command and pins its exact snapshot or revision for execution. Hold, release, discard and validation resolve the active build by name and do not accept a package ID or control version. The database mutation still checks the exact server-resolved snapshot and its state. A name-based command targets the current build at request time, not an earlier UI observation. Rejection acknowledgement retains exact delivery IDs. Publication retains its separate optional stale-build precondition. S-102 has its own dataset, revision and export workflow. The single-product AOI endpoint reads the stored Surface footprint for an S-101 or S-102 dataset, and an S-57 request uses its mapped S-101 footprint.

A valid ENC detector receipt preserves observations for held, paused and busy sources and resolves eligible S-101/S-57 members against S-128. The receipt changes eligible tracks, queues export and advances the watermark in one System database transaction. Bathymetric detection independently retains pending observations in `JobRunState` and admits its own producer jobs in the receipt. Normal export returns HTTP 409 when no eligible detected work exists. Dry-run tests should use an isolated System database.

`ChangesDetected` is a pending export state. Operators cannot place a new hold, discard a candidate, send, or run a second test export while that state protects the dataset. An ENC hold is a package-level Pause/Resume control, never a member candidate action. S-102 retains its independent Hold/Release control. Existing historical ENC member hold records are still respected by the processing safeguards until explicitly resolved by an administrator.

Catalogue, status, history, job inspection, and artifact listing, metadata and download require `productmanager:access`. Export requests, job cancellation, package and dataset controls, and supporting-file mutations require `productmanager:manage`. Scheduler execution uses `productmanager:execute`. Distributor delivery, decisions and transfer reconciliation use `productmanager:distribute`.

S-101 compilation records `Exported` and reserves validation in the same SQL transaction. S-57 skips validation and becomes ready for distribution. S-101 validation executes with the track in `Validating`. Delivery requires a ready candidate, and application to S-128 requires acceptance of the exact delivered revision. Decision and uncertain-transfer resolution requests retain exact identifiers and evidence.

`GET /products/{name}` now returns package-level status and a single `members` collection with each dataset's published and candidate edition/update, status and current validation artifact links. Consumers must migrate from the previous duplicated `s101`, `s57`, `package` and `exports` detail fields. The separate product status and state history routes are unchanged. Artifact history is served by ArtifactController.

Use the returned `jobId` with `GET /jobs/{id}`. Job status reports `packageName` and `packageId` for ENC work, `datasetName` and `productSpecification` for dataset-targeted work, and the diagnostic `revisionId` for jobs bound to one candidate. Filter the queue with `packageName`, `datasetName`, `productSpecification` or `revisionId`. For an S-101 dataset view, `includePackageJobs=true` also includes its package-level jobs. The publication routes require the distribution role. Artifact links use `GET /artifact/{id}/download`.

Use the [System database scripts](Data/Migrations/README.md) to create the fresh schema. Configure the API's System and read-only S-128 connections, and grant the Windows Scheduler account the execute policy. Bathymetric AOI and product reads are available from the API. Enable bathymetric detection in [Scheduler](../Scheduler/README.md#bathymetric-work) and configure its read-only sources. The S-102 producer runs separately. Live delivery decisions can be recorded through the publication API. Scheduler does not poll the delivery mailbox.


### Distribution recovery and deployment boundaries (Batch 4)

The `productmanager:distribute` policy uses the authenticated Windows primary SID allowlist; the Scheduler keeps its separate `productmanager:execute` policy. No additional operator secret is accepted. `POST /datasets/{datasetName}/publications?productSpecification=S-101` is unchanged. For exact S-57, S-101 or S-102 live evidence use the acknowledgement route above, substituting the delivered specification. This is distinct from operator rejection acknowledgement in package/dataset controls. The authenticated operator must independently verify provider provenance and the exact delivered edition/update and delivery ID. Successful FTPS transport is not acceptance. Automatic mailbox/provider ingestion is not implemented: obtain the provider's authenticated access, sender/signature validation, message schema, stable event identifier, exact delivery correlation, and durable cursor/replay rules before implementing an adapter. Never accept arbitrary emails as evidence. The reserved PollDeliveryDecisionEmails ID remains unavailable for claims.

Reconciliation is a privileged operator action after the original worker has stopped and the provider has confirmed receipt or absence. It uses persisted job mode, not the current transport settings. Repeated identical outcomes do not mutate a newer candidate. Missing or unrecognized historical delivery mode is not assumed to be live: verify and correct that data through an authorized maintenance procedure before attempting recovery. Confirmed absence permits a new authorized publication; uncertain transfers remain protected. Simulated transfers can only be reset as absent. Keep the original API/System database available for delayed live decisions even when distribution is disabled or the profile changes.

Simulation is Development-only. Set `SendToIcEnc:Mode` (ENC) or `BathymetricSurfaceDelivery:Mode` (S-102) to `Simulation` in the API and Scheduler. Use the existing System database and read-only catalogue connection. No separate simulation connection is required. The Scheduler never contacts the distributor or writes to S-128 for a simulated delivery. Catalogue completion still requires the exact accepted revisions and a valid lease, and uses the persisted delivery mode, not the current configuration. SQL records successful simulated jobs and acceptance, retires the candidates and returns to Idle without advancing the authoritative published edition/update or recording a real Published event. Source replay is preserved so later live export cannot miss unpublished changes. Detection may rediscover those changes; pause recurring detection during a one-off demo if needed. Use a disposable development System database if simulated operational history must not affect real operations. Live accepted work still requires the normal writer connection and independent authoritative read-back.
