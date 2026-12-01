# ProductCatalogue Scheduler foundation

For the latest queue behavior, deployment gates and changes following the independent review, see [Scheduler review remediation](scheduler-review-remediation.md). This document records the initial foundation.

This change moves the existing bathymetric detector scaffold to an independent Worker Service. The API owns its durable scheduling, execution leases and checkpoints. Existing external bathymetric producers still reserve and complete their exports through the original API contracts.

The Scheduler foundation is an integration increment for `refactor/productcatalogue-scheduler-separation`. Keep the existing API and Hangfire worker in service for ENC detection, snapshot construction, export, validation, publication, mailbox processing and history reconciliation. This increment cannot replace them.

## Project boundaries

| Project | Responsibility |
| --- | --- |
| `src/ProductCatalogueAPI` | Owns the System database and S-128 mutations. Exposes the job protocol, commits scan checkpoints and serves artifact downloads. |
| `src/Scheduler` | Standard .NET Worker Service. Runs the configured ArcGIS source detector with one execution slot. Communicates with ProductCatalogueAPI over HTTPS and Windows authentication. |
| `src/ProductCatalogue.Contracts` | Shared job, bathymetric export and artifact metadata contracts. No executable project references. |
| `src/ProductManagerCore` | Reusable ArcGIS and S-100 code, including the STA scheduler used by the detector. |
| `tests/TestProductManager` | Existing suite plus focused queue, artifact and Scheduler client tests. |

Scheduler references Contracts and ProductManagerCore. It has no reference to ProductCatalogueAPI and requires no System database connection. Bathymetric source access remains on the existing dedicated STA thread. Renewal uses HTTP outside that thread.

## SQL ownership and recovery

- The API creates a due job when a capable Scheduler polls. SQL Server UTC supplies the source cutoff, creation time, retry times and lease deadlines. A transaction-owned SQL application lock and a unique index allow one pending or leased scan at a time across API and Scheduler instances. Ticks coalesce across downtime. A new scan starts from the saved checkpoint.
- Each claim has a stable request ID, a worker process identity and the Primary SID from Windows authentication. The API returns a new lease ID for each execution attempt. Repeating a claim after losing the HTTP response returns the existing lease if it is still active. Repeating an accepted result returns the recorded outcome for that attempt.
- A retry keeps the original job, operation and scan window. Reclamation after an expired lease applies the configured attempt budget and delay. A running cancellation denies renewal and receipts. Its slot stays reserved until lease expiry. A queued cancellation takes effect immediately.
- Successful completion validates the owner, lease, operation, scan bounds and previous checkpoint. The API writes the checkpoint with the job receipt in one transaction at full `datetime2(7)` precision. An independently changed checkpoint supersedes the job. Failed, expired or cancelled calls cannot advance it. The detector must account for the entire leased window before reporting success.
- Cancellation is cooperative. A blocked ArcGIS call can outlive its lease, so a later attempt can overlap a still-running process. Neither stale receipts nor expired leases can commit a checkpoint. Keeping the scheduled detector disabled is required until its implementation can account for changes safely on retry and any producer mutations are protected by the owning operation and lease.
- The API and Scheduler keep the existing System database and ArcGIS transaction boundaries. The bathymetric queue does not reserve a product revision or perform publication. Keep the existing delivery ledger and reconciliation rules for external transmission uncertainty.

## Database installation

1. Select the disposable or intended System database. An existing installation requires migration 013 and the preceding ProductCatalogue schema. Verify backup and restore before changes to a production database.
2. Run `Data/Migrations/014_VerifyScheduledJobs.sql` with `@ExpectScheduler = 0` for the pre-upgrade check.
3. Have the database owner run `Data/Migrations/014_AddScheduledJobs.sql`. On a fresh database use `Create-All-Tables.sql`. These scripts do not access ArcGIS or run on API startup.
4. Run verification with `@ExpectScheduler = 1`. Expect `dbo.ScheduledJob`, `dbo.ScheduledJobAttempt` and their indexes and ownership constraints. The existing `JobRunState` row history is retained. The API database identity needs read and write access to the two new tables in addition to its existing application grants. Scheduler needs no SQL identity.

Migration 014 is additive. To roll back this increment, disable new bathymetric scheduling in the API, stop Scheduler, and deploy the preceding API/Worker binaries if needed. Keep the added tables and all checkpoints for audit. Review any jobs left leased and any independently reserved bathymetric exports before resuming the detector. Stop or disable publication only through the existing deployment and reconciliation procedures. Preserve the Hangfire store and review queued, running, scheduled and failed work, Exporting products, InTransit deliveries and unread replies before attempting a future cutover.

## Configuration and service operation

