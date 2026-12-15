# ProductCatalogue Scheduler

The Scheduler hosts Windows Service execution slots. It submits a periodic ENC source scan tick when enabled and polls the API for work. Windows authentication must grant its service account the API's `productmanager:execute` policy. Each slot claims a job, verifies the lease, runs the implementation and submits a receipt. A renewal uses the same verify endpoint. The worker logs claim, verification, execution, heartbeat, receipt submission and final attempt status. Executors return prepared results; the worker submits the result or a bounded fallback failure receipt during finalization. A process kill or unavailable API cannot guarantee a receipt: the API recovers the expired lease on a later claim. If a native operation does not stop after cancellation, the worker exits without releasing a potentially active writer lease early.

## Source layout

`Jobs/` contains named job implementations. Keep data readers, change detectors, transport clients and other execution dependencies under `Execution/`, not `Jobs/`.

| Contract job | Scheduler implementation |
| --- | --- |
| `DetectENCChanges` | `DetectENCChangesJob` |
| `DetectBathymetricSurfaceChanges` | `DetectBathymetricSurfaceChangesJob` |
| `ExportDataset` | `ExportJob` (source snapshot or member compilation, selected by the verified plan) |
| `ValidateDataset` | `ValidationJob` |
| `PublishDataset`, `PublishBathymetricSurface` | `PublicationJob` (shared transfer protocol, independent profiles) |
| `CatalogueDataset` | `CatalogueDatasetJob` |

`Execution/ENC/` owns the shared `EncSourceReader`, `EncSnapshotBuilder` and lease-scoped `EncMemberWorkspace`. Both ENC detection and snapshot preparation use the same initialized source catalogue. Bathymetric scan support lives in `Execution/Bathymetry/`; distributor FTPS transport lives in `Execution/Publication/`. `ExportBathymetricSurface` remains external and `PollDeliveryDecisionEmails` is not dispatched by this Scheduler.

An ENC scan reports canonical S-101 source names and archive evidence in its normal leased receipt. The API resolves the mapped members, marks eligible tracks, queues the shared snapshot export and advances the checkpoint in one transaction. Held, paused and busy sources retain replay observations. Executors use the leased plans and the shared jobs protocol. Operator-facing package and revision routes are independent of the Scheduler.

## Startup readiness

Before polling any job or enqueueing a recurring detection tick, the Scheduler checks the local prerequisites of every enabled capability, resolves the executors, and waits for CoreHost, the source reader and the publication writer when enabled. The `Scheduler ready` message marks the point at which claims can begin. A missing `Connections:S128PublicationConnection` or `Connections:S128Connection`, unavailable compiler/pipeline input, missing SevenCs credential settings or invalid enabled distributor configuration stops startup before any job is claimed. Live publication requires both intake directories, a disjoint staging directory and transport credentials; simulation does not require FTPS configuration. `Scheduler:NativeStartupTimeoutSeconds` bounds the combined native initialization, retaining the existing termination grace period for uncancellable operations. Disabled capabilities are not initialized. These are local readiness checks, not a provider connectivity test or a write-permission probe: the API, SevenCs, live FTPS and actual S-128 writes retain their execution-time checks.

## Local job workspaces

ENC compiler and validation attempts use `%TEMP%\ProductCatalogueScheduler\<lease-id-without-hyphens>`, relative to the account running Scheduler. The absolute path is logged when the workspace is created. For S-101 exports, `source.yaml` contains the downloaded UTF-16 snapshot and `<dataset>\<edition>\temp_<dataset>.yaml` is the actual UTF-8 compiler input. The generated `S100_ROOT` directory and compiler index remain there until successful receipt confirmation. For S-57 exports, `<source-dataset>.yaml` is the original S-101 mapper input. `mapper-output/<target-dataset>.yaml` preserves the raw S-57 mapper output. `<target-dataset>/S57/<edition>/000/<target-dataset>.yaml` is the compiler input with the independently reserved S-57 base edition assigned. Only the complete base-edition workflow is supported by the mapper integration; the API verifies artifact integrity and leaves dataset-content validation to the execution tools. S-101 and S-57 validation attempts download `exchange-set.zip` into their own lease directory and restore only the exact reserved base cell. The API continues to store the shared YAML and completed exchange-set artifacts in SQL Server.

