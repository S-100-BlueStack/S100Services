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
| `ApplyAcceptedDataset` | `ApplyAcceptedDatasetJob` |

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
| `Scheduler:CataloguePublicationEnabled` | Applies accepted revisions to S-128 with the dedicated `Connections:S128PublicationConnection` writer connection. |
| `Connections:S128Connection` | Read-only S-128 catalogue and ENC source path for the Scheduler. |
| `Connections:S128PublicationConnection` | Explicit, fully qualified S-128 connection path for applying accepted versions. Required when catalogue publication is enabled. |

For local testing, both connection keys may explicitly name the same writable test `.sde` file. The writer never falls back to `S128Connection`. An environment-specific JSON file or environment variable may override either setting, including with an empty value. Set both keys in the effective configuration beside the executable and restart. Connection values are not logged.

Configure the compiler and validator on Scheduler using the existing `S100Compiler`, `S100Mapper`, `S57Compiler`, `ArtifactsPath` and SevenCs settings. The Scheduler uses the API for artifacts, receipts and checkpoints.

## Simulated publication (Development only)

Set `SendToIcEnc:Mode` to `Simulation` in both hosts' `appsettings.Development.json` and enable `Scheduler:PublicationEnabled` and `Scheduler:CataloguePublicationEnabled`. Restart both hosts. Use an isolated System database and an isolated writable S-128 catalogue, read by the API and written by Scheduler's `Connections:S128PublicationConnection`. Simulation does not simulate the S-128 write.

Queue or observe an ENC export, wait for the required candidates to be ready, then send `POST /datasets/{packageName}/publications?productSpecification=S-101`. Supply the observed `packageId` if you want to require that build. Use the canonical S-101 source as the package name. Windows distribution and execution policies remain required. No operator key or FTPS settings are needed for simulation. The worker downloads and checks each reserved archive but never contacts the distributor. The API atomically records successful simulated deliveries and synthetic acceptances and queues `ApplyAcceptedDataset` after every required member is accepted. Monitor `GET /jobs` and product status until Idle. History identifies simulations (`IsSimulation`, decision source `Simulation`); real distribution counters exclude them. No database migration is needed. A failed/interrupted handoff remains protected; after the worker stops, use the existing transfer-resolution endpoint in simulation mode with `Received: false` to reset it to ready. Never switch modes mid-package.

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

### External S-102 producer

The HDF5 producer and validator run outside the API. An authorized producer uses the existing
`productmanager:execute` policy and job protocol. Operators can also use `POST /datasets/{datasetName}/exports?productSpecification=S-102`
for detected S-102 changes or `POST /datasets/{datasetName}/exports/dry-run?productSpecification=S-102` for a test export in Development.

1. Use `PUT /jobs/claim` with capability `ExportBathymetricSurface` and stable claim request
   and instance IDs. Read the resulting lease.
2. Use `PUT /jobs/{id}/verify` with `prepare: true` to read `BathymetricExport`. It includes
   the exact dataset, published edition, reserved edition and UTC source cutoff. Renew the
   lease with the existing verify heartbeat during production. Verify again before sending.
3. Build and validate the exchange set for that plan. Submit `PUT /jobs/{id}/receipt` as
   multipart with `instanceId`, `operationId`, `leaseId`, and `validationPassed`. A pass requires
   an `exchangeSet` ZIP (up to 256 MiB). Either result can include one `validationReport` VLD
   (up to 32 MiB). The API verifies the signed exchange-set layout and declared edition, then
   stores the exact revision and artifacts. On execution failure, send the shared failure receipt.
4. Queue transfer with `POST /datasets/{datasetName}/publications?productSpecification=S-102`. The API pins the current validated S-102 candidate.
   Inspect the current candidate at `GET /products/{datasetName}/status`, report history at
   `GET /products/{datasetName}/artifacts/history`, and the transfer at `GET /jobs/{id}`.
   The generic publication decision and transfer reconciliation routes accept the S-102
   specification. Live approval requires the S-102 API operator key.

Enable `Scheduler:PublicationEnabled` and configure `BathymetricSurfaceDelivery:Mode` on both
hosts to claim S-102 transfer jobs. For Live mode, set `OperatorKey` on the API. Set `Host`, `Port`,
`Username`, `Password`, `StagingRoot`, and `IntakeRoot` on Scheduler. Use an existing staging
directory outside the intake. Simulation is restricted to Development and records a synthetic
acceptance without FTPS. An accepted S-102 edition becomes current when the external S-128
catalogue publishing process updates its record. The ENC catalogue writer owns ENC pairs.
