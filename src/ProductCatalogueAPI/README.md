# ProductCatalogue

ProductCatalogueAPI owns products, lifecycle decisions, the System SQL database, job leases and authoritative S-128 writes. Scheduler is the only background execution host. It claims work from the HTTPS API, reads source archives, builds verified ENC snapshots, runs compilers and SevenCs, retrieves Graph evidence and transports explicitly approved publications. Scheduler has no System SQL connection. The API reads the S-128 surface and owns lifecycle decisions in SQL. Scheduler owns source reads, execution cadence and S-128 publication writes.

## Local setup

1. Build `ProductCatalogue.slnx` on Windows with .NET 10, x64, the organizational S100Framework package source, and the matching ArcGIS Pro/CoreHost runtime. For a custom ArcGIS Pro installation, pass `-p:ArcGisProBin="<ArcGIS Pro installation>\bin"` or set the `ArcGisProBin` environment variable.
2. Select an empty, disposable **System** database and apply [Create-All-Tables.sql](Data/Migrations/Create-All-Tables.sql) as its owner. Point the API's `Connections:SystemConnection` at its connection file. Configure an S-128 account with read-only privileges under `Connections:S128Connection`. The API only reads the surface feature class.
3. Configure the API's Windows policy file. Assign `productmanager:execute` to the Scheduler account's primary SID. Assign a separate identity to external producer routes. Use the existing access, manage and distribute policies for user operations.
4. Configure `Scheduler:ApiBaseUrl` as the HTTPS application root. The ENC source slot needs the Scheduler account's own **read-only** S-128 and configured source geodatabase access. Use `Scheduler:EncSourceEnabled=true` and `Scheduler:EncExecutionEnabled=true` for the whole ENC workflow. The compiler host needs `ArtifactsPath`, the feature catalogue and mapper assets, `S100Compiler:ExecutablePath`, `S100Mapper:ExecutablePath`, `S57Compiler:ExecutablePath`, and the existing SevenCs credential.
5. Start ProductCatalogue.API and Scheduler as separate processes. Scheduler can run with `dotnet run --project src/Scheduler -p:Platform=x64` or as the published Windows Service named `ProductCatalogue Scheduler`. The service identity needs the matching ArcGIS runtime and source access, execution privileges in the API policy, and any enabled provider credentials. Keep secrets in the established configuration provider.

Set `EncPackageActions:Enabled=true` on the API for manual paired controls. Use `Scheduler:MaintenanceExecutionEnabled=true` for discard dispatch. Enable the separate `Scheduler:CataloguePublicationEnabled` and dedicated `Connections:S128PublicationConnection` to finalize accepted packages. Use `Scheduler:PublicationEnabled=true` to consume publication jobs. `ValidationEmail:Mode=Simulation` with `SendToIcEnc:Mode=Simulation` and `Scheduler:MailboxExecutionEnabled=true` exercises paired simulation and normal acknowledgement processing without external traffic. The optional API setting `ScheduledJobs:AutomaticSimulationPublicationEnabled=true` schedules ready ENC pairs once while both simulation modes are enabled. Manual publication is available independently. Generated messages and both simulated reservations commit together. Inbox application and S-128 finalization follow as separate recoverable operations. Accepted pairs remain pending until the Scheduler writer confirms both surface updates.

In live email mode the API and Scheduler must agree on tenant, mailbox, folder, and sender trust settings. Only Scheduler needs the Graph application client ID and read-only mailbox certificate. Set the API's rollout and dry-run controls explicitly. For live ENC delivery, configure the API operator key and separate Scheduler FTPS credentials, intake roots and `SendToIcEnc:StagingRoot`. The staging directory must be disjoint from both intake directories. Confirm the provider supports promotion between these directories with the selected account. Bathymetric live delivery uses its independent `BathymetricSurfaceDelivery` configuration.

## Tests and publishing