| Executable | Key | Value or default |
| --- | --- | --- |
| API | External `Policies` JSON | Add `"productmanager:execute": ["<dedicated service account Primary SID>"]` to enable that identity. Omission denies execution access. Group membership alone grants no job execution permission. |
| API | `ScheduledJobs:BathymetricDetectionEnabled` | `false`. Keep disabled while the source detector is a scaffold. |
| API | `ScheduledJobs:BathymetricIntervalSeconds` | `60` |
| API | `ScheduledJobs:LeaseSeconds` | `120` |
| API | `ScheduledJobs:MaxAttempts` | `3` |
| API | `ScheduledJobs:RetryLimitSeconds` | `120` |
| Scheduler | `Scheduler:ApiBaseUrl` | HTTPS application URL including any IIS application path. |
| Scheduler | `Scheduler:BathymetricDetectionEnabled` | `false`. Starts an idle host without ArcGIS initialization. |
| Scheduler | `Scheduler:PollSeconds` | `5` |
| Scheduler | `Scheduler:HeartbeatSeconds` | `30`. A shorter lease causes an earlier heartbeat. |
| Scheduler | `Scheduler:RequestTimeoutSeconds` | `10` |
| Scheduler | `Scheduler:ConnectionBackoffSeconds` | `60` |
| Scheduler | Source services and Portal credentials | See [bathymetric surface workflow](s102-change-detection.md). Use read-only credentials in a test environment. |

For local execution from a Windows x64 checkout, build with the repository's .NET 10 SDK and NuGet feeds. Configure the API URL through `Scheduler__ApiBaseUrl` or `appsettings.Development.json` in the Scheduler executable's content root. Run `dotnet run --project src/Scheduler/Scheduler.csproj -p:Platform=x64`. Ctrl+C stops the host. HTTPS is required in production. `Scheduler:AllowInsecureLoopback` is available only in the Development environment.

For a service deployment, publish `src/Scheduler/Scheduler.csproj` for `win-x64` to a dedicated directory and install the matching .NET runtime. A licensed ArcGIS Pro installation is required on the execution host when the detector capability is enabled. Install with an authorized Windows service account that has Log on as a service and access to the published files. The following commands are for an elevated administrative PowerShell session after configuring the service's environment and log access.

```powershell
$serviceName = 'ProductCatalogue Scheduler'
$executable = 'C:\services\ProductCatalogueScheduler\Scheduler.exe'
New-Service -Name $serviceName -BinaryPathName ('"' + $executable + '"') -Credential (Get-Credential) -StartupType Manual
sc.exe failure "$serviceName" reset= 86400 actions= restart/15000/restart/60000/none/0
Start-Service -Name $serviceName
Get-Service -Name $serviceName
Stop-Service -Name $serviceName
```

With the detector disabled, verify that the host starts and stops and that the API authorizes the dedicated SID in an isolated environment. Set the service to automatic startup only after deployment verification. On release or recovery, inspect the Windows event log and job status before restarting execution. An unconfirmed claim is released by its lease deadline and is recovered by the next capable polling instance.

## Endpoint changes

| Existing use | Added endpoint or action |
| --- | --- |
| Hangfire job status and dashboard | Continue to use the current routes for existing workflows. `GET /jobs?active=true` and `GET /jobs/{id:guid}` inspect bathymetric Scheduler jobs. These IDs are GUIDs and the responses report queue state, not product state. |
| Scheduler execution | `POST /jobs/claim`, `/jobs/{id}/verify`, `/heartbeat`, `/complete`, `/fail` require the execution SID. HTTP 204 means no eligible work at claim. HTTP 409 means the execution or receipt cannot be used. Operators with manage access can `POST /jobs/{id}/cancel`. |
| Existing product-specific diagnostic links | The existing links retain their public contracts. Operators with manage access can additionally list by `GET /artifact?productId=…` or `?revisionId=…`, get `GET /artifact/{id}`, and stream `GET /artifact/{id}/download`. |
| Recognized formats | `GET /lookup/productspecifications` lists S-57, S-101, S-102, S-122 and S-128 with internal and external export availability. |

No frontend files were edited. There is no complete old-to-new route mapping in this increment because product, publication, producer and legacy job routes still serve their current callers. Artifact upload and deletion have no new routes. Existing producer operations retain the bathymetric write behavior.

## Verification and release limits

The Contracts project built independently. A targeted .NET 10 Linux test harness linked the actual API queue and artifact code, Scheduler protocol code and focused tests. Four queue SQL tests and one artifact SQL test ran against a disposable local SQL Server 2022 Developer instance. The fresh creation script and the numbered upgrade sequence through migration 014 both executed successfully. The client tests simulated lost claim and completion responses. The detector tests used a fake detector to verify UTC bounds and cancellation.

Restore of the full solution failed because the available NuGet feed lacks the S100Framework packages. The full Windows build and test suite, ArcGIS CoreHost execution, end-to-end Windows SSO, Windows Service execution, and Windows BAT execution were unavailable. Live data, providers and the existing deployments were not exercised.

Remaining work includes complete Hangfire replacement, ENC reservation and export snapshot version contracts, atomic export-to-validation queueing, external transport and mailbox moves, provider-independent product and publication controllers, secure artifact upload and recovery, and a verified production cutover. The queue currently accepts one job type and does not provide production export or publication execution. Keep live publication in the existing workflow.
