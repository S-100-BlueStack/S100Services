# ProductCatalogue API

ProductCatalogue owns the System database and reads S-128. The Scheduler prepares source snapshots, compiles, validates, transfers exchange sets and writes accepted metadata to S-128.

## Job flow

1. An operator requests an export, validation or publication. Scheduler requests recurring ENC scan work through `POST /jobs`.
2. Scheduler claims work with `PUT /jobs/claim` and verifies or renews its exact lease with `PUT /jobs/{id}/verify`.
3. Scheduler downloads immutable input through `POST /jobs/{id}/input` when needed. It submits the result using `PUT /jobs/{id}/receipt` or reports execution failure using `PUT /jobs/{id}/fail`.
4. The API commits each receipt with its workflow changes. A successful S-101 compile queues validation. Final acceptance for the current ENC members queues application to S-128.

ENC source preparation uses the export job type. One preparation receipt freezes the shared YAML and creates the exact S-101 and optional S-57 compiler reservations. A compiler receives the fixed revision and published and candidate versions. A validation job pins the exchange-set artifact from that revision.

## Public workflow requests

| Operation | Request |
| --- | --- |
| Export | `POST /export/{datasetName}`. Optional `productSpecification` query, default S-101, and `Idempotency-Key` GUID header. A mapped S-57 request resolves to its S-101 source. |
| Validation | `PUT /validation/{datasetName}` with `productSpecification` and optional `revisionId`. |
| Publication | `PUT /publication/{datasetName}` with `packageId` from the source product's current package. |
| Distributor decision | `PUT /publication/{datasetName}/decision` with `deliveryId`, `productSpecification`, `edition`, `update`, `decision`, `noticeReference` and optional `reason`. |
| Uncertain transfer resolution | `PUT /publication/{datasetName}/transfer` with `jobId`, `deliveryId`, `revisionId`, `received`, `workerStopped` and `evidenceReference`. |
| Hold or release | `PUT /products/{name}/hold` or `DELETE /products/{name}/hold`. |
| Discard | `PUT /products/{name}/discard`. The optional body pins `packageId`. Supply `rejectedDeliveryIds` with the exact package ID when retiring a distributor rejection. |

Use the returned `jobId` with `GET /jobs/{id}` for asynchronous operations. The publication routes require the distribution role and the configured operator key. Artifact links use `GET /artifact/{id}/download`.

Use the [System database scripts](Data/Migrations/README.md) to create the fresh schema. Configure the API's System and read-only S-128 connections, and grant the Windows Scheduler account the execute policy. Bathymetric AOI and product reads remain available. Bathymetric detection and delivery-decision polling are reserved job types without automatic execution.
