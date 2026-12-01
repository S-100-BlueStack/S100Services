# ProductCatalogue

ProductCatalogue.API owns product lifecycle decisions, the System SQL database and job leases. Scheduler is the only background execution host. It claims work from the HTTPS API, reads source archives, builds verified ENC snapshots, runs compilers and SevenCs, retrieves Graph evidence and transports explicitly approved publications. Scheduler has no System SQL connection. The API reads the S-128 surface and owns lifecycle decisions in SQL. Scheduler owns source reads, execution cadence and S-128 publication writes.

## Local setup

1. Build `ProductCatalogue.slnx` on Windows with .NET 10, x64, the organizational S100Framework package source, and the matching ArcGIS Pro/CoreHost runtime. For a custom ArcGIS Pro installation, pass `-p:ArcGisProBin="<ArcGIS Pro installation>\bin"` or set the `ArcGisProBin` environment variable.
2. Select an empty, disposable **System** database and apply [Create-All-Tables.sql](Data/Migrations/Create-All-Tables.sql) as its owner. Point the API's `Connections:SystemConnection` at its connection file. Configure an S-128 account with read-only privileges under `Connections:S128Connection`. The API only reads the surface feature class.
3. Configure the API's Windows policy file. Assign `productmanager:execute` to the Scheduler account's primary SID. Assign a separate identity to external producer routes. Use the existing access, manage and distribute policies for user operations.
4. Configure `Scheduler:ApiBaseUrl` as the HTTPS application root. The ENC source slot needs the Scheduler account's own **read-only** S-128 and configured source geodatabase access. Use `Scheduler:EncSourceEnabled=true` and `Scheduler:EncExecutionEnabled=true` for the whole ENC workflow. The compiler host needs `ArtifactsPath`, the feature catalogue and mapper assets, `S100Compiler:ExecutablePath`, `S100Mapper:ExecutablePath`, `S57Compiler:ExecutablePath`, and the existing SevenCs credential.
5. Start ProductCatalogue.API and Scheduler as separate processes. Scheduler can run with `dotnet run --project src/Scheduler -p:Platform=x64` or as the published Windows Service named `ProductCatalogue Scheduler`. The service identity needs the matching ArcGIS runtime and source access, execution privileges in the API policy, and any enabled provider credentials. Keep secrets in the established configuration provider.

Set `EncPackageActions:Enabled=true` on the API for manual paired controls. Use `Scheduler:MaintenanceExecutionEnabled=true` for discard dispatch. Enable the separate `Scheduler:CataloguePublicationEnabled` and dedicated `Connections:S128PublicationConnection` to finalize accepted packages. Use `Scheduler:PublicationEnabled=true` to consume publication jobs. `ValidationEmail:Mode=Simulation` with `SendToIcEnc:Mode=Simulation` and `Scheduler:MailboxExecutionEnabled=true` exercises paired simulation and normal acknowledgement processing without external traffic. The optional API setting `ScheduledJobs:AutomaticSimulationPublicationEnabled=true` schedules ready ENC pairs once while both simulation modes are enabled. Manual publication is available independently. Generated messages and their simulated reservations commit together. Accepted simulated pairs return to Idle in SQL without changing published versions. A live pair requires matching accepted notices from the trusted IC-ENC mailbox for both exact current revisions. The Scheduler writer confirms both surface updates before SQL closes the live package.

In live email mode the API and Scheduler must agree on tenant, mailbox, folder, and sender trust settings. Only Scheduler needs the Graph application client ID and read-only mailbox certificate. Set the API's rollout and dry-run controls explicitly. For live ENC delivery, configure the API operator key and separate Scheduler FTPS credentials, intake roots and `SendToIcEnc:StagingRoot`. The staging directory must be disjoint from both intake directories. Confirm the provider supports promotion between these directories with the selected account. Bathymetric delivery is available in simulation. Live bathymetric delivery requires a verified decision adapter and an S-128 writer for that specification.

## Tests and publishing

```powershell
dotnet restore ProductCatalogue.slnx
dotnet build ProductCatalogue.slnx -c Debug -p:Platform=x64 --no-restore
dotnet test tests/TestProductManager/ProductCatalogue.API.Tests.csproj -c Debug -p:Platform=x64 --no-build
dotnet test tests/TestProductManager/ProductCatalogue.API.Tests.csproj -p:PortableTests=true
```

The API test project exercises its HTTP and SQL workflows. ArcGIS and SQL integration checks require their test environments. The portable mode runs its managed validation and workflow checks without ArcGIS or SQL Server. The [Scheduler test project](../Scheduler/README.md) runs separately.

Publish the renamed API project with its generated IIS configuration. Any externally maintained IIS configuration or launch script must target `ProductCatalogue.API.dll` for framework-dependent DLL launch or `ProductCatalogue.API.exe` for executable launch.

See the [paired ENC smoke test](docs/enc-export-smoke-test.md) for a disposable Windows setup, the manual export checkpoints and the external DPC retry contract.

## Work and ownership

