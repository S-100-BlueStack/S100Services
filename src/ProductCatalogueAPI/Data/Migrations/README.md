# ProductCatalogue System database

Run `Create-All-Tables.sql` once against a fresh ProductCatalogue System database. The API account owns its workflow operations. Scheduler needs access to ProductCatalogue API routes and the execution resources for its enabled jobs.

`Clear-All-Tables.sql` resets the schema's rows in foreign-key order. Use it only on an explicitly selected disposable development database with both services stopped.

| Table | Purpose |
| --- | --- |
| `Product` | Stable dataset identity shared by its specification tracks. |
| `ProductExportTrack` | One operational state and version fence per dataset and specification. |
| `ProductExportTrackFreezeHold` | Per-track operator holds. Its separate row preserves the version fence of a paused candidate. |
| `ProductRevision` | Exact candidate edition, update and immutable source YAML. |
| `ProductArtifact` | Immutable binary artifacts and metadata. |
| `ProductDelivery` | Exact delivered revision, exchange set, job, transfer outcome and independent distributor decision. |
| `ProductStateHistory` | State transitions and version history for an export track. |
| `ProductHistoryEvent` | Structured operation events keyed by their operation ID. |
| `EncPackage` | Active shared ENC snapshot and required members. The S-57 association is optional. |
| `Job` | Queue, execution intent, version fences and current lease. |
| `JobReceipt` | One durable attempt per claim. Completion saves the receipt outcome and result digest. |
| `JobRunState` | Recurring job checkpoints and source-specific replay windows retained when a dataset is blocked. |

The export receipt, reference to the stored exchange set, product transition and validation job commit together. The final required distributor acceptance and authoritative application job also commit together. The S-128 write uses its own edit transaction and an attachment identity. The API verifies authoritative versions before closing the SQL candidate.

The schema includes S-102 detection, producer and transfer job kinds in the existing Job table.
Paired ENC delivery pause and its optimistic concurrency version are stored on the current
EncPackage. Use this branch's create script for a fresh development System database.
