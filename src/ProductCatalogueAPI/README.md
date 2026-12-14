# ProductCatalogue API

ProductCatalogue owns the System database and reads S-128. The Scheduler prepares source snapshots, compiles, validates, transfers exchange sets and writes accepted metadata to S-128.

## Shared development log

With the `Development` host environment, the API writes its bootstrap and runtime Serilog events to `%LOCALAPPDATA%\ProductCatalogue\Logs\Developer-YYYYMMDD.log`, alongside the Scheduler when both use the same Windows account. The shared file identifies the producing application and includes HTTP method, request path, response status and duration for API requests. It rolls daily or at 50 MiB and retains 14 files. Existing API file/central logging is preserved. The additional shared sink and request timing middleware are development-only; no configuration settings are required. The log contains internal diagnostic information and should not be shared publicly.

## S-128 in-memory catalogue

Before listening for HTTP requests, the API loads the read-only S-128 surface into a single managed snapshot. It indexes exact dataset/specification identities, independent published editions and updates, S-101/S-57 ProductMapping bindings, AOI rectangles and S-101 footprints. No ArcGIS rows or geometry handles are retained. The API does not write S-128.

A hosted service refreshes the snapshot once an hour, retrying after 30 seconds if a scan fails. A successful complete scan atomically replaces the previous generation. A failed or cancelled scan leaves the last complete generation untouched. Normal lookups do not queue native calls or wait for an in-progress refresh. The maximum usable observation age is 65 minutes, measured from the start of the scan. After this age, new job claims return HTTP 503 rather than consuming attempts; catalogue-dependent operations fail closed instead of treating unavailable data as missing products. Existing lease renewal and failure reporting remain SQL-only.

The snapshot is bounded-age, not a transactional replica: independent external edits can remain invisible until the next successful refresh. Normal export admission, verification, input and artifact receipt checks use the cached mapping and versions alongside SQL-owned leases and revisions. Publication verifies a newly read S-128 observation before reserving one-time distributor deliveries, and again before each irreversible handoff. Completion of `ApplyAcceptedDataset` also forces a fresh read to confirm the exact versions written by Scheduler before finalizing SQL. Neither operation treats the cache as evidence that the S-128 write or distributor transfer succeeded. The existing AOI response geometry cache can retain its prior geometry list for up to two minutes; the shared snapshot removes its native read cost.

Startup and refresh logs include product and ENC pair counts and total refresh time. Detailed refresh stages, successful heartbeats and fast empty claim polls are logged at Debug; failures and slow requests remain visible. Job verification logs separately report SQL lease and cached catalogue check time. Export admission logs SQL preparation and total duration. Cache and refresh ownership are local to each API process; no additional SQL tables or services are required.

## Job flow

1. An operator requests an export, validation or publication. Scheduler requests recurring ENC scan work through `POST /jobs`.
2. Scheduler claims work with `PUT /jobs/claim` and verifies or renews its exact lease with `PUT /jobs/{id}/verify`.
3. Scheduler downloads immutable input through `POST /jobs/{id}/input` when needed. It submits the result using `PUT /jobs/{id}/receipt` or reports execution failure using `PUT /jobs/{id}/fail`.
4. The ENC and bathymetric detector receipts commit eligible ChangesDetected transitions, retained observations, export jobs and the checkpoint together. A successful S-101 compile queues validation. Final acceptance for the current ENC members queues application to S-128.

ENC source preparation uses the export job type. One preparation receipt freezes the shared YAML and creates the exact S-101 and optional S-57 compiler reservations. A compiler receives the fixed revision and published and candidate versions. A validation job pins the exchange-set artifact from that revision.

## Public workflow requests

