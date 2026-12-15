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
| `JobRunState` | Recurring checkpoints, source replay windows and throttled worker observations named `Capability:<job type number>`. |

The export receipt, reference to the stored exchange set, product transition and validation job commit together. The final required distributor acceptance and authoritative application job also commit together. The S-128 write uses its own edit transaction and an attachment identity. The API verifies authoritative versions before closing the SQL candidate.

The schema includes S-102 detection, producer and transfer job kinds in the existing Job table.
Paired ENC delivery pause and its optimistic concurrency version are stored on the current
EncPackage. Use this branch's create script for a fresh development System database.

## Job recovery

The API checks up to 32 expired leases every 30 seconds using SQL UTC. Publication stays single-attempt. Reconcile any unresolved Sending or Uncertain deliveries against the distributor before resubmission. Accepted work uses CatalogueDataset and the original evidence.

Pending jobs report Busy for a live lease of the same type, RecentlyObserved for a poll recorded in the last five minutes, or NotRecentlyObserved. Polls are recorded while work is pending. These observations cannot establish worker health. LongPending starts five minutes after the job is due.

Every two minutes the API checks cached S-128 differences. The normal cache refresh is hourly. Forward changes require a fresh read and a protected SQL update. Regressions, busy tracks and reserved candidates require investigation. S128_BASE_RECONCILED records both versions without retiring source observations. SQL and S-128 commit independently.

Use the API-projected Export action for an exhausted detector snapshot. Validate permits a manager to POST to `datasets/{datasetName}/validations?productSpecification=S-101` after exhausted validator infrastructure failure. The API resolves the current package and fences the stored S-101 exchange set against its exact revision and current S-128 bases. Critical findings require product correction.

Deploy the API and contracts before the Scheduler. No additional schema migration is required after _001.
