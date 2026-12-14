# Paired ENC export smoke test

## Set up one disposable pair

1. Build on Windows x64 with .NET 10, the matching ArcGIS Pro/CoreHost runtime and the organizational S100Framework feed. Restore `ProductCatalogue.slnx` from the full checkout and build with `dotnet build ProductCatalogue.slnx -c Debug -p:Platform=x64 --no-restore`. Use the checkout's `build/ArcGisPro.props`. The context ZIP omits that file, private settings and compiler assets.
2. Create a fresh disposable System database and apply `src/ProductCatalogueAPI/Data/Migrations/Create-All-Tables.sql` as its owner. The job queue uses `dbo.Job` and the attempt ledger uses `dbo.JobReceipt`. Set the API's `Connections:SystemConnection` to the connection-file path and give its identity the required System SQL access. No System SQL grants are needed by Scheduler or the external DPC.
3. Pick one exact S-101 dataset name with one S-57 target in S-128 `ProductMapping`. Verify that both rows expose their explicit published edition and update, that the API identity can read the S-128 surface and that there is no Hold, active export, in-transit delivery or paused package. Starting from a fresh System database, use `GET /products/{S101}/status` and confirm both members in `Data.Package`. For an unpublished dataset use catalogue version `0/0`; an existing published dataset needs readable prior S-128 YAML attachments if archive evidence requires a removal membership check.
4. Configure API and Scheduler `Connections:S128Connection` as their own readable S-128 connections. Use an absolute Scheduler path. Verify the Scheduler account can open the S-101 connection referenced by the S-128 `configuration` row for `S-128.NuvionPro` / `ProductCatalogue`. The manual snapshot still reads source edits. Point, pointset, curve, surface, featuretype and informationtype must expose the required archive history. Check access and licensing under the actual Windows Service account, including any network paths and the account's profile used by CoreHost.
5. On the API configure `Policies` to the Windows SID policy file and enable Windows Authentication in IIS. The Scheduler's authenticated Windows **primary SID** must appear in `productmanager:execute`. Give the operator `productmanager:manage` for test exports and `productmanager:access` for inspection and artifact downloads. Run Scheduler under the configured service identity and recycle IIS/Scheduler after changing inherited environment settings.
6. Configure Scheduler as below. Set `ArtifactsPath` to the absolute directory holding `101_FC_2.0.0.xml`, `pipeline-S101-S57.yaml` and its relative mapping files. Set `S100Compiler:ExecutablePath`, `S100Mapper:ExecutablePath` and `S57Compiler:ExecutablePath` to the installed executables if the Program Files defaults differ. Verify read and execute access and required compiler runtime settings from the service account. Give that account a writable service temp directory. Set `productcatalogue_7cs_credentials` to the existing encrypted credential and provide its `productmanager_encryption_key` to that process. The decrypted format is `userId::password`. Verify DNS, TLS and provider entitlement for the endpoint configured by `SevenCsService`. Keep publication and the mailbox disabled for this test.
7. On the API, verify the host and any proxy accept the body sizes required for the selected dataset. The managed caps are 256 MiB for JSON and 512 MiB for the whole multipart `PUT /jobs/{id}/receipt` request, including the envelope. Result uploads allow at most ten parts. IIS request filtering separately defaults to 30,000,000 bytes. Merge the request limit into the deployment's existing IIS configuration if the smoke cell exceeds it. Keep the application defaults for individual routes. Ensure the API service account can write its multipart temp directory (`ASPNETCORE_TEMP` if configured).

```powershell
$env:Scheduler__ApiBaseUrl = 'https://your-iis-host/your-api-app/'
$env:Scheduler__EncSourceEnabled = 'true'
$env:Scheduler__EncDetectionEnabled = 'false'
$env:Scheduler__EncExecutionEnabled = 'true'
```

Set these values in the service's effective configuration when running through SCM. PowerShell process variables apply when launching `dotnet run --project src/Scheduler -p:Platform=x64` from that session. `EncDetectionEnabled=false` skips the built-in `DetectEncChanges` slot and retains the export and validation slots. A manual dry-run leaves the detection checkpoint untouched.

For a deployment that needs the full ENC upload cap, the IIS nesting under `configuration` is:

```xml
<system.webServer>
  <security>
    <requestFiltering>
      <requestLimits maxAllowedContentLength="536870912" />
    </requestFiltering>
  </security>
</system.webServer>
```

## Run the manual path

Leave Scheduler stopped for the first call if you want to observe the initial `Pending` state. Use the HTTPS application root, including the trailing slash. PowerShell uses the caller's Windows credentials:

```powershell
$api = 'https://your-iis-host/your-api-app/'
$s101 = 'REPLACE_WITH_EXACT_S101_DATASET'
$name = [Uri]::EscapeDataString($s101)
$export = "${api}packages/$name/exports/dry-run"
$response = Invoke-WebRequest -Method Post -Uri $export -UseDefaultCredentials
if ($response.StatusCode -ne 202) { throw "Expected 202, received $($response.StatusCode)" }
$snapshot = ($response.Content | ConvertFrom-Json).jobId
Invoke-RestMethod -Uri "${api}jobs/$snapshot" -UseDefaultCredentials
```

Start Scheduler. Poll `GET /jobs/{snapshot}` and `GET /jobs?packageName={S101}` for package and member jobs. Package actions take the canonical S-101 name. Supply the package ID from `GET /products/{S101}/status` when you need to require the same build you inspected.

