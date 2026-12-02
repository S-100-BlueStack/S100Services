# System database setup

Use `Create-All-Tables.sql` once in an empty ProductCatalogue System database. The database owner selects the target and runs the entire script. It creates the workflow, history, artifact, delivery, mailbox and Scheduler job tables in one transaction. The API account needs access to those tables. Scheduler uses only the API and has no System database grants.

The branch uses a fresh database. There are no incremental upgrade scripts. `Clear-All-Tables.sql` is a development reset scoped to the ProductCatalogue tables. Stop ProductCatalogueAPI and Scheduler before resetting a disposable database.

## Scheduler persistence

| Table | What it owns |
| --- | --- |
| `ScheduledJob` | One row per job. `job_type` is the stable `ScheduledJobType` discriminator, and the API exposes it by name. The row owns queue state, retry policy, a typed JSON payload when needed, and enqueue idempotency through `work_key` and `enqueue_request_id`. |
| `ScheduledJobAttempt` | One row per lease, linked to the job. The row starts with the claim identity and may store a per-lease execution context. Completion, failure or expiry fills in the receipt. An accepted result can include the SHA-256 digest used to check a replay. One job can have several attempts and receipts. |
| `IcEncMailboxPage` and `IcEncMailboxPageMessage` | Staged mailbox cursor changes and durable accounting for every declared message on a page. An attempt can have multiple pages. The cursor advances only when every message on the current page has been accounted for. |

ENC compiler and validation jobs link to their exact `ProductRevision` and record their expected track row version. The payload supplies the independently reserved published edition and update. The revision supplies the candidate version and owning track. Validation also links to the exact `ProductArtifact` with a foreign key that requires the artifact to belong to that revision. The compiler receipt, artifacts, and validation admission still commit together. The package GUID provides history and job list filtering after the active package is retired.

Workflow JSON is for values used by one execution type. The queue's state, claim identity and revision/artifact relationships remain columns so SQL can constrain or index them directly.