| Operation | Request |
| --- | --- |
| Export ENC package | `POST /packages/{packageName}/exports`. The package name is the canonical S-101 source name. |
| Export S-102 | `POST /datasets/{datasetName}/exports?productSpecification=S-102`. Targets an independent bathymetric dataset. |
| Development test export | Use `POST /packages/{packageName}/exports/dry-run` or `POST /datasets/{datasetName}/exports/dry-run?productSpecification=S-102`. Creates real test candidates without requiring detector evidence. Holds, pending detected work and protected candidates still apply. |
| Validate | `POST /datasets/{datasetName}/validations?productSpecification=S-101`. Requires the current candidate in `Exported` with its exchange set. |
| Publish ENC package | `POST /packages/{packageName}/publications`. Each required member of the current build must be ready. |
| Publish S-102 | `POST /datasets/{datasetName}/publications?productSpecification=S-102`. Requires the current validated bathymetric candidate. |
| Distributor decision | `PUT /publication/{datasetName}/decision` with `deliveryId`, `productSpecification`, `edition`, `update`, `decision`, `noticeReference` and optional `reason`. |
| Uncertain transfer resolution | `PUT /publication/{datasetName}/transfer` with `jobId`, `deliveryId`, `received`, `workerStopped` and `evidenceReference`. The API reads the delivered revision from the delivery record. |
| Dataset hold or release | `PUT /products/{name}/hold` or `DELETE /products/{name}/hold`. Accepts `productSpecification` for exact track selection. |
| Pause or resume ENC delivery | `PUT /packages/{packageName}/pause` or `DELETE /packages/{packageName}/pause`. |
| Discard an ENC package | `PUT /packages/{packageName}/discard`. Include `rejectedDeliveryIds` to acknowledge exact distributor rejections and retire the package. |
| Discard a standalone candidate | `PUT /products/{name}/discard` with optional `productSpecification`. |
| Add a supporting file | `POST /datasets/{datasetName}/artifacts/supporting-file?productSpecification={productSpecification}` with the multipart file and its `X-Content-SHA256` digest. |

A package name stays stable across builds. The API resolves the current package or dataset candidate when admitting a command and pins its exact snapshot or revision for execution. Package actions accept an optional `packageId` as a stale-build precondition, and pause and resume additionally accept `expectedControlVersion`. The GUI supplies these preconditions for the build the operator reviewed. S-102 has its own dataset, revision and export workflow. The single-product AOI endpoint reads the stored Surface footprint for an S-101 or S-102 dataset, and an S-57 request uses its mapped S-101 footprint.

A valid ENC detector receipt preserves observations for held, paused and busy sources and resolves eligible S-101/S-57 members against S-128. The receipt changes eligible tracks, queues export and advances the watermark in one System database transaction. Bathymetric detection independently retains pending observations in `JobRunState` and admits its own producer jobs in the receipt. Normal export returns HTTP 409 when no eligible detected work exists. Dry-run tests should use an isolated System database.

`ChangesDetected` is a pending export state. Operators cannot place a new hold, discard a candidate, send, or run a second test export while that state protects the dataset. A manual hold is an independent operator control.

Catalogue, status, history, job inspection, and artifact listing, metadata and download require `productmanager:access`. Export requests, validation requests, job cancellation, package and dataset controls, and supporting-file mutations require `productmanager:manage`. Scheduler execution uses `productmanager:execute`. Distributor delivery, decisions and transfer reconciliation use `productmanager:distribute` and the configured Live operator key.

S-101 compilation records `Exported` and reserves validation in the same SQL transaction. Validation executes with the track in `Validating`. Delivery requires a ready candidate, and application to S-128 requires acceptance of the exact delivered revision. Decision and uncertain-transfer resolution requests retain exact identifiers and evidence.

`GET /products/{name}` now returns package-level status and a single `members` collection with each dataset's published and candidate edition/update, status and current validation artifact links. Consumers must migrate from the previous duplicated `s101`, `s57`, `package` and `exports` detail fields. The separate status and history routes are unchanged.

Use the returned `jobId` with `GET /jobs/{id}`. Job status reports `packageName` and `packageId` for ENC work, `datasetName` and `productSpecification` for dataset-targeted work, and the diagnostic `revisionId` for jobs bound to one candidate. Filter the queue with `packageName`, `datasetName`, `productSpecification` or `revisionId`. For an S-101 dataset view, `includePackageJobs=true` also includes its package-level jobs. The publication routes require the distribution role and the configured operator key. Artifact links use `GET /artifact/{id}/download`.

Use the [System database scripts](Data/Migrations/README.md) to create the fresh schema. Configure the API's System and read-only S-128 connections, and grant the Windows Scheduler account the execute policy. Bathymetric AOI and product reads are available from the API. Enable bathymetric detection in [Scheduler](../Scheduler/README.md#bathymetric-work) and configure its read-only sources. The S-102 producer runs separately. Live delivery decisions can be recorded through the publication API. Scheduler does not poll the delivery mailbox.