| Step | Expected result | First check if it fails |
| --- | --- | --- |
| Manual request | `202`, `jobId`, and `Location` under the API application path. `GET /jobs/{id}` shows the `ExportDataset` snapshot job. | `401` Windows Authentication or credentials, `403` manage group SID, `404` S-101 catalogue name, `409` exact mapping/published version/Hold or active candidate eligibility, `500` API exception and System SQL/schema. |
| Source build | the `ExportDataset` snapshot job runs and succeeds. Two `ExportDataset` member jobs exist. Each compiler plan has its own revision, expected published edition/update and target edition with update 0. Both receive the same persisted source YAML. | Pending with no claim suggests disabled source slot or Scheduler API connection. Look in Scheduler startup logs for CoreHost, S-128 and source connection issues. A source attempt failure points first to archive history, source access, or required prior membership attachments. |
| S-57 compiler | The job succeeds and stores one `ExchangeSet` for the S-57 revision. The member reaches `ReadyForDistribution`. No `ValidateDataset` is queued for S-57. | Mapper/compiler launch, mapping rules, executable permissions and version in S-57 DSID. The edition can differ from S-101. |
| S-101 compiler | The job succeeds. The exact S-101 revision receives `ExchangeSet`, `CompilerIndex` and `CatalogueSignature`. The same SQL commit puts S-101 in `Validating` and creates the validation job. | Compiler feature catalogue, index/signature and XML edition/update. HTTP `400` suggests malformed or mismatched output. HTTP `413` or IIS `404.13` suggests request limits. A server failure rolls the transaction back, including the artifact inserts. |
| SevenCs | The validator claims `ValidateDataset`, downloads the compiler's exact stored exchange set, restores the exact S-101 base cell and uploads its outcome. Both zero and nonzero critical counts finish the job as `Succeeded`. S-101 becomes `ReadyForDistribution` for zero and `Error` for nonzero. A critical result has downloadable diagnostics, with the summary as a fallback if the provider files are unavailable. | Check the validation claim and exchange-set ID, the network/entitlement under the Windows Service account, and the Scheduler provider and HTTP status logs. A failed execution leaves the exact candidate in `Error`; an explicit validation request creates a new job. |
| Artifact download | `GET /artifact?revisionId={revisionId}` shows the exact revision's files. `GET /artifact/{artifactId}/download` returns the bytes. Hash the output with `Get-FileHash -Algorithm SHA256` and compare with the artifact metadata. | Check baseline access, the requested revision/artifact GUID and API System SQL access. For validation files, `GET /products/{S101}/artifacts/history` also provides revision and artifact IDs. |

Use `GET /products/{S101}/status` to inspect `Data.Package.S101.Status` and `Data.Package.S57.Status`. The package aggregate can remain Idle while a member is exporting or validating. For an artifact lookup without diagnostic history, the exact revision is present on the worker claim's `EncMember.RevisionId`. In the disposable database, it can also be found by the compiler job ID with `SELECT revision_id FROM dbo.Job WHERE job_id = @CompilerJobId AND job_type = 2`.

The automated HTTP test uses a local Kestrel host, synthetic S-128 versions, test authentication and a new SQL database per test. On Windows, with an authorized disposable test server connection to `master`, run:

```powershell
dotnet test tests/TestProductManager/ProductCatalogue.API.Tests.csproj -c Debug -p:Platform=x64 --filter 'FullyQualifiedName~ManualEncExportHttpTests|FullyQualifiedName~ScheduledEncExportSqlTests|FullyQualifiedName~ScheduledArtifactSqlTests'
dotnet test tests/Scheduler.Tests/Scheduler.Tests.csproj -c Debug -p:Platform=x64 --filter 'FullyQualifiedName~SevenCsExportValidationTests|FullyQualifiedName~S57ExchangeSetOutputTests|FullyQualifiedName~SchedulerSettingsTests'
```

Set `PRODUCTCATALOGUE_DPC_SQL_TEST_CONNECTION` for the first command. The first suite tests successful and critical outcomes, validation enqueue rollback, a failed attempt followed by a new job, stale leases and artifact downloads. With native tools, use a known clean S-101 fixture and a known critical fixture. To rehearse provider unavailability, temporarily disrupt SevenCs access in the isolated Scheduler host and restore it after the job fails, then send `POST /datasets/{datasetName}/validations?productSpecification=S-101` for an eligible `Exported` candidate. The new job ID must differ while the exchange-set identity remains unchanged.

To check the fence manually in a disposable environment, stop the Scheduler validator before claiming one pending validation through `PUT /jobs/claim` using the Scheduler identity, with `{instanceId,requestId,capability:"ValidateDataset"}`. Keep the returned lease. Use the operator identity to cancel that job with `PUT /jobs/{id}/cancel`. As the Scheduler identity, submit a valid multipart validation result with the original `instanceId`, `operationId`, `leaseId`, `validationPassed` and a `ValidationDiagnostic` file to `PUT /jobs/{id}/receipt`. Expect `409` and the same artifact list, with no transition to `ReadyForDistribution`. Allow the next poll after lease expiry to settle cancellation. A replay of an already accepted exact receipt can return `200` without any state change or file writes.

## Detector and operator checks

For normal detection, submit the leased archive observations with `PUT /jobs/{id}/receipt`. Check that one accepted receipt changes the eligible tracks to ChangesDetected, queues exactly one shared export and advances the watermark. Replaying the same receipt returns the committed result. A held or busy package retains replay evidence so changes can be reprocessed when it becomes eligible.

An operator can inspect or re-request an eligible detected export with `POST /packages/{packageName}/exports`. Use the canonical package or dataset name. The API pins the exact build or revision for execution. See the [API workflow routes](../README.md#public-workflow-requests) for the current paths and role requirements.
