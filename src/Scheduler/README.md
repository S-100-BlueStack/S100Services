# ProductCatalogue Scheduler

The Scheduler hosts Windows Service execution slots. It submits a periodic ENC source scan tick when enabled and polls the API for work. Windows authentication must grant its service account the API's `productmanager:execute` policy. Each slot claims a job, verifies the lease, runs the implementation and submits a receipt. A renewal uses the same verify endpoint. The worker logs claim, verification, execution, heartbeat, receipt submission and final attempt status. Executors return prepared results; the worker submits the result or a bounded fallback failure receipt during finalization. A process kill or unavailable API cannot guarantee a receipt: a hosted API service recovers expired leases independently of polling. If a native operation does not stop after cancellation, the worker exits without releasing a potentially active writer lease early.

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

`Execution/ENC/` owns the shared `EncSourceReader`, `EncSnapshotBuilder` and lease-scoped `EncMemberWorkspace`. Both ENC detection and snapshot preparation use the same initialized source catalogue. Bathymetric scan support lives in `Execution/Bathymetry/`; distributor FTPS transport lives in `Execution/Publication/`. `ExportBathymetricSurface` remains external.

An ENC scan reports canonical S-101 source names and archive evidence in its normal leased receipt. The API resolves the mapped members, records pending package observations, queues the shared snapshot export and advances the checkpoint in one transaction. Held and busy sources retain replay observations. Executors use the leased plans and the shared jobs protocol. Operator-facing package and product routes are independent of the Scheduler.

## Startup readiness

Before polling any job or enqueueing a recurring detection tick, the Scheduler checks the local prerequisites of every enabled capability, resolves the executors, and waits for CoreHost, the source reader and the publication writer when enabled. The `Scheduler ready` message marks the point at which claims can begin. A missing `Connections:S128PublicationConnection` or `Connections:S128Connection`, unavailable compiler/pipeline input, missing SevenCs credential settings or invalid enabled distributor configuration stops startup before any job is claimed. Live publication requires both intake directories, a disjoint staging directory and transport credentials; simulation does not require FTPS configuration. `Scheduler:NativeStartupTimeoutSeconds` bounds the combined native initialization, retaining the existing termination grace period for uncancellable operations. Disabled capabilities are not initialized. These are local readiness checks, not a provider connectivity test or a write-permission probe: the API, SevenCs, live FTPS and actual S-128 writes retain their execution-time checks.

## Local job workspaces

ENC compiler and validation attempts use `%TEMP%\ProductCatalogueScheduler\<lease-id-without-hyphens>`, relative to the account running Scheduler. The absolute path is logged when the workspace is created. For S-101 exports, `source.yaml` contains the downloaded UTF-16 snapshot and `<dataset>\<edition>\temp_<dataset>.yaml` is the actual UTF-8 compiler input. The generated `S100_ROOT` directory and compiler index remain there until successful receipt confirmation. For S-57 exports, `<source-dataset>.yaml` is the original S-101 mapper input. `mapper-output/<target-dataset>.yaml` preserves the raw S-57 mapper output. `<target-dataset>/S57/<edition>/000/<target-dataset>.yaml` is the compiler input with the independently reserved S-57 base edition assigned. Only the complete base-edition workflow is supported by the mapper integration; the API verifies artifact integrity and leaves dataset-content validation to the execution tools. S-101 validation attempts download `exchange-set.zip` into their own lease directory and restore only the exact reserved base cell. The API continues to store the shared YAML and completed exchange-set artifacts in SQL Server.

The worker deletes a workspace only when the API confirms `Succeeded` and validation, if performed, has no critical findings. Failed, cancelled and unconfirmed attempts are retained, including across worker crashes, without a new configuration option. These files are local diagnostic data, not authoritative artifacts; inspect them only with appropriate access, and remove old failed attempt directories manually when no worker is using them. Windows temporary-file cleanup may also remove them. Compiler stdout and stderr are drained but logged only on export failure; the exit code and duration remain visible on success. Build warnings can be hidden for a local launch with a separate `dotnet build .\src\Scheduler\Scheduler.csproj --nologo -clp:ErrorsOnly` followed by `dotnet run --no-build --no-launch-profile --project .\src\Scheduler\Scheduler.csproj`; ordinary builds still show warnings.

## Shared development log

When the API and Scheduler run with the `Development` host environment under the same Windows account, they both append to `%LOCALAPPDATA%\ProductCatalogue\Logs\Developer-YYYYMMDD.log`. Each entry identifies `[API]` or `[Scheduler]`. The file rolls daily or at 50 MiB, retaining 14 files. The absolute rolling path is logged at startup. Existing console and production logging are unchanged. Keep this local diagnostic log private; it includes operational identifiers, local paths and compiler diagnostics. The two processes must use the same user profile to share the file.

