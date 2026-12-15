# ProductCatalogue production readiness

## Batch 5 • 15 December 2026

These entries use the backend production readiness identifiers. The frontend hardening review uses a separate numbering scheme.

| Finding | Status | Implementation and outstanding work |
| --- | --- | --- |
| PC-011 | Implemented – verification pending | The operator sends the observed revision set for candidate changes. Verify replacement, concurrent requests, stale rejection IDs and recovery against an isolated SQL database. |
| PC-015 | Partially resolved | The backend reports build progress, acceptance, catalogue attempts and package holds. The frontend owner still needs to map the additional status values and check filters and labels. |
| PC-018 | Partially resolved | Job responses expose exact delivery evidence. The frontend owner still needs to distinguish receipt success from transfer, acceptance and registration in notifications. |
| PC-022 | Implemented – verification pending | The original S-102 version rule already required edition ≥ 0 and update 0. First hold now checks fresh S-128 metadata. Verify existing holds, active work and stale metadata on Windows. |

PC-005 remains open for external acceptance ingestion. PC-016 stays with the bathymetric detection owner.

## Operator contract

Use the action owner from the status or detail response. Echo its opaque ActionSnapshot in X-Action-Snapshot for Publish, Discard, Validate and CatalogueDataset. The root value covers the ENC package including both revisions. A standalone discard uses the member value. S-102 owns its own value. A missing or replaced snapshot cannot start these operations. On HTTP 409, refresh and ask the operator to review the current candidate before resubmitting. Never refresh the token silently on retry.

CatalogueDataset remains bodyless. An already completed operation can return 204. An exact active catalogue request can return its existing job even though no new action is offered. Acknowledgement uses exact rejected delivery IDs on the discard route. Transfer recovery retains the original job, dataset, specification and delivery IDs. Hold, Release and Export target the current resource. Pause and Resume use package-wide Hold and Release. Existing S-102 holds can be released without initializing a new catalogue base.

Deploy the popup request forwarding with the API. Other clients must forward the same observed value. The older uploadProduct and exportRollback helpers have no active popup call site in this snapshot. Before reusing them, pass the value from the reviewed selection through confirmation.

## Reading workflow evidence

ENC package status adds Exporting (9), Validating (10), Exported (11) and AcceptedForDistribution (12). A partial acceptance remains InTransit until every required member is accepted. Check member states for mixed outcomes. A package pause is also available as Paused. An accepted member exposes CatalogueJobState and DeliveryMode. A missing catalogue attempt is not proof of completion. S-102 adds Exported (12), Validating (13) and Lifecycle alongside its separate Held, DeliveryStatus and DeliveryMode fields.

GET /jobs and GET /jobs/{id} include Deliveries by original job, delivery and revision. An empty list supplies no transfer evidence. Sending means reserved and requires reconciliation if execution ended. NotDelivered confirms a failed handoff. Uncertain needs verification. Delivered awaits a decision. Accepted and Rejected describe decisions. Check every member, including prior jobs for a partial resend. Simulation records synthetic outcomes and cannot establish an S-128 write. Succeeded retains its receipt meaning.

Operational health counts distinct export tracks. A paused pair contributes two held tracks and a paused single-member package contributes one. Direct and package holds on one track count once. Processing includes detected changes, compilation, exported work and validation. AwaitingIcEnc counts InTransit. AwaitingCatalogue counts accepted tracks. These categories can overlap with holds. Distribution counts live delivery records within the reporting period, and report totals count artifacts.

## Verification

Run the API test project on a Windows .NET 10 host with the project's ArcGIS dependencies. Use disposable SQL databases for the HTTP and repository integration suite. Verify status against an S-128 test catalogue and exercise both package sizes, stale snapshots, partial delivery, simulation and catalogue recovery. The JavaScript suite cannot establish backend correctness.