| Step | Scheduler | API |
| --- | --- | --- |
| Source detection | Compares the exact UTC archive window and replay bounds using the existing ArcGIS reader | Stores scan evidence, updates replay and the checkpoint, checks both S-128 members and queues snapshot work |
| Snapshot and compiler | Builds one verified source snapshot and compiles one exact member per job | Chooses target editions, rechecks SQL and S-128, atomically replaces an eligible prior pair and persists both immutable reservations |
| Validation | Reads the exact ZIP and runs SevenCs in a separate execution slot | Stores compiler artifacts and enqueues required validation in the same SQL transaction, then applies findings and stores diagnostics |
| Publication | Downloads hash-verified input, verifies the lease and published version again, stages remotely and promotes once | Authorizes an exact reservation, records transport outcome separately from acceptance, applies approved acknowledgements |
| Recovery | Retrieves mailbox evidence and publishes exact accepted pairs in S-128 | Keeps provider evidence, resolves exact orphaned deliveries and commits final SQL state after verifying both published surface versions |

The bathymetric detector scaffold is in `src/Scheduler/Jobs/BathymetricSurfaceChangeDetector.cs`. Its implementation returns the canonical names affected by a complete scan of the leased UTC window. A failed or incomplete scan retains the previous checkpoint. Enable `ScheduledJobs:BathymetricProducerEnabled` only when an external producer is available to complete reservations. Use the existing producer reservation and completion endpoints for operator-driven exports. A scheduled reservation uses the scan operation ID as its export ID. Read the current export and its state through `GET /products/{name}/status` and complete that exact export through the producer endpoint.

The active ENC source reader requires ArcGIS archive history for point, pointset, curve, surface, featuretype and informationtype. Enable archiving on each required source class before starting detection. The scan reports a disabled archive without committing its checkpoint.

## HTTP surfaces

| Area | Route |
| --- | --- |
| Products, details, AOI, status, history, dashboard, freshness | `/products` and its product subroutes |
| Package availability, pause, resume | `/products/packages/{sourceName}` subroutes |
| Export, exact discard, hold, producer reservation and completion | `/export`, with external bathymetric producer endpoints under `/export/bathymetric` |
| Technical validation | `POST /validation/{datasetName}` and `GET /validation/{jobId}` |
| Artifact metadata and bytes, supporting file operations | `/artifact` |
| Sends, acceptance, recovery and email audit | `/publication` |
| Queue inspection, cancellation and recurrence resume | `GET /jobs`, `GET /jobs/{id}`, `POST /jobs/{id}/cancel`, `POST /jobs/{id}/resume` |
| Product specification and capability lookup | `/lookup/productspecifications` and `/lookup/capabilities` |

A manual export returns its snapshot job ID. On a first build, use the snapshot job ID as the package ID to follow compiler and validation jobs at `GET /jobs?packageId={id}`. A mixed rejection can retain the original package ID while reserving a replacement for the rejected member. Send the exact `rejectedDeliveryIds` from the package actions response when acknowledging a rejection. Refresh the package after an acknowledgement. The queue response distinguishes a successful validation execution from a candidate that failed validation.

The AOI and product-status responses represent standalone S-101 products with `pairedActionsAvailable: false` and no package object. Geometry refreshes after a two-minute cache interval. `GET /lookup/exportformats` lists the ENC compiler formats. `GET /lookup/productspecifications` distinguishes live publication from simulation.

The frontend must use the current routes and job status payloads. Keep live delivery authorization on the operator request and handle each member’s transfer receipt independently.

## Recovery

Scheduler owns detection timing and explicitly starts each scan through `POST /jobs/detection/start`. The API coalesces concurrent active scans and records attempts for recovery. The scan starts from the last committed checkpoint and retained replay after API downtime. Concurrent Scheduler instances claim through the same SQL transaction and lease. The Unix process smoke in the delivery used native stand-ins. Windows Service operation requires its own rehearsal.

- Stop new detection ticks by disabling the corresponding Scheduler capability or stopping the relevant instance. Stop a specific operation through its GUID. A failed implementation can be resumed with `POST /jobs/{id}/resume` after correcting the underlying issue.
- A publication preparation reserves the delivery and is one-time. Connection loss or a worker stop after reservation can leave a `Sending` record. Keep it locked, stop the original worker and independently confirm intake of the exact delivery. Use the orphan reconciliation endpoint with that evidence, the job ID and the original revision or export identity. A confirmed absence allows a separately authorized new job. A transport receipt by itself does not change S-128.
- Hold preserves queued compiler and validation work. A running attempt loses permission to renew or submit output; release becomes available after its lease expires. A terminal attempt with no retry leaves an exact in-progress candidate in Error.
- For a live bathymetric reservation already handed off, the existing reconciliation endpoints resolve transport uncertainty. A delivered reservation remains locked until an exact provider decision can be applied. During simulation, the authorized `simulate-decision` route records an exact simulated delivery result without changing S-128. The authorized `abandon` route releases an exact unsent export after Hold is released.
- After mailbox acceptance of both exact live members, S-128 writes are idempotent by package identity. A subsequent SQL commit may fail independently. Accepted rows remain discoverable for reconciliation and Scheduler retries publication using durable acceptance, followed by API verification and SQL finalization.
- `Clear-All-Tables.sql` is for disposable development databases only. Stop both processes before using it. The fresh schema and development reset do not include legacy job storage. Recreate the disposable System database and run Create to apply schema changes. Clear only deletes application rows and leaves S-128 unchanged.
