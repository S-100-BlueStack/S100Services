# ProductCatalogue job ownership

The previous candidate left many workflows on the legacy worker hosted by the ProductCatalogueAPI project. The final architecture has one background job host, Scheduler. ProductCatalogueAPI owns state, evidence, and authoritative S-128 writes. A Scheduler job calls the API to apply a workflow decision and performs provider calls on the execution host.

The current increment moves Graph polling and reconciliation dispatch. The full cutover remains open.

| Work | Execution location after the corresponding Scheduler capability is enabled |
| --- | --- |
| Bathymetric detector scaffold | Scheduler. Nonempty scheduled detection remains blocked. |
| ENC compilation and SevenCs validation | Scheduler for the prior opt-in paired new-edition path. |
| Graph validation mailbox | Scheduler fetches Graph pages and messages. The API persists evidence and applies the existing acceptance policy. |
| Product-history and accepted-package reconciliation | Scheduler claims and dispatches each recurrence. The API applies idempotent reconciliation to its own history and S-128. |
| ENC archive detection and snapshot preparation | Legacy worker. These jobs still need a Scheduler migration. |
| Remaining export or discard operations, simulated sends and live IC-ENC transport | Legacy worker. These jobs still need migration before retiring Hangfire. |

## Baseline

Apply this delta on the candidate reconstructed from ProductCatalogue-Context-20261201-092136940-5f594c15.zip, then S100Services-20261201-093644-cccf9395.zip, then S100Services-20261201-101640-924fc6c5.zip. The preceding 61-path change set was reconstructed and checked against its manifest. The BAT stages only this delta and does not change application configuration or start services.

## Mailbox behavior

- The Scheduler certificate stays on the execution host. With the new mailbox path enabled, the API and legacy worker register neither the Graph client nor polling synchronizer. The API continues to validate the mailbox identity and incoming decision policy.
- The API reuses the original mailbox key, lookback, cursor, and durable inbound evidence. Each Graph page declares its exact, case-sensitive immutable identities under one live lease. It records relevant original evidence and accounts for unrelated correspondence without storing its body. A cursor can advance only after the API accounts for every identity on the declared page. Failed or expired work retains the previous cursor, and a later attempt deduplicates captured evidence by mailbox key and immutable ID.
- A Graph delta reset retains the original lookback. Page data and cursor tokens stay out of request audit logs. The Scheduler and API must agree on the mailbox and sender trust configuration. The Scheduler cannot replace trust decisions by pointing its Graph client at a different mailbox.
- The API applies previously captured decisions through the same review lock and acknowledgement rules. Application of already persisted evidence is an API-owned idempotent workflow. The Graph job has one execution slot and a bounded poll, independent of compiler and reconciliation slots.
- With Scheduler maintenance enabled, acceptance can still finalize immediately through the owning API service. Any interrupted finalization remains recoverable through the durable acceptance records and the Scheduler recurrence. History retains the UTC quarter-hour schedule and reads the old Hangfire evidence for old jobs. The legacy wrappers remain loadable for pre-upgrade invocations.

## Rehearse the handoff

1. Rehearse on a disposable System database with migration 016 and an isolated validation setup. Run 017_VerifyScheduledMailbox.sql with @ExpectMailbox=0, apply 017_AddScheduledMailbox.sql as the database owner, then verify with @ExpectMailbox=1.
2. Pause the old mailbox and reconciliation execution while swapping binaries. Drain old invocations that are already performing provider calls before starting the new Scheduler slots. Retain the Hangfire store for existing operations and history. Restart the API and legacy worker with consistent configuration.
3. Set ScheduledJobs:MailboxExecutionEnabled and ScheduledJobs:MaintenanceExecutionEnabled on the API and retained worker for the selected handoffs. Set Scheduler:MailboxExecutionEnabled and Scheduler:MaintenanceExecutionEnabled on the Scheduler host. Use the existing HTTPS API URL and dedicated execution SID.
4. Configure the same ValidationEmail:Mode, tenant, mailbox, folder, and trust settings in both applications. In Live mode the Scheduler needs the existing Graph client ID and read-only mailbox certificate. The API keeps dry-run and rollout controls, including ApplyReceivedAfterUtc if it applies live decisions. The new slots stay disabled by default.
5. Verify the three job types in GET /jobs. Confirm the old Hangfire mailbox and history recurrences have been removed from the running worker. Verify the cursor moves only after a complete page, interruption replays from the preserved cursor, and history and package acceptance remain consistent. Operator reconciliation, artifact and product routes are unchanged.

For rollback, stop new Scheduler claims and drain or stop the active Scheduler operations before re-enabling legacy schedules. Keep the existing inbound evidence and committed cursor. Preserve accepted-package records and use the owning API's recovery logic for any interrupted S-128 finalization. Migration 017 is additive to existing business records.

## Verification limits

The focused .NET 10 harness links the changed SQL, API and Scheduler code, with native stand-ins where required. It exercises both new and upgraded schemas, wrong or expired leases, incomplete pages, preservation of the initial lookback, duplicate evidence, simulation without Graph and independent maintenance receipts. A separate fake-provider test verifies Scheduler/API message sequencing and trust-configuration mismatch. Full Windows restore requires the unavailable S100Framework packages. Windows Service and SSO, ArcGIS, actual Graph polling, real IC-ENC transfers and execution of the BAT on Windows were not run.

This increment does not remove Hangfire or the API/Worker process-role split. Do not treat it as the final job-host cutover.