The worker deletes a workspace only when the API confirms `Succeeded` and validation, if performed, has no critical findings. Failed, cancelled and unconfirmed attempts are retained, including across worker crashes, without a new configuration option. These files are local diagnostic data, not authoritative artifacts; inspect them only with appropriate access, and remove old failed attempt directories manually when no worker is using them. Windows temporary-file cleanup may also remove them. Compiler stdout and stderr are drained but logged only on export failure; the exit code and duration remain visible on success. Build warnings can be hidden for a local launch with a separate `dotnet build .\src\Scheduler\Scheduler.csproj --nologo -clp:ErrorsOnly` followed by `dotnet run --no-build --no-launch-profile --project .\src\Scheduler\Scheduler.csproj`; ordinary builds still show warnings.

## Shared development log

When the API and Scheduler run with the `Development` host environment under the same Windows account, they both append to `%LOCALAPPDATA%\ProductCatalogue\Logs\Developer-YYYYMMDD.log`. Each entry identifies `[API]` or `[Scheduler]`. The file rolls daily or at 50 MiB, retaining 14 files. The absolute rolling path is logged at startup. Existing console and production logging are unchanged. Keep this local diagnostic log private; it includes operational identifiers, local paths and compiler diagnostics. The two processes must use the same user profile to share the file.

## Configuration files

Scheduler loads `appsettings.json` beside its executable and merges `appsettings.{Environment}.json` over it. The project copies these files to the build and publish directories. The base file leaves execution disabled until an environment enables it.

The development file targets `https://localhost:7271/` and enables manual ENC export and validation. Start the API first, then run Scheduler from the repository root in PowerShell.

```powershell
$env:DOTNET_ENVIRONMENT = 'Development'
dotnet run --project .\src\Scheduler\Scheduler.csproj
```

In Visual Studio, set `DOTNET_ENVIRONMENT` to `Development` in the Scheduler debug profile. For a service deployment, edit the base file beside the deployed executable or select a named environment with `DOTNET_ENVIRONMENT` and place its environment-specific file beside the executable. Restart the process after editing the files. Previously configured environment variables such as `Scheduler__ApiBaseUrl` override JSON values.

SevenCs credentials continue to come from `productcatalogue_7cs_credentials` and `productmanager_encryption_key`. Keep credentials out of the committed files.

| Configuration | Purpose |
| --- | --- |
| `Scheduler:ApiBaseUrl` | HTTPS API root, including the IIS application path if present. |
| `Scheduler:EncSourceEnabled` | Initializes the ArcGIS source reader for scans and snapshot preparation. |
| `Scheduler:EncDetectionEnabled`, `Scheduler:EncDetectionIntervalSeconds` | Enables periodic ENC detection and sets the interval. |
| `Scheduler:EncExecutionEnabled` | Runs SevenCs validation. When the source reader is also enabled, runs ENC snapshot and compile work. |
| `Scheduler:PublicationEnabled` | Runs distributor transfer or development-only simulation. The `SendToIcEnc:Mode` must match the API. |
| `Scheduler:CataloguePublicationEnabled` | Catalogues accepted revisions; simulated delivery skips the S-128 write. |
| `Connections:S128Connection` | Read-only S-128 catalogue and ENC source path for the Scheduler. |
| `Connections:S128PublicationConnection` | Explicit, fully qualified authoritative S-128 writer path. Required for authoritative catalogue publication. |

For a simulation-only Development host, the normal writer connection may be omitted. The writer never falls back to `S128Connection`. An environment-specific JSON file or environment variable may override either setting, including with an empty value. Set required keys in the effective configuration beside the executable and restart. Connection values are not logged.

Configure the compiler and validator on Scheduler using the existing `S100Compiler`, `S100Mapper`, `S57Compiler`, `ArtifactsPath` and SevenCs settings. The Scheduler uses the API for artifacts, receipts and checkpoints.

## Simulated publication (Development only)

