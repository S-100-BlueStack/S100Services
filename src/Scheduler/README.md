# ProductCatalogue Scheduler

The Scheduler hosts Windows Service execution slots. It submits a periodic ENC source scan tick when enabled and polls the API for work. Windows authentication must grant its service account the API's `productmanager:execute` policy. Each slot claims a job, verifies the lease, runs the implementation and submits a receipt. A renewal uses the same verify endpoint.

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
