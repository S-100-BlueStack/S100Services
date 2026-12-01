# ProductCatalogue Scheduler

Scheduler exchanges work and results with ProductCatalogue over authenticated HTTP. It uses its own source and provider connections. It has no reference to the ProductCatalogue API project or System database. ProductCatalogue.Core belongs to the Scheduler source tree.

From S100Services, use `tools/Export-ProductCatalogueScheduler.ps1 -Destination <new-directory>` to prepare a standalone source tree for the external repository. It includes Scheduler, Core, Scheduler.Tests, the shared source they compile, and the ArcGIS build configuration. Update the external repository's copy of the protocol from the same API release when its HTTP contracts change. Edit the canonical protocol sources in S100Services before exporting them. The protocol is compiled into Scheduler from source, without linking an API or Contracts project assembly.

## Run and test

On Windows x64, install the matching ArcGIS Pro/CoreHost runtime and configure the organizational S100Framework package source. If necessary set `ArcGisProBin` to the ArcGIS Pro bin directory.

```powershell
dotnet build src/Scheduler/Scheduler.csproj -c Debug -p:Platform=x64
dotnet test tests/Scheduler.Tests/Scheduler.Tests.csproj -c Debug -p:Platform=x64
dotnet test tests/Scheduler.Tests/Scheduler.Tests.csproj -p:PortableTests=true
```

Set `Scheduler:ApiBaseUrl` to the HTTPS application root. The Windows identity needs the API's execution policy. Set `Scheduler:EncSourceEnabled=true` for native ENC snapshots and provide the read-only `Connections:S128Connection`. `Scheduler:EncDetectionEnabled` defaults to true when ENC source access is enabled. Enable bathymetric detection independently with `Scheduler:BathymetricDetectionEnabled`. The two `Scheduler:EncDetectionIntervalSeconds` and `Scheduler:BathymetricDetectionIntervalSeconds` settings default to 60 seconds. Run a single cadence owner for each source if there must be exactly one tick per interval. The API coalesces concurrent active scans and stores the successful windows transactionally. Start and stop detection through Scheduler configuration or service control.

Set `Scheduler:CataloguePublicationEnabled=true` on a Scheduler instance with its own `Connections:S128PublicationConnection` providing write access to the ElectronicProduct surface and attachment tables. Once the trusted IC-ENC mailbox has durably accepted both exact live deliveries, the writer obtains the immutable pair from the API, verifies the lease and writes S-128 idempotently by package ID. It confirms the write with the API, which reads both published surface rows before retiring the candidates from SQL. Simulation closes in SQL. A crash or failed SQL confirmation for a live package leaves acceptance pending. The next lease retries the same package and its attachment identity prevents a second publication.