Set `SendToIcEnc:Mode` to `Simulation` in both hosts' `appsettings.Development.json` (or `BathymetricSurfaceDelivery:Mode` for S-102). Enable `Scheduler:PublicationEnabled` and `Scheduler:CataloguePublicationEnabled`. Keep the normal reader and System database connections. The normal writer connection can be omitted on a simulation-only host; live recovery requires a configured writer. Restart both hosts. Simulated cataloguing does not contact the S-128 writer and does not advance the authoritative published versions.

Queue or observe an ENC export, wait for the required candidates to be ready, then send `POST /datasets/{packageName}/publications?productSpecification=S-101`. Supply the observed `packageId` if you want to require that build. Use the canonical S-101 source as the package name. Windows distribution and execution policies remain required. No FTPS settings are needed for simulation. The worker downloads and checks each reserved archive but never contacts the distributor. The API atomically records successful simulated deliveries and synthetic acceptances and queues `CatalogueDataset` after every required member is accepted. Monitor `GET /jobs` and product status until Idle. History identifies simulations (`IsSimulation`, decision source `Simulation`); real distribution counters exclude them. No database migration is needed. A failed/interrupted handoff remains protected; after the worker stops, use `PUT /jobs/{jobId}/transfers/{deliveryId}/reconcile?datasetName=...&productSpecification=...` with `received: false` to reset it to ready. Never switch modes mid-package.

Normal publication is initiated through the API. Successful heartbeat renewals are logged at Debug; the lease renewal interval and expiry safeguards are unchanged. A partial delivery must be reconciled before normal publication can be considered again; the API does not automatically resend a subset. An uncertain transfer stays protected until an operator verifies provider intake and confirms that the original worker has stopped. If authoritative application succeeds and its SQL receipt is lost, the replacement attempt checks the exact S-128 version and attachment before completing the same revision.

## Bathymetric work

Set `Scheduler:BathymetricDetectionEnabled` to `true` to run S-102 detection on Scheduler.
`Scheduler:BathymetricDetectionIntervalSeconds` defaults to 300. Configure the following on the
Scheduler service account through the deployment's secret and configuration providers.

| Setting | Required value |
| --- | --- |
| `S128AoiConnection` | HTTPS URL of the numeric S-128 Surface feature layer |
| `S102ConstraintConnection` | HTTPS FeatureServer root exposing the historical `constraintarea` feature class and `depth` |
| `S102DeconflictedSurveyConnection` | HTTPS FeatureServer root exposing the historical `deconflictedsurvey` feature class and `surveyid` |
| `arcgis_portal_url` | HTTPS Portal URL for the federated services |
| `arcgis_portal_user` | Portal credential in `username::password` format |

The initial successful scan establishes the baseline for existing footprints. Subsequent
scans compare both services at the exact persisted UTC bounds and match added or removed
footprints to the current S-102 AOIs. The API commits each scan's producer reservations and
checkpoint with the receipt. An active producer retains its fixed cutoff. The API retains
newer observations and defers busy or held datasets while letting the scan advance.

### External S-102 producer and standalone registration (Batch 2)

The actual S-102 HDF5 engine and technical validator are **not included**. The producer is an
independent execution host using Windows authentication and the API's `productmanager:execute`
policy (authenticated Windows SID). It must not connect to the ProductCatalogue System database.
The Scheduler still owns detection, delivery and authoritative application, not HDF5 production.

#### Producer HTTP protocol

Use the API base URL over HTTPS. JSON property names are case-insensitive on input; use the
shared `ProductCatalogue.Contracts` types for enum spellings and response parsing. Each process
keeps its instance GUID stable; reuse a claim request GUID if its HTTP response is lost.