```powershell
dotnet restore ProductCatalogue.slnx
dotnet build ProductCatalogue.slnx -c Debug -p:Platform=x64 --no-restore
dotnet test tests/TestProductManager/ProductCatalogue.API.Tests.csproj -c Debug -p:Platform=x64 --no-build
dotnet test tests/TestProductManager/ProductCatalogue.API.Tests.csproj -p:PortableTests=true
```

The API test project exercises its HTTP and SQL workflows. ArcGIS and SQL integration checks require their test environments. The portable mode runs its managed validation and workflow checks without ArcGIS or SQL Server. The [Scheduler test project](../Scheduler/README.md) runs separately.

Publish the renamed API project with its generated IIS configuration. Any externally maintained IIS configuration or launch script must target `ProductCatalogue.API.dll` for framework-dependent DLL launch or `ProductCatalogue.API.exe` for executable launch.

## Work and ownership

| Step | Scheduler | API |
| --- | --- | --- |
| Source detection | Compares the exact UTC archive window and replay bounds using the existing ArcGIS reader | Stores scan evidence, updates replay and the checkpoint, checks both S-128 members and queues snapshot work |
| Snapshot and compiler | Builds one verified source snapshot and compiles one exact member per job | Chooses target editions, rechecks SQL and S-128, atomically replaces an eligible prior pair and persists both immutable reservations |
| Validation | Reads the exact ZIP and runs SevenCs in a separate execution slot | Stores compiler artifacts and enqueues required validation in the same SQL transaction, then applies findings and stores diagnostics |
| Publication | Downloads hash-verified input, verifies the lease and published version again, stages remotely and promotes once | Authorizes an exact reservation, records transport outcome separately from acceptance, applies approved acknowledgements |
| Recovery | Retrieves mailbox evidence and publishes exact accepted pairs in S-128 | Keeps provider evidence, resolves exact orphaned deliveries and commits final SQL state after verifying both published surface versions |

The first positive bathymetric detector remains application work. The existing scaffold is in `src/Scheduler/Jobs/BathymetricSurfaceChangeDetector.cs`. Use the leased result contract once the detector can account for a whole scan. A scaffold failure does not consume its checkpoint.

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

For operators, a manual export returns its snapshot job ID and planned package ID. After it succeeds, `GET /jobs?packageId={id}` follows both compiler jobs and validation. The queue response distinguishes a successful validation execution from a candidate that failed validation.

The existing frontend still calls legacy routes and interprets old job status payloads. The branch requires corresponding client changes for those workflows. No frontend assets are included in this refactor.

## Recovery

Scheduler owns detection timing and explicitly starts each scan through `POST /jobs/detection/start`. The API coalesces concurrent active scans and records attempts for recovery. The scan starts from the last committed checkpoint and retained replay after API downtime. Concurrent Scheduler instances claim through the same SQL transaction and lease. The Unix process smoke in the delivery used native stand-ins. Windows Service operation requires its own rehearsal.

- Stop new detection ticks by disabling the corresponding Scheduler capability or stopping the relevant instance. Stop a specific operation through its GUID. A failed implementation can be resumed with `POST /jobs/{id}/resume` after correcting the underlying issue.
- A publication preparation reserves the delivery and is one-time. Connection loss or a worker stop after reservation can leave a `Sending` record. Keep it locked, stop the original worker and independently confirm intake of the exact delivery. Use the orphan reconciliation endpoint with that evidence, the job ID and the original revision or export identity. A confirmed absence allows a separately authorized new job. A transport receipt by itself does not change S-128.
- After acceptance, S-128 writes are idempotent by package identity. A subsequent SQL commit may fail independently. Accepted rows remain discoverable for reconciliation and Scheduler retries publication using durable acceptance, followed by API verification and SQL finalization.
- `Clear-All-Tables.sql` is for disposable development databases only. Stop both processes before using it. The fresh schema and development reset do not include legacy job storage. Neither script is a production upgrade procedure.
