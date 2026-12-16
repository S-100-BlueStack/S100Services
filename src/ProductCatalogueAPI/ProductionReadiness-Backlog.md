# Production readiness after Batch 5.5

Pending means that the implementation still needs integration evidence. The portable tests exercise policies. They cannot establish production readiness across SQL Server, the Scheduler and the authoritative stores.

| ID | Status | Evidence still needed or owner action |
| --- | --- | --- |
| PC-001 | Pending | Interrupt one ENC transfer and exercise reconciliation, partial repair and publication with the accepted peer protected. |
| PC-002 | Partial | Deploy the external S-102 producer against the verified lease and candidate contract. Exercise positive and negative receipts. |
| PC-003 | Pending | Read back issue date, navigation flag, edition and attachment digest from an actual S-102 test registration. |
| PC-004 | Pending | Lose the HTTP response after each native commit and prove that retry verifies the same candidate identities without another delivery. |
| PC-005 | Partially resolved | Authorized operators can record a verified live notice. Automatic external acceptance ingestion still requires provider infrastructure. |
| PC-006 | Pending | Stop all workers. Verify independent lease expiry on two API hosts, cancellation and ownership during failover. |
| PC-007 | Pending | Verify observations survive repair of just the rejected member, including edits after the retained peer's cutoff. |
| PC-008 | Pending | Test idle membership moves, blocked remaps and authoritative version changes against concurrent real catalogue refreshes. |
| PC-009 | Pending | Check bounded backoff and permanent failures against the actual compiler, validator and publication writer. |
| PC-010 | Open, frontend | Check integrated Windows authentication and access-denied behavior with the updated consumers. |
| PC-011 | Pending | Exercise simultaneous conditional commands and profile changes over HTTP. The package rules include the observed delivery mode and current identities in the precondition. |
| PC-012 | Pending | Verify development simulations never contact the distributor or write S-128, including interrupted registrations. |
| PC-013 | Partial | Confirm independent live and simulated profiles, especially configuration changes during handoff and recovery. |
| PC-014 | Partial | A trusted S-102 verifier must bind the exchange set and report to the reservation. Missing verification blocks positive admission. |
| PC-015 | Open, frontend | Use the new package lifecycle, hold and availableActions contract. |
| PC-016 | Open, bathymetric detection owner | Assess historical object identity and source changes that the footprint comparison can detect. Detection implementation unchanged. |
| PC-017 | Open | Large file inputs, receipts and registration bundles buffer bytes. Measure peak memory and lock times during concurrent operation. |
| PC-018 | Open, frontend | Show worker completion, provider receipt, acceptance and registration as separate facts. |
| PC-019 | Deferred | Scheduler uses authenticated HTTP. Contracts and native source still share the checkout. Plan versioned distribution when repository separation starts. |
| PC-020 | Partial | Run the Windows x64 build, full test projects, opt-in SQL tests and isolated native and provider workflows. |
| PC-021 | Pending | Superseded services, execution models, SQL and tests were removed. Verify solution builds and deployment discovery in a clean Windows checkout. |
| PC-022 | Pending | Test new S-102 holds against a fresh catalogue, including edition zero, nonzero update, unavailable catalogue and release of an existing hold. |
| PC-023 | Pending | Simulate loss of the one-time transfer preparation response. Verify expiry requires reconciliation before a second handoff. |
| PC-024 | Build check pending | Removed the detached ValidationEmailReplay executable and obsolete project references. Confirm no deployment job still invokes it. |
| PC-025 | Regression covered, HTTP check pending | A missing decision could default to acceptance in the new request model. Require an explicit named decision and exact edition and update. Confirm malformed requests fail binding over HTTP. |

The persistent PackageId spans many attempts. ENC native evidence therefore keys an application by the S-101 and optional S-57 candidate identities and the source, index and signature digests. Include two consecutive editions of one package in the PC-004 test.