| Request | Body / result |
| --- | --- |
| `PUT /jobs/claim` | `{"instanceId":"<guid>","requestId":"<guid>","capability":"ExportBathymetricSurface"}`. HTTP 200 `ClaimedJob` with `JobId`, `Lease`, `Attempt`, `LeaseLifetime`; 204 no eligible job; 503 catalogue unavailable. |
| `PUT /jobs/{id}/verify` | `{"lease":<lease>,"prepare":true}`. 200 `JobLeaseStatus.BathymetricExport` includes `DatasetName`, `ProductSpecification`, `PublishedEdition`, `PublishedUpdate`, `Edition`, `Update`, `ThroughUtc`. S-102 uses new editions and update zero. A 409 means stop executing. |
| `PUT /jobs/{id}/verify` | `{"lease":<lease>,"renew":true}`. 200 remaining `LeaseLifetime`; renew before expiry, and stop on rejection. Do not combine `prepare` and `renew`. |
| `PUT /jobs/{id}/verify` | `{"lease":<lease>}`. Recheck exact reserved plan before submitting a result. |
| `PUT /jobs/{id}/receipt` | Multipart fields described below; 200 `JobReceipt`, 400 malformed/unverified evidence, 409 stale/conflicting lease or reservation, 503 trusted verifier unavailable. |
| `PUT /jobs/{id}/fail` | `{"lease":<lease>,"code":"BathymetricValidatorUnavailable"}` (or another permitted code). 200 `JobReceipt` with the next state; 409 stale/conflicting lease. |

`<lease>` is the exact JSON object returned by claim, with `InstanceId`, `OperationId` and
`LeaseId`; do not generate replacements. Keep all result bytes until the API confirms receipt.
A lost HTTP response must be retried with the identical lease and identical file names and bytes.
Do not treat a conflict as authorization to upload another result for that lease. A lease retry
may reuse the reserved plan but has a new attempt identity.

Multipart form (`PUT /jobs/{id}/receipt`):

| Field | Requirement |
| --- | --- |
| `instanceId`, `operationId`, `leaseId` | Three exact lease GUID strings. |
| `validationPassed` | `true` or `false`. A boolean alone is never technical validation. |
| `exchangeSet` | One `.zip`, maximum 256 MiB, required for `true`, omitted for `false`. |
| `validationReport` | One `.vld`, maximum 32 MiB, required for `true`; optional failure diagnostic for `false`. |

The ZIP must contain `S100_ROOT/CATALOG.XML`, `S100_ROOT/CATALOG.SIGN`, exactly one named HDF5
file under `S100_ROOT/S-102/DATASET_FILES/`, and any permitted catalogues under
`S100_ROOT/S-102/CATALOGUES/`. Discovery metadata must name that file and declare the exact
reserved edition. Expansion, path, count and size limits apply. Structural validation does not
establish authentic signatures, HDF5 compliance or real technical validation.

**Deployment blocker:** install a trusted implementation of the API's
`IBathymetricValidationVerifier` via DI (`BackendRegistrations` composition root). It must
validate the actual provider format, trustworthy report provenance, association with the exact
ZIP and HDF5 bytes, S-102 specification/version/update, and derive the issue date and navigation
suitability from the accepted metadata. The current source archive provides no validator API,
report samples or complete producer metadata specification; the API deliberately has no default
success adapter. A passing receipt returns 503 when no adapter is installed and 400 for evidence
that the adapter rejects. The integration-test adapter is synthetic and must never be deployed.
Review the provider's registration metadata against the actual S-128 catalogue and FC before
installing the adapter. Existing AOI geometry and configured product metadata are preserved;
the writer sets edition, update zero, issue date, clears the obsolete update date, HDF-5 format
(code 7 in the supplied S-128 FC), and the verified not-for-navigation value.

A successful producer receipt creates the exact revision and persists exchange and report hashes.
A completed receipt with `validationPassed=false` records a domain Error (the receipt itself is
Succeeded because it committed). For a failure without a result use the following classifications:

- `BathymetricInvalidSource`, `BathymetricValidationFailed`, `ResultRejected`: terminal;
- `BathymetricProductionFailed`, `BathymetricValidatorUnavailable`, `BathymetricArtifactUploadFailed`,
  `ExecutionFailed`: bounded retry using the existing attempt budget;
- `BathymetricCancelled`: terminal cancelled; `ExecutionNotImplemented`: terminal failed.
- `LeaseExpired` is server-generated, never a worker-supplied result.

