# System database setup

Use `Create-All-Tables.sql` once in an empty ProductCatalogue System database. The database owner selects the target and runs the entire script. It creates the workflow, history, artifact, delivery, mailbox and Scheduler job tables in one transaction. The API account needs access to those tables. Scheduler uses only the API and has no System database grants.

The branch uses a fresh database. There are no incremental upgrade scripts. `Clear-All-Tables.sql` is a development reset scoped to the ProductCatalogue tables. Stop ProductCatalogueAPI and Scheduler before resetting a disposable database.
