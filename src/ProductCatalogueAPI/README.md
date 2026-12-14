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
4. The ENC detector first marks eligible sources through the product endpoint. Its leased receipt then commits the archive evidence, export reservations and checkpoint together. Bathymetric receipts continue to handle their own detected state transitions. A successful S-101 compile queues validation. Final acceptance for the current ENC members queues application to S-128.

ENC source preparation uses the export job type. One preparation receipt freezes the shared YAML and creates the exact S-101 and optional S-57 compiler reservations. A compiler receives the fixed revision and published and candidate versions. A validation job pins the exchange-set artifact from that revision.

## Public workflow requests

| Operation | Request |
| --- | --- |
| Mark detected changes | `PUT /products/changes-detected?productSpecification=S-101` with a JSON array of S-101 dataset names. `S-57` selects names of mapped ENC members and `S-102` selects bathymetric names. Requires the access and execute policies. Eligible Idle, Error and ReadyForDistribution tracks move to ChangesDetected. Returns HTTP 204. |
| Export | `POST /export/{datasetName}`. Requires a recorded detector observation and `ChangesDetected` on each member to be exported. A mapped S-57 request resolves to its S-101 source. |
| Development test export | `POST /export/{datasetName}/dry-run`. Requires the manage policy and Development hosting. Creates real test candidates and artifacts without requiring detected edits. Holds, pending detected work, active jobs and protected deliveries still apply. |
| Validation | `PUT /validation/{datasetName}`. Requires the current S-101 revision in `Exported` state with its stored exchange set. The mapped S-57 name may select the same S-101 candidate. |
| Publication | `PUT /publication/{datasetName}`. No body; selects the unique current package and requires every member to be ready for distribution. |
| Distributor decision | `PUT /publication/{datasetName}/decision` with `deliveryId`, `productSpecification`, `edition`, `update`, `decision`, `noticeReference` and optional `reason`. |
| Uncertain transfer resolution | `PUT /publication/{datasetName}/transfer` with `jobId`, `deliveryId`, `revisionId`, `received`, `workerStopped` and `evidenceReference`. |
| Hold or release | `PUT /products/{name}/hold` or `DELETE /products/{name}/hold`. |
| Discard | `PUT /products/{name}/discard`. The optional body pins `packageId`. Supply `rejectedDeliveryIds` with the exact package ID when retiring a distributor rejection. |

For ENC, the state endpoint resolves each selected catalogue identity to the S-101 source and its mapped S-57 member. It marks eligible tracks together, creating their SQL tracking rows when needed and retaining prior candidates until snapshot verification. The detector skips known held, paused and in-transit sources in the state request, and the API rechecks current state before admitting an export. Their observations remain available for replay. Bathymetric detection records pending observations per dataset in `JobRunState` so held datasets do not block the scan watermark. The normal export endpoint returns HTTP 409 when no eligible detected work exists. Dry-run tests should use an isolated System database.

The single-product AOI endpoint reads the stored Surface footprint for an S-101 or S-102 dataset. An S-57 request uses its mapped S-101 footprint. The collection AOI endpoint still returns map extents.

`ChangesDetected` is a pending export state. Operators cannot place a new hold, discard a candidate, send, or run a second test export while pending work protects the dataset. The Scheduler can still reserve and run the detected export. A manual hold is an independent operator control.

Existing mixed-product reads and requests accept an optional `productSpecification` query parameter. This covers the product index, AOI, workspace freshness, dashboard, product detail, status and history, hold and discard, export and dry-run, publication, and the artifact and job lists. Use the hyphenated names shown in Swagger, for example `?productSpecification=S-101`. Older compact spellings are still accepted on input. ENC package views and actions still resolve the selected member to its pair. The distributor decision and transfer resolution requests use the body field `productSpecification`. The batch state operation requires the query parameter.

S-101 compilation records `Exported` and reserves validation in the same SQL transaction. Validation executes with the track in `Validating`. Delivery requires a ready candidate, and application to S-128 requires acceptance of the exact delivered revision. Decision and uncertain-transfer resolution requests retain exact identifiers and evidence.

`GET /products/{name}` now returns package-level status and a single `members` collection with each dataset's published and candidate edition/update, status and current validation artifact links. Consumers must migrate from the previous duplicated `s101`, `s57`, `package` and `exports` detail fields. The separate status and history routes are unchanged.

Use the returned `jobId` with `GET /jobs/{id}` for asynchronous operations. The publication routes require the distribution role and the configured operator key. Artifact links use `GET /artifact/{id}/download`.

Use the [System database scripts](Data/Migrations/README.md) to create the fresh schema. Configure the API's System and read-only S-128 connections, and grant the Windows Scheduler account the execute and access policies for ENC detection. Bathymetric AOI and product reads are available from the API. Enable bathymetric detection in [Scheduler](../Scheduler/README.md#bathymetric-work) and configure its read-only sources. The S-102 producer runs separately. Live delivery decisions can be recorded through the publication API. Scheduler does not poll the delivery mailbox.