The detector does not reset a terminal budget for the same observation. A newer observation can
queue new work. A manager can explicitly start initial production for an edition-zero dataset
once the historical baseline exists, or retry a retained failed/discarded observation using
`POST /datasets/{datasetName}/exports?productSpecification=S-102`. Do not use the Development-only
`/exports/dry-run` as a production recovery path. Holds defer production; release lets the detector
process pending work on its next successful scan. Successful global scans retain per-dataset
observations through production, handoff and registration. Only normal successful registration
consumes observations through the original cutoff; later observations survive. Historical reads
compare actual object IDs, grouping values and geometries, including overlapping rows. Upstream
must guarantee that any production-relevant survey-content edit changes a detectable field or
footprint; the supplied source contract exposes only `surveyid`, `depth`, OID and geometry.
An in-place HDF5/depth-content change with unchanged source row evidence is not detectable here.

#### Distribution and registration

A distributor with the required Windows policy requests
`POST /datasets/{datasetName}/publications?productSpecification=S-102`. Only an exact ready,
verified candidate can be reserved. The shared transfer receipt and decision paths retain existing
uncertain-transfer and rejection safeguards. Acceptance automatically queues standalone
`CatalogueDataset`, with no ENC package. The Scheduler downloads the leased immutable bundle
(`bathymetric-plan.json`, `exchange.zip`, `validation.vld`), checks exact hashes and edition,
verifies the lease again and applies the accepted version with its dedicated writer connection.
The S-128 update and exact revision/delivery marker are one geodatabase edit; the API independently
reads that marker and product metadata before SQL finalization. A matching edition without the
marker is a conflict, not a successful retry. SQL finalization retires the candidate and preserves
artifacts, accepted delivery, history, and later observations. Geodatabase and SQL commits are
separate consistency boundaries. A manager can use
`POST /catalogue/{datasetName}?productSpecification=S-102` if the exact current
acceptance is recoverable and no conflicting execution is active. The action does not export or
redistribute. A lost receipt can be retried using the marker. A conflicting authoritative version
requires manual reconciliation; never reset an edition to force the application.

Configure `Scheduler:PublicationEnabled`, `Scheduler:CataloguePublicationEnabled` and
`Connections:S128PublicationConnection`, and matching `BathymetricSurfaceDelivery:Mode` profiles.
The API read-only S-128 account must be able to read the existing attachment table as well as
surface; the Scheduler writer must be able to edit both. For live mode configure Scheduler `Host`, `Port`, `Username`, `Password`, `StagingRoot`, `IntakeRoot`.
Simulation is Development-only. Set the applicable delivery profile to `Simulation` in both hosts. Simulated accepted jobs use the persisted mode and skip the S-128 write entirely; live accepted jobs still require the normal writer connection and authoritative verification.

#### System schema deployment and old data

`Create-All-Tables.sql` now permits an explicit standalone S-102 application target. Fresh
isolated System databases must use that script. For an existing System database, an authorized
DBA must replace `CK_Job_ApplicationTarget` before enabling the new application path; no data
needs to be deleted. Apply the following in a transaction **only to the confirmed System database**:

```sql
BEGIN TRANSACTION;
ALTER TABLE dbo.Job DROP CONSTRAINT CK_Job_ApplicationTarget;
ALTER TABLE dbo.Job WITH CHECK ADD CONSTRAINT CK_Job_ApplicationTarget CHECK (
    job_type <> 6 OR (revision_id IS NOT NULL AND
        (package_id IS NOT NULL OR (related_revision_id IS NULL AND work_key IS NOT NULL
            AND work_key LIKE 'S102/%' AND payload IS NOT NULL))));
COMMIT;
```

Pre-Batch-2 ready candidates without verified evidence must not be sent; accepted legacy
candidates without the exact evidence and authoritative marker require operator reconciliation,
not automatic redistributing, fabricated evidence, or version-number-based finalization. Do not
clear a live database or reset editions. Before enabling production, execute the isolated API SQL
and Scheduler ArcGIS tests, verify stable historical OIDs, confirm the registration marker with
actual ArcGIS enterprise transaction behavior and read permissions, and test the actual provider
and report adapter end-to-end.
