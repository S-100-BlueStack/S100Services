# ProductCatalogue System database

1. Stop workers and the API for the development cutover. Resolve outstanding live transfers and accepted registrations in their original environment first. Keep the previous database intact.
2. Select a new, empty SQL Server System database and execute Create-All-Tables.sql once. This creates only operational tables, keys and indexes. No previous schema or data is imported.
3. Set Connections:SystemConnection to the protected connection file for that database. Grant the API the required table read/write and transaction-owned application lock permissions. The API's S-128 reader uses a separate connection.
4. Start the API and verify GET /packages against S-128, including idle packages, standalone S-102 and incomplete ENC mappings (which cannot export or publish). Start matching Scheduler and producer builds only after reviewing the effective delivery profiles.

Package and Product retain identity across exports. Candidate preserves attempts, with one open attempt per Product. EncSnapshot stores a shared source and membership. CandidateArtifact, CandidateDelivery and PackageHistory retain evidence. Job and JobReceipt track execution separately from production state. JobRunState and PendingObservation preserve detector boundaries and deferred work. Package.source_through_utc records the latest admitted ENC source cutoff, scan_through_utc tracks eligible inspected ranges, and live_replay_from_utc retains unpublished simulated work. Neither registration nor rejection advances the source cutoff. The authoritative S-128 database must not be reset.

The API uses a database-scoped transaction lock to serialize workflow changes across hosts. Keep external work outside these transactions. Benchmark contention and large artifact handling before scaling out. A SQL transaction cannot commit an S-128 edit.

The SQL tests require an isolated SQL Server explicitly authorized for disposable database creation and removal. Only in that test environment, supply PRODUCTCATALOGUE_DPC_SQL_TEST_CONNECTION targeting master. Each test creates and removes its own uniquely named database. Never configure a shared production server for this suite.
