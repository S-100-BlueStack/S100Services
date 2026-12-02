# ProductCatalogue Scheduler

The Scheduler hosts Windows Service execution slots. It submits a periodic ENC source scan tick when enabled and polls the API for work. Windows authentication must grant its service account the API's `productmanager:execute` policy. Each slot claims a job, verifies the lease, runs the implementation and submits a receipt. A renewal uses the same verify endpoint. The worker logs claim, verification, execution, heartbeat, receipt submission and final attempt status. Executors return prepared results; the worker submits the result or a bounded fallback failure receipt during finalization. A process kill or unavailable API cannot guarantee a receipt: the API recovers the expired lease on a later claim. If a native operation does not stop after cancellation, the worker exits without releasing a potentially active writer lease early.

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
| `Scheduler:PublicationEnabled` | Runs live distributor transfer. Configure the `SendToIcEnc` FTPS settings on Scheduler and separately enable live publication on the API. |
| `Scheduler:CataloguePublicationEnabled` | Applies accepted revisions to S-128 with the dedicated `Connections:S128PublicationConnection` writer connection. |
| `Connections:S128Connection` | Read-only S-128 catalogue and ENC source path for the Scheduler. |

Configure the compiler and validator on Scheduler using the existing `S100Compiler`, `S100Mapper`, `S57Compiler`, `ArtifactsPath` and SevenCs settings. The Scheduler uses the API for artifacts, receipts and checkpoints.

Normal publication is initiated through the API. An uncertain transfer stays protected until an operator verifies provider intake and confirms that the original worker has stopped. If authoritative application succeeds and its SQL receipt is lost, the replacement attempt checks the exact S-128 version and attachment before completing the same revision.