## Configuration files

Scheduler loads `appsettings.json` beside its executable and merges `appsettings.{Environment}.json` over it. The project copies these files to the build and publish directories. The base file leaves execution disabled until an environment enables it.

The development file targets `https://localhost:7271/` and enables ENC export and validation execution. Start the API first, then run Scheduler from the repository root in PowerShell.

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
| `Scheduler:CataloguePublicationEnabled` | Catalogues accepted candidates. Simulated delivery skips the S-128 write. |
| `Connections:S128Connection` | Read-only S-128 catalogue and ENC source path for the Scheduler. |
| `Connections:S128PublicationConnection` | Explicit, fully qualified authoritative S-128 writer path. Required for authoritative catalogue publication. |

For a simulation-only Development host, the normal writer connection may be omitted. The writer never falls back to `S128Connection`. An environment-specific JSON file or environment variable may override either setting, including with an empty value. Set required keys in the effective configuration beside the executable and restart. Connection values are not logged.

Configure the compiler and validator on Scheduler using the existing `S100Compiler`, `S100Mapper`, `S57Compiler`, `ArtifactsPath` and SevenCs settings. The Scheduler uses the API for artifacts, receipts and checkpoints.

S-101 signing credentials are read from the Scheduler process environment using the exact names `Metadata.Certificate` and `Metadata.PrivateKey`. Set both through the Scheduler service account's secret/configuration provider, then restart Scheduler. Values are used as supplied (including multiline PEM text); neither variable is required when the existing compiler signing configuration is used. Setting only one stops S-101 compilation. The credentials are injected into the local S-101 compiler YAML, not the shared snapshot or S-57 mapper input. The credential-bearing temporary YAML is deleted when the compiler invocation finishes or fails, and captured compiler output is not logged for such attempts. A forced process termination or filesystem failure can prevent cleanup; keep the lease workspaces restricted to the service account and remove any residual signed compiler input securely. Do not place the keys in source-controlled configuration.


## Simulated publication (Development only)

Set `SendToIcEnc:Mode` to `Simulation` in both hosts' `appsettings.Development.json` (or `BathymetricSurfaceDelivery:Mode` for S-102). Enable `Scheduler:PublicationEnabled` and `Scheduler:CataloguePublicationEnabled`. Keep the normal reader and System database connections. The normal writer connection can be omitted on a simulation-only host; live recovery requires a configured writer. Restart both hosts. Simulated cataloguing does not contact the S-128 writer and does not advance the authoritative published versions.

Read GET /packages/{packageName} and wait for Publish in availableActions. Send POST /packages/{packageName}/publish. The worker verifies the reserved files and skips FTPS. The API records synthetic acceptance for successful simulated transfers and queues CatalogueDataset when all required candidates are accepted. Inspect GET /jobs and GET /products/{datasetName}/history for evidence. A failed or uncertain handoff requires reconciliation as described in the API README.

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

The first committed detector baseline establishes the detection starting point. Subsequent detector observations admit surface production; the Development-only dry-run is available for isolated testing. Each external production job has a fixed CandidateId and UTC cutoff. No S-102 compiler runs in this Scheduler.

1. With the execute policy, PUT /jobs/claim with instanceId, a fresh requestId and capability ExportBathymetricSurface. Retry the same claim with its original requestId. A 204 response means no work.
2. PUT /jobs/{id}/verify with the returned lease and prepare set to true. Use bathymetricExport from the verified response. Honor the reserved datasetName, candidateId, edition, update zero and throughUtc. Renew before lease expiry using the same lease and renew set to true.
3. PUT /jobs/{id}/receipt as multipart data. Include instanceId, operationId and leaseId from the lease. Successful validation requires validationPassed=true, exchangeSet (ZIP, up to 256 MiB) and validationReport (VLD, up to 32 MiB). For a completed negative validation send validationPassed=false and optionally the report. Report execution failures through PUT /jobs/{id}/fail with lease and code.
4. A trusted IBathymetricValidationVerifier must verify the exact files and issue metadata. An unavailable verifier prevents successful admission. Retry a lost receipt with identical fields and bytes. Never reuse a lease for a different candidate.

The API owns reservations, receipts and delivery state. Scheduler handles publication and accepted S-128 registration using the package workflow. See ../ProductCatalogueAPI/README.md for operator recovery.
