# DataCatalogue Project Tracker

## Current status and next work

The live scope is [Packages, Processes and Workspaces](FEATURE_WORKSPACE_SCOPE.md).
Use the [architecture](ARCHITECTURE.md), [backend contracts](BACKEND_CONTRACTS.md)
and [backend gap register](DC_API_BACKEND_GAPS.md) for implementation and
integration details.

- Package information, Main Map labels, the native Workspace popup and saved
  automatic Workspace matches are accepted. The meeting entries below record
  their acceptance and remaining follow-ups. Preserve the accepted performance
  and legend work.
- Individual Package history, Windows actor capture and optional AD profiles
  are accepted locally. See the TIMELINE entries below for the user-reported
  commits and checks. Deployed IIS and cross-account directory access still
  need verification. Retention follows the event store.
- DC-DOC-01 was accepted and committed at
  `fa944f3af61c4a98fac0a8cc790a9aa53afbff5b` as reported by the user.
- COMMENT-01 is accepted locally at `18c29ff4aa34dfcc72fbdb7924a20540ee178581`
  as reported by the user.
- DC-ASSIGN-SAVE-FEEDBACK-01 is accepted locally at
  `a7cfd438c169f172a7874faab48da7b6d85507c7`, merged at
  `1e71d17693294cf75d5aa26afcf378cc337e3bda`, as reported by the user.
- DC-MAIN-MAP-PERF-01 was accepted locally and committed at
  `9f5efc23934c0349b1ede2a42d5ca12270091319` as reported by the user.
- DC-MAIN-MAP-SYNC-01 was accepted at
  `7e82018e7f2608af86f3c1c27fde78d8135b0cee` and merged at
  `4b2e7b73f16140d25b99767032301d0e73bfcb5e`, as reported by the user.
- COMMENT-02 v2 passed local testing and was committed at
  `7678ace5a49df95da19a37f7738ce85be53b4cdb`, as reported by the user.
- COMMENT-03 v1 was rejected; v2 passed functional browser acceptance; v3
  presentation was accepted and committed at
  `89e0ed65f5465c5a9cbabdd5f651d611562b87b2`, merged at
  `af4cb616846d4dfc12200e736a375e5aa8b27f35`, as reported by the user on
  2026-11-26. Exact final backend test counts were not supplied.
- DC-DETAILED-POINT-LABELS-01 was tested and committed at
  `299b7241a8b009ce929d102025957b53d2ba24f2`, as reported by the user.
  Both live maps number detailed points in stored point order. Local acceptance
  is user-reported. No separate deployment evidence was supplied.
- DC-QUICK-WINS-DISCOVERY-01 is complete. OWNER-01-DISPLAY was accepted locally
  and committed at `bbf921204b690657949054eaeebd4a9c3b45f2e6`, as reported by the user.
- DC-CREATOR-EDITOR-01 discovery is complete. The user superseded the proposal
  to start with WorkZone ZIP import and approved manual Package creation
  through the current API. The user tested DC-CREATOR-EDITOR-02 v2 and requested
  UX refinements, then visually reviewed v3 and authorized extended AOI drawing.
  CE-02 v4 was accepted and committed at
  `3699e2a8cc7ed4cdf2b86d302d537525d56ebfc5` as reported by the user.
  DC-CREATOR-EDITOR-03 v2 was accepted and committed at
  `74966724e2c1923a39520578f7cd7af5ee282bed` as reported in the handoff.
  The Contract Alignment frontend candidate was rejected. BE-01 v1 failed
  the Windows compile with two CS0104 errors. DC-CREATOR-DUAL-GEOMETRY-01
  integrates both corrections. v2 was rejected during browser testing. The
  user confirmed all v3 drawing tools in the browser. v4 adds completed
  draft history and derives automatic calculation from manual coverage.
  The user accepted and committed v6 with the local 8/12 rem Sketch width
  adjustment at `34d430457d2f442497a9720eed5892423cba2544` on 2026-12-01.
  Deployment was in progress; completion and exact final Windows test counts
  were not supplied. CE-04 was accepted in the local browser and committed
  at `9a6d7adcef4091ebe0a0bc93737c1e5ff3100df3` on 2026-12-01, as reported
  by the user. The baseline includes the local `{ cause: error }` fix. Local
  format/check acceptance follows the project convention for a user-reported
  frontend commit. Exact output and deployment completion are unconfirmed.
  The user accepted the DC-CREATOR-UX-01 v3 sidebar and coordinate guidance.
- PAGE-01-BE-01 was locally accepted and committed on 2026-12-01 at
  `968c7a95a9631659e095f522aec9b7c2bb954efb`, as reported by the user. Local
  checks reported 28/28 focused tests, 438/438 complete backend tests, 6/6
  invariant Danish tests and an API build with the WindowsBase MSB3277 warning.
  Manual API checks covered omitted and explicit empty `q` (34 records each),
  six `harbour` matches, a valid empty Discarded result and 400 for duplicate
  `q`. Deployment and production-scale performance are unverified.
- PAGE-01-FE-01 revised Assignment search and compact Details/History tabs
  were accepted locally and committed at
  `1487857f0c4d3b0993db302eb3442b7cc17043b3`, as reported by the user on
  2026-12-02. Exact local gate output and deployment are unverified. Existing
  Assignment map inspection supersedes standalone PAGE-01-FE-02. A possible
  Notice to Mariners Details tab needs separate relation contract discovery.
- OWNER-01-BE-01 was locally accepted and committed on 2026-12-02 at
  `e30788b9b985611c65d365b12d9cc364b958dccc`, as reported by the user.
  The user reports that OWNER-01-FE-01 was deployed, tested and committed at
  `e85af49b425e3f622177d9523edbef0481359616`. Detailed deployment logs and
  request traces were not supplied.
- The user accepted DC-MAIN-MAP-HOVER-01 v2 locally and reported commit
  `f50314f48a254d46823c28236a9d396c831165d9` on 2026-12-02. The subsequent
  export at `31ac28d0e3424394b81a6f35075d591c90504a3b` supplies the baseline for
  DC-MAIN-MAP-AUTO-REFRESH-01. The accepted hover uses serialized pointer
  coalescing. A lock read that invalidates a focused confirmation returns
  focus to the current opener.
- The user reported local acceptance and commit of DC-MAIN-MAP-AUTO-REFRESH-01
  v2 and the **Claim workspace** wording at
  `4b3fec616e9f92132e6d85cf04d85446cc70a36b` on 2026-12-03. The verified source
  includes the two-minute, visibility-aware catalogue schedule and separate
  scoped lock cadence. The exact local gate output and deployment are unverified.
- The user reported acceptance and commit of DC-WORKSPACE-LOCK-UX-01 at
  `2ad50b25ed34c285f05f8769dd3e45654bc29db1`. The verified baseline contains
  the primary Claim and outlined Release actions and the external confirmation.
- The user reported local acceptance and commit of DC-PACKAGE-EDITOR-BE-01 v5 at
  `95aca675fc76dbe377d81806f71e63e4e3ab1d62`. Deployment remains unverified.
- DC-PACKAGE-EDITOR-FE-01 v4, including the local lint-related history
  assertion correction, was accepted and committed at
  `db1564183e0dd7d390e68c3be13856ccf3d04271`, as reported by the user on
  2026-12-07. The verified source contains the corrected assertion. The
  modal, pencil action, conditional Original tab, compact Modified indicator,
  both History consumers and Package-scoped metadata freshness are accepted.
  Exact final local test output and deployment remain unverified.
- The editing policy follows category across manual and ZIP provenance.
  GeneralSubmission may progressively edit catalogue metadata, Severity,
  descriptions and geometry. Imported professional categories retain local
  Title and Severity edits. Source bytes and references, canonical identity
  and retained History are protected for all categories. Charts and Display
  scale are deferred pending a concrete need. Geometry is a separate save
  in the existing Editor workflow.
- DC-PACKAGE-EDITOR-DESCRIPTIONS-BE-01 was locally accepted and committed on
  2026-12-07 at `7ba2e9a412b61c42a41a7f4cf556cf7dab06c96c`, including the two
  explicit `PackageDescriptionEditEntryRequest` test-construction fixes. The
  supplied Windows x64 API build succeeded with 12 warnings. The user reported
  passing focused and complete C# test runs after correcting the two test
  lines. Exact final counts and deployment remain unverified. Shared
  description writes require accepted DESCRIPTIONS-FE-01, both upgraded
  History consumers, coordinated deployments and retirement of incompatible
  clients. STORE-01 and immutable source retention and authorized retrieval
  remain production dependencies.
- DC-PACKAGE-EDITOR-DESCRIPTIONS-FE-01 Correction 02 v3 was visually accepted
  locally and committed at `32d85c612fab18d7f9a59181fc7172a06bbbea33`, as
  reported by the user on 2026-12-07. The verified source contains the
  Details-aligned wider Editor, directly editable prefilled descriptions,
  exact revision-bound stored HTML retention, Original/Modified, both v2
  History consumers and the accepted freshness and disclosure corrections.
  Local format/check acceptance follows the convention for a user-reported
  frontend commit. Exact final logs and deployment are unverified. Geometry
  was outside the visual acceptance. Shared writes remain gated on compatible
  deployment and retirement of incompatible clients.
- DC-PACKAGE-EDITOR-BE-02 v3 was locally accepted and committed at
  `f309b6f4ea8aa2ae3fb075c3cc47f0673c701f59` (user-reported). Windows
  x64/CoreHost acceptance covered 52 focused geometry tests and 563 backend
  tests. Sparse PATCH, opt-in Original/Modified, the shared Package revision
  and History v3 are present in the pinned source. Deployment remains unverified.
- DC-PACKAGE-EDITOR-FE-02 Correction 04 v5 was accepted and committed at
  `5e290ba6f7f7df665631f5d879b5f7bcb099b2c1`, as reported by the user on
  2026-12-08. The integrated Geometry and Details Editor shares one revision
  and retains independent drafts and Saves. Both History consumers used v3 at acceptance.
  The pinned source contains explicit Detailed geometry More actions and
  active Sketch-scope click handling. Local npm gate acceptance follows the
  user-reported commit convention; exact logs and deployment remain unverified.
  Keep coordinated rollout, STORE-01, immutable source retention and authorized
  retrieval open.
- Editor closure is complete for the requested explanation. The user chose
  a broad Danish explanation for their own understanding instead of a
  colleague-facing document. The architect provided it and the user
  acknowledged it. No separate Editor handover is outstanding; this does not
  establish a newly verified scoped backend diff or deployment.
- DC-ASSIGN-MATCH-PREVIEW-BE-01 is accepted in user-reported commit
  `7fb5a3e2acb48338a6684607352804b997e6b04d`. The user reported a successful
  Windows x64 build and 10/10 focused and 573/573 full backend tests, with no
  skips or failures after correcting the test identity. Verified source intake
  matched nine BE-01 candidate files byte for byte and the exact single-line
  test identity correction in the tenth. Deployment remains unverified.
- DC-ASSIGN-MATCH-PREVIEW-FE-01 was locally accepted and committed at
  `425170a1410f06c99b427a409bfa9ee3f0c4455c`, as reported by the user. It retains
  **Expected Workspace matches** and the gray 14 pt bold Workspace labels.
  Compatible deployment remains unverified.
- JOB-01-BE-01 is accepted and committed at
  `9505e0145dce1dc41d5dcd2ae1bff350c9fc44d6`. The user reported the Windows
  x64/CoreHost projects built and all backend tests passed after changing the
  unsupported History-version expectation from 4 to 5. Final rerun counts
  were not supplied. Deployment remains unverified.
- JOB-01-FE-01 was locally accepted and committed at
  `0e7c7c7e9f19c60c0265f0b64489ee27a628ece4`, as reported by the user and
  verified against the source export. Live status uses conditional writes,
  affected-Workspace readback and History v4 across shared readers.
  Deployment remains unverified.
- DC-PACKAGE-QC-01-BE-01 was accepted at
  `3adb2ba92e764571e46b0eb29efde2b714fb23e0`. The user reported local backend
  and frontend tests passed. Deployment is unverified.
- The user accepted DC-PACKAGE-QC-01-FE-01 and committed it at
  `748b019f412cf36c6a28130d93ad75b76ba5b7f1`. Main Map uses
  Compilation and QC as Work Scope projections of the same catalogue. QC uses
  contextual conditional writes, Pending QC counts, and reason-required rejection
  to Open. Both History views and Discard/Reopen verification request v5.
  Verify coordinated History v5 rollout across all consumers. QC role separation
  and STORE-01 remain separate.
- DC-PACKAGE-QC-01-FE-01-CORRECTION-01 v2 followed
  user testing of v1 and adds explicit list-only Status choices, aligned QC
  actions, recorded Compilation attribution and contextual QC feedback.
  The correction carries the local whitespace-regex lint fix forward.
- DC-PACKAGE-QC-01-FE-01-CORRECTION-02 v3 follows the user's visual acceptance
  of the v2 button alignment and colors. The candidate shares Status between
  the list and Main Map Package AOI overview, pages the list at 25 Package
  groups, enriches active QC feedback through its recorded event, and displays
  browser-local times.
- DC-QC-ACTOR-01 follows the user's deployed observation that QC list rows
  show the compiler B-number while Details and History show name and photo.
  BE-01 was committed as `c27639ee` and merged into `a9da629d`. The 13 accepted
  replacement files were verified at their canonical paths in the source intake.
  Windows x64/CoreHost checks after corrected installation are unconfirmed.
  The accepted FE-01 uses the optional `compilationEventId` and shared Main Map
  profile coordinator for visible QC rows. Automated request evidence used 51
  pending Package groups and measured two initial profile calls, two after
  expanding a group with two uncached accounts, one on each subsequent page
  and zero new calls on a cached page or refresh. No History page was requested
  before Details. The user locally accepted the QC list attribution and
  committed it at `58cfd5605fd5304ba5eccd8533796c36577b52a7`. The distinct
  compiler/reviewer account scenario remains unconfirmed. Deployment is
  pending and coordinated History v5 rollout remains unverified.
- DC-QC-REWORK-PACKAGE-01 is deferred. A future design must settle copied
  content, references, assignment, original Package lifecycle, atomicity
  and retry safety before rejection can create a related rework Package.
- Dated candidate and demo entries retain the state at delivery. Read newer
  acceptance records above those entries for current status.

### Current functional priorities (2026-12-15)

| Priority | Task                                 | Current planning status                                                                                                           |
| -------- | ------------------------------------ | --------------------------------------------------------------------------------------------------------------------------------- |
| 1a       | DC-PACKAGE-EDITOR-DESCRIPTIONS-BE-01 | Accepted and committed at `7ba2e9a4`. Deployment remains unverified.                                                              |
| 1b       | DC-PACKAGE-EDITOR-DESCRIPTIONS-FE-01 | Accepted and committed at `32d85c61` (user-reported). Geometry UI was outside acceptance. Coordinated rollout remains unverified. |
| 2a       | DC-PACKAGE-EDITOR-BE-02              | Accepted and committed at `f309b6f4` (user-reported Windows x64/CoreHost acceptance). Deployment remains unverified.              |
| 2b       | DC-PACKAGE-EDITOR-FE-02              | Accepted and committed at `5e290ba6` (user-reported). Deployment remains unverified.                                              |
| 3a       | DC-ASSIGN-MATCH-PREVIEW-BE-01        | Accepted at `7fb5a3e2` (user-reported Windows x64/CoreHost acceptance). Deployment unverified.                                    |
| 3b       | DC-ASSIGN-MATCH-PREVIEW-FE-01        | Accepted at `425170a1` (user-reported). Compatible deployment remains unverified.                                                 |
| 4a       | JOB-01-BE-01                         | Accepted at `9505e014` (user-reported Windows x64/CoreHost acceptance). Deployment unverified.                                    |
| 4b       | JOB-01-FE-01                         | Accepted at `0e7c7c7e`. History reader superseded by FE-01 v5.                                                                    |
| 5        | DC-PACKAGE-QC-01                     | BE-01 accepted at `3adb2ba9`. FE-01 accepted at `748b019f` per the user.                                                          |
| 6a       | DC-QC-ACTOR-01                       | Locally accepted and committed at `58cfd560`. Deployment and distinct-account verification remain pending.                        |
| 6b       | PAGE-02A                             | BE-01 and FE-01 accepted locally at `8faeebd0` and `a43331d4` respectively.                                                       |
| 6c       | PAGE-02B                             | BE-01 and FE-01 accepted locally at `cbfae380` and `4b6873d1`. Deployment unverified. PAGE-02C parked.                            |
| 7        | DC-ARCHIVE-IMPORT-FE-01              | Accepted including CORRECTION-01 at `760e6c8f` (user-reported). Deployment unverified.                                            |
| 8        | DC-CREATOR-UX-01                     | Accepted v3 at `a2151a59`, merged at `9d23700e` (user-reported). Deployment unverified.                                           |
| 9a       | DC-PACKAGE-REFERENCES-01-BE          | Accepted and committed at `c4728110` (user-reported). Deployment unverified.                                                      |
| 9b       | DC-PACKAGE-REFERENCES-01-FE          | Candidate pending local acceptance; backend-first activation.                                                                     |

Parallel backend work covers STORE-01, Source URI and BIND-02. Other archive
categories and direct integrations remain deferred.

### DC-PACKAGE-REFERENCES-01-BE (2026-12-15)

The backend candidate adds [immutable outgoing Package references](BACKEND_CONTRACTS.md#dc-package-references-01-be---package-references)
at manual and archive creation, including automatic Process bindings.
The user reported local tests passed and acceptance/commit at
`c472811000be40c20d1db4fe6a2be60c21bf31cc` on 2026-12-16. Deployment is unverified.

DC-PACKAGE-REFERENCES-01-FE is a candidate pending local acceptance. It adds
optional ordered reference selection in both Creator modes and bounded,
read-only navigation in Assignment Details. Reference input defaults off;
verify both backend creation modes before enabling it.

DC-PACKAGE-REFERENCES-01-FE-CORRECTION-01 (v2 candidate) addresses the user
browser feedback without changing the accepted backend contract: compact
Creator summary, modal draft selection with debounced catalogue search,
integrated Details hyperlinks and guarded Package-only Back/Forward. The
user reported creation and target navigation worked in v1; the presentation
and return navigation required correction. The user reported the v2 modal,
search, reference summary, hyperlinks and Back/Forward working locally.
DC-PACKAGE-REFERENCES-01-FE-CORRECTION-02 (v3 candidate) aligns the new
management and footer buttons with existing Calcite variants. Final visual
acceptance is pending; broader design alignment remains deferred.

Lifecycle discovery closed without implementation. The demo retains
Compilation **Done** / **No update** and QC **Approved**. No whole-Package
completion state is planned for this slice. The Notice to Mariners viewer
remains parked pending colleague source. PAGE-02C stays parked. Source
Data Management and production API readiness remain future work.

### DC-CREATOR-UX-01 (2026-12-15)

The user reported acceptance of v3 at `a2151a59e33f3b3631e8a0e516a0bbbb299f183c`,
merged at `9d23700ec94fd511f48076ef62d1cd4b4860dec2`. The live
Creator clarifies manual and archive choices, Source link, priority,
AOI (Simple), AOI (Detailed), coordinate input and read-only recovery.
CORRECTION-01 (v2) keeps the reviewed layout, shortens routine hints,
enlarges Creator map tools and adds a fictional example under **Import
archive**. The user confirmed the reduced text and enlarged buttons in v2.
CORRECTION-02 (v3) boxes the fixed category, reserves 16/22 rem for Sketch
and presents a neutral ZIP workflow with a synthetic survey template.
WorkZone remains the only archive format offered by the live Creator.

The user plans to organise the future Process catalogue around operational
processes independently of source systems and archive formats. Current names,
IDs and automatic bindings remain authoritative installation data. Process
configuration and sample initialization remain unchanged.
Deployment remains unverified. PAGE-02C remains parked.

### DC-ARCHIVE-IMPORT-FE-01 (2026-12-14)

The user reported local acceptance and commit of archive import including
CORRECTION-01 at `760e6c8f4e6276fd3ec11b5aa0322903482b177f`.
Deployment remains unverified.
The live [Creator](../src/features/packageCreator/README.md) defaults to
manual creation. WorkZone import uses one repository upload and one Package
creation, then reads stored geometry. Incomplete receipts require explicit
read-only checks or abandonment with a duplicate warning. Test with fictional
archives only. See [operating gaps](DC_API_BACKEND_GAPS.md) before rollout.
PAGE-02A/B remain locally closed. No PAGE-02C work is included.

### PAGE-02 discovery and approved direction (2026-12-10)

The 25-group page bounds rendered DOM. Membership still loads through the
Workspace overview and continuation. At discovery, large catalogues used one
authoritative metadata request per Package. Discovery used the frontend
loader with simulated transport across 2 Workstreams, 33 Workspaces and 20%
extra Pipeline-bound nonmembers.

| Unique member Packages               | 25      | 250     | 2,500    |
| ------------------------------------ | ------- | ------- | -------- |
| Total requests                       | 7       | 257     | 2,552    |
| Individual metadata requests         | 0       | 250     | 2,500    |
| Contextual memberships               | 58      | 563     | 5,625    |
| Uncompressed synthetic payload       | 75 KB   | 610 KB  | 6.04 MB  |
| Discarded membership AOIs            | 8 KB    | 79 KB   | 791 KB   |
| Loader median                        | 5.6 ms  | 42.8 ms | 276.4 ms |
| Local filter, group and count median | 0.09 ms | 0.41 ms | 4.01 ms  |
| Store snapshot median                | 0.41 ms | 1.90 ms | 19.81 ms |

Individual metadata reads account for about 98% of requests in the two large
fixtures. These prior synthetic results have no native IIS, SSO, CoreHost, AD
or browser timing. They exclude profile, History, lock and comment requests.

- **A.** The user reported local BE-01 acceptance and committed
  `8faeebd054163c97a768d28513b754a15d51ecee` with the test namespace import.
  Exact native build, test, body-limit and timing logs are unavailable.
  The accepted FE-01 calls `POST /v1/packages/metadata/batch` for
  authoritative multi-ID loading, with at most 200 IDs per request and two
  concurrent requests per load. It retains the bounded list shortcut,
  guarded detail checks and single-ID read. A required missing ID fails
  verification and preserves last-good state. Deploy BE-01 before FE-01.
  The user reported local FE acceptance and commit
  `a43331d447d8f77cb7e7faa97481074a926b10b2`. Final logs and deployment
  are unverified.
- **B** (2026-12-14) PAGE-02B-BE-01 accepted at
  `cbfae380ad1ec13672d355476d2b6760132e1be3`. The user reported a successful
  Windows x64 build and 614/614 passing tests with two MSB3277 WindowsBase
  warnings. Local HTTP CSV (400 responses, 20 rounds) showed equal normalized
  results. Overview with six memberships fell from 110711 to 107861 JSON bytes.
  The two single-member pages fell from 856 and 843 to 372 bytes each.
  Empty pages and Workspace detail were unchanged. Overview median times
  (default, true, false) were 72.19, 77.41 and 69.17 ms. Page times varied.
  This small dataset does not establish general latency gains. Native hydration
  counters remain unavailable. Payload savings, equality and verified backend
  code justified activation without further native measurements.
- PAGE-02B-FE-01 was locally accepted and committed per the user (short ID
  `4b6873d1`). The verified merge export at
  `4b199ab248cecb6141907acff6a56f1d4fd29b3e` confirms both
  membership routes request `includeAoi=false` on every page. Deploy the
  accepted backend first and verify responses in Network. Rollout is unverified.
  Process/Processes supersedes Workstream/Workstreams for live Pipeline labels
  as of 2026-12-14. Historical entries and the mock Work stream retain their
  original terminology.
- **C** remains parked. It considers server-side filtering and complete-group pagination if
  measurements justify it. Define consistent snapshot semantics, full map
  eligibility and independent Workspace counts before selecting an approach.

#### PAGE-02A-FE-01 controlled comparison (2026-12-11)

The reconstructed fixtures used the same transport and topology for the
baseline and candidate. The client, Main Map adapter, Workspace Overview,
metadata loader and Package AOI loader ran in Node. Context rows, grouped
pages, map eligibility and Workspace counts matched across both variants.

| Unique members | Baseline metadata | Candidate metadata | Baseline total | Candidate total |
| -------------- | ----------------- | ------------------ | -------------- | --------------- |
| 25             | 2 list            | 2 list             | 7              | 7               |
| 250            | 250 detail        | 2 batch            | 257            | 9               |
| 2,500          | 2,500 detail      | 13 batch           | 2,552          | 65              |

At 25 members, an uneconomical projected list used one probe and one
batch, replacing one probe and 25 detail reads. An active mutation guard
on the successful 25-member list required one guarded GET on both versions.
No additional event reads were inferred. The native backend time and load
remain to be measured with local browser acceptance.

The 2026-11-23 first-look proposal for a separate historical entry is superseded.
PAGE-01 searches retained Packages and reuses individual History. Durable
retention and authoritative completed/archived semantics remain dependent on
STORE-01 and agreed lifecycle rules.

## DC-CREATOR-DUAL-GEOMETRY-01 - Explicit coverage and Creator editing layers

**Baseline:** `74966724e2c1923a39520578f7cd7af5ee282bed`.
**Status:** v6 accepted and committed at
`34d430457d2f442497a9720eed5892423cba2544` as reported by the user on
2026-12-01, including the committed 8 rem Simplified AOI / 12 rem Detailed
geometry widths. Deployment completion and exact final Windows checks remain
unconfirmed. Historical delivery sequence: the user reported
a successful API compile on v1 and a test compile failure. v2 added the direct
test reference and was rejected after Rectangle/Square and Circle disappeared.
The user confirmed all drawing tools in v3. v4 added draft Undo/Redo
and derived calculation status. Local v4 browser feedback requested Calcite
history icons and direct drawing tool visibility. The user confirmed
direct tool visibility in v5 and reported excess width and moving history
actions. v6 narrows the docked Sketch allocation by layer and keeps one
Calcite Undo/Redo pair for both active and completed history.

The candidate corrects both ambiguous JSON exception references from BE-01
v1. Supplied coverage takes precedence. Manual calculation requires opt-in
and missing AOI. Calculated imports, Notice and GeneralSubmission
initialization, and geometry replacement keep the projected extent and
fallback policy.

v3 revises Rectangle/Circle completion handling and keeps rejected-drawing
feedback visible. The combined Creator submits a drawn Simplified AOI and
optional details in one request. v4 automatically selects calculation from
valid details when manual coverage is absent and shows a read-only envelope
preview. Independent bounded Undo/Redo histories track completed draft changes.
Sketch still handles Undo/Redo within an active operation. A switch chooses which layer Sketch edits. The
other layer is visible by default and can be hidden. General submission,
conditional validation, field-specific rejections and the five detailed
tools are carried forward from Contract Alignment. Source URI design
remains with the backend owners. Existing Package editing and import UI
remain separate.

## DC-CREATOR-EDITOR-04 - Coordinate entry

**Baseline:** `34d430457d2f442497a9720eed5892423cba2544`.
**Status:** Accepted in the local browser and committed at
`9a6d7adcef4091ebe0a0bc93737c1e5ff3100df3` on 2026-12-01, as reported by
the user. The committed implementation preserves the caught error as
`{ cause: error }`. Exact local gate output and deployment completion are
unconfirmed. The earlier UX deferral is superseded by DC-CREATOR-UX-01.
In Detailed geometry, users can enter bounded WGS 84 DD/DDM Points, one Polyline
or one Polygon with explicit order and row errors. Preview uses a separate
read-only layer and labels source order; Add validates the whole prospective
draft and records one completed history change. The existing geometry and
submission path remains authoritative. See the [Creator README](../src/features/packageCreator/README.md)
for the grammar, limits and interaction. No backend, API contract or dependency
change. DMS, other CRS, file import and existing Package editing remain deferred.

## DC-CREATOR-GEOMETRY-BE-01 - Explicit simplified AOI creation

**Status at delivery:** BE-01 v1 implemented supplied-coverage priority and
explicit opt-in calculation. The user reported a Windows compile failure
at two ambiguous JSON references. The integrated candidate supersedes it.

## DC-CREATOR-CONTRACT-ALIGNMENT-01 - Manual Creator alignment

**Status at review:** Rejected. Its alternative submission modes sent only
the active draft. The integrated candidate carries forward the fixed category
and validation with simultaneous drafts.

## DC-CREATOR-EDITOR-03 - Detailed geometry

**Baseline:** `3699e2a8cc7ed4cdf2b86d302d537525d56ebfc5`.
**Status:** v2 accepted and committed at
`74966724e2c1923a39520578f7cd7af5ee282bed`, as reported in the handoff.
The following describes the CE-03 delivery contract before the backend change.

Creator supports independent AOI and Detailed geometry drafts. Native Sketch
adds point, polyline and polygon drawing. The active mode, feature counts and
create button identify the submitted geometry. At CE-03 delivery the API stored the
ordered point, line and surface groups and computed the saved AOI in the
destination reference. Manual multipart AOI, authoritative readback and
mutation-aware refresh retain the CE-02 behavior.

Verify single-point and axis-aligned fallback storage, ordered point readback
with duplicates, multipart surfaces and Workspace gap membership locally.
Coordinate entry is addressed by CE-04. Editing, import and functional Compilation/QC
remain separate work.

## DC-CREATOR-EDITOR-02 - Standalone manual Package Creator

**Baseline:** `bbf921204b690657949054eaeebd4a9c3b45f2e6`.
**Status:** v4 accepted locally and committed at
`3699e2a8cc7ed4cdf2b86d302d537525d56ebfc5` as reported by the user.

A separate live page lets users enter a source URI, optional reference and
metadata, exact Severity, and a drawn AOI. The existing API
allocates the Package IDs, applies category routing, and returns confirmed
metadata. The Creator reads stored geometry by canonical ID. Assignment list
and Main Map membership refresh through their existing owners.

v3 places the native rectangle sketch, Clear AOI and Fit AOI in the map.
The grouped form exposes priority and description language selectors.
In live Package chips exact Severity zero is shown as Highest priority with
the numeric value available. v4 introduces independent rectangles, polygons
and circles, the bottom-center Sketch toolbar and one dissolved manual AOI
without changing the API payload. Keep native multipart persistence and gap
Workspace membership in the local regression checklist.

Use the [Creator README](../src/features/packageCreator/README.md) and delivered
Review for local steps. The Windows/native AOI target, actual category routing,
IIS route and SSO require local acceptance. Detail drawing and existing-record
editing are separate follow-ups. Archive import is outside this manual slice.

## OWNER-01-BE-01 - Advisory Workspace locks

**Baseline:** `1487857f0c4d3b0993db302eb3442b7cc17043b3`.
**Status:** User-reported local acceptance and commit
`e30788b9b985611c65d365b12d9cc364b958dccc`. The user reported 56/56 focused
backend tests. The initial full run passed 459/460 with an outdated OpenAPI
route assertion. The user confirmed the tests and API after the assertion
correction. The exact final count and deployment are unverified.

The Workspace feature stores a nullable B-number. The scoped lock resource
supports current state, conditional takeover, owner-only release and optional
AD enrichment. Legacy events remain replayable. Package History and retention
follow the existing event store.

## OWNER-01-FE-01 - Live Main Map Workspace lock candidate (2026-12-02)

**Baseline:** `e30788b9b985611c65d365b12d9cc364b958dccc`.
**Status:** This entry records the original implementation candidate. The
user-reported test, deployment and commit above supersede its pending status.

- At delivery, the existing Workspace popup offered Take workspace, Take over with
  confirmation, or Release workspace, based on the dedicated lock read.
- Opening, polling after 30 seconds, explicit Package Refresh and mutation
  reconciliation use the narrow lock resource for the active popup. Opening
  during a pending write to the same Workspace waits for that write's readback.
- Optional directory enrichment uses the B-number while unavailable. Claim time
  is omitted because BE-01 does not persist it.
- Next Main Map slices are Workspace hover and general automatic refresh.
  Lock enforcement, durable storage, History Manager and ArcGIS Pro stay deferred.

## OWNER-01-DISPLAY - Workspace responsibility in the native popup (2026-11-27)

**Baseline:** `299b7241a8b009ce929d102025957b53d2ba24f2`.
**Status:** user-reported local acceptance and commit
`bbf921204b690657949054eaeebd4a9c3b45f2e6`.

- The Main Map popup shows the owner and browser-local claim time from the last
  accepted Overview. A successful Refresh updates open content in place when
  Workspace geometry is reused. The original UTC value remains available.
- `Take workspace` stays disabled. The backend permits takeover and third-party
  clearing. Advisory versus exclusive responsibility, actor eligibility and
  expected-owner/version policy remain unresolved for claim and release.
- No new reads or writes. See [Workspace map ownership and lifecycle](../src/features/map/workspaces/README.md).

## DC-DETAILED-POINT-LABELS-01 - Sequential detailed point labels (2026-11-26)

**Baseline:** `af4cb616846d4dfc12200e736a375e5aa8b27f35`.
**Status:** user-reported local acceptance and commit
`299b7241a8b009ce929d102025957b53d2ba24f2`.

- Both live selected-Package geometry overlays use the shared renderer. The
  backend returns point references in stored order; Notice import appends
  Point/MultiPoint coordinates in source part/feature/coordinate-array order.
  The frontend uses that single point collection, resets numbering at one per
  Package, and does not count AOI, curve or surface vertices. Exact coincident
  display positions share a label listing all their sequence numbers.
- Reuse native label placement/deconfliction on a local label-only FeatureLayer.
  Preserve the existing marker, geometry focus, detail count, selection lifetime,
  overview labels, mock maps and request path. Multipoint anchors are projected
  independently in their source array order. No new API request or contract.
- The original local acceptance checklist compared Notice coordinate lists
  through the importer/storage round trip and both live maps. Source part boundaries
  are not present in the geometry response; per-part numbering or an external
  list order different from the imported array is not inferred. See the
  [Package map README](../src/features/map/packages/README.md).

## DC-MAIN-MAP-SYNC-01 - Main Map synchronization after assignment (2026-11-26)

**Baseline:** `9f5efc23934c0349b1ede2a42d5ca12270091319`.
**Status:** user-reported local acceptance and merge. The notes below describe
the delivered behavior.

- A confirmed or possibly committed binding mutation, or authoritative binding
  readback proving a Pipeline change, invalidates Main Map membership. The next
  accepted return starts one fresh Overview load. Unchanged Home returns do
  not fetch membership. Explicit Packages opens retain their normal reuse policy
  when membership is current and share the dirty load when one is pending.
- A failed or canceled load retains the pending invalidation and previous valid
  snapshot. The existing Retry and Refresh actions use the same load path.
  Package History keeps its independent refresh. A timed-out write can still
  commit after a successful Overview read.

## DC-MAIN-MAP-PERF-01 - Fresh Main Map Workspace overview (2026-11-26)

**Baseline:** `1e71d17693294cf75d5aa26afcf378cc337e3bda`.
**Status:** user-reported local acceptance and commit
`9f5efc23934c0349b1ede2a42d5ca12270091319` (2026-11-26).

- Live Refresh reads the current catalogue through the existing bounded
  Workspace overview. The accepted Jobs load publishes membership and Workspace
  scope from that same read. Healthy first pages require no individual
  membership calls. A null page uses the targeted fallback and overflow continues
  at page two. Startup still shares its initial overview.
- Work Scope, map and list use the same catalogue. Healthy unchanged Workspace
  coverage is retained. The existing Package metadata and scoped AOI reads
  remain separate. Request-count tests cover 29 Workspaces across three
  Workstreams and 100/200 in one Workstream. Actual timings and payload sizes
  require a controlled comparison on the local API.
- The user reported that Refresh went from 34 to 18 requests. The reported Network
  view included Overview, individual Package metadata and geometry calls.
  This is an observation from local acceptance. The synthetic request-count
  tests use controlled fixtures. Metadata scaling and long-running memory
  behavior remain separate measurement questions.

## DC-ASSIGN-SAVE-FEEDBACK-01 - Confirmed assignment Save (2026-11-25)

**Baseline:** `18c29ff4aa34dfcc72fbdb7924a20540ee178581`.
**Status:** accepted locally as reported by the user on 2026-11-26.
The verification notes below describe the original candidate delivery.

- After explicit Save of a changed live Package draft, the existing disabled
  Save control shows a green check and announces **Changes saved** when the
  service confirms the bindings and any draft comments. The check survives
  ordinary refreshes of that Package. A new edit, Package switch or leaving
  Assignment clears it. A later undo does not restore old feedback.
- Initial loads, clean Save calls, rejected or uncertain saves, and read-only
  recovery never set the indicator. The existing draft, recovery and comment
  history paths continue to handle the server outcomes.
- Work checks passed for all 145 focused Node tests. The broad suite passed
  636 tests and encountered the same three missing ArcGIS imports as baseline.
  The npm gate stopped at missing Prettier. Local acceptance covers repeated
  saves, comment-only and mixed edits, refresh and navigation, partial and
  uncertain responses, and the light/dark and keyboard experience. Run
  `npm run format`, `npm run check` and `git diff --check` locally.

## Package comment and assignment status follow-ups (2026-11-25)

- **COMMENT-02:** locally accepted at
  `7678ace5a49df95da19a37f7738ce85be53b4cdb`. V1 was rejected for opening an
  in-flow card and aggregating across Workstreams. The accepted V2 popup
  anchors to its button and uses exact Package–Pipeline binding scope.
- **COMMENT-03:** v2 passed functional browser acceptance on the COMMENT-02
  baseline. Discard submits from its popup with a fresh required reason. Reopen
  is direct or confirmed before a regular binding Save. V1's standalone
  writing and staged Discard were rejected. V3 keeps the read-only viewer
  compact and displays its timestamps in the browser's local time zone.
  V3 was locally accepted and committed/merged as recorded in Current status.

## COMMENT-01 - Workstream binding comments (2026-11-25)

The original implementation uses baseline `fa944f3af61c4a98fac0a8cc790a9aa53afbff5b`.
The user reports successful local tests and browser acceptance, followed by
commit `18c29ff4aa34dfcc72fbdb7924a20540ee178581`.

- The binding event stream records append-only comments with a stable operation
  UUID, authenticated Windows account and server UTC time. Comments survive
  unbind/restore while the event store retains the binding stream. The existing
  Package History includes the actual comment events and optional actor profiles.
- In Package Assignment, the speech-bubble editor shows saved comments and one
  local draft per row. Explicit Save handles newly checked Workstreams first.
  Independent failures preserve unconfirmed drafts. Use **Check saved changes**
  for read-only reconciliation after an uncertain append.
- The in-memory store still loses events and retry identities on process restart.
  Broader binding concurrency (BIND-02), functional QC and persistent contextual
  status remain separate. See the [binding comments contract](BACKEND_CONTRACTS.md#comment-01---process-binding-comments).

## DC-PACKAGE-TIMELINE-04 - Active Directory actor profiles (2026-11-25)

**Authoritative baseline:** `c0e9497d81fc3e2b4acc70416e501117c401b3c3`.
**Status:** accepted locally and committed at `7408bd0bd4a24f767a7364fa975f0a08ac888464`
as reported by the user. The user reports correct display name and thumbnail
in the browser and passing frontend and backend checks. Deployed IIS execution
identity and cross-account profile access remain unverified.

- Retain the original recorded Windows account as authoritative. Show the current
  AD display name and 24 px thumbnail alongside the recorded account in live
  History when available; fall back to the account and a neutral user icon.
  System and legacy unattributed entries remain unchanged. Profiles are current
  directory information, not a historical identity/name snapshot.
- Read a separate authorized profile resource identified by Package and event
  GUID after the history page has rendered. No caller-supplied account search,
  new auth flow, changes to events or writes. Validate identity and image type/size.
- Resolve full domain-qualified accounts by SID within the API's default AD
  naming context; use integrated Windows credentials with signing/sealing and
  no referral chasing. Missing names/photos, other domains, invalid images,
  timeouts or AD errors must not block History or Package mutations.
- Backend cache: 256 entries, positive 30 min / negative 2 min, four concurrent
  lookups with same-account coalescing and a five-second reader timeout. Frontend
  requests up to four unique accounts in parallel for the selected Package;
  abort superseded reads, retry on History Refresh, preserve scrolling/focus.
- Dependency: `System.DirectoryServices` 10.0.13 in DataCatalogueAPI only.
  No profile attributes/photos in the event store or browser persistent storage.
  Preserve ProductCatalogue, Work Scope, map, right metadata and status controls.
- For deployment, verify directory access under the IIS application pool
  identity with a permitted recorded account other than the history reader.
  See [BACKEND_CONTRACTS.md](BACKEND_CONTRACTS.md) and [DC_API_BACKEND_GAPS.md](DC_API_BACKEND_GAPS.md).

---

## DC-PACKAGE-TIMELINE-03 - Attribute history to Windows accounts (2026-11-25)

**Authoritative baseline:** `d453900ffe342354aaf52a628f0b085fd905d6e7`.
**Status:** accepted and committed at `c0e9497d81fc3e2b4acc70416e501117c401b3c3`.
The user reports successful frontend and backend checks after the v2 test
correction, and browser verification of System and Windows account labels.
These are user-reported results, not new test executions.

- Preserve the accepted Package history read, pagination, layout, and request
  lifecycle. No change to authentication, authorization, public mutation DTOs,
  routes, or event store configuration.
- Capture the authenticated request principal's name once at the HTTP mutation
  boundary. Carry the full Windows account through internal commands and services
  into each committed Package/binding event. Initial severity, detailed geometry
  and automatic bindings inherit the initiating creation actor. Restoration and
  removal record their respective actors. Explicit startup sample operations use
  `System`; older events and other internal calls without attribution remain null.
  No inference from the history reader, process identity, request body or logs.
- Add nullable trailing `Actor` fields to the existing six V1 event types; old
  payloads without this property remain valid. No change to aggregate state,
  replay, idempotency, binding identity, event identifiers or timestamps.
- The existing history response's `actor` contains the recorded identity. Display
  the account name/B-number for domain-qualified Windows accounts; keep the full
  identity in the tooltip. `System` and `Actor not recorded` are distinct.
- Decision: keep the current in-memory event store until the planned durable
  Eventuous store is adopted. No separate durable history persistence task.
  When changing stores, the history read must support the new store and retained
  related binding streams. No history retention beyond the current store is promised.
- At this milestone the history view showed the recorded account without
  directory calls. The user's desktop lookup confirmed access to their own
  `displayName` and `thumbnailPhoto`. The subsequent event-scoped profile read
  and local acceptance are recorded under TIMELINE-04 above. That acceptance
  leaves IIS and cross-account validation open.
- Contextual `Done` / `No update`, QC, Workspace ownership/history and archived
  Package discovery remain separate. See [BACKEND_CONTRACTS.md](BACKEND_CONTRACTS.md)
  and [DC_API_BACKEND_GAPS.md](DC_API_BACKEND_GAPS.md).

---

## DC-PACKAGE-TIMELINE-02 - Read committed Package history (2026-11-25)

**Authoritative baseline:** `c4c1dfcbebdb7dd689cf8edf560ddab971786a62`.
**Status:** accepted by the user and committed in
`d453900ffe342354aaf52a628f0b085fd905d6e7`. The user reported testing and acceptance;
this is not an independent .NET test result. TIMELINE-03 extends this read with
write-time Windows actor attribution.

- The accepted individual Package history preview is replaced by an authorized,
  paged, read-only history of actual committed Package and binding events.
  The canonical Package ID identifies history independently of the selected
  contextual Job. Workstream binding events include removed and restored
  assignments. The current in-memory event store indexes related stream identities
  during existing commits; reads snapshot the relevant streams together.
- The new v1 history read projects event IDs, UTC domain timestamps, known event
  types, optional current Pipeline name/ID and exact decimal severity. Raw event
  payloads and geometry are not exposed. The existing access policy applies.
  At this milestone existing events had no recorded actor; TIMELINE-03 adds
  attribution for newly written events. Do not infer historical actors from the
  reader, logs, or current locks. In-memory retention is limited to the process.
- Keep the accepted left-panel placement, medium-weight heading and scroll region.
  Load only when live Details opens; history has its own refresh, retry and older
  page controls. Selection replacement/Back abort obsolete reads. Same-Package
  contextual changes reuse the mounted request lifecycle. Loading, empty and
  failure are distinct; failed refresh can retain labeled previous events. No
  history fixtures, status-derived events, map reads or new mutations.
- ProductCatalogue's history read and safe projection are references only. No
  ProductCatalogue changes, dependency changes or new persistence technology.
- Remaining at this milestone: write-time actor attribution (see TIMELINE-03),
  persistent Job status/history, QC and archive discovery. A separate durable
  history store is explicitly out of scope; history follows the event store's
  retention policy. See [BACKEND_CONTRACTS.md](BACKEND_CONTRACTS.md) and
  [DC_API_BACKEND_GAPS.md](DC_API_BACKEND_GAPS.md).
- Acceptance: deploy matching API first, create and bind/unbind a Package, replace
  its geometry, and inspect real events. Check exact severity, actor fallback,
  independent history refresh/paging, unauthorized/failed requests, rapid selection
  and Back, keyboard scrolling, both themes, and unchanged map/status behavior.
  See the delivery report for executed checks and remaining local verification.

---

## DC-PACKAGE-TIMELINE-01 - Individual Package history design preview (2026-11-24)

**Authoritative baseline:** `5f17bad52469ea464477796c7232751ada99ae10` (explicitly
accepted newer repository commit). **Status:** accepted. The user accepted the corrected heading and reported commit
`c4c1dfcbebdb7dd689cf8edf560ddab971786a62` on 2026-11-25. The following section
records the historical preview; DC-PACKAGE-TIMELINE-02 supersedes it with live reads.

- Live Main Map Package Details displays a compact read-only `History` section
  below status actions and facts. The right Package information overlay remains
  dedicated to metadata. List mode, the historical mock workflow and Package
  Assignment are unchanged.
- The heading identifies a `Design preview` and the notice explicitly states
  that real Package history is not available and the fictional examples are not
  events for the selected Package. Six fixed illustrative entries demonstrate
  newest-first order, timestamp (UTC), event, actor and optional Workstream /
  Workspace context. They never use the selected Package, current user, live
  bindings or temporary status as history data. These examples do not define
  backend event types or a production history contract.
- Browser feedback (2026-11-25): the overall preview layout was well received.
  The History heading was too heavy; the correction uses a scoped medium-bold
  weight (600) and preserves the existing in-flow layout and scroll behavior.
  The user subsequently accepted the correction and committed the preview.
- The history list has a bounded native scroll region with keyboard focus.
  Same-context rerenders restore its scroll position and use existing contextual
  focus recovery. Switching contextual Jobs, leaving Details or losing the
  selection resets the preview; no new selection owner is introduced.
- The reusable presentation list renders plain text and receives display-ready
  entries; the preview wrapper supplies the isolated static fixture. No history
  service, endpoint, requests, persistence, mutations, or mock audit trail are
  introduced. The existing Package metadata, map, Work Scope, QC preview and
  status lifecycles are preserved.
- The next functional stage requires verified authorized Package history reads,
  event semantics, actors/timestamps, context, order and paging/retention as
  applicable. Implement actual loading, valid empty, failure and retry states
  only with the real read lifecycle. An unavailable contract is not an empty
  result. See [DC_API_BACKEND_GAPS.md](DC_API_BACKEND_GAPS.md).
- Acceptance: inspect the layout and scrolling in both themes and at laptop
  heights; test Back, selection replacement, same-context refresh/status changes,
  keyboard focus, and unchanged right overlay, map and request counts. The
  delivery report records actual automated verification.

---

## DC-TERMINOLOGY-WORKSTREAM-01 - Workstream terminology (2026-11-24)

**Authoritative baseline:** `d91b54b2a0cbe1ff00a60f483a5f0f39f5d3a3fc`.
**Status:** accepted. The user confirmed local acceptance and reported commit
`76f1d0a3b7843900d1898c9bc69a3e5568d901e9`, merged at
`5794e66a06f0abab104b20e163df85679efa121c`. Local checks are accepted under the
standing commit convention; no new local run is claimed here.

- Use Workstream / Workstreams for the backend Pipeline in user-facing live Main
  Map Work Scope, Package list/details, Workspace popup, assignment controls,
  accessible names and application-owned messages. Workspaces remain Workspaces.
  The Main Map workflow is Packages; contextual Job identities are unchanged.
- Preserve backend routes, methods, request/response fields, identity, existing
  bindings, storage keys, service names, stable DOM IDs and map/list lifecycle.
  Preserve backend-provided names, opaque IDs and diagnostic text verbatim; do
  not rewrite arbitrary backend error payloads. Historical mock Feature/Work
  stream terminology is distinct and remains historical. The retry label in
  that prototype uses its existing Work stream vocabulary, not the live term.
- The terminology rule supersedes earlier user-facing Pipeline labels in dated
  sections below; technical Pipeline references and historical evidence remain
  valid. No dependency, backend or authorization change.
- DC-PACKAGE-QC-01 design preview is accepted in user-reported commit
  `d038defa009814f60e6c25c660f232a2dce6a722`. Functional filtering and decisions
  were outside that delivery and are covered by the current FE-01 candidate.
- Acceptance: verify both themes, long labels, keyboard/ARIA, unchanged Work
  Scope and contextual statuses, saved Workspace matches, and identical wire
  contracts/request behavior. See the candidate delivery report for actual checks.

---

## DC-MAP-LABEL - Main Map Workspace and Package labels (2026-11-24)

**Authoritative baseline:** `76c268f042dd4b35988c82071bc5e5d2fec2729c` (merge;
312 committed source files verified, including the previously ignored
`src/features/map/packages` modules). **Status:** accepted; the user confirmed
browser acceptance, adjusted the scale limits, updated tests/documentation and
reported commit `26472a59188f61eed632c59abc0e59d2a06e64e9`.

- Live Main Map labels use the existing normalized Workspace display name and
  the `shortId` from the existing paged Package AOI response. Blank/missing
  Package short IDs produce no label; no description, synthetic identifier or
  extra detail read is substituted. The existing Workspace display-name
  normalization (including its existing ID fallback) is unchanged.
- Accepted scale limits: Workspace names from 1:5,000,000 and closer; Package
  short IDs from 1:3,000,000 and closer. Compact dark text with a white halo
  remains legible independently of the chosen basemap/theme. ArcGIS native
  label deconfliction can suppress crowded labels rather than drawing every
  label; tune thresholds and check cross-layer collisions in the browser.
- Existing GraphicsLayers remain the sole coverage/AOI/popup owners. Local
  label-only FeatureLayers have transparent geometry symbols and disabled
  popups, with native polygon label placement for Workspaces and point labels
  anchored at Package AOI extent centers. Package IDs are deduplicated by the
  existing Pipeline union, not by label text. No catalogue request, new
  dependency, backend change, or Package Assignment/mock label change.
- Label publication follows the same generation and visibility snapshots as
  the source graphics. Clear labels immediately on a changed scope, retain
  them on failed same-scope Package refresh, and dispose them on view teardown.
  Status-only recoloring does not recreate Workspace labels. Keep native
  Workspace popups, geometry styling, selection, map controls, information
  overlay and Work Scope behavior unchanged.
- The former missing Package map modules were confirmed excluded by a broad
  NuGet Packages ignore rule and are now present in the authoritative merge
  baseline; this candidate makes no further Git-ignore changes.

**Accepted detail-panel work:** The user approved v2 and reported commit
`6342966632af3774d336b6f7e7d4e85ac0a51cf9`. The earlier candidate-only and
pending-acceptance statements below are historical. The right panel remains
metadata-only; future individual Package history belongs in the **left
Packages detail view**. At that milestone history itself was not implemented;
see the later DC-PACKAGE-TIMELINE-01 design preview entry.

---

## DC-MEETING-02 - Package details, history and QC follow-ups (2026-11-24)

**User-reported accepted baseline:** `a7bd819d46da1e22fcd5dd7036bfc80631a20a91`.
**Meeting:** 2026-11-23. This section records requirements and priorities, not an implementation or new backend contract.

### Accepted work and meeting priorities (historical)

- `DC-MAP-POPUP` / `DC-MAP-POPUP-05`: user accepted the rebuilt native Workspace popup and the v6 header contrast correction in both themes, then reported the commit above. The earlier candidate-only status and pending visual acceptance statements below are superseded. Local checks are accepted on the basis of the reported commit; no new test run is claimed here. At that milestone, the disabled `Take workspace` action and visual `unlock` / `None` placeholder were non-authoritative. See OWNER-01-DISPLAY for the subsequent display slice and OWNER-01-FE-01 for the subsequently accepted lock workflow.
- `DC-MAP-POLISH-01`: accepted in user-reported commit `ce9e71effe8b240625158853b9d4ed6adab98acf`. The Main Map legend is usable for now; its size/placement may be revisited later. The Package Assignment legend and solid orange saved auto-match geometry are accepted. The earlier source-coverage limitation for Package geometry symbols is not a claim of renderer-level verification. `DC-ASSIGN-MATCH-PREVIEW-01` remains open; gray dashed geometry is reserved for a read-only prospective match result from a verified backend contract.
- `DC-ASSIGN-AUTOMATCH` and `DC-PERF-03` remain closed. Do not reopen them merely to introduce the new Package UI. Historical acceptance and candidate evidence below are retained for traceability.

| Suggested order | Task                                                                                                            | Status / dependency                                                                    |
| --------------- | --------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------- |
| 1               | `DC-PACKAGE-DETAILS-PANEL-01` - read full Package details on Main Map without navigation                        | Accepted (`63429666`); complete                                                        |
| 2               | `DC-MAP-LABEL` - Workspace and Package map labels                                                               | Accepted (`26472a59`); complete                                                        |
| 3               | `DC-PACKAGE-QC-01` - Compilation/QC work mode                                                                   | Design preview accepted (`d038defa`); functional filtering depends on backend contract |
| 4               | `DC-PACKAGE-TIMELINE-01` - history for an individual Package                                                    | Design, read, actor capture and profile enrichment accepted locally through `7408bd0b` |
| Parallel        | `DC-ASSIGN-MATCH-PREVIEW-01`, `DC-PACKAGE-HISTORY-01`, `OWNER-01`, `JOB-01`, `PAGE-01`, `COMMENT-01`, `BIND-02` | Existing backend-dependent topics; prioritize with backend owner                       |

This shortlist records the meeting sequence. The current status above supersedes that order and schedules Package Creator/Editor discovery before functional Compilation/QC.

### DC-PACKAGE-DETAILS-PANEL-01 - Main Map Package information panel

**Observed:** Users must follow a Package Assignment quick link merely to inspect a Package's full details, losing the convenience of the Main Map workflow. The current contextual Package Details view is relatively sparse.

**Requirements / acceptance criteria:**

- On entering the existing Main Map Package Details view, show a right-hand information panel for the selected Package with the same read-only Package metadata as the Package Assignment details panel. Keep the contextual Details view and its workflow/status actions separate; this is not a second assignment editor. Preserve the explicit quick link to Package Assignment for actual assignment work.
- Reuse the existing detail service/normalization and presentation logic where practical. Keep canonical Package identity separate from contextual Job identity (`packageId`, `pipelineId`, `workspaceId`). Preserve the exact Severity, optional fields and sanitized description HTML. Do not invent metadata, duplicate independent detail requests, or make the map and list own separate selected Packages.
- Provide a compact panel with independent scrolling, light/dark styling, keyboard navigation, close/Back behavior and predictable focus. Preserve Work Scope, map selection, existing Package status actions and navigation. Decide exact width and panel closure behavior from the current UI before implementation; do not introduce overlapping layout owners.
- Handle loading, missing details, errors/retry, selection replacement and teardown without stale data or unintended navigation. Reopening the same current selection should not cause redundant logical requests. Preserve authorized access and truthful unavailable states.
- Leave a natural extension point for Package history; neither a history backend nor a simulated history is required to deliver this panel.

**Frontend candidate (2026-11-24, baseline `29d937f08f39d80534ee1ccdef5562c6549e1462`):**

- Entering live contextual Details opens the right-hand `Package information` panel. The left panel retains the existing contextual status actions and the existing Package Assignment link remains available in the workflow. The information panel is independently dismissible; its left-header information action reopens it, while Back and selection clearing close both details views. Explicitly entering Details again reopens it. Mock mode does not mount the live information panel.
- The existing Jobs store already owns Package hydration through `loadLivePackageMetadata.js` and `catalogueService.normalizePackage`. The shared metadata projection and sanitized description renderer used by Package Assignment now also render the current selected Job's normalized Package metadata, using `packageTitle` rather than the contextual display title. No additional request, binding lookup, independently selected Package, or persistent cache is introduced. The saved-binding summary remains specific to Package Assignment; the Main Map's existing context remains in the left panel.
- The information view reflects the existing load/refresh state. A pending or missing selection never displays another Package's fields. A failed refresh may retain the last loaded metadata for the same selection with a clear warning and Retry using the existing Packages refresh. Status-only updates do not replace the metadata DOM or reopen a dismissed panel.
- **v2 browser-feedback correction (2026-11-24):** The user accepted the basic Package information presentation but requested a true overlay instead of docking/resizing the map, preservation of the Packages panel shadow, and removal of Refresh from Details. Both panels now overlay the existing MapView; the left grid and shadow are unchanged and the right panel has its own shadow and independent scroll region. The right map controls and Workspace legend move clear of the overlay using CSS, not MapView padding. At narrow widths the information panel uses a lower-right overlay. Opening or closing information must not change MapView dimensions or center. The stable header Refresh remains list-only in both source modes; Back restores it and error-only Retry remains available. Verify the updated layout, controls, focus and shadows in both themes locally.
- This candidate introduced no endpoint, dependency, timeline, historical search, QC state or Workspace ownership behavior. Its delivery report records the checks available at that stage. The user subsequently accepted the overlay in `6342966632af3774d336b6f7e7d4e85ac0a51cf9`.

### DC-PACKAGE-TIMELINE-01 - History of an individual Package

**Observed:** Users want to inspect what has happened to a Package. At the initial meeting there was no confirmed backend history feed; see DC-PACKAGE-TIMELINE-02 for the subsequent read implementation. The user accepted the new Main Map Package information overlay but found that long metadata descriptions can fill it. The confirmed initial location for history is the **left Packages detail view**, beneath the contextual actions and facts. Keep the right information overlay reserved for Package metadata. A secondary history entry in Package Assignment may be considered later; placement there remains undecided.

**Requirements / acceptance criteria:**

- Provide a compact, independently scrollable read-only history section in the left Packages detail view, beneath contextual actions and facts. Keep the status controls accessible and the right information panel dedicated to metadata. If also exposed in Package Assignment, reuse the same history presentation/service rather than building a second independent history model. Keep normal metadata and assignment controls accessible and uncluttered.
- Define actual history semantics with the product and backend owners: which events are recorded, event time and ordering, actors, transitions, Package identity/version, and whether Pipeline/Workspace context is present. These are contract questions, not promised fields or event types.
- Render only authorized backend history once a contract is verified. Do not synthesize events from temporary `Done` / `No update` state, current assignments, or browser storage. If a UI shell is explicitly selected before integration, label history as unavailable rather than claiming an empty history. Support loading, valid empty, failure, retry and bounded paging if required by the eventual contract.
- Keep `DC-PACKAGE-HISTORY-01` (finding older or archived Packages in the catalogue), `JOB-01` (durable contextual Job status/history), and this individual Package timeline distinct. They may share backend capabilities after agreement but none implies the others are complete.

### DC-PACKAGE-QC-01 - Compilation / QC work mode

Historical design and acceptance record. See current status above for FE-01.

**Observed:** The planned workflow introduces quality control (QC) in addition to the working/compilation phase. Users want a compact toggle by the Main Map Packages list, in the spirit of the existing `Show empty Workspaces` control, switching between `Compilation` and `QC` and filtering Packages by workflow state.

**Requirements / acceptance criteria:**

- Provide a clear two-mode control labelled `Compilation` and `QC`, with the accepted initial/default mode `Compilation`. The control must be distinguishable from `Show empty Workspaces` and existing Work Scope/status controls, with keyboard access and both themes. The accepted design-only preview precedes backend integration.
- The working and QC states, eligible transitions, ownership, permissions, and whether the workflow is Package-level or scoped to Pipeline/Workspace are not yet defined by a verified backend contract. Do not infer that a Workspace lock, Severity, `Done`, or `No update` means QC. Preserve contextual Job identities and existing status semantics.
- In a pre-backend live UI, a toggle may expose the intended layout/selection but must explicitly indicate that QC filtering is unavailable. It must not invent QC membership, persist synthetic live workflow state, hide real Packages under a misleading filter, or send writes. Any later isolated mock-mode design data must be explicitly scoped and never used as live fallback.
- Once the backend contract is agreed, filter the authoritative Package/Job list using the selected mode alongside existing Pipeline/Workspace and status scope. Define map/AOI visibility, Workspace counts/legend behavior, empty-state and selection reconciliation explicitly before implementation. Avoid adding a second map scope owner. Verify behavior on mode changes, refresh, stale responses, navigation and error recovery.
- Do not add a QC completion button, reassignment, status mutation, or QC authorization rule in the design-only scope. Those require separate product/backend decisions.

**Accepted design-only frontend preview (2026-11-24; implementation baseline `26472a59188f61eed632c59abc0e59d2a06e64e9`):**

The user reported successful local testing and commit `d038defa009814f60e6c25c660f232a2dce6a722`, merged at `d91b54b2a0cbe1ff00a60f483a5f0f39f5d3a3fc`. Preview UX acceptance is complete; the backend-dependent functional stage is not.

- A compact native radio group below the existing live Work Scope selectors and `Show empty` switch exposes `Compilation` (default) and `QC`. It is list-only, with theme-aware selected and keyboard-focus states. Selecting QC displays `QC filtering is not yet available.` Selecting Compilation removes that notice.
- The mounted radio inputs own ephemeral presentation state. Scope option rerenders, catalogue and Job updates do not replace these inputs. The existing Details visibility lifecycle hides the entire scope section; Back shows the same selection. Recreating the controls starts in Compilation. No storage preference or authoritative workflow state is introduced.
- Mode changes do not publish `onChange` scope events, alter `getScope()`, rerender the Package list, reload data, change map/label visibility or Workspace counts, or write status. Existing Work Scope and status controls continue to operate normally. The preview is mounted only in the existing live scope controls; mock mode and Package Assignment are unchanged.
- The design preview is accepted on the basis of the user-reported testing and merge. No new browser-test run is claimed here. Backend workflow identity, status values, transition rules and actual mode-dependent filtering remain open. The preview does not establish a QC workflow or authorize any QC actions.

Backend dependencies for the timeline and QC are recorded in [DC_API_BACKEND_GAPS.md](DC_API_BACKEND_GAPS.md). Earlier first-look requirements remain in [DC_FIRST_LOOK_BACKLOG.md](DC_FIRST_LOOK_BACKLOG.md). No new endpoint, schema or dependency is introduced.

---

## DC-MAP-POPUP-05 - Workspace popup rebuild from ProductCatalogue (candidate, 2026-11-24)

**Baseline:** `2a6310c206749de555e72ec22f8b48b74f9c25fb` (286 source files verified).
This is a fresh implementation from the committed baseline, superseding the uncommitted
DC-MAP-POPUP-01 through -04 candidates. The ProductCatalogue working-tree reference
export of 2026-11-23 was verified (98 files) and used for the native-title,
action-row and metadata layout; no ProductCatalogue files are changed.

- The Main Map Workspace layer alone has an ArcGIS `PopupTemplate`. Its native
  title and native close control remain the only popup header and close action.
  The application-owned content contains one disabled `Take workspace` action,
  the visual `unlock`/`None` placeholder, and a compact read-only `Pipeline`/
  `Open packages` information table. `None` is not an authoritative lock state.
- Header background uses the exact current count-based Workspace color. The
  adapter follows ProductCatalogue's native-header implementation. Since the
  SDK has no public header-background property, its DOM access is isolated and
  explicitly documented in `CALCITE_USAGE_LOG.md`; verify against the installed
  ArcGIS 5.2.1 build and reconsider when an official styling hook is available.
- Popup surface colors have independent light/dark values at the popup host to
  avoid circular Calcite CSS custom-property references. No second panel,
  custom header, or custom close button is rendered.
- Hidden/removed Workspaces close only their own popup. Package, Job and AOI
  popups retain their normal SDK behavior. No backend endpoints or mock lock
  state are added; `OWNER-01` remains a separate backend integration task.
- **Browser feedback (2026-11-24):** The user confirmed the rebuilt single-header
  layout is substantially improved in light and dark mode. The remaining issue
  is weak native title contrast in dark mode. A focused correction applies
  contrast-selected foreground colors to the native title and header actions,
  preserving the v5 layout and restoring all temporary style overrides.
- **Acceptance pending:** Local `npm run format`, `npm run check`, and browser
  verification of corrected header contrast in both themes, including popup
  switching, overlapping features and keyboard/Escape behavior.

---

## DC-MAP-POLISH-01 — Main Map and Package Assignment legends (frontend candidate, 2026-11-23)

**Baseline:** `6c8a5db695f990f014108360010689170be611b8` (Git-archive
context, 279 verified source files; DataCatalogue working tree clean at export).
**Status:** v3 correction candidate; user has accepted the Assignment legend layout
and considers the Main Map legend usable for now. Full `npm run check` after v3
and visual approval of saved-match color remain pending.

- `DC-MAP-LEGEND-01`: Main Map now hosts a compact, passive Workspace legend outside
  the removed Pipelines panel, using the exact `WORKSPACE_JOB_COLOR_LEVELS` and
  unknown-color value used by the main Workspace renderer. Counts refer to open
  contextual Packages, not persisted backend status. It adds no filters or API reads.
- `DC-ASSIGN-LEGEND-01`: Package Assignment uses a larger native
  `<details open>` / `<summary>` disclosure below the map, initially expanded and
  collapsible without a persistence key, extra event owner or focus replacement.
- `DC-ASSIGN-MAP-SYMBOLS-01`: v3 uses a **solid orange polygon outline** for
  Workspaces returned by confirmed saved Package-Pipeline bindings, rather than
  the v2 neutral dotted outline. The Assignment legend names these
  `Current auto-matched Workspaces`, separately from Package AOI and detailed Features.
  Gray **dashed** outlines are reserved for newly predicted automatic matches
  **before Save** under `DC-ASSIGN-MATCH-PREVIEW-01`; no speculative preview is
  drawn until a verified read-only backend preview is available. The main map's
  count-based Workspace renderer is unchanged.
- **Verification boundary:** This export did not contain
  `src/features/map/packages/**`. The existing Package AOI and detailed Feature
  renderers are intentionally untouched; their live symbol colors/geometry types
  could not be checked against this exact commit. Browser verification and a
  targeted source read are needed before accepting full symbol/legend parity.
  Unsaved match preview (`DC-ASSIGN-MATCH-PREVIEW-01`) and historical Packages
  (`DC-PACKAGE-HISTORY-01`) remain separate, open items.
- **First-look browser feedback (2026-11-23):** Assignment legend size and
  placement accepted; Main Map legend is somewhat large but acceptable for now.
  Corrected the misunderstanding that the gray dotted treatment applied to
  saved matches rather than prospective matches. v2's saved gray dotted symbols
  are superseded by the orange solid v3 symbols; this is not acceptance of the
  future gray dashed preview, which remains blocked on backend verification.
- No new dependencies, backend endpoints, ArcGIS/Calcite private APIs or auth changes.

---

## DC-FIRST-LOOK-01 — Internal demo follow-ups (recorded 2026-11-23; open)

**User-reported accepted frontend baseline:** `50b12afaee6d26e7fd0b58b06d31687cbaad6c8d`.
DC-ASSIGN-AUTOMATCH was locally accepted and committed; DC-PERF-03 is closed.
The items below are new **planning entries**, not implemented changes.

| Order | Task                                                                                                                      | Status / dependency                                                         |
| ----- | ------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------- |
| 1     | `DC-ASSIGN-MAP-SYMBOLS-01` — distinguish detailed Package AOI/Features from Workspace coverage and correct legend wording | Candidate; Package layer source verification and browser acceptance pending |
| 2     | `DC-MAP-LEGEND-01` — restore the Main Map Workspace-color legend without the removed Pipelines panel                      | Implemented candidate; browser acceptance pending                           |
| 3     | `DC-ASSIGN-LEGEND-01` — increase assignment-map legend readability and provide collapse/expand                            | Implemented candidate; browser acceptance pending                           |
| 4     | `DC-ASSIGN-MATCH-PREVIEW-01` — preview auto-matched Workspace geography for unsaved Pipeline additions                    | Open; verify read-only backend preview contract first                       |
| 5     | `DC-PACKAGE-HISTORY-01` — discover older Packages through a low-prominence entry point                                    | Open; define history and verify backend search/paging first                 |

Existing `DC-MAP-POPUP` and `DC-MAP-LABEL` remain separate, previously recorded
map follow-ups. See [DC_FIRST_LOOK_BACKLOG.md](DC_FIRST_LOOK_BACKLOG.md) for
requirements, acceptance criteria, domain boundaries, backend dependencies and
the consolidated remaining-work shortlist. Do not restore manual Workspace
assignment or claim preview/history data can be derived from the active list.

---

## DC-ASSIGN-AUTOMATCH — Read-only automatic Workspace matches (frontend candidate, 2026-11-17)

**Authoritative baseline:** `48e8fa39664d8dcbfc36e3866c1c4b82e50c1343`
(commit follows the accepted DataCatalogue performance implementation, and was created
in ProductCatalogue). This implementation supersedes the manual Workspace preview
editor described in the dated DC-UX-01 v2/v3 sections below.

- In live Package Assignment, the Pipeline checkbox remains the only binding
  selector. An active Pipeline displays only the auto-matched Workspaces supplied
  by the **saved** Package-Pipeline binding response. The list is semantic,
  non-interactive text; neither unassigned Workspaces nor manual add/remove
  controls appear. Zero matches are displayed explicitly.
- Newly checked, unsaved Pipelines show that matches are calculated after Save;
  they do not fabricate a preview of Workspace membership. Unchecking a saved
  Pipeline changes only the Pipeline draft until successful authoritative
  reconciliation. Saved bindings, map geometry and contextual Jobs are unchanged.
- Remove the retired Workspace preview draft state, its session mutation methods,
  extra Pipeline-scoped Workspace-catalogue fetches and preview tests. Preserve
  the live API adapter's rejection of unsupported manual Workspace mutations,
  independent Pipeline writes, partial failures, comments, selection lifecycle,
  mock mode and map behavior.
- Frontend-only change. No backend contract, dependencies or authentication
  changes. Source-level focused tests have been added/updated; full local
  `npm run check` and browser validation are required before acceptance.
  The 2026-11-12 DC-ASSIGN-AUTOMATCH requirement is addressed by this candidate;
  older OVERRIDE-01 proposals are historical, not an active instruction to
  reintroduce manual Workspace selection.

---

## DC-PERF-FE-01 — Main Map combined Workspace overview consumption (frontend candidate, 2026-11-16)

**Authoritative frontend baseline:** `bcd52ce9192b82f629a9fc2e1e20e1cf40a3b851`,
using the verified 2026-11-16 working-tree source export. The pre-existing local
edits to this tracker and `BACKEND_CONTRACTS.md` are preserved. Backend dependency:
DC-PERF-BE-02, ZIP SHA-256
`ED38EFC038CCC0CDFD90FE36BC8ABFECBBD8036426DC23EE61E18946F565D460`.

- Live Main Map loads the Pipeline list and then bounded Workspace overview pages
  (`pageSize=20`, up to two Pipelines in flight). The response supplies a single
  current catalogue generation for the map polygon and the initial Pipeline/
  Workspace-scoped Package membership read. The previously separate
  `/v1/workspaces`, Workspace detail and membership calls are not needed on an
  error-free initial load. Assignment-page reads are unchanged.
- A null overview polygon uses the existing targeted detail route; a null
  membership page uses the existing targeted membership route. Embedded Package
  pages beyond 200 continue at page two using the existing membership endpoint.
  Empty, non-null membership pages remain authoritative empty results. Invalid,
  duplicate, inconsistent or incomplete pages fail visibly rather than silently
  truncating the Jobs scope.
- At the initial integration, subsequent manual Packages refreshes queried
  individual Workspace memberships. DC-MAIN-MAP-PERF-01 above supersedes that
  path with fresh bounded overview reads.
- User-reported backend smoke test: 18 Paper Chart and 15 ENC Workspaces, zero
  null geometry/membership fields; selected Workspace geometry/count/Package ID
  match and successful backend overview logs. Frontend browser performance and
  deployment remain unverified. See [validation](DC_PERF_FE_01_VALIDATION.md).

---

## DC-PERF-BE-02 — Bounded combined Workspace overview read (candidate, 2026-11-16)

**Controlled input:** backend commit `bcd52ce9192b82f629a9fc2e1e20e1cf40a3b851`
plus the verified, locally tested but not yet committed DC-PERF-BE-01 candidate
(SHA-256 `0FE0B46ACD8E9A0F955297806492083522950545ED6E9F1E5CB3424EB246B201`).
The three DataCatalogue Main Map HAR exports show 17.23 s cold and 14.66/14.59 s
warm network completion, with 66 Workspace read requests per run. Backend logs
show 53/50/49 ArcGIS dispatches, zero batches combining Details and Packages
for the same Workspace, median Workspace scope roughly 117–121 ms, Package
scope roughly 118–120 ms, and geometry reads around 3 ms. Queueing and repeated
scope setup therefore dominate the read waterfall.

- Candidate adds `GET /v1/pipelines/{id}/workspaces/overview`, paged by Workspace
  (1–20). It reads the selected Workspaces and their current Pipeline-scoped
  Package memberships in **one** dispatcher action, opening each relevant
  geodatabase/feature-class context once per page. It retains the existing
  authorized v1 controller, member ordering, current AOI reference checks,
  polygon serialization and first-200 Package page semantics.
- Per-Workspace errors produce nullable geometry/Package results for that
  Workspace; the new contract requires explicit fallback to the existing
  detail/membership endpoints. A returned empty Package page is distinct from
  an unavailable Package read. Further Package pages use existing endpoints.
- **Backend-only stage:** the frontend remains unchanged and continues using
  DC-PERF-BE-01 routes until an up-to-date frontend baseline is available and
  the new backend contract has passed local Windows x64/ArcGIS tests. No
  extra ArcGIS CoreHost, persistent cache, auth changes or NuGet dependencies.
- See `src/DataCatalogueAPI/docs/DC_PERF_BE_02_VALIDATION.md` for tests,
  timing comparisons and regression cases. Full browser improvement is untested.

---

## DC-PERF-BE-01 — Shared Workspace detail and membership batching (candidate, 2026-11-16)

**Authoritative backend baseline:** `bcd52ce9192b82f629a9fc2e1e20e1cf40a3b851`.
This task follows the HAR observation of 33 Workspace detail and 33 Workspace
membership requests, which extend the live Main Map load. The HAR data support
the request fan-out and elapsed time, but do not prove a backend speedup.

- Both existing Workspace detail and membership routes now submit reads to the
  existing four-request/six-millisecond `WorkspacePackageReadBatcher`. Geometry
  references are deduplicated **within a batch**; no persistent cache, independent
  ArcGIS thread, CoreHost instance or frontend contract is added.
- Different Pipelines and Workspaces retain independent event-state validation,
  current membership filters, pagination and cancellation. Geometry objects stay
  on the ArcGIS STA thread; only Esri JSON strings and page DTO data leave it.
- `Workspace detail read` timing logs separate event-state read, batch wait,
  ArcGIS queue wait, shared coverage-scope setup, geometry read and JSON
  serialization. Batch scope and deduplicated polygon timings are shared, not
  additive across HTTP requests.
- This may reduce geodatabase openings and repeated Workspace polygon reads
  during a mixed startup burst, but **does not reduce the 66 HTTP requests**.
  A larger API-level bulk read is a separate contract decision and should only
  be pursued after a controlled warm-up benchmark of this bounded change.
- Backend test/build requires Windows x64, .NET 10, licensed ArcGIS Pro and
  the existing fixture/template. See
  [DataCatalogueAPI validation](../../DataCatalogueAPI/docs/DC_PERF_BE_01_VALIDATION.md).

---

## DC-PERF-02 — Bounded Package metadata hydration (candidate, 2026-11-13)

**Authoritative source:** `917aaef68f6c6297df78fbb1670f5b5231385579`.
No backend, Package/Workspace contract, dependencies, UI, or startup-loader changes.

- Main Map still reads **all verified Workspace memberships** to establish the
  authoritative `(packageId, pipelineId, workspaceId)` Job identities. The
  existing four-concurrent membership reader and scoped mock statuses are unchanged.
- `features/jobs/services/loadLivePackageMetadata.js` opportunistically uses the
  existing paginated `GET /v1/packages?hasPipeline=true` for metadata only. With
  12–200 distinct membership IDs, it first requests a one-item count probe. If
  every member fits within one list page of at most 200 entries and at most four
  times the member count, it reads that page and verifies every ID before
  publishing. Otherwise it uses the previous six-concurrent individual Package
  reads. A changed count, missing member or incomplete projection triggers
  **all-targeted** fallback; invalid contracts and request errors stay visible.
  No cross-refresh metadata cache or saved assignment state is introduced.
- **Request-count example (test fixture, not observed production traffic):**
  30 unique members with 60 assigned Packages in the catalogue: metadata requests
  fall from 30 individual reads to two list reads. For large catalogues, the
  count probe adds one request before the original targeted path; zero/small
  catalogues avoid that probe. These bounds prevent unbounded summary downloads.
- Remaining startup fan-out: per-Workspace membership and individual Workspace
  geometry reads. No verified bulk contract covers these. The current live shell
  still becomes interactive before independent map/list enrichments finish.
  `DC-UX-LOADER-01` is deferred until request-waterfall measurements and a
  required-read readiness decision are available.
- Verify with [DC_PERF_02_VALIDATION.md](DC_PERF_02_VALIDATION.md) and cold/warm
  browser Network waterfalls. Request counts are source/test verified; elapsed
  time, payload size, deployment and ArcGIS readiness are not.

---

## DC-UX-03G / DC-PERF-01 — Full Package Details and Main Map startup review (2026-11-13)

**Authoritative merge baseline:** `17ff86537bd7041cb1a025d113862898e1814046`,
containing the user-accepted DataCatalogue commit
`a2f2f36df08f99e4bcd12479d6e276a79b9c62fa`. The source export was
verified using SHA-256 and Git blob hashes. No backend, authentication, SDK,
or dependency changes belong to this correction.

- **DC-UX-03G (candidate):** Live Package Assignment now always shows the
  entire sanitized `Details` description, regardless of length. Remove the
  `Full details` disclosure rather than adding per-field toggles; the existing
  semantic field rows, compact bold/underlined labels, alternating backgrounds,
  and mock Feature presentation remain unchanged. The earlier DC-UX-03F
  disclosure design is superseded by this decision.
- **DC-PERF-01 (review complete; performance implementation pending):** The live
  Main Map startup combines one Pipeline catalogue read, paginated Workspace
  catalogue reads, per-Workspace paginated membership reads, per-unique-Package
  metadata reads, per-Workspace geometry reads, and a separate selected-Pipeline
  Package AOI overview. Workspace-membership and metadata requests use bounded
  concurrency but grow with catalogue size. The existing initial Pipeline
  request and an in-flight Packages read are already joined; do not describe
  them as unconditional duplicate HTTP calls. No wall-clock measurements or
  live API traces were available. See
  [DC_STARTUP_LOADING_REVIEW.md](DC_STARTUP_LOADING_REVIEW.md) for exact
  source paths, request-count formulas, risks and proposed measurements.
- **DC-PERF-02 (next; blocked on actual request measurements):** Record cold and
  warm Main Map network waterfalls, identify repeated or oversized reads, and
  compare existing paginated Package-list responses with the per-Package detail
  path. Investigate batched Workspace-membership and bulk Package metadata
  reads with the backend owner only if verified existing contracts are
  insufficient. Preserve stable contextual Job identity and cancellation.
- **DC-UX-LOADER-01 (future):** Add one live Main Map startup coordinator/loader
  after data-read optimization. Gate entry on verified _required_ initial
  catalogue/Jobs and map readiness, with clear progress, honest failure/retry
  and cancellation. Do not gate on optional on-demand detailed Package geometry
  or indefinitely on basemap tiles. Keep the existing mock startup gate intact.
  Current live mode intentionally releases the shell before required data has
  finished loading; reuse the established loader architecture rather than
  creating an independent progress owner.

Acceptance checks: [DC_STARTUP_DETAILS_VALIDATION.md](DC_STARTUP_DETAILS_VALIDATION.md).

---

## DC-AOI-REG-01 — Package AOI overview and selected-geometry regressions (combined v4 candidate, 2026-11-13)

**Controlled inputs:** uncommitted DC-BE-FE-03 v3 candidate, ZIP SHA-256
`63CE548D5D98A366D22558CAA653E2056E806A0E65AC059FF29B192EE3069D23`,
then the DC-AOI-REG-01 v4a Workspace membership correction. Committed frontend
baseline remains `01ad3b4646f66143f01db09b59cd47dda57795f0`. The selected
Package renderer was read from a separately verified working-tree snapshot;
its informational HEAD (`d064ed8234518c7e2d8c0a9866c48c9bae05d2c4`) is not
used as a substitute for the controlled frontend candidate chain.

- **AOI overview (v4a, browser-confirmed):** Main Map overview AOIs are
  restricted to Package IDs with confirmed Workspace membership in the active
  Work Scope. `All Workspaces` means all loaded Workspace memberships, not all
  Pipeline-bound Packages. A Job marked `Done` or `No update` retains its
  Workspace membership and does not disappear merely because it is completed.
  Before a successful membership read no unscoped overview AOIs are shown.
- **Selected Package geometry (v4 renderer correction):** The renderer accepts
  a projected Esri `Point` with finite XY even when the SDK returns `null` for
  `Point.extent`. Polygon and other geometry validation remains extent-based.
  A selected Package containing a tiny WGS84 AOI plus detailed point Features
  can be prepared without raising the former empty/unsupported-extent error.
  When an AOI is unavailable, map focus can use a single Point or the combined
  extent of multiple Point, line, and surface Features. Overview membership
  filtering, existing highlights, API geometry normalization, authorization,
  and the generation-based selection lifecycle are unchanged.
- **Verification boundary:** Focused geometry tests and isolated SDK-stub
  integration checks cover the regression; the actual ArcGIS `MapView`, live
  Package API, full `npm run check`, and browser acceptance still require local
  verification. See [DC_AOI_REG_01_VALIDATION.md](DC_AOI_REG_01_VALIDATION.md).
- No backend, API contract, authentication, or dependency changes.

---

## DC-BE-FE-03 v3 — Dropdown dismissal and grouped Package metadata (candidate, 2026-11-13)

**Controlled input:** the uncommitted DC-BE-FE-03 v2 candidate ZIP,
SHA-256 `057587BD6EAD42627014EAC19198A7F443EE9D2749AC5497E68AB74D8E9BFB32`.
The committed frontend baseline remains `01ad3b4646f66143f01db09b59cd47dda57795f0`.
This focused overlay preserves v1/v2 Work Scope selection, Job status isolation,
Pipeline-scoped AOIs, Workspace visibility and default `All pipelines` behavior.

- Only one native Pipeline/Workspace selection dropdown may be open at a time.
  Opening one closes the other. A pointer interaction outside both dropdowns
  dismisses them, including clicks on the external `Show empty` switch and
  other panel controls. Keyboard focus leaving both also dismisses them.
  `Escape` continues to restore focus to the active dropdown summary. Dismissal
  must not redirect focus on outside interaction. Document listeners are removed
  when the scope component is destroyed.
- The Packages header vertically centers its title with the existing Refresh
  and Close controls while retaining the accepted compact typography and
  sticky-header behavior.
- Grouped Packages replace contextual/completed-job count prose with one
  concise scope label: `2 pipelines` when the Package spans more than one
  Pipeline, otherwise `2 workspaces` when it spans more than one Workspace.
  Child Jobs retain their own independent statuses and Package assignment links.
- API services, backend contracts, mock workflows, authentication and
  dependencies are unchanged. Real-browser acceptance and the full local
  `npm run check` remain required before commit.

Validation: [DC_BE_FE_03_VALIDATION.md](DC_BE_FE_03_VALIDATION.md).

---

## DC-BE-FE-03 v2 — Main Map scope control polish (candidate, 2026-11-13)

**Controlled input:** the uncommitted DC-BE-FE-03 candidate, ZIP SHA-256
`246B36CE8E13FEFBD0A5E3A23333449102E0EC4D2CE33A2E5DAF5128DAAE7B69`.
The committed source baseline remains `01ad3b4646f66143f01db09b59cd47dda57795f0`.
No backend or dependency change is included. This v2 correction supersedes only the
DC-BE-FE-03 presentation/default details listed below; all accepted map/list
scope and contextual Job behavior remains in force.

- Live Main Map starts with **Packages open** instead of the read-only Pipelines
  catalogue panel. The Pipelines panel/action is removed from live navigation;
  the catalogue reader remains available to the Jobs adapter, Workspace
  geometry service and scope controls. Mock navigation remains unchanged.
- `All pipelines` is the initial selection when the first nonempty verified
  catalogue arrives; subsequent explicit choices remain valid across reloads.
  The Pipeline selector spans the panel width. The Workspace selector is on
  its own row for long names, with a separate `Show empty Workspaces` switch
  beside it. The switch is outside the dynamic options list and closes an
  open Workspace menu before its contents change.
- Dropdown option lists contain wheel/trackpad scrolling at their boundaries;
  rerenders retain internal scroll position and focused options when still
  valid. This uses CSS `overscroll-behavior`, not wheel-event interception.
- The live Packages summary uses only `<count> Packages` and excludes the
  contextual Job count. The Packages heading receives a modest size increase
  without a large header/card redesign.
- Multi-selection, Workspace open-Job counts/sorting, empty Workspace
  filtering, distinct contextual Job statuses, grouped Packages and
  Pipeline-assigned AOI union/deduplication are preserved. Package Assignment
  and all API contracts remain unchanged.

Acceptance and browser validation: [DC_BE_FE_03_VALIDATION.md](DC_BE_FE_03_VALIDATION.md).

---

## DC-BE-FE-03 — Unified Main Map Work Scope (candidate, 2026-11-13)

**Controlled input:** the uncommitted DC-BE-FE-02 candidate (ZIP SHA-256
`20712E71BF16A8534070223F96AC9290D6BB9AE72BBDFC48C2174CF9E688C22B`),
which itself overlays DC-BE-FE-01 on frontend commit
`01ad3b4646f66143f01db09b59cd47dda57795f0`. Backend source contract
`313ea65a4fc07276da587a3f0acb038b72190e66` is unchanged. This is a
**frontend-only correction**, not a new commit or live deployment verification.
See [DC_BE_FE_03_VALIDATION.md](DC_BE_FE_03_VALIDATION.md).

### User-approved scope and behavior

- One authoritative **Work Scope** in the live Main Map Packages panel controls
  its contextual Jobs list, background Package AOIs and Workspace geometry
  visibility. The old Pipelines panel is read-only context, **not** a second
  visibility selector. No independent Layers control is reinstated.
- Pipeline and Workspace selectors are multi-select. `All pipelines` is an
  exclusive, explicit option; the initial default is the first concrete
  Pipeline from the verified catalogue, not `All pipelines`. `All Workspaces`
  is the default within selected Pipelines. Selections are reconciled against
  catalogue reloads; Workspace keys include **both** Pipeline ID and Workspace
  ID to avoid collisions.
- Workspace options display the number of **open contextual Jobs**, descending.
  `Done` and `No update` are terminal statuses and do not count as open.
  Zero-open Workspaces are hidden by default in the Workspace selector and on
  the map after the first successful Job read. `Show empty Workspaces` enables
  them again. Until an authoritative Job read exists, unknown counts must not
  silently classify Workspaces as empty. Counts use existing Job data, not new
  per-Workspace count requests.
- When a Package is present in multiple visible Pipeline/Workspace contexts,
  the list groups those entries beneath one Package ID. Child Jobs retain
  independent status buttons, canonical identities and Package Assignment
  links; filtering never merges or mutates contextual status. A native
  collapsible group limits repeated Package titles while preserving keyboard
  access. Singleton Packages keep their existing card presentation.
- Multiple selected Pipelines use **independently bound** backend geometry
  pages (`hasPipeline=true` with the exact Pipeline ID), then deduplicate the
  union by canonical Package ID. Workspace narrowing locally filters the
  fetched Package graphics using the contextual membership Jobs; it does
  not send Workspace filters to the geometry API or exclude Pipeline-assigned
  Packages without Workspace overlap when `All Workspaces` is selected.
  Superseded requests, MapViews and generations cannot publish stale layers.
- The current display limit is 5,000 unique Package AOIs across the union.
  Larger overviews fail visibly rather than silently truncate. The backend
  does not provide a cross-page snapshot token; total-count changes still
  trigger a retryable error.
- The approved DC-BE-FE-01 Package Assignment assigned/binding summaries and
  DC-BE-FE-02 null-language fix remain unchanged. Mock Jobs, temporary status
  persistence, existing selected Package/Workspace overlays, authentication,
  backend APIs, dependencies and routes are outside this change.

### Still open

Workspace locking/ownership is not implemented and requires a verified API
contract; changing Work Scope is **not** locking. Workspace popups/labels,
Creator/Editor, Notice to Mariners / WorkZone integrations, read-only
Workspace auto-match UI, Workspace-membership read optimization, and the
persisted Job statuses remain separate tasks. The earlier DC-BE-FE-02
single-select/independent-Pipelines-panel design is superseded. Browser
acceptance, full `npm run check` and deployment verification are pending.

---

## DC-BE-FE-02 — Main Map Package scope correction and meeting outcomes (candidate, 2026-11-12)

**Controlled input:** DC-BE-FE-01 candidate SHA-256
`C47BF077BF6F77F1DDB6C969AFC22ED75CB13CE50E79E3C48E9A3E1D87A00787`,
frontend commit `01ad3b4646f66143f01db09b59cd47dda57795f0`,
backend geometry/assignment contract commit `313ea65a4fc07276da587a3f0acb038b72190e66`.
The user accepted the new Package Assignment list summaries but rejected the
unscoped Main Map Layers UI in DC-BE-FE-01. The v1 Layers control must not be
considered accepted behavior. See [DC_BE_FE_02_VALIDATION.md](DC_BE_FE_02_VALIDATION.md).

### Current correction (candidate, browser acceptance pending)

- Remove the independent Main Map `Layers` popup/checkbox/`Refresh AOIs` action.
  AOIs must instead follow the selected **Pipeline** in the live Main Map
  Packages panel. The first available Pipeline is selected when the verified
  Pipeline catalogue loads; switching Pipelines supersedes previous geometry.
- Use the verified paged `GET /v1/packages/geometry` read with
  `hasPipeline=true`, exact selected `pipelineId`, `includeDetails=false`, and
  normal 200-item pages. **Never draw unassigned Packages** or treat Workspace
  intersection as a prerequisite for an active Pipeline binding. There is no
  implicit geometry read without a selected Pipeline.
- The live Packages panel has a required `Pipeline` selector and optional
  `Workspace` selector (default `All Workspaces`). Workspace selection narrows
  **list rows**, not the Pipeline-bound AOI geometry. Preserve each contextual
  Job identity and independent temporary status; do not flatten one Package
  appearing in multiple Workspaces into one editable Job. A selected AOI popup
  explicitly retains its existing cross-Pipeline relation behavior.
- Keep the Package list Refresh action and use manual Refresh to update the
  selected Pipeline's AOIs as well. Failures remain visible, and stale
  responses from an earlier Pipeline/MapView must not publish graphics.
- In live Package Details, a missing/null description language must not render
  the fabricated text `Unspecified language`. Display the language label only
  when it is supplied. Preserve sanitized description HTML.
- The accepted assigned/binding summaries in Package Assignment remain
  unchanged. No backend changes, API inventions, new npm dependencies or
  working-tree commits are part of this candidate.

### New meeting requirements (2026-11-12; **not implemented by DC-BE-FE-02**)

| ID                  | Requirement / decision                                                                                                                                                                                           | Next step / owner                                                                                                                               |
| ------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------- |
| DC-MAP-POPUP        | Workspace popups on Main Map must present useful Workspace context                                                                                                                                               | Design and verify existing Workspace layer popup/selection contract before coding                                                               |
| DC-MAP-LABEL        | Show Workspace/Package labels on Main Map without overwhelming the map                                                                                                                                           | Choose label fields, scale limits and conflict behavior from verified geometry metadata                                                         |
| DC-WORKSPACE-FILTER | Hide Workspaces with no open Packages by default; expose an opt-in `Show empty Workspaces` filter in the shared Filters panel                                                                                    | Define the active/terminal Job state aggregation per Pipeline/Workspace; keep counts consistent with mock-only status and async catalogue state |
| DC-PACKAGES-SCOPE   | Use Pipeline then optional Workspace filtering for Main Map Packages                                                                                                                                             | DC-BE-FE-02 candidate; validate contextual duplicates and Package statuses in browser                                                           |
| DC-ASSIGN-AUTOMATCH | In Package Assignment Bindings, list only automatically matched Workspaces. Manual Workspace assignment must not appear possible; active Pipeline bindings remain distinct from automatic Workspace intersection | Plan a separate UI/domain change; remove obsolete draft-only Workspace include/exclude affordances without inventing a persistence endpoint     |
| DC-CREATOR-EDITOR   | Add a Creator/Editor page for new Packages and editing existing Packages, including drawing/changing an AOI                                                                                                      | Next discovery phase after OWNER-01-DISPLAY; verify create/update API, geometry, concurrency, authorization and editable map scope              |
| DC-INTEGRATIONS     | Add integrations into external systems, e.g. Notice to Mariners (NM) modal or WorkZone navigation                                                                                                                | Future separate design and backend integration; verify identifiers, access and destinations before linking                                      |

**Existing separate work still open:** high request count from Workspace
membership plus per-Package metadata in Main Map (`PAGE-02`), persisted Job
status/history, selected Workspace/Package map enhancements, default empty
Workspace filter, and the normal remaining UX backlog. Backend geometry pages
are not Workspace-membership pages; do not replace contextual Jobs with
`PackageGeometryResponse` alone.

---

## DC-BE-FE-01 — Package assignment summaries and Main Map AOI overview (candidate, 2026-11-12)

Verified backend contract source: `313ea65a4fc07276da587a3f0acb038b72190e66`.
Frontend baseline: `01ad3b4646f66143f01db09b59cd47dda57795f0`.
This candidate consumes authoritative `hasPipeline` and `pipelineBindings` on Package pages, and adds an opt-in, paginated Package AOI overview to the live Main Map using `GET /v1/packages/geometry?includeDetails=false`. See [DC_BE_FE_01_VALIDATION.md](DC_BE_FE_01_VALIDATION.md) for acceptance and limits.

**Closed contract prerequisites (in source):** list assignment summaries and bulk generalized Package AOI reads. **Still pending:** full local `npm run check`, deployment and browser verification, and the existing Workspace-by-Workspace Jobs read optimization (`PAGE-02`). The geometry endpoint does not contain Workspace membership. Manual Workspace overrides, comments, persistent Job status and global search remain blocked separately. Earlier `PAGE-01` and `GEO-01` gap statements are historical for the pre-`313ea65a` backend.

---

## DC-UX-03F — Package Assignment Details hierarchy (candidate, 2026-11-12)

Authoritative baseline: `eaceae8ff8be286c22cd886a05ff14edf3ebce96`
(user-reported accepted DC-UX-03E commit). The source export contains 49
Git-blob-verified files and recorded a clean working tree.

- Live Package Assignment Details retains the six existing metadata fields,
  Package title, and confirmed saved Pipeline/Workspace bindings. Fields remain
  semantic `<dl>` term/value pairs with compact separators and neutral
  alternating surfaces. The accepted follow-up gives field titles bold text and
  a short text-only underline (not a full-width heading divider), using the
  existing light/dark theme tokens.
- Details descriptions still pass through the established allowlist sanitizer.
  Only descriptions exceeding 650 **rendered text characters** gain a native
  `Full details` disclosure; no raw backend HTML is reparsed, and other fields
  stay visible without extra interactive controls.
- Mock Feature assignment, selection/loading/retry lifecycle, draft bindings,
  Save/reconciliation, routes, map geometry, basemaps, API calls, authentication
  and dependencies remain unchanged. The disclosure is local UI state only.
- DC-UX-03F v3 follow-up: the native Assignment map `Retry map` action is hosted
  in public `MapView.ui`, whose UI subtree may keep a light color scheme. Its
  application-owned background, icon/text and hover colors now explicitly
  follow the `html[data-theme]` mode without moving the control, changing its
  retry lifecycle, or modifying SDK/Calcite internals.
- Browser verification for light/dark, HTML tables, keyboard activation,
  loading and selection transitions is required. See
  [DC_UX_03F_VALIDATION.md](DC_UX_03F_VALIDATION.md).

---

## DC-UX-03E — Package assignment shortcuts and local refresh time (candidate, 2026-11-12)

Authoritative source baseline: `4419b3af9bf169eb56241f3ed6ab5ac5c9621674`
(user-reported accepted DC-UX-03D commit). The committed files were exported as 77
Git-blob-verified source files with a clean working tree at export.

- Live Packages cards now include a small native link beside the short ID using
  the public Calcite `launch` icon. It opens the existing assignment deep link
  for the **canonical Package ID**, not the composite contextual Job ID or
  display-only short ID, in a new browser tab with `noopener noreferrer`.
  Mock Jobs and the existing Package Details action are unchanged. Missing or
  unencodable Package identifiers do not produce broken links.
- Assignment route helpers recognize the same frontend mount prefix as the
  main-map URL, including IIS subapplication paths; direct links and local
  Back/Forward navigation remain inside that prefix. The host still must
  provide an SPA fallback for direct deep-link reloads (not verified here).
- Package Assignment's last successful list-read indicator displays only
  `Last refreshed: HH:MM` in the browser's local time (24-hour clock).
  The `<time>` element keeps its ISO `dateTime` metadata. Failed, aborted and
  stale reads must not advance the visible time. Other Refresh semantics remain
  unchanged.
- No API, persistence, dependency, basemap, ArcGIS map lifecycle, status,
  theme, or backend changes. Test and browser acceptance are detailed in
  [DC_UX_03E_VALIDATION.md](DC_UX_03E_VALIDATION.md).

---

## DC-UX-03D — Packages list and detail hierarchy (candidate, 2026-11-12)

The uploaded commit-pinned context uses `b3de325d57100170be49415b5d7ea8e122bb23cc`,
which differs from the last user-reported accepted commit
`0cbe2c99fa5e1c7ce196e734389c6dca9b593184`. The source ZIP validated
successfully against its Git blob IDs and SHA-256 manifest; ancestry between
those commits was not independently established here. This candidate targets
only the uploaded snapshot and must not be applied onto a different file state
without comparing the manifest's source hashes.

- In the live main-map Packages list, the short ID remains the primary line;
  Pipeline/Workspace context and exact Severity are muted secondary information.
  A subtle divider anchors the `Done` / `No update` controls directly beneath
  each Package, with equal control widths and no new status choices.
- In live Package Details, the existing selected-Package title, status and
  Severity stay present with lighter type weights. The empty header action
  container is omitted for live mode; fact fields use compact bordered
  definition-list rows with neutral alternating surfaces, and the status actions
  occupy a consistent two-column strip. Both remain single-panel views; no
  new detail route, collapsible section or backend metadata is invented.
- Live status controls are labeled as an accessible group on list rows.
  Existing pressed state, keyboard/pointer focus recovery, mock behavior,
  notice flow, HTTP reads, contextual identity, map actions and Basemap Gallery
  remain unchanged. No API/backend, dependency or auth change.

See [DC_UX_03D_VALIDATION.md](DC_UX_03D_VALIDATION.md) for regression results
and browser verification requirements. Visual acceptance is still pending.

---

## DC-SDK-02 — Basemap Styles authorization and Gallery theme (candidate, 2026-11-11)

Authoritative baseline: `6388ee0d60eb72144c2b21a1353c0532295dd880`
(user-reported accepted DC-UX-03C commit). The user reports that the same
ArcGIS API key works in ProductCatalogue but DataCatalogue's Human Geography Dark
validation rejects it, and that Esri Basemap Gallery has stopped following
application theme changes.

- Source comparison confirmed ProductCatalogue configures
  `esriConfig.apiKeys.basemapStyles` before map use; DataCatalogue v6 attempted
  a protected `Basemap.load()` without setting its configured key on the SDK.
  DC-SDK-02 uses `BasemapStyle.apiKey` for an isolated access probe, then sets
  `esriConfig.apiKeys.basemapStyles` only after success and the settings
  lifecycle accepts the result, without assigning
  `esriConfig.apiKey` or altering Catalogue API auth. An invalid key cannot
  poison the global Basemap Styles configuration or the normal defaults.
  The protected style remains unavailable until verification succeeds; a
  rejected request keeps both maps on usable defaults. External origin/referrer
  restrictions and actual Esri authorization require browser verification.
- The Gallery selector previously consumed only the basemap ID from settings
  notifications, ignoring the provided theme mode. It now explicitly updates
  `color-scheme` on its MapView UI host, `arcgis-expand`, and
  `arcgis-basemap-gallery`, both at mount and on live theme changes. This uses
  Calcite 5.2's public CSS mode contract, not deprecated mode classes or private
  shadow DOM. No MapView recreation, popup/focus reset, or replacement gallery.
- Keep saved/manual basemap selection, Preferences defaults, both MapViews,
  asynchronous generation guards, and existing API/deployment behavior. No
  dependency, backend, credential-storage or unrelated UI change.

See [DC_SDK_02_VALIDATION.md](DC_SDK_02_VALIDATION.md) for the test matrix and
unverified browser checks. The original DC-SDK-01 notes below remain historical.

---

## DC-UX-03C — Pipelines panel hierarchy and bounded Workspace lists (candidate, 2026-11-11)

Authoritative source baseline: `5e3350778e98eb7997a628ea9af00e7878a5cee7`
(accepted `DC-UX-03B` merge). Limit this candidate to the live main-map Pipelines
panel: draw each Pipeline as a distinct group header with a compact Workspace count,
visually nest its Workspaces, and cap each child list at approximately six rows
before independent scrolling. The Pipeline toggle stays outside that scrolling
area; long lists have an accessible keyboard scroll stop, and short lists do not.
All Workspaces remain rendered and selectable. Use existing light/dark theme
tokens and keyboard focus-visible patterns, with no added decorative UI copy.

Preserve Pipeline/Workspace selection, catalogue fetch and reload lifecycle,
independent map visibility, complete Package membership, panel placement and
MapView sizing. Do not introduce new API requests, backend changes, dependencies,
filter semantics or a second UI component framework. Local browser acceptance
is required for 18-Workspace groups, short/empty groups, keyboard navigation,
light/dark and long Workspace names. See the map Workspace feature README and
`DC_UX_03C_VALIDATION.md` for implementation details and verification gates.

---

## DC-UX-03B — Avoid redundant live Packages reads on panel reopen (accepted, 2026-11-11)

User-reported implementation commit: `54353eebfe6921da61517edf13f75c4148574994`;
user-reported merge: `5e3350778e98eb7997a628ea9af00e7878a5cee7`.
The code is included in the verified DC-UX-03C baseline. Local browser testing and
commit were reported by the user; the performance result was not independently
replayed in this environment.

- The main-map Packages panel no longer starts a second live catalogue read while an
  earlier read is in flight. Reopening the panel within 60 seconds of an accepted
  successful load reuses the current `jobStore` data without a new request or
  synthetic refresh event. The store records the actual completion time of the
  latest successful, current-generation load, including a verified empty result.
- Manual Refresh, error recovery, a new Workspace scope (`clear: true`) and an
  expired reuse window continue to fetch authoritative data. Stale/superseded
  requests cannot advance the timestamp. Demo/mock Packages still refresh every
  time their panel opens, preserving mock-created Job behavior.
- No new backend endpoint, HTTP response cache, hidden network call, credentials,
  API URL change, route, map layer, UI component or dependency is introduced.
  The user confirmed the test-server configuration works with an empty
  `api_target` value; that setting is outside this change.
- This addresses redundant reads on reopening the panel, **not** the underlying
  N Workspace-membership reads plus N unique Package-detail reads on a truly
  fresh load. The observed 26 calls have not been independently reproduced in
  a browser. A separately scoped backend batch/read contract or trace analysis
  may be needed to reduce first-load request count; do not invent it here.

See [DC_UX_03B_VALIDATION.md](DC_UX_03B_VALIDATION.md) for automated/manual
checks, cache semantics and the remaining backend/API performance gap.

---

## DC-DEPLOY-01 — Test-server API base-path follow-up (2026-11-11)

Source baseline: committed `a986e7f20f96aa3e4a6d5acbaeebe836b5cb91d0`.
The user reports the test server worked after removing
`VITE_CATALOGUE_API_BASE_URL=/api` from `.env`. In the committed source,
`catalogueService.js` uses only `/v1/...` resource paths and `catalogueClient.js`
adds only the configured prefix. Thus an absent base emits same-origin `/v1/...`,
whereas `/api` emits `/api/v1/...`. There is no verified need for another
frontend/backend routing change or an automatic rewrite.

The earlier DC-DEPLOY-01 `/api` deployment instructions below describe the
**specific IIS-subapplication topology** tested in code, not a universal
production setting. The actual deployed Request URL, build-time environment
sources and IIS/rewrite configuration were not included in the context export.
Keep the functioning test-server configuration unless browser Network evidence
shows a mismatch; use the hosting matrix and acceptance steps in
[DC_DEPLOY_01_VALIDATION.md](DC_DEPLOY_01_VALIDATION.md). This follow-up changes
only current frontend documentation, not frontend JavaScript, API contracts,
Windows authentication, backend configuration or dependencies.

---

## DC-SDK-01 v6 — Restore Esri gallery; key validation fail-safe (candidate, 2026-11-11)

Browser feedback after v5: the replacement thumbnail layouts did not match the
original Esri Basemap Gallery, and a saved Human Geography Dark choice with an
expired API key caused a Basemap Styles 401 and could block MapView startup.
The v3-v5 custom-selector choices are superseded. Use the official public
`arcgis-expand` + `arcgis-basemap-gallery` with the existing `MapView`, the
5.2 `LocalBasemapsSource` path and upgrade-before-connect guards. Defer a
broader map-component migration. Basemap settings now validate protected style
access asynchronously before applying it, preserving usable default basemaps
if authorization fails. Changes are limited to the basemap feature and its
app notice wiring; no backend, API or dependency changes.

The v6 implementation remains a candidate pending a real ArcGIS 5.2.1 browser
check, including standard gallery visuals, no `null.state` error, key-expiry
fallback, two-map synchronization, and local `npm run check`. See
[DC_SDK_01_BASEMAP_FOLLOWUP.md](DC_SDK_01_BASEMAP_FOLLOWUP.md).

---

## DC-SDK-01 v5 — Thumbnail list layout correction (candidate, 2026-11-11)

Browser feedback on v4 shows the two-column Calcite Card layout differs
from the previous ArcGIS Basemap Gallery: images are visibly cropped into
strips, and basemap labels appear beneath cards. The desired layout is one
vertical, scrollable list with full 112 x 64 px thumbnails to the left of
labels. v5 switches only the selector presentation to documented Calcite
List/List Item APIs and keeps the v3/v4 basemap-settings ownership,
selection, MapView lifecycle, themes, persistence and v4 geometry API migration.
No backend, dependencies or unrelated frontend controls change. Browser
acceptance remains pending after `npm run check`.

See [DC_SDK_01_BASEMAP_FOLLOWUP.md](DC_SDK_01_BASEMAP_FOLLOWUP.md).

---

## DC-SDK-01 — Basemap selector runtime follow-up (candidate, 2026-11-11)

Source baseline: `22e2ff7da5578f26559189eca06c9118e8227bfe` with a
separately verified, dirty DataCatalogue working-tree snapshot. User browser
evidence on ArcGIS/Calcite 5.2.1 shows an empty Basemap Gallery and an
`arcgis-basemap-gallery` rendering error reading `state` from `null`.
The precise root cause inside the SDK/component has not been established.

- Supersede the earlier `arcgis-expand` + `arcgis-basemap-gallery` choice **only**
  for DataCatalogue's basemap selector. Use a native icon button and radio group
  instead, with a public `calcite-icon` and public `MapView.ui.add` placement.
- Keep the existing `Map`/`MapView` architecture, basemap option set, API-key
  gating, shared settings, map sync, manual/theme defaults and Preferences
  persistence. Keep keyboard Escape/focus/outside-click/view teardown behavior.
- Load feature-owned CSS from `src/main.js`; do not replace uncommitted
  `src/styles/map.css`, update package versions, or edit backend routing.
- This is a focused candidate, not a verified SDK/browser fix. Require
  local `npm run check` and real browser checks on both maps before acceptance.

See [DC_SDK_01_BASEMAP_FOLLOWUP.md](DC_SDK_01_BASEMAP_FOLLOWUP.md) for the
source evidence, verification boundary and local acceptance checklist.

---

## DC-DEPLOY-01 — IIS API route base alignment (candidate, 2026-11-11)

Authoritative committed baseline: `22e2ff7da5578f26559189eca06c9118e8227bfe`.
The separate working-tree overlay from the 2026-11-11 export preserves uncommitted
DC-SDK-01/theme changes; this task does not approve or commit them.

- DataCatalogueAPI controllers expose application-relative `/v1/...` and `/v2/...`
  routes; IIS hosts the API under `/api`, giving public `/api/v1/...` and `/api/v2/...`.
- The browser API client composes base URL and `/v1/...` resource paths in one
  place. Production uses `VITE_CATALOGUE_API_BASE_URL=/api`; standalone Kestrel
  uses the Kestrel origin (or an empty base only with an appropriate same-origin host).
- TestServer integration covers direct routes, an `/api` PathBase, URL generation,
  and OpenAPI routes. Swagger and Scalar resolve their documents relative to the app.
- No changes to authentication, authorization policies, database contracts, Job
  semantics, ArcGIS/Calcite dependencies, or other frontend behavior.
- Routing integration tests: user-reported 100/100 passed after DC-DEPLOY-01
  v3 test correction on 2026-11-11 (four compiler warnings remain).
  Frontend `npm run check`, browser SSO, OpenAPI UI and IIS acceptance remain
  separate verification gates.

See [DC_DEPLOY_01_VALIDATION.md](DC_DEPLOY_01_VALIDATION.md) for checks,
release sequencing, rollback and the documentation scope.

---

## DC-SDK-01 — ArcGIS and Calcite 5.2 alignment (candidate, 2026-11-10)

Authoritative input: `22e2ff7da5578f26559189eca06c9118e8227bfe`, exported using
`git archive`, with all 276 source-file SHA-256 checks verified. This is a
frontend-only candidate; local dependency installation and browser acceptance
remain pending.

- Align `@arcgis/core`, `@arcgis/map-components` and `@esri/calcite-components`
  at the exact stable `5.2.1` release. Generate `package-lock.json` with npm
  locally; do not copy or hand-edit lockfile dependency records.
- Keep the existing `Map`/`MapView` architecture. `arcgis-expand` and
  `arcgis-basemap-gallery` remain public components. Esri's Basemap Gallery
  component still documents `LocalBasemapsSource` from the `widgets/.../support`
  path; it is a source helper, not an instantiated legacy UI widget.
- Replace Calcite's deprecated Action Bar `expandDisabled` and
  `overflowActionsDisabled` with public `expandToggleDisabled` and
  `overflowMode = "none"` to retain the existing fixed-width map controls.
- Move theme selection from deprecated `calcite-mode-*` classes to CSS
  `color-scheme`; use the existing application-owned `data-theme` attribute
  for local CSS overrides. No Preferences storage or ArcGIS theme-link changes.
- Legacy Calcite `--calcite-color-background` and `--calcite-color-foreground-*`
  tokens remain in older app styles. Their visual replacements require separate
  theme-parity browser acceptance before a 6.0 migration; they are documented
  rather than silently altered in this dependency-focused candidate.
- Backend APIs, auth, assignment/Jobs semantics, packages and ProductCatalogue
  remain unchanged. No major-version/6.0 migration or new app dependency is
  included. All unverified browser/SDK-dependent behavior is a release gate.

See [DC_SDK_01_VALIDATION.md](DC_SDK_01_VALIDATION.md) for the exact local npm
command, verification and remaining 6.0 work.

---

## DC-BRAND-01 — Configurable DataCatalogue branding (candidate, 2026-11-10)

Authoritative source: commit-pinned `2de4635d23b26e112d998919ede71a5e7812e119`.
The export includes committed DataCatalogue files only; unrelated dirty ProductCatalogue
working-tree changes were excluded. Local validation and acceptance are pending.

- `VITE_APP_LOGO_URL`, `VITE_APP_LOGO_ALT` and `VITE_APP_FAVICON_URL` configure
  shared main-map/assignment navbar branding and the browser icon through existing
  Vite environment variables. Root-relative `/branding/...` paths support IIS
  virtual-directory hosting without changes to API contracts or IIS configuration.
- Missing or invalid overrides use the bundled `/images/logo96.png` logo/icon;
  a failed custom navbar logo falls back to this asset after its load error.
- Branding is applied once during app composition; it does not cause API requests,
  alter workflow navigation, ArcGIS map lifecycle, preferences, or Package state.
- No SDK/dependency upgrade is part of this focused branding delivery. Compatibility
  migration is separately scoped as DC-SDK-01.

See [README.md](../README.md) for setup and verification requirements.

---

## DC-UX-03A — Navbar, assignment loading and refresh feedback (candidate, 2026-11-10)

Authoritative commit-pinned baseline: `fc75611c06b0d9e531dc5a68c136bb90fce3450a`.
The exported handoff contained 273 source files with verified SHA-256 values.
Status: **frontend candidate; local `npm run check` and browser acceptance pending**.

- The shared navbar places Notifications before Preferences in the main-map and
  Package assignment workflows. No separate navbar, panel instance, or state is introduced.
- Direct `/assignments` and Package deep links no longer programmatically focus the
  route link during initial navigation. When hiding a workflow that currently owns
  keyboard focus, navigation still moves focus to the visible route control.
  The native `:focus-visible` affordance is preserved.
- The unsaved-draft dialog body aligns with its title; Save, Discard and Cancel
  semantics are unchanged. The informational Pipeline comment dismissal uses `OK`.
- While a new Package and its bindings are loading, Package details, saved-binding
  summaries and Pipeline controls from the previous selection are not displayed.
  The committed session and map context remain retained internally for the
  existing stale-response, failure recovery and draft guards. A failed selection
  may restore the prior committed content and offer Retry; no extra network
  requests or fake persistence are introduced.
- The **Package assignment Packages list** displays `Last refreshed` directly
  beside its existing Refresh action. This is the browser's time of the last
  _successful, current_ Package list read, not a backend modification timestamp.
  A failed or superseded read does not advance the time. The mock prototype hides
  this indicator. Jobs/main-map refresh behavior is unchanged.
- No backend contracts, authentication, packages, ArcGIS layers, preferences
  persistence, dependencies, SDK versions, routing or unrelated panel designs change.

See [DC_UX_03A_VALIDATION.md](DC_UX_03A_VALIDATION.md) for focused tests and manual
browser acceptance. The remaining design, map preview and performance feedback
from the 2026-11-10 walkthrough belongs to later tasks, not this candidate.

---

## DC-CANCEL-01 — Expected HTTP client cancellation handling (candidate, 2026-11-10)

Authoritative commit-pinned baseline: `f10d9fca276aab93fff645cf0d181efac3a5ef72`
(99/99 exported source-file checksums verified). Supersedes the previous known
DC-PERF-03 commit `790fa8854473df21d47d8c9cc18f9282c2240a80` for this task.

- Rapid Package selection caused expected `OperationCanceledException` from Package
  geometry and bindings reads. Serilog request logging reported `500` Error entries
  even though the outer ASP.NET Core request completion recorded `499`.
- Add narrow middleware immediately inside Serilog request logging: translate only
  `OperationCanceledException` with `HttpContext.RequestAborted` canceled to a
  bodyless `499` when headers have not started, and suppress status-code pages.
  Other cancellation and application errors retain their existing exception paths.
- No changes to controllers, request contracts, authentication, Package storage,
  ArcGIS dispatching, frontend, or dependencies.
- Five native-runtime-independent xUnit tests cover aborted and non-aborted requests,
  unrelated failures, and successful responses. Windows x64 build/test and browser
  log verification are required before accepting the candidate.

See `src/DataCatalogueAPI/docs/DC_CANCEL_01_VALIDATION.md` for acceptance steps.

---

## DC-PERF-03 — Bounded Workspace Packages read batching (candidate, 2026-11-09)

Authoritative commit-pinned baseline: `dfd38deb3990c184f6c096486650364d8c7802c3`.
DC-PERF-02 was accepted on `ef93e3b914c164bc6a08ebbe0fe11eb28e9e1ec8`;
no exported DataCatalogue paths changed in the intervening commits.

- The existing Jobs/main-map Workspace-Packages requests remain at four concurrent
  frontend workers. Their HTTP contract, Pipeline scoping, per-Workspace membership,
  exact current AOI, pagination, auth, and stale-load cancellation are unchanged.
- A bounded backend read scheduler groups up to four Workspace-Packages requests
  within six milliseconds. Each group runs on the existing STA ArcGIS dispatcher,
  sharing one Workspace and one Package read scope while preserving individual
  request cancellation, results and error handling. No new API endpoint or cache.
- New backend timings distinguish batch collection, STA queue, shared connection
  setup, Workspace lookup, spatial query, Package hydration and HTTP response.
  Previously observed 924 ms mean queue wait is not a predicted speedup.
- Additional focused integration tests cover parallel Pipeline isolation,
  empty/nonempty memberships, concurrent pagination and isolated cancellation.
  Full Windows x64 build,
  tests and browser benchmark remain required before acceptance.

See `src/DataCatalogueAPI/docs/DC_PERF_03_VALIDATION.md` for current validation
steps and limitations. This candidate must not be considered committed.

---

## DC-UX-02 — Navbar and Preferences visual consistency (candidate, 2026-11-09)

Implementation source: verified `git archive` export from `main` at
`6f38fdb67fcaebfc06b852291718b8d3f474c4c2` (776/776 source-file hashes
matched). The separately reported DC-UX-01 commit
`b6b596f25a5ef4451dc76b96278ca71574404e63` is not the archive's
baseline commit; no Git ancestry relationship was independently checked.

- Preserve the DC-UX-01 v5 Packages workflows, assignment layout, selected
  Package summaries, map position controls, reversible statuses and guarded
  draft Save logic. ProductCatalogue is a read-only design reference.
- Keep the native route links and their existing navigation ownership. Align
  navbar action sizing, accessible labels, last-updated typography, active
  Preferences state and responsive icon spacing with ProductCatalogue.
- Retain the application-owned, non-modal Preferences panel and its existing
  lifecycle. Align placement, surface, shadow, section grouping and control
  density with ProductCatalogue. Use public Calcite `calcite-switch` controls
  for Theme and the three independent Auto-save choices; native controls
  remain responsible for panel Close and basemap Reset.
- Keep the exact existing DataCatalogue preference storage keys and opt-in /
  opt-out rules. Enabling Theme Auto-save records the current theme, disabling
  it clears stored theme values; Map position and Basemap retention stay
  separate. Do not import ProductCatalogue's reset-all, map controls, or
  persistence implementation.
- Public `setFocus`, `calciteSwitchChange` and `checked` component APIs are
  used without querying Calcite shadow DOM. Escape and Close restore focus;
  outside-pointer dismissal does not interfere with the clicked target.
  Panel positioning follows the Preferences action and updates on viewport
  resize without re-creating the main/assignment map.
- No backend, authentication, API, dependency or ProductCatalogue changes.
  Visual browser acceptance and the local full `npm run check` remain required.

See [DC_UX_02_VALIDATION.md](DC_UX_02_VALIDATION.md) for focused regression
results, manual theme/layout checks and delivery boundaries.

---

## DC-UX-01 v5 — Selected-Package summary cache and full-height map (2026-11-06)

Status: focused correction of the controlled v4 candidate. Authoritative baseline remains
`2d596754d43d00352fe0adfac9b0f8420fb817c8`; controlled v4 candidate ZIP
SHA-256: `2A36FC68CA108822D6EE059D6D06E7A537E8715FE179522D2FE5105CBDEEC41F`.

- Reverted the v4 per-page bindings hydration following browser feedback that it
  stalled the application. Package paging/filtering now uses only the ordinary
  Package list request. Selecting a Package retains the existing single
  Package-detail and bindings loads; no background `bindingSummaries` API seam
  or extra Pipeline-name catalogue read runs for the Package list.
- The live assignment view retains each successfully loaded Package's saved
  binding status and Pipeline IDs in a page-lifetime in-memory cache. Pipeline
  names are resolved from the existing Pipeline catalogue loaded for selection.
  Previously inspected rows retain their summaries when another Package is
  chosen or a list page/filter changes. Uninspected rows must not invent status
  or Pipeline bindings. Draft checkboxes do not change saved summaries.
  A confirmed Save or reconciliation updates the cache; an uncertain write
  invalidates the affected summary. Reselecting a Package reads current data.
- The live assignment map now spans both grid rows in the center column, using
  the formerly empty upper-middle space. The existing two-column narrow-screen
  layout retains details above the map. Native ArcGIS Zoom controls receive a
  10px gap before the basemap gallery on both maps; action ownership, dimensions
  and MapView lifecycle are unchanged.
- Saved-binding and comment API limitations, Package details, navbar, filters,
  Save, status buttons and other v4 behavior remain unchanged. No backend,
  contracts, dependencies or authentication changes were made.

The following v4 section documents the preceding candidate's superseded
per-page read behavior; it is not the implementation target for v5.

---

## DC-UX-01 v4 — Browser feedback refinement (2026-11-06)

Status: controlled candidate on v3; awaiting local browser and full quality-gate
acceptance. The authoritative repository baseline remains
`2d596754d43d00352fe0adfac9b0f8420fb817c8`; the controlled v3 ZIP has
SHA-256 `8F7651349123E7EC4DFB90337A5352CDF7D989AC4687DD1D36EEA5419A009DA9`.

- Package assignment list now hydrates saved status and Pipeline names for each
  Package on the currently loaded server page, not only the selected Package.
  The existing per-Package binding GET is used with four concurrent workers,
  abortable generations, and honest errors. This is an interim per-page read
  path, not a backend search or batch-contract substitute. Pipeline names sit
  beside the Package short ID instead of consuming a separate line.
- Package-list Refresh sits next to Next. Binding Save uses a larger icon with
  brand color only when actionable, beside `Unsaved changes`; the comment icon
  is slightly larger. Removed demo-style helper copy from binding rows without
  changing the temporary, unsupported backend-write semantics.
- Both map controls share ArcGIS-managed upper-right alignment and consistent
  32px basemap/Retry surfaces with an elevation shadow. Browser acceptance of
  real Zoom component sizing and popup alignment remains pending.
- Browser tab titles now use `Data Catalogue`, `Package assignment` and
  `Package assignment: {shortId}`, based on the current accepted route/selection.
  The right-hand Package details presentation is preserved.
- Backend follow-ups: a paged Package binding-summary/bulk endpoint for large
  lists; manual Workspace overrides; durable binding comments; completed Package
  history. No backend endpoint, persistence, authorization, or dependencies changed.

---

## DC-UX-01 v3 — Browser feedback correction (2026-11-06)

Status: controlled frontend candidate; local browser review, full `npm run check`
and commit pending. This corrects v2, not a new backend contract.

- Live Package assignment uses three columns as reviewed: Packages top-left,
  bindings bottom-left, map bottom-middle, details right full-height. The upper-middle
  cell is intentionally unused until a real backend-backed purpose is confirmed.
- Inline Category/Status/search filters have no visible extra labels. Refresh and Save
  present accessible icon-only actions. `Select to view bindings`, success summaries
  and instructional Workspace-preview text were removed.
- Active Pipeline rows display the Workspace list directly, with saved auto-matches
  checked by default. Manual inclusion/exclusion remains a reversible _unsaved draft_
  until OVERRIDE-01 backend endpoints/readback are verified. No reset button or hidden
  drop-down; the user returns checkboxes to saved values to cancel an override.
- Pipeline `speech-bubble` opens an anchored comment draft. Live Save is blocked while
  comments are unsaved to avoid misrepresenting a missing COMMENT-01 backend write.
  No mock persistence or new contract was added for the live workflow.
- Selected Package rows may show actual saved Pipeline names and assignment status;
  other rows cannot have these facts invented from the current list response.
- Both MapViews place zoom at upper-right, with basemap controls (and assignment
  Retry) below. Header navigation follows the ProductCatalogue active underline and
  uses `Data Catalogue` and matching route typography. Preferences remains DC-UX-02.
- v2 user validation: lint passed after the separate caught-error correction; the
  user supplied a 420-test run with 416 pass and four **outdated label expectations**.
  The separate test patch updates them. v3 still requires local full check.

---

## DC-UX-01 v2 — Workspace selection preview and lint follow-up (2026-11-06)

The user confirmed that Pipeline bindings should auto-select overlapping Workspaces but
must also permit manually including or excluding individual Workspaces, even when their
geography does not intersect the Package AOI. The live v1 backend has no durable
Package/Pipeline/Workspace override contract. The frontend now exposes a **clearly labeled,
read-only-backend Workspace preview editor** under each Pipeline: its checkboxes initialize
from saved automatic membership, list all Workspaces in that Pipeline (on demand), and
allow reversible local inclusion/exclusion draft choices. Preview changes are **not saved**,
cannot alter map/Jobs membership, and block Pipeline Save until reset. No unsupported
Workspace mutation is sent; leaving with pending previews uses the existing unsaved-draft
confirmation. This is an interim UI to validate the interaction, not fulfillment of
persistent OVERRIDE-01. Backend read/write/reconciliation and effective-membership
propagation to Jobs remain required.

Two unrelated lint warnings reported from the v1 candidate were corrected:
`prefer-const` in `liveCatalogueReadiness.test.js` and an unused import in
`mapController.js`. The reported `preserve-caught-error` error in
`features/map/packages/createPackageGeometrySource.js` cannot safely be changed
from the pinned handoff because that file was absent from the 418-file export;
its current local source must be supplied to complete that correction.

---

## DC-UX-01 — Package-oriented UI cleanup (candidate, 2026-11-06)

Authoritative source: local `main` commit `2d596754d43d00352fe0adfac9b0f8420fb817c8`,
exported by `git archive` with 418 SHA-256-verified tracked files. This is an
uncommitted frontend-only candidate; historical sections below are retained as
context and must not override the baseline.

- The main-map user interface says **Packages** instead of Jobs. Internal `Job`
  identities, event names and the three-part Package/Pipeline/Workspace scope
  remain unchanged. Package status actions are **Done** and **No update** only:
  mutually exclusive, reversible and visually pressed when selected. Reset
  statuses and mock-state narration are removed; one icon-only Refresh resides
  in the stable panel header. Just-completed cards remain visible until a
  refresh/panel close, unless a filter changes their eligibility.
- Both terminal states count as completed for map colors, list filtering and
  hidden-count behavior. Existing `todo` and `inProgress` inputs remain valid
  _internally_ and display as **Open**, not as selectable status actions.
  Status storage remains transient and per full Job tuple, not a backend write.
- Pipeline/Workspace visibility has no redundant count banner. Package
  assignment uses a compact Package selector and bindings on the left, saved
  binding names and ordered Package details above the map on the right. The
  details contain Title, Category, Severity, Details, Nautical charts and
  Publication; technical IDs, AOI references and References are removed from
  the visual details. Removed controls: Show active, permanent Reload pipelines
  and Focus geography. The Pipeline retry remains visible on errors only.
- Free-text **Search this page** matches name, short ID and title among the
  currently fetched Package page; it neither performs backend text search nor
  filters other pages, descriptions or the global total. It makes no extra API
  calls. Category/Status continue using existing server filters.
- The assignment map keeps saved geography, lifecycle and real errors; regular
  “Showing selected…” narration is removed. No ProductCatalogue or backend
  files were changed. Shared navbar/Preferences visual alignment is a separate
  future DC-UX-02 scope.
- **Backend follow-up:** durable Done/No update transitions, completion history,
  server-side search, status filtering, stable sort/pagination and effective
  historical membership require a backend-owned contract. Do not represent
  current temporary mock status or page-local search as that contract.
- **Verification note:** targeted local Node tests run in this offline candidate;
  `npm run check` requires a complete local dependency installation. The pinned
  export contains `createLiveCatalogueMap.js` references to
  `features/map/packages/`, but that directory is absent in the 418-file
  export; verify this source/import completeness in the local checkout before
  claiming a successful build. See `DC_UX_01_VALIDATION.md`.

---

## DC-API-06 — Package AOI and detailed geometry (implementation candidate, 2026-11-05)

**Frontend baseline:** `f36b9956f9d5d9b35addf71b9d90eacd32e19948`.
**Backend contract snapshot:** `8960c5f815d4a4bb3a1af6733406250d024b2334`.
Both uploaded archives and source manifests were verified. This frontend
candidate does **not** include the abandoned earlier DC-API-06 documentation
handoff (which still claimed no geometry GET). It is not committed.

- **GEO-01/GEO-04:** The backend now exposes the existing authorized
  `GET /api/v1/packages/{id}/geometry` with `aoi` and nullable
  `detailedGeometry`. Source contract is verified; deployment availability and
  live geometry are not verified in the frontend test environment.
- The selected Package's rectangular AOI (dashed outline), detailed point,
  multipoint, curve and surface groups are shown on the **assignment map**,
  alongside existing saved Workspace coverage. `detailedGeometry: null`
  produces an AOI-only display without treating missing details as an error.
- The **Jobs main map** renders the selected Job's Package geometry from the
  same endpoint when Job Details opens. It does not fetch all Job AOIs on
  startup, avoids duplicate reads for the same Package and clears selection
  on exit. Mock Job status and mock map layers remain unchanged.
- Source reads are abortable with a 20-second deadline. One selection generation
  owns publication and focus; older Package responses cannot replace later
  choices. No cross-selection geometry cache or Feature Service dependency.
- Package, detailed Feature and Workspace geographies remain distinct.
  Existing Pipeline/Workspace visibility controls, basemaps, map position
  persistence, navigation and bindings are preserved.
- **Next:** Local `npm run check`, live browser test with actual AOI and nullable
  details, access failures, large geometry, Denmark/Greenland projection and
  rapid selections. OVERRIDE-01 manual Workspace membership is still blocked
  pending a separate backend contract. Consider an explicit geometry version/
  conditional read contract only if measured performance or freshness requires it.

---

## DC-STAB-02E — Current scope and targeted regression coverage (candidate, 2026-11-04)

Authoritative baseline: `664be515a00d89985005634336392d47a0fb4ca3`
(user-reported accepted DC-STAB-02D commit). The candidate uses the checksum-verified
02D delivery over the previously verified handoff and accepted 02A/02B/02C
candidate chain. The exact new Git tree is not mounted; a commit-pinned preimage
check must pass before installation. No backend projects or dependencies change.

- **F09 (P3):** The current `FEATURE_WORKSPACE_SCOPE.md` and early architecture
  summary now describe all-Workspace Jobs independent of map visibility,
  allowlisted HTML descriptions, public ArcGIS Basemap Gallery, and opt-in
  per-map position persistence. The live filters hint no longer implies a
  manually selected Workspace.
- `DC_API_BACKEND_GAPS.md` corrects the obsolete `QA-01` missing-`tokens.css`
  assertion. The verified source archive included that file; offline npm
  dependencies/SDK imports were the actual blockers.
- Regression coverage protects all-Workspace membership across map visibility
  changes, HTML sanitization copying and separate Preferences map slots.
  Actual browser parsing, ArcGIS/WebGL and auth checks remain local acceptance.
- Prior prototype/candidate status sections below are historical and do not
  supersede this scope or user-confirmed accepted commits.

### DC-MAP-01 — Denmark and Greenland map extent (P2, implementation candidate)

Requested baseline: `e02bfd84e89740e14f34dcb6d904879df396c136`
(user-reported accepted DC-STAB-02E commit). The exact Git tree is not mounted
in the authoring environment; the delivery requires a commit-pinned preimage
check before installation. The accepted DC-STAB-02E candidate is the controlled
source snapshot used to prepare this change.

- The shared `createDefaultMapConfig()` feeds `createBaseMapView()` for the Jobs
  main map and both live/mock Package assignment maps. Its previous explicit
  `minZoom: 4` prevented the required Denmark/Greenland overview.
- The shared `MapView` defaults now permit zoom level **0**. This removes the
  application-owned lower-zoom restriction without changing the accepted
  default center `[10.4, 56.15]`, initial zoom `6`, rotation constraint,
  basemap selection, navigation controls or MapView lifecycle.
- Defaults are defined in a small SDK-independent configuration module so
  Node tests can verify the bound and independent options for both maps.
  Existing optional per-map saved center/zoom values continue to work,
  including lower zooms, with no migration.
- No new geographic extent, automatic fit, geometry request, Pipeline filtering
  or Workspace data behavior is introduced by this change. The current map
  remains centered on Denmark at initial startup unless a saved position exists.
- ArcGIS `constraints.effectiveMinZoom` also depends on the active basemap's
  supported LODs. Verify the actual zoom-out limit in the local browser for
  Topographic, Oceans, Dark Gray and optional Human Geography Dark; a particular
  basemap may require a follow-up if its LOD range is narrower than expected.

Acceptance: Both Maps reach an overview including Denmark and Greenland in one
view at laptop dimensions; mouse wheel, +/- controls and keyboard navigation
remain usable. Switching basemaps, preserving independent saved positions,
changing Workspace visibility and switching Packages must not recreate a
MapView or trigger Workspace geometry reads solely because of zoom. Confirm
light/dark modes and a normal Denmark startup. Browser/SDK verification is
pending on the implementation candidate.

## DC-STAB-02C v3 — Stable Package assignment selection (candidate, 2026-10-30)

Controlled source: the locally accepted DC-STAB-02C v2 candidate (SHA-256
`2732a9f9f0eea2a57be4857fbe546122584005c721caca29b20b65e8620e7e65`).
Requested Git baseline remains `5d51589c2ba5c86ec67ea01e98fe0b75574e7dd0`;
the independently committed Git tree is unavailable in the authoring environment.
The local v3 preimage guard must pass before replacement.

- Switching Packages previously emitted `feature: null`, `record: null` and
  `draft: null` during every read. That intermediate state showed temporary
  "Select a Package" messages in both assignment bindings and the map.
- `createAssignmentSession` now retains the last complete selection while the
  new Package and its saved bindings load concurrently. It publishes the new
  context in a single state update, ignores superseded responses and joins
  repeated reads for the same pending Package. Pending selections disable edits.
- The assignment page retains its existing Pipeline rows while the next
  catalogue request is pending and marks them `inert`/`aria-busy`; it swaps
  rows only after the new response is ready. It never presents stale rows as
  editable bindings for a newly selected Package. A failed Pipeline load shows
  an explicit error and allows Retry instead of publishing old bindings.
- A failed Package read preserves the prior complete selection and exposes a
  selection-specific Retry. Genuine clearing/reset still shows the explicit
  unselected state. Neither draft binding saves nor the saved Workspace map
  context are changed by a pending request.
- The live API contract, Package/Pipeline identity, map layers, v2 Workspace
  Job-color behavior and accepted F03/F04 race fixes are unchanged. Focused
  session/UI tests cover pending, failure, Retry, duplicated and superseded
  selections, and delayed Pipeline publication. Browser validation is required.

## DC-STAB-02C v2 — Retain verified Workspace colors during Jobs refresh (candidate, 2026-10-30)

Controlled input: DC-STAB-02C v1 SHA-256
`c93ee8cf541c8d7e2e3d69745a41b52e6464a06cb0d28f39106039415a416b91`.
The requested authoritative Git baseline remains
`5d51589c2ba5c86ec67ea01e98fe0b75574e7dd0`; the source is the verified v1
candidate, not an independently retrieved Git tree. Run the local baseline guard
before replacing files.

- Opening Jobs triggers a Jobs refresh but does not require a Workspace geometry reload.
  Previously every loading/error store emission replaced the verified open-Job counts
  with `null`, briefly painting all main-map Workspace polygons neutral blue.
- `features/map/workspaces/createWorkspaceJobColorSync.js` now publishes new counts
  only after an authoritative Jobs load or status change. Loading and failed refreshes
  retain the last verified counts; they do not mark an empty loading list as zero Jobs.
- The first load stays neutral until confirmed. A changed set of Pipeline/Workspace
  identities invalidates old counts; a successful empty Jobs result still colors
  existing Workspaces green (zero open Jobs). The current Jobs error handling remains
  responsible for making failed refreshes visible to the user.
- Workspace geometry, SDK layers, visibility choices, status storage, and the accepted
  F03/F04 mock-map lifecycle fixes are unchanged. Five focused tests cover initial,
  loading, failed, status-update and changed-catalogue transitions.
- Local browser verification must confirm that opening/refreshing Jobs retains the
  previous color without blue flicker after the first successful load. A real catalogue
  scope change may legitimately reset to neutral while the new Jobs read completes.

## DC-STAB-02C — Mock-map highlight cancellation and latest Job geometry (candidate, 2026-10-30)

Requested authoritative baseline: `5d51589c2ba5c86ec67ea01e98fe0b75574e7dd0`.
Implementation source is the verified `4e479073...` handoff plus the accepted
DC-STAB-02A and DC-STAB-02B replacement archives. The new commit tree was not
available in the authoring environment; a required commit-pinned preimage check
must succeed before installing these complete replacement files.

- **F03 (P2):** mock Job/AOI highlight controllers share a lifecycle generation.
  Public `clearHighlight()` invalidates pending queries, LayerView readiness and
  subsequent highlight installation even when no visible handle exists. Destroy
  prevents new highlights. The map-sync coordinator checks its current request
  after rejected AOI/Job scope operations and before invoking highlight effects.
- **F04 (P2):** a per-map `createJobLayerUpdateQueue` serializes and coalesces mock
  Job geometry snapshots. The newest queued snapshot replaces an older pending
  snapshot, never an active write. Preparatory reads and `applyEdits` submission
  check current generation; all sibling layer edits settle before another
  snapshot starts. On teardown queued work is canceled and subsequent writes
  cannot begin. Already submitted ArcGIS edits cannot be rolled back; the latest
  snapshot applies after an older in-flight edit finishes.
- Startup required/deferred geometry and ordinary status/Refresh synchronization
  now use this single queue. Live Workspace geometry, Jobs status persistence,
  Pipeline/Workspace bindings, Preferences and backend contracts are unchanged.
- Regression tests exercise highlight clear/destroy, rejected canceled scopes,
  coalesced snapshots, reversed preparation/edit completion, disposal and edit
  failures using controlled async boundaries. Browser/WebGL verification remains
  necessary before stabilization acceptance.
- Remaining DC-STAB-01 findings: F06 (binding deadline/reconciliation), F07
  (Jobs keyboard focus), and F09 (current documentation drift).

## DC-STAB-02B — Navigation intent ownership and Workspace LayerView notices (candidate, 2026-10-30)

Authoritative requested baseline: `67ae3ba1452075535dec2b59f65a9e53e50833a3`.
Implementation input: the verified `4e479073...` source archive plus the accepted
DC-STAB-02A replacement ZIP, which the user reported committed as this new baseline.
The exact Git commit tree cannot be independently verified in this environment;
local diff/merge review remains required.

- **F02 (P2):** `app/ui/createWorkflowNavigation.js` serializes workflow navigation and
  retains only the latest pending history/button intent. An async Save/Discard/Cancel
  decision cannot publish older route, host visibility, Jobs side effects or focus
  after a newer navigation request. When multiple history changes still request
  leaving the same assignment, the completed decision is reused rather than
  opening a duplicate dialog. Rejected history changes restore the last accepted
  route. Deep links continue using canonical encoded Package IDs.
- **F05 (P2):** `features/map/workspaces/createWorkspaceCoverageStatus.js` handles
  public ArcGIS MapView `layerview-create-error` and `layerview-create` events for
  the main Workspace coverage layer. Rendering failures use the existing visible
  coverage notice callback, deduplicate repeated failures, retain the error while
  overlay preparation succeeds, and clear it only after a new matching LayerView
  succeeds. SDK event listeners are disposed with their map.
- Focused regression tests cover overlapping history intents, cancellation,
  button navigation, destruction, rendering errors, recovery and SDK teardown.
  The existing mock map, API contracts, Package bindings, Jobs status and
  basemap/Preferences ownership are unchanged.
- Local browser instructions: [DC_STAB_02B_VALIDATION.md](DC_STAB_02B_VALIDATION.md).
  DC-STAB-01 findings F03, F04, F06, F07 and F09 remain open.

## DC-STAB-02A — Live Jobs catalogue readiness and in-panel recovery (committed, 2026-10-30)

User-reported accepted commit: `67ae3ba1452075535dec2b59f65a9e53e50833a3`.

Authoritative baseline: `4e4790733bc2c59e74254d3f06a12eef3967e513`.
Scope: DC-STAB-01 findings F01 (P1) and F08 (P3). This is a focused frontend
correction; no other audit findings are claimed as fixed.

- A live Jobs scope starts **uninitialized**, not as an authoritative empty array.
  Only a successful Pipeline/Workspace catalogue response may establish the scope,
  including an explicitly valid zero-Workspace catalogue.
- `createPipelineVisibility` owns the initial catalogue request, bounded by its
  existing AbortController/generation guard. A Jobs read joins an in-flight
  catalogue request, or retries that prerequisite after failure; map-only
  Pipeline/Workspace visibility changes do not reload Jobs.
- Once the catalogue is verified, Jobs membership and Package detail reads retain
  their existing boundaries. A failed prerequisite produces an error in the Jobs
  panel instead of a successful empty list or `Jobs refreshed` notice.
- The first successful catalogue completion avoids a duplicate Jobs load when
  one is already awaiting the prerequisite. Subsequent catalogue reloads replace
  any in-flight Jobs read using the previous scope.
- An initial empty Jobs error in either list or details mode presents an
  accessible `Retry` action; the normal refresh affordances remain unchanged.
- Local validation: [DC_STAB_02A_VALIDATION.md](DC_STAB_02A_VALIDATION.md).
  F02–F07 and F09 remain deferred to the next audit remediation tasks.

## DC-API-05 — Compact Jobs presentation candidate (2026-10-30)

Authoritative repository baseline: `2972cd6356c502a963342122bcbd48a321670eb9`.
The preceding DC-API-04 work is committed and user-accepted. This DC-API-05 change is
an uncommitted frontend-only candidate; run the local quality gate and browser checks
before acceptance.

- Live Jobs cards use the Package `shortId` as their visible identity. A small
  Pipeline / Workspace subtitle distinguishes contextual Jobs for the same Package.
  The internal composite `(packageId, pipelineId, workspaceId)` ID is unchanged and
  is never presented as a user-facing label.
- Live cards retain direct status actions and exact Severity, but remove the extra
  Expand/Collapse card controls, unnecessary Created chip and Expand all/Collapse all
  toolbar actions. Mock cards and their AOI details/expansion remain intact.
- Live Job Details show `shortId`, an optional source Package title, status and Severity,
  plus minimal Pipeline/Created metadata; duplicate Package/Severity facts and repeated
  temporary-status help text are removed. Refresh is an accessible Calcite icon action.
  The panel subtitle still identifies status as mock-only.
- No changes to Job scope, status persistence, sorting, filters, navigation, backend
  contracts, Package assignment, map layers, basemaps or Preferences. Manual Workspace
  overrides and Package/Job coordinates still depend on the existing backend gap register.
- Verification and browser acceptance steps: [DC_API_05_VALIDATION.md](DC_API_05_VALIDATION.md).

## DC-API-04 v5 correction candidate — map viewport, navigation and basemap behavior (2026-10-30)

Controlled input: DC-API-04 v4 (SHA-256 `d9b2bdccbab65df6ff6f13ebe4516af3d896a7d610324afa5f6e1b358f53c068`), based on commit `829bb6ee9ff9b6925431d5f040f9a1b55eba297d`. Browser acceptance and local `npm run check` are pending. This section supersedes the v3/v4 layout and basemap-selection decisions below; other accepted v4 behavior remains in scope.

- **Fixed-width Action Bar and overlay content:** only the Calcite Action Bar consumes a column. The single mutually exclusive Jobs/Pipelines panel is positioned over MapView. Its opening and closing must not resize/recreate the MapView. Move live map zoom controls to the unobstructed bottom-right corner through the public View UI API. The previous `calcite-shell-panel float-content` approach still resized the map in local browser tests and is replaced by application-owned grid layout with public Calcite Actions.
- **Jobs availability:** the live Jobs action must be enabled from the initial main-map render; never gate live Jobs on optional geography startup. Mock startup retains its existing gate. Add regression coverage for live navigation state.
- **Preferences:** the navbar contains only the Preferences gear; theme selection is exclusively within a compact, accessible application-owned panel. Support button click, outside click, Escape, focus restoration, and independent persistence toggles. The earlier Calcite Popover failed to open in the local browser; do not manipulate its shadow DOM.
- **Basemap Gallery:** always offer all four configured basemaps (including opposite-theme choices). Until a user explicitly selects a basemap, changing theme selects `topo-vector` for light or `dark-gray-vector` for dark. After an explicit selection, keep that basemap across theme changes. Preferences provides "Use theme default" to restore automatic behavior. Store an explicit choice only if the user enables basemap persistence; migrate nondefault v4 choices without turning persisted defaults into artificial manual choices. Both maps share the same setting.
- **Workspace controls:** remove the visible Reload text button from the Pipeline panel. The internal catalogue reload method remains available; a browser refresh is an acceptable explicit reload for now. Pipeline and Workspace toggles continue to change only visibility, not cached graphics or Jobs membership.
- **Backend and security:** Package/Job geometry and manual Workspace overrides remain backend-owned gaps (GEO-01/GEO-04/OVERRIDE-01). No invented writes, geometry, auth or Feature Service dependency. User-reported npm audit before the correction found eight vulnerable dependencies (three with `--omit=dev`), with a dry run proposing 16 dependency updates. Dependency remediation is separate from this source candidate and must be generated by npm locally, checked for regressions and audited again before commit/deployment.

## DC-API-04 v3 — accepted browser feedback and correction candidate (2026-10-29)

Controlled implementation input: DC-API-04 v2 candidate based on
`829bb6ee9ff9b6925431d5f040f9a1b55eba297d`. This section records the
requirements and candidate state; it does **not** claim browser acceptance.

- Main map action bar/panels must use Calcite Shell + docked Shell Panel, not map overlays.
  MapView zoom/navigation controls must stay unobstructed. Pipelines and Jobs share one
  mutually exclusive panel host; keyboard and accessible state must remain coherent.
- All Pipelines and their Workspaces are on by default; every Workspace can be independently
  toggled beneath its Pipeline. The Pipeline checkbox is a parent visibility gate that does
  not erase saved child visibility. Neither toggle changes Jobs membership or mock status.
- Workspace color is derived from current **open Jobs** (`todo` and `inProgress`) in the
  Package/Pipeline/Workspace scope: zero = green, 1–2 = yellow, 3–4 = orange, 5+ = red.
  Missing/loading Jobs data stays neutral blue. Thresholds and palette are maintained in
  `src/features/map/workspaces/workspaceJobColors.js` for later review. Colors indicate
  workspace job counts, not the geometries of individual Packages/Jobs.
- Provide 2 light and 2 dark basemap choices on both maps, preserving existing
  `topo-vector` as default. Optional browser-exposed `VITE_ARCGIS_BASEMAP_API_KEY` enables
  ArcGIS basemap styles. Never hardcode or commit the key. Both maps share one basemap
  preference (`localStorage` when available); changing either selector updates both views.
- Safely render backend Package `descriptions[]` as language-separated HTML, preserving
  paragraphs, encoded characters and position tables using a strict element allowlist;
  never inject raw backend markup into a live document element.
- **Confirmed future requirement — editable Workspace membership:** after automatic
  intersection, users may override individual Workspace assignments (including outside
  Package AOI). Current binding and Workspace package APIs do not support a durable override;
  see `DC_API_BACKEND_GAPS.md` OVERRIDE-01. No fake frontend-only Save.
- Package generalized and detailed AOI coordinates remain a backend API gap, not a demand
  for a published Feature Service. This correction must not invent Package footprints.
- Future browser settings follow-up: persist the last per-map extent/center/zoom in localStorage
  with validated spatial reference and a reset action. Only the basemap choice is implemented
  in this candidate. Respect explicit Focus actions and avoid stale map-state restoration.

## DC-API-04 correction candidate — browser feedback (2026-10-29)

Authoritative repository baseline: `829bb6ee9ff9b6925431d5f040f9a1b55eba297d`.
Controlled input: the original DC-API-04 candidate (SHA-256
`678630eea19fc7b703eecd9637672d8e95e5e0cfed90924734fb89ef5914181c`).
The original candidate has not been committed. All following changes are candidate behavior,
not accepted production status until local `npm run check` and browser tests succeed.

| Requirement / observation                     | Current correction                                                                                                                                                      |
| --------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Main map must not require Workspace selection | Replace selector with Pipeline visibility; all Pipelines and all available Workspaces start enabled.                                                                    |
| Each Pipeline may be hidden or shown          | Toggle live main-map Workspace polygons without mutating backend bindings or filtering/resetting contextual Jobs.                                                       |
| Display underlying Package/Job AOIs           | Backend gap GEO-01 remains: Package detail exposes only geometry references. No fabricated footprints.                                                                  |
| Assignment link does nothing                  | Include required `map-focus` render target in the assignment contract and test the constructor contract. Show a notice if initialization fails.                         |
| Remove main-map information box               | Visually hide live map status while preserving screen-reader announcements and error notices.                                                                           |
| Separate Package assignment page              | Header navigation links to `/assignments`; optional stable Package deep link uses `/assignments/packages/{packageId}`. Validate direct access and Back/Forward locally. |
| Move Jobs control left                        | Use a docked public Calcite `action-bar` containing the Jobs action and the Pipelines panel action.                                                                     |
| Reduce live Job Details clutter               | Remove Workspace focus/clear-map actions, internal Job ID, summary and Related AOIs section in live mode. Preserve mock UI.                                             |
| Align page navigation with ProductCatalogue   | Links were supplied but not retrievable in this environment; compare navbar styling locally before accepting visual parity.                                             |

The user locally confirmed the original candidate renders Workspace polygons on the Jobs map,
but could not test Package assignment because its page did not open. Every correction above
requires new local verification; no browser acceptance is implied here. Do not commit until
verification is accepted.

## DC-API-04 — Live Map Geometry candidate (2026-10-29)

Authoritative baseline: `829bb6ee9ff9b6925431d5f040f9a1b55eba297d`.
Status: **Implemented frontend candidate; local quality gate and browser acceptance pending.**
The user reports the preceding integration accepted, with local checks and live binding,
Workspace Jobs, mock-status and Severity browser flows working. Those are user-reported
results, not verification of this geometry candidate.

- Live Jobs map renders the explicitly selected Workspace from existing v1 detail Esri JSON.
  `Focus Workspace` deliberately returns to coverage; ordinary Jobs/status/filter rerenders
  do not reload polygons or reset the view. No global Workspace detail sweep is performed.
- Live Package assignment map now uses the existing MapView/basemap and real Workspace
  GraphicsLayer overlays from the last loaded saved bindings. Unsaved Pipeline checkboxes
  do not alter geography. `Focus Workspaces` refocuses; Retry map recreates only that map.
- Shared validation, four concurrent geometry reads per map, per-read 20-second timeout,
  cancellation, Pipeline/Workspace identity checks and generation-owned publication are in place.
  No cross-selection or persistent geometry cache is introduced.
- GEO-02's Feature Service assumption is superseded: backend Esri JSON is sufficient.
  GEO-01 remains a precise missing read-only Package AOI coordinates contract. No Package or
  Job footprint is invented; reference fields remain metadata. No Feature Service is required.
- Straight polygon rings, multipart polygons/holes, WKID/latestWKID and WKT are supported
  subject to ArcGIS projection support. Curve rings fail explicitly; see GEO-03.
- Mock map, bindings, contextual statuses, exact Severity, authentication and backend code
  are preserved. No dependency or lockfile changes; no commits.

Actual run details and source omissions are in `DELIVERY/IMPLEMENTATION_REPORT.md` in the
candidate ZIP. The snapshot lacks `tokens.css` and dependencies; local build/browser gates
remain required. Follow [geometry browser verification](DC_API_GEOMETRY_VERIFICATION.md).
The older candidate status below is historical where superseded by this section.

## DC-API combined integration candidate — current status (2026-10-28)

Status: **In progress — source implementation candidate delivered; local acceptance pending.**
Authoritative baseline: `08d9281fe35b06012bda430c94767ef69a439d3e`.
Source ZIP SHA-256: `9f18f23d319d4eccda61c8bddaebfb532c0eb06cd976afe0b5cfe3331ba51238`.
All 937 selected source files and handoff checksums were verified before implementation.

| Scope                                                                    | Candidate state                                                                                                                                                                         |
| ------------------------------------------------------------------------ | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| DC-API-01 transport/read adapters                                        | Implemented; controlled-fixture tests. Explicit live/mock configuration, exact integer JSON, real v1 normalization and pagination; deployment/auth unverified.                          |
| DC-API-02 Package assignments                                            | Implemented in existing four panels. Multi-Pipeline binding writes, per-request outcomes, preflight and post-write reconciliation, retained failed draft, read-only derived Workspaces. |
| DC-API-03 Workspace-backed Jobs                                          | Implemented list/service path in existing Jobs panel. Complete selected Workspace membership, contextual identity, exact Severity sort, isolated resettable mock status.                |
| Live generalized AOI / Workspace overlays                                | Blocked by GEO-01/GEO-02. Honest missing-geometry state; no synthetic replacement. List access remains available.                                                                       |
| Demo regression                                                          | Existing mocks and UI paths retained; dependency-free regression tests run. ArcGIS/browser acceptance pending.                                                                          |
| Final Job lifecycle, comments, deadline/follow-ups, bands, durable store | Deferred. See current gap register; no invented live contract.                                                                                                                          |

Authoritative current scope is [FEATURE_WORKSPACE_SCOPE.md](FEATURE_WORKSPACE_SCOPE.md).
A Package owns one generalized AOI and detailed Features; a Package is not a Feature.
Pipeline binding is the editable relation. Workspace membership derives from overlap.
Jobs use `(packageId, pipelineId, workspaceId)`; status is mock-only at that scope. Severity
is Package priority, smaller first, zero highest, uint64 maximum Not prioritized, null unknown.

No backend project or package-lock changes; no dependency additions or commits.
Exact current test logs/file inventory are in the candidate delivery report. The full check
is blocked by missing dependencies; do not reuse historical test counts as current results.
Next: run [local verification](DC_API_LOCAL_VERIFICATION.md), capture permitted API response
and mutation evidence, resolve geographic mapping, then accept/revise the candidate.

## Historical DC-001 tracker and preserved demo behavior

All prior status/baseline descriptions below are historical. They do not override the current
Package/Pipeline/Workspace decisions. Historical task IDs are intentionally retained.

This document is the source of truth for DataCatalogue project goals, requirements, architecture decisions, folder structure, implementation order, open questions and progress.

Keep this document updated when requirements, technical decisions, backend assumptions or implementation status change.

The DataCatalogue scope below supersedes the earlier Jobs/AOI-only delivery order. Historical phase entries and `JM-*` task IDs are retained for traceability; they are not renamed or newly revalidated by this candidate. Accepted assignment-page requirements are recorded in [FEATURE_WORK_STREAM_SCOPE.md](FEATURE_WORK_STREAM_SCOPE.md).

## 1. Project summary

DataCatalogue supports two related but distinct workflows: the existing Jobs/AOI main map and the prototype assessment of incoming geographic Features against Work streams.

DC-001 provides a separate Feature-to-Work stream assignment page candidate. Features, Work streams, work-area AOIs, ENC cells and Jobs remain separate concepts. Assigned indicates an active Work stream link, not completion of downstream chart updates.

```txt
S100Services/
  src/
    ProductManager/
    DataCatalogue/
```

Follow Product Manager patterns where useful, without coupling domains or changing API projects. The DC-001 frontend candidate uses the accepted Work stream terminology without renaming external API contracts.

## 2. Current project status

Status: DC-001 final visual/interaction polish candidate prepared; full dependency-backed checks, browser acceptance and live Work stream service verification remain pending.

Authoritative DC-001 input: `184fdca6f5f8d87dc7a3a878c867b6714ec873f8`. The archive and context SHA-256 values were verified against the supplied manifest. The accepted DataCatalogue rename is preserved. Informational local changes were not exported and are not reconstructed.

The corrected candidate keeps the independent four-region assignment workflow and explicit Jobs-open navigation, scopes the Jobs/AOI startup gate to its workflow host, standardizes the frontend domain on Work stream, gives the assignment map a larger right-column share, uses a compact map Retry icon, seeds deterministic saved-comment history, keeps paged NM/KP Features behind their service boundary, and renders the complete applicable Work stream list in its scroll region. New comments require an active draft assignment. Jobs/AOI remains the default. See section 20 and [DC_001_VALIDATION.md](DC_001_VALIDATION.md) for validation and remaining integration work.

Current known baseline:

- The accepted baseline places the frontend in `src/DataCatalogue` with DataCatalogue branding and internal namespace.
- Vite dev server works.
- Use `npm run check` for readiness; use `npm run rdy` only when a development server is also wanted.
- Calcite stylesheet import uses `@esri/calcite-components/main.css`.
- ArcGIS Maps SDK theme CSS is switched at runtime between light and dark mode.
- Package versions are aligned with the current Product Manager major-version baseline.
- Feature-based folder structure is in place.
- Jobs are loaded through a mock backend hidden behind services.
- ArcGIS Map/MapView lifecycle is isolated under `features/map/core`.
- AOIs are displayed through an ArcGIS FeatureLayer from runtime configuration.
- Current AOI field mapping uses the test Feature Service and is not final backend contract.
- Jobs are displayed on the map through read-only client-side point and polygon FeatureLayers.
- Jobs panel starts closed and can be opened from the navbar, AOI popup flow or Job popup flow.
- Shared Job filters affect both the Jobs panel and map Job layers.
- Done Jobs are hidden by default and can be shown with the explicit `Done` status filter.
- AOI popup content shows related Job summary counts.
- AOI `Show related Jobs` opens the Jobs panel, highlights the selected AOI and scopes map Job layers to related Jobs.
- Selecting a Job highlights the Job geometry and related AOIs.
- Job point clustering is implemented with count, priority pie and priority group modes.
- Job cluster picker is implemented for point clusters.
- Hover feedback supports Jobs and AOIs and clears reliably when the pointer leaves the map.
- Jobs panel supports a dedicated Job details mode in addition to list mode.
- Job details mode has sticky panel navigation, sticky selected Job context, status mutation controls and read-only Job metadata.
- AOI overview filters are available from the Filters popover and can filter AOIs by visible Jobs, active Jobs and high-priority Jobs.
- AOI overview controls use compact button groups, a stable active-filter summary, section header hover hints and a dedicated `Clear AOI overview` action.
- Global `Clear filters` is available from the Filters popover header and clears both Job filters and AOI overview filtering.
- AOI overview map filtering surfaces a map warning when the active overview produces no matching AOIs or when relation ids are incompatible with the current AOI service identifier field.
- Job status mutations now sync map Job layers, AOI renderer summaries and active map scope/highlight state without requiring manual refresh.
- Job service now uses an explicit adapter boundary. The mock backend remains the default adapter, and a future HTTP adapter seam exists without introducing endpoint or auth assumptions.
- AOI service readiness has been reviewed after the Job service adapter work. AOI FeatureLayer ownership remains the right current approach, and canonical queried AOI state remains deferred until final AOI service inputs are known.
- Phase 20 adds regression tests for Job service adapter boundaries, Job store mutation metadata, AOI readiness validation and AOI overview fallback/no-match behavior without changing runtime behavior.
- Startup stage coordination is now isolated behind a startup controller with regression tests for stage order, retry reuse and invalid Jobs load results.
- Map refresh and selection restore coordination is now isolated behind a map sync coordinator with regression tests for manual refresh, mutation sync, selected AOI restore, selected Job restore and stale refresh guards.
- Cluster picker popup state detection is more robust when Job filters, AOI-scoped Job map filters, cluster settings or refreshed Job data change while a cluster popup is open.
- Job popup lifecycle is now coordinated with selected-Job panel context so normal Job popups can stay open while details are used, but close when the selected-Job context is left.
- Jobs overlay layout now fills the map workspace height without leaving a bottom gap in list or details mode.
- Filters popover layout, low-height scrolling and Escape close behavior have been polished for laptop/desktop use without changing filter state ownership or map/list filtering behavior.
- User-driven map/list transitions cancel pending async map refresh restore work so stale AOI/Job scope or highlight state cannot be reapplied after the user changes context.
- The current UI-polish baseline is considered stable. Do not start additional UI polish unless manual testing finds a concrete reproducible issue.
- Final Jobs/AOI backend integration remains gated by confirmed inputs. This does not block the separately accepted mock assignment page or its verified direct-browser test map integration.
- Backend/AOI readiness gate has been converted into a concrete input checklist for future Job HTTP adapter, AOI Feature Service and relation-ownership work.

Current known limitations:

- AOI renderer enrichment is still asynchronous after filter changes, but mutation-driven AOI renderer flashing has been fixed.
- AOI overview filtering can only apply destructive AOI layer filtering when relation AOI ids are compatible with the current provisional AOI `GlobalID` field.
- AOI clustering or AOI cluster-like overview is still deferred until real AOI geometry density and shape are confirmed.
- Job polygon clustering is deferred because centroid-based clustering could hide real polygon footprint.
- Final AOI Feature Service fields, auth requirements, geometry characteristics and backend relation ownership remain unconfirmed.
- Backend/AOI input checklist is documented, but the required endpoint, auth, field, geometry and relation-ownership answers remain unavailable.

## 3. Product principles

### 3.1 Primary goal

Support manual assessment of incoming Features and retain visibility of geographic work that needs to be done. The next delivery is defined in `FEATURE_WORK_STREAM_SCOPE.md`.

Existing Jobs/AOI goal: make it difficult to miss Areas of Interest that require work.

The user should be able to:

- open the app and understand where Jobs exist geographically
- quickly filter to AOIs with active Jobs
- inspect an AOI and see related Jobs
- inspect a Job and see related AOIs
- update simple Job status
- use either the map or a Job list depending on workflow

### 3.2 What DataCatalogue is not

DataCatalogue is not intended to become a heavy case-management system.

Avoid adding complex workflow unless it becomes an explicit requirement.

Jobs should remain simple:

- created date
- optional deadline
- priority
- status
- related AOIs
- simple status buttons

### 3.3 User-facing language

All authored UI text must be English. Source data retains its original language; Danish notice content is not translated just to display it.

Use the user-facing term `Jobs`.

Do not use these as app labels:

- Tasks
- Opgaver
- Corrections, unless a later requirement explicitly introduces it as a different domain concept

Danish can be used in internal planning conversations, but not in app UI.

## 4. Core domain concepts

## 4.1 Area of Interest

An Area of Interest, abbreviated AOI, represents a geographic area defined through an ArcGIS/Esri Feature Service.

AOIs are expected to be polygons unless the actual Feature Service proves otherwise.

AOI responsibilities:

- load from ArcGIS/Esri Feature Service
- display on the map
- support hover/selection feedback
- support popup
- show related Jobs
- support filtering
- participate in clustering or cluster-like overview
- support navigation from AOI to related Jobs

Important constraint:

AOI geometry and AOI clustering must be treated carefully. If AOIs are large or irregular polygons, clustering the polygons directly may misrepresent the work distribution. The implementation should support using an AOI display layer and a separate derived cluster layer if needed.

## 4.2 Job

A Job is a simple work item that can affect one or more AOIs.

Minimum Job fields:

```txt
id
title
summary or description
createdAt
deadline
priority
status
relatedAoiIds
```

Initial priority values:

```txt
Low
Medium
High
```

Initial status values:

```txt
To do
In Progress
Done
```

Suggested internal enum values:

```txt
todo
inProgress
done
```

Use stable internal values and map them to user-facing labels in UI/domain helpers.

## 4.3 AOI/Job relationship

A Job may affect one or more AOIs.

An AOI may have zero or more Jobs.

The final backend responsibility is not decided yet. The relation may be:

- returned directly by backend
- calculated by backend using geometry
- temporarily calculated by frontend
- temporarily mocked

Architecture rule:

UI must not know whether AOI/Job relations came from mock data, frontend spatial calculation or backend relation data.

Use a relation service/domain layer.

## 5. Functional requirements

## 5.1 Map

The map must support:

- ArcGIS Maps SDK for JavaScript
- AOI Feature Service loading
- AOI display
- AOI hover feedback
- AOI selection feedback
- AOI popup
- clustered or cluster-like overview
- filtering
- quick filters
- filtering AOIs by selected Job
- clear loading states
- clear empty states
- clear error states

## 5.2 Clustering and geographic overview

The app must help users quickly identify areas with many Jobs.

Initial clustering/overview requirements:

- show AOIs with related Jobs
- visually distinguish AOIs with active Jobs
- visually distinguish high-priority Jobs where possible
- support zooming from overview to individual AOIs
- avoid misleading polygon clustering

Preferred initial direction:

- display actual AOI polygons for detailed spatial context
- consider a derived AOI centroid/representative-point layer for clustering
- keep cluster configuration isolated in `features/map/layers`
- keep cluster business meaning isolated in domain helpers
- disable clustering or change representation when zoomed in enough to inspect AOIs directly

Open issue:

The correct cluster strategy depends on actual AOI geometry size, shape and density.

## 5.3 Filters

The app must support shared filters used by both map and list where possible.

Initial filters:

- AOIs with Jobs
- AOIs with active Jobs
- AOIs with high-priority Jobs
- Jobs by status
- Jobs by priority
- Jobs due soon
- Jobs without deadline
- AOIs affected by selected Job

Filtering principles:

- filters should be represented as state, not scattered DOM logic
- filter predicates should live in domain/service utilities
- map and list should consume the same filter state
- quick filters should be easy to extend

## 5.4 AOI popup

AOI popup must show:

- AOI name or display identifier
- AOI metadata needed for user recognition
- related Job count
- active Job count
- high-priority Job count, if available
- action to open related Jobs
- action to filter or focus related Jobs, if useful

The AOI popup should follow the Product Manager pattern of custom popup UI/actions where appropriate.

Avoid locking the app into Esri default popup actions if custom actions give better control and consistency.

## 5.5 Job list

The app must include a Job list view/panel.

The Job list must show:

- title
- status
- priority
- created date
- deadline, if set
- related AOI count
- clear loading/error/empty states

The Job list should support:

- selecting a Job
- changing Job status
- filtering by status
- filtering by priority
- focusing/filtering the map to AOIs affected by the selected Job
- opening related AOI information where practical

## 5.6 Job details

Job details should show:

- title
- summary or description
- created date
- deadline
- status
- priority
- related AOIs
- mutation state if status update is running
- clear error feedback if update fails

Do not add heavy editing forms unless required later.

## 5.7 Job status mutations

Users must be able to change status using simple buttons:

- To do
- In Progress
- Done

Mutation behavior:

- show per-Job loading state
- prevent duplicate mutation clicks for the same Job
- show success notice
- show failure notice
- preserve user context after mutation
- allow mock backend failures to surface in UI

## 5.8 Cyclic mock work

The mock backend must simulate cyclic work.

When a Job is marked `Done`, the mock backend should sometimes create a new Job.

This behavior must be:

- isolated in mock backend/service code
- visible through a user-facing notice
- deterministic enough for development if seeded mode is later added
- easy to disable or tune

## 5.9 Notices

Notices must be used for important user-visible outcomes:

- Job status updated
- Job status update failed
- new mock Job created
- AOI loading failed
- Job loading failed
- refresh failed
- filters produce no results, if useful
- backend conflict, when later supported

Notices should use a centralized service, not ad hoc DOM messages scattered across features.

## 5.10 Theme

DataCatalogue must support dark and light mode.

Theme behavior should follow Product Manager patterns where useful.

Initial requirements:

- support light mode
- support dark mode
- persist or respect existing app preference if Product Manager has a reusable pattern
- ensure map, Calcite components and custom CSS remain readable in both modes

## 5.11 Refresh

Refresh behavior should be planned early, even if not fully implemented first.

Expected future behavior:

- manual refresh
- possible auto-refresh
- preserve filters where practical
- preserve selected AOI/Job where practical
- do not use full-screen loader for silent refresh
- show notice on refresh failure

## 6. Non-functional requirements

## 6.1 Maintainability

Code should be easy to replace, test manually and refactor.

Rules:

- keep UI components thin
- keep backend/mock normalization out of UI
- centralize app state where needed
- avoid circular imports between features
- avoid hidden global mutable state unless documented
- keep file responsibilities narrow
- document important flows in README files when they become non-trivial

## 6.2 Security

The project is open source.

Never commit:

- tokens
- credentials
- private service URLs
- private portal configuration
- user-specific settings
- generated secrets
- real sensitive operational data

Use `.env.example` with placeholders.

Environment variables must use the `VITE_` prefix only when they are safe to expose to browser code.

## 6.3 Backend flexibility

There is no backend yet.

Frontend must not lock itself to a final backend contract too early.

Rules:

- use services/adapters
- normalize incoming data to frontend models
- isolate mock data
- make mocked responses resemble likely backend result shapes without pretending the contract is final
- document backend assumptions in this file or `BACKEND_CONTRACTS.md`

## 6.4 Performance

Performance concerns to keep in mind:

- AOI Feature Service may contain many geometries
- clustering and filtering can become expensive
- Job/AOI relation mapping can become expensive
- map refresh should avoid unnecessary full reloads
- large data updates should avoid blocking UI

Early implementation can be simple, but architecture should not prevent later optimization.

## 6.5 Accessibility and UX

Use Calcite and Bootstrap patterns consistently.

UX requirements:

- clear button labels
- visible focus states
- no status conveyed by color alone
- readable empty/error/loading states
- status and priority labels should be text-based
- map interactions should have list/panel alternatives where practical

## 7. Folder structure

Initial structure:

```txt
DataCatalogue/
  docs/
    PROJECT_TRACKER.md
    BACKEND_CONTRACTS.md
    ARCHITECTURE.md

  public/

  src/
    app/

    features/
      aoi/
        api/
        config/
        domain/
        services/
        state/
        ui/

      jobs/
        api/
        domain/
        mock/
        services/
        state/
        ui/

      relations/
        domain/
        services/

      map/
        config/
        core/
        filters/
        layers/
        popups/

      notices/
        services/
        ui/

      theme/

    shared/
      api/
      config/
      dom/
      errors/
      events/
      utils/

    styles/
```

## 7.1 Folder responsibilities

### `src/app`

Application composition and lifecycle wiring.

Allowed responsibilities:

- app bootstrap
- root layout composition
- feature initialization
- high-level state wiring

Avoid:

- backend calls
- feature-specific business logic
- direct mock data access

### `src/features/aoi`

AOI-specific logic.

Allowed responsibilities:

- AOI frontend model
- AOI Feature Service loading
- AOI normalization
- AOI state
- AOI UI components
- AOI filtering helpers
- AOI display metadata

### `src/features/jobs`

Job-specific logic.

Allowed responsibilities:

- Job frontend model
- Job service API
- mock Job backend
- status mutation service
- cyclic mock Job behavior
- Job state
- Job list UI
- Job detail UI
- Job filtering helpers

Rule:

UI may use `jobs/services`, but must not import from `jobs/mock` directly.

### `src/features/relations`

AOI/Job relation-specific logic.

Allowed responsibilities:

- relation frontend model
- relation source values
- relation lookup helpers
- deriving relations from mock Jobs
- deriving AOI Job summaries
- finding Jobs for an AOI
- finding AOIs for a Job

Rules:

- relation code may use `jobs/services`, but must not import from `jobs/mock` directly
- relation code must not own canonical Job or AOI state
- UI must not know whether relations came from mock Jobs, frontend geometry or backend data

### `src/features/map`

Map-specific logic.

Allowed responsibilities:

- ArcGIS Map and MapView creation
- layer creation
- layer lifecycle
- clustering config
- map filters
- popup integration
- map selection/highlight behavior

Avoid:

- storing canonical Job state
- backend response normalization
- mock data creation

### `src/features/notices`

Notice system.

Allowed responsibilities:

- notice rendering
- notice queue/state
- notice service API
- mapping API/mutation outcomes to user-facing messages

### `src/features/theme`

Theme integration.

Allowed responsibilities:

- dark/light mode
- persisted theme preference
- Calcite theme integration
- theme toggle UI, if needed

### `src/shared`

Shared utilities with no domain ownership.

Allowed:

- generic API result wrapper
- error normalization
- DOM helpers
- config helpers
- event utilities
- small pure utilities

Avoid:

- dumping domain logic here
- creating vague catch-all files
- moving feature logic into shared prematurely

## 8. Architecture decisions

## 8.1 Use feature-based structure from project start

Status: Done

DataCatalogue will use a feature-based frontend structure from the beginning instead of growing folders organically. The top-level app structure follows Product Manager where useful, but DataCatalogue separates AOI, Jobs, Map, Notices and Theme responsibilities early to avoid later structural refactoring.

## 8.2 Keep mock backend behind services

Status: Done

Initial Jobs data will be provided by a mock backend, but UI code must not import mock data directly. Job UI should depend on service/domain functions so the mock backend can later be replaced by a real backend adapter.

## 8.3 Keep package versions aligned with Product Manager

Status: Done

DataCatalogue should initially stay aligned with Product Manager package major versions unless there is a specific reason to diverge. The initial Vite dependency was changed from an open-ended `>=7.3.1` range to `^7.3.1` to avoid unintentionally installing Vite 8 during project bootstrap.

## 8.4 Use Calcite 5 stylesheet entrypoint

Status: Done

Calcite 5 stylesheet imports should use `@esri/calcite-components/main.css` instead of deep `dist/...` CSS imports, because package exports can block deep imports in modern Vite versions.

## 8.5 Treat AOI/Job relation mapping as a service concern

Status: Proposed

The UI should not know whether AOI/Job relations are mocked, calculated in frontend or returned by backend. Relation lookup should be provided through a service/domain layer.

Rationale:

This keeps the app flexible while the backend contract is not decided.

## 8.6 Avoid direct polygon clustering assumptions

Status: Proposed

AOI clustering must not assume that clustering AOI polygons directly is always correct. If AOIs are large or irregular, a derived representative point layer should be considered for clustering while preserving polygon display for detailed inspection.

Rationale:

Direct polygon clustering can misrepresent spatial distribution if AOIs vary greatly in size or shape.

## 8.7 Use stable frontend models

Status: Proposed

Incoming AOI and Job data should be normalized into stable frontend model shapes before reaching UI components.

Rationale:

Backend contracts are not final, and UI should not be refactored whenever response casing, field names or metadata structure change.

## 8.8 Use user-facing status labels separately from internal status values

Status: Proposed

Internal Job statuses should use stable code values such as `todo`, `inProgress` and `done`, while UI labels should display `To do`, `In Progress` and `Done`.

Rationale:

This avoids coupling UI labels to logic and makes future localization or label changes safer.

## 8.9 Use Product Manager-style map-first shell

Status: Done

DataCatalogue should use a Product Manager-style map-first shell instead of a generic dashboard layout. The map should be the primary workspace, with navigation/header and panels layered over the map where practical.

Rationale:

Product Manager uses a full-height map workspace with app UI around and over the map. DataCatalogue should preserve that UX direction so Jobs, filters and AOI details can become panels or overlays without later layout refactoring.

## 8.10 Match Product Manager navbar and overlay behavior

Status: Done

DataCatalogue should use Product Manager's navbar baseline more closely: GST logo, `#456178` navbar color, 50px header height, text navigation in the navbar and action/filter controls in the header area.

Jobs should open as a left-side overlay panel above the map and must be closable. This preserves the right side of the map workspace for future Job-related tools and detail actions.

Quick filters should be accessible from the navbar. A dedicated Filters panel can be used when filters need more explanatory text or advanced controls.

## 8.11 Use a navbar HTML template like Product Manager

Status: Done

DataCatalogue should use a static navbar template in `public/components/navbar.html` and enrich it from JavaScript, matching the Product Manager pattern more closely than constructing the entire navbar in JS.

The navbar should use Product Manager's header baseline: `#456178`, 50px height, GST logo, centered text navigation and Calcite action icons on the right.

Filters should be opened from a right-side navbar Calcite dropdown, not as a permanent map panel. Quick filters should live inside that dropdown until shared filter state is implemented.

Rationale:

This keeps the shell closer to Product Manager, makes the navbar easier to compare and maintain, and avoids hardcoding too much Product Manager-style markup inside `createApp.js`.

## 8.12 Prefer Calcite components and log active opt-outs

Status: Done

DataCatalogue should use Calcite and Calcite Components where they fit the UI need. When the project actively chooses not to use Calcite for a UI element where a relevant Calcite component was considered, the decision must be logged in `docs/CALCITE_USAGE_LOG.md` with the reason and any feedback that may be useful to Esri.

Normal semantic HTML used for layout and document structure is not considered a Calcite opt-out.

Rationale:

This keeps UI decisions explicit, makes Product Manager alignment easier to review and preserves feedback that may be useful when Calcite components do not fit a specific app-shell need.

## 8.13 Use native navbar panel toggle when Calcite button styling does not fit

Status: Done

The Jobs navbar control uses a native `button` with `calcite-icon` instead of `calcite-button`.

Rationale:

`calcite-button` worked functionally but produced styling and focus behavior that did not fit the Product Manager-style navbar. The decision is logged in `docs/CALCITE_USAGE_LOG.md` as an active Calcite opt-out.

## 8.14 Add lint, format and HTTPS dev server foundation

Status: Done

DataCatalogue uses ESLint flat config, Prettier and an HTTPS Vite dev server through `vite-plugin-mkcert`.

Rationale:

Linting and formatting should be available early so implementation quality does not drift. HTTPS should be available from the start because ArcGIS/browser integrations and future auth-related flows may require secure local development behavior.

## 8.15 Align package versions with current Product Manager state

Status: Done

DataCatalogue should align package versions with the current Product Manager implementation, not only with the originally documented package versions. Vite is kept on version 8 because Product Manager has also been updated to Vite 8.

Rationale:

Product Manager is the practical baseline for DataCatalogue. Package alignment should follow the actively maintained project state to avoid unnecessary divergence.

## 8.16 Use square corners for panels and app surfaces

Status: Done

DataCatalogue should generally use square corners for panels, popovers, notices, map overlays and app surfaces. Rounded corners are acceptable for navbar actions and compact header controls where they match the Product Manager style.

Rationale:

This keeps DataCatalogue closer to the visual style used in Product Manager and avoids drifting into a generic rounded dashboard look.

## 8.17 Include Job geometry in mock data without coupling UI to spatial logic

Status: Done

Mock Jobs include geometry within Denmark and the surrounding Danish waters. Mock geometry may be either point or polygon geometry.

The UI must not use Job geometry directly for AOI/Job relation logic. Initial relation flow should use mocked `relatedAoiIds` through the relation/service layer. Later, relation logic can be replaced by frontend spatial calculation or backend-provided AOI/Job relations.

Rationale:

This supports realistic map-oriented development while avoiding early coupling to an unconfirmed backend or spatial relation strategy.

## 8.18 Add lightweight color guide before expanding UI states

Status: Done

DataCatalogue should define a lightweight color guide early instead of letting priority, status, filter and notice colors emerge randomly during implementation.

The first color guide should be implemented as CSS variables and used for Job priority and status UI. It should stay small and practical, and can be refined later when dark mode and map symbology are implemented.

Rationale:

Priority and status are central to the Job workflow. Defining their colors early improves consistency and avoids a later UI color refactor.

## 8.19 Hide Done Jobs from the default Jobs list

Status: Done

Done Jobs should remain in state/mock data but be hidden from the default Jobs list. The default list should focus on actionable work.

A later filter can allow users to include Done Jobs when needed.

Rationale:

The main workflow is to identify remaining work. Showing Done Jobs by default adds noise and reduces the usefulness of the Jobs panel.

## 8.20 Use collapsible Job cards in the Jobs panel

Status: Done

Job cards should be collapsed by default and show only title, status, priority and status action buttons. Users can expand a Job to inspect summary, created date, deadline and related AOI count.

Geometry type should not be shown in the Job card because geometry is primarily map information.

Rationale:

The Jobs panel should remain scannable. Users need to identify and act on Jobs quickly, while detailed metadata should still be available on demand.

## 8.21 Use status buttons as the primary Job status indicator

Status: Done

Job cards should not show a separate status badge when status action buttons are already visible. The active status button should visually indicate the current Job status.

Rationale:

Showing both a status badge and status buttons duplicates information and makes the card harder to scan.

## 8.22 Keep collapsed Job cards information-dense

Status: Done

Collapsed Job cards should show the key operational information: title, priority, created date, deadline, affected AOI count and status actions. Expanded content should be reserved for summary text and later supporting links/actions.

Rationale:

The Jobs panel is primarily a work queue. Users should be able to scan and act on Jobs without expanding each card.

## 8.23 Defer deadline editing until workflow is confirmed

Status: Done

Deadline should be displayed in the Job card, but editing deadline should not be implemented until it is confirmed as part of the frontend workflow.

Rationale:

Deadline editing introduces mutation handling, validation and backend contract assumptions. It should not be implemented before the workflow is confirmed.

## 8.24 Split global CSS by UI area

Status: Done

DataCatalogue CSS should be split by UI area once the app has more than generic bootstrap styling. `main.css` should only import CSS sections, while navbar, map, overlays, notices, Jobs UI, filter popover and design tokens live in separate files.

Rationale:

This follows the Product Manager direction and prevents `main.css` from becoming a large mixed-responsibility stylesheet.

## 8.25 Keep newly completed Jobs visible until refresh or panel close

Status: Done

When a user marks a Job as Done, the Job should remain visible in the current Jobs panel session so the result of the action is visible. Done Jobs are hidden again after refresh or when the Jobs panel is closed and reopened.

Rationale:

Removing a Job immediately after clicking Done makes the UI feel abrupt and can make users unsure whether the update succeeded.

## 8.26 Queue mock-created Jobs until refresh or panel reopen

Status: Done

Mock-created Jobs should be stored in the mock backend immediately, but should not be inserted into the currently visible Jobs list immediately after a status update.

New mock-created Jobs should become visible after refresh or after the Jobs panel is closed and reopened.

Rationale:

The real backend is expected to create later Jobs through a slower process. Showing newly created Jobs immediately after clicking Done makes the mock UI feel less realistic and visually abrupt.

## 8.27 Avoid transient updating UI for Job status mutations

Status: Done

Job status updates should not show a temporary inline "updating" message or force a visible card re-render before the mutation result is returned.

A local pending guard prevents duplicate status clicks while the mock/backend mutation is running, but the card UI should only change when the mutation result updates the Job state.

Rationale:

The inline updating state made the Jobs panel flash and made small status updates feel visually heavier than necessary.

## 8.28 Add dedicated relation feature boundary

Status: Done

AOI/Job relation logic lives under `features/relations` instead of being owned by either `features/aoi` or `features/jobs`.

Rationale:

AOI/Job relations are shared by AOI popups, Job details, filters and map rendering. A dedicated relation feature keeps cross-domain logic out of UI components and avoids making either AOI or Jobs responsible for the other domain's canonical state.

## 8.29 Add AOI renderer foundation before final relation matching

Status: Done

AOI renderer logic lives under `features/map/layers` and uses relation summaries as best-effort input.

Current behavior:

- AOIs get a neutral default renderer when no relation summaries match.
- AOIs can be styled as having active Jobs or high-priority active Jobs when relation summary ids match the AOI Feature Service id field.
- Renderer enrichment does not block map startup.

Rationale:

The current test Feature Service uses `GlobalID` as the provisional AOI id, while mock Jobs may still use mock AOI ids. The renderer must therefore be ready for real relation matching without making the current map depend on matching test data.

## 8.30 Add selected AOI to related Jobs flow

Status: Done

AOI popup actions can now open the Jobs panel scoped to Jobs related to the selected AOI.

Current behavior:

- AOI popup includes a `Show related Jobs` action.
- The action resolves the selected AOI id from the Feature Service attributes.
- Selected AOI state is stored in `features/aoi/state`.
- The Jobs panel can show a scoped view for the selected AOI.
- The scoped Jobs list uses relation service helpers instead of importing mock data directly.

Rationale:

The main workflow requires users to start from an AOI and inspect related Jobs. This flow connects the map and Jobs panel while keeping relation-source details isolated behind service/domain code.

## 8.31 Keep AOI popup action wiring production-safe

Status: Done

Temporary AOI popup debug logging was removed after the `PopupViewModel` action flow was verified.

The Jobs overlay close flow now moves focus back to the navbar Jobs control before hiding the panel.

Rationale:

The popup action debug logs were useful while diagnosing the lazy ArcGIS popup lifecycle, but they should not remain in normal development output. Moving focus before hiding the panel avoids browser accessibility warnings caused by hiding a panel while a descendant still has focus.

## 8.32 Add read-only Job geometry layer foundation

Status: Done

Job geometry is displayed on the map through client-side ArcGIS `FeatureLayer`s populated from Job service data.

Current behavior:

- Point Jobs are displayed in a dedicated Job point layer.
- Polygon Jobs are displayed in a dedicated Job polygon layer.
- Job geometry layers are read-only.
- Job geometry is styled by active priority and Done status.
- Job geometry popups show basic Job metadata.
- Job data is loaded through `jobs/services`, not directly from `jobs/mock`.

Rationale:

Jobs may use different geometry types, and ArcGIS client-side FeatureLayers are geometry-type specific. Splitting point and polygon Jobs keeps renderer, popup and later selection/highlight behavior isolated while preserving the service boundary around mock data.

Implementation note:

Client-side Job FeatureLayer data is replaced with `FeatureLayer.applyEdits()` instead of mutating `layer.source` after load. ArcGIS does not propagate `source` mutations after a client-side FeatureLayer has loaded.

## 8.33 Add Job selection as shared map/list state

Status: Done

Job selection is represented as frontend state shared by the map and Jobs panel.

Current behavior:

- selecting a Job geometry popup action opens the Jobs panel
- the matching Job card is expanded and focused
- selected Job geometry is highlighted on the map
- AOI scoped mode is cleared when opening a specific Job from the map
- selected Job state is cleared when returning to the normal Jobs list or closing the Jobs panel
- related AOI highlighting is deferred until the basic Job selection flow is stable

Rationale:

Job geometry is now visible on the map, and users can move directly from map geometry to operational Job details. Keeping selected Job state outside the map layer keeps map UI, Jobs UI and later backend integration decoupled.

Implementation note:

AOI popup actions use `PopupViewModel trigger-action` because the selected AOI flow is stable there.

Job details uses a `PopupTemplate` action for action bar placement. A hidden Esri `CustomContent` item captures the feature-scoped Job selection from the rendered popup graphic, because `PopupViewModel` selected feature state can be ambiguous for point Jobs when multiple popup features are present.

## 8.34 Add selected Job related AOI highlight

Status: Done

Selecting a Job highlights the AOIs listed in the selected Job's `relatedAoiIds`.

Current behavior:

- selected Job geometry remains highlighted
- related AOIs are highlighted on the map through the AOI FeatureLayerView
- clearing selected Job also clears related AOI highlight
- AOI popup and related Jobs flow continue to work while highlight is active
- clustering remains deferred

Rationale:

The user can now move from Job geometry to Job details and see which AOIs are affected by the selected Job. This closes the basic Job-to-AOI navigation loop before broader shared filters and clustering are introduced.

Status: Done

Implementation note:

Related AOI highlight queries AOI graphics through the `FeatureLayerView` and highlights the returned graphics. The first implementation queried the AOI `FeatureLayer` and passed object ids to `FeatureLayerView.highlight()`, which was not reliable for the current AOI service/view state.

## 8.35 Add shared Jobs filter state before clustering

Status: Done

Shared Jobs filter state has been introduced before clustering and broader AOI filtering.

Current behavior:

- navbar filter controls update central frontend Job filter state
- Jobs panel uses the shared filter state
- Jobs can be filtered by active-only, high priority and Jobs with AOIs
- Jobs can be filtered by explicit status values
- Jobs can be filtered by explicit priority values
- active filter state is shown in the Jobs panel
- the navbar filter action shows an indicator when filters are active
- map Job layers hide Done Jobs by default, matching the Jobs panel
- map Job layers reveal Done Jobs when the user explicitly selects the `Done` status filter
- Job filter state is owned by `features/jobs` because the filter rules are Job-domain rules. Map-specific application of the same filter state should live under `features/map/filters`.

Implementation note:

Done Jobs remain hidden by default unless the user explicitly selects the `Done` status filter. Selecting `Done` disables the Jobs panel's hidden-Done rule for the filtered result set, so the status filter behaves as an explicit request to view Done Jobs.

Rationale:

The app now supports AOI-to-Job and Job-to-AOI navigation. Shared filtering is the next foundation needed before clustering, because clusters and map counts should reflect the same filtered Job set shown in the Jobs panel.

Implementation note:

Job filter rules and filter state are owned by `features/jobs` because the filters describe Job-domain properties. ArcGIS-specific application of those filters lives under `features/map/filters`.

Done Jobs remain hidden by default in the Jobs panel unless the user explicitly selects the `Done` status filter. Selecting `Done` disables the Jobs panel's hidden-Done rule for the filtered result set, so the status filter behaves as an explicit request to view Done Jobs.

Current map behavior:

- shared Job filters are applied to Job point and polygon layers through `definitionExpression`
- map Job layers use the same filter state as the Jobs panel
- map Job layers hide Done Jobs by default, matching the Jobs panel
- map Job layers reveal Done Jobs when the user explicitly selects the `Done` status filter
- AOI renderer summaries are rebuilt from the same visible Job set used by map filtering
- selected Job highlight and related AOI highlight remain independent of layer filter state

Implementation note:

The map filter expression includes `status <> 'done'` by default so Job point and polygon layers match the Jobs panel's hidden-Done behavior. The default Done exclusion is removed only when the explicit `Done` status filter is active.

AOI renderer summaries use `filterJobsForVisibleJobSet(...)` before relations and summaries are built, so AOI severity follows active Job filters and the hidden-Done default. Existing unfiltered relation-service calls remain supported when no `jobFilters` argument is provided.

Deferred:

- clustering

## 8.36 Add Job point clustering foundation

Status: Done

Job point clustering has been enabled through the ArcGIS `FeatureLayer.featureReduction` cluster configuration.

Current behavior:

- Job point layer uses `featureReduction: { type: "cluster" }`
- cluster labels show the number of Jobs in each cluster
- cluster popup shows the cluster Job count
- Job point clusters respect the existing Job layer `definitionExpression` filters
- individual Job point popups still use the existing `Show Job details` popup action
- Job polygon layer is not clustered yet
- mock data includes enough active point Jobs to visibly exercise clustering
- mock polygon Jobs use compact footprints so they do not dominate the map

Rationale:

Initial clustering is limited to Job points because it provides a low-risk geographic overview without changing polygon rendering. Polygon and AOI clustering can be misleading if centroid-based clusters hide the actual polygon footprint, so those strategies remain deferred until the actual AOI geometry density and scale are better understood.

Known limitation:

AOI renderer color updates can take roughly a second after filters are cleared because relation summaries and the AOI renderer are rebuilt asynchronously. This is acceptable for now and should be optimized later only if it becomes disruptive.

Deferred:

- AOI clustering or cluster-like overview
- polygon Job clustering strategy
- cluster styling based on priority/severity
- AOI renderer refresh performance optimization

Implementation note:

Initial point clustering did not visibly cluster because the mock dataset had too few active point Jobs and oversized polygon Jobs dominated the map. The mock dataset now includes clustered point Jobs around several Danish waters and smaller polygon Jobs that better approximate realistic Job footprints.

Point clustering remains limited to the Job point layer. Polygon Jobs are still rendered individually.

## 8.37 Add Job point clustering UI settings

Status: Done

Job point clustering can now be controlled from the navbar popover.

Current behavior:

- clustering is map state, not Job filter state
- available presets are `Off`, `Low`, `Medium` and `High`
- `Medium` remains the default clustering preset
- `Off` disables point clustering by setting the point layer feature reduction to `null`
- `Low`, `Medium` and `High` map to different ArcGIS cluster radius values
- Job polygon layer remains unclustered
- Job filters continue to affect clustered Job points through layer filtering

Rationale:

Clustering distance is a map presentation concern, not a Job-domain rule. Presets are used instead of a free slider to keep the behavior predictable and easier to test.

Known limitation:

Clustering settings are frontend runtime state only and are not persisted across reloads.

## 8.38 Add priority-aware Job point clustering modes

Status: Done

Job point clustering now supports multiple demo styles.

Current behavior:

- `Count` keeps the existing count-based cluster style.
- `Priority pie` uses ArcGIS smart mapping pie-chart cluster rendering to show the priority distribution inside each cluster.
- `Priority groups` uses separate Low, Medium and High point layers so clusters only contain Jobs with the same priority.
- Priority group layers reuse the same point Job features but add priority-specific layer filters.
- Job filters still apply to all point clustering modes.
- Job polygon layer remains unclustered.
- Mock point Job density has been increased to make clustering modes easier to test.

Rationale:

Priority pie clustering is useful for overview and demo value because mixed-priority clusters show their composition directly. Priority-separated clustering cannot be expressed as one normal spatial cluster layer, so it is implemented with separate priority point layers.

Deferred:

- polygon Job clustering
- AOI clustering or AOI overview aggregation
- persisting clustering settings across reloads

## 8.39 Extract app-shell UI wiring from createApp

Status: Done

App-shell UI construction has been extracted from `src/app/createApp.js` into focused modules under `src/app/ui`.

Current structure:

```txt
src/app/createApp.js
  -> app composition
  -> store creation
  -> high-level map/list/selection wiring
  -> lifecycle cleanup

src/app/ui/createNavbarController.js
  -> navbar template loading
  -> Filters popover creation
  -> Job filter controls
  -> Job point clustering controls
  -> popover open/close behavior

src/app/ui/createJobsOverlay.js
  -> Jobs overlay shell
  -> hosts Jobs list UI

src/app/ui/createMapWorkspace.js
  -> map workspace shell
  -> map status region
```

Decision:

- Keep Job filter rules and filter state under `features/jobs`.
- Keep Job point clustering settings under `features/map`.
- Keep ArcGIS layer filtering and clustering application under `features/map`.
- Keep app-shell UI modules under `src/app/ui` when they coordinate multiple features but do not own feature-domain logic.
- Keep `createApp.js` focused on app composition, store creation, high-level feature wiring and lifecycle cleanup.

Rationale:

`createApp.js` had grown to mix app composition with detailed navbar/filter/clustering DOM construction. Extracting this keeps the next feature work simpler without changing domain ownership or behavior.

Known limitation:

AOI renderer color updates can lag after filter reset because relation summaries and renderer enrichment are rebuilt asynchronously. Keep this documented as a later optimization unless it becomes disruptive.

## 8.40 Add AOI popup Job summary content

Status: Done

AOI popup content now includes a related Jobs summary.

Current behavior:

- AOI popup shows related Job count.
- AOI popup shows active Job count.
- AOI popup shows high-priority active Job count.
- Counts use relation service snapshots and current Job filters where available.
- Done Jobs remain hidden by default unless the `Done` filter is active.
- If an AOI has no matching relation summary, the popup shows a neutral empty summary.
- The existing `Show related Jobs` action still opens the Jobs panel scoped to the selected AOI.
- Open AOI popup summary counts live-refresh after Job filter changes, successful Jobs refresh and Job status changes.
- Popup summary refresh uses the current shared Jobs store snapshot when available, instead of loading a separate Jobs snapshot from the relation service.

Rationale:

Users can now inspect an AOI and see the operational Job signal before opening the Jobs panel. The implementation keeps relation source details behind the relation service and does not import mock Job data into popup UI.

Implementation note:

AOI popup summary content keeps track of active custom content containers and re-renders them best-effort when Job-derived state changes. Closed popup content is cleaned up on later refresh attempts.

## 8.41 Add selected AOI highlight from popup action

Status: Done

Selecting `Show related Jobs` from an AOI popup now highlights the selected AOI on the map.

Current behavior:

- AOI popup action still opens the Jobs panel scoped to the selected AOI.
- Selected AOI state remains owned by `features/aoi/state`.
- Visual AOI highlight remains owned by the map controller/layer highlight code.
- Closing the Jobs panel clears selected AOI highlight.
- Reopening the normal Jobs list clears selected AOI highlight.
- Selecting a Job clears selected AOI highlight before applying selected Job and related AOI highlights.

Rationale:

The AOI-to-Jobs workflow now gives immediate geographic feedback, so users can see which AOI the scoped Jobs panel refers to without relying only on popup/list context.

## 8.42 Add map hover feedback for Jobs and AOIs

Status: Done

Map hover feedback now supports both Job geometry and AOI polygons.

Current behavior:

- Pointer movement performs frame-throttled map hit testing against registered Job/AOI layers.
- Job geometry has hover priority over AOIs below it.
- Hovered Jobs get a transient ArcGIS layer-view highlight.
- Hovered AOIs get a transient ArcGIS layer-view highlight.
- Hover layer views are warmed and cached to avoid resolving layer views during normal pointer movement.
- Hover hit testing coalesces pointer movement instead of cancelling every in-flight hit test.
- Hover highlight clears when the pointer leaves the map.
- Hover highlight clears when the user drags the map.
- Hover highlight clears when a map click begins, so selected highlight can take over.
- Hover cleanup runs through the map controller destroy flow.
- Cursor styling remains the default map cursor for now.
- Selected AOI, selected Job and related AOI highlights use separate controllers and are not overwritten by hover cleanup.

Rationale:

The first AOI-only hover implementation worked, but AOI-only hit testing could highlight an AOI underneath a Job geometry. The hover controller now respects map hit-test order and treats Jobs as the top-priority interactive target while keeping hover separate from selection state.

The hover controller follows the Product Manager hover pattern more closely by caching layer views, limiting hit testing to relevant layers and frame-throttling pointer movement. This avoids the delayed feel caused by invalidating each in-flight hit test while the pointer is still moving.

## 8.43 Add AOI-scoped Job map filtering

Status: Done

Selecting `Show related Jobs` from an AOI popup now scopes both the Jobs panel and map Job layers to Jobs related to the selected AOI.

Current behavior:

- The selected AOI still highlights on the map.
- The Jobs panel still shows Jobs related to the selected AOI.
- Map Job point and polygon layers are filtered to the same related Job ids.
- Existing Job filters are combined with the selected AOI Job scope.
- Done Jobs remain hidden by default unless the `Done` filter is active.
- Job point clustering follows the AOI scope because clustering uses the filtered point layer.
- Clearing the AOI scope in the Jobs panel clears the map Job scope.
- Opening the normal Jobs list clears the map Job scope.
- Closing the Jobs panel clears the map Job scope.
- Selecting a specific Job clears the AOI Job scope before applying selected Job highlight and related AOI highlight.

Rationale:

The AOI-to-Jobs workflow should make related Jobs visible on both the list and the map. Filtering the Job layers is clearer than adding another highlight color because clusters and visible counts then represent only the scoped Job set.

## 8.44 Add Job cluster picker

Status: Done

Job point cluster popups now include a compact picker for the Jobs represented by the cluster.

Current behavior:

- Clicking a Job point cluster opens a compact Job picker.
- The picker queries the clustered layer view for member Jobs using the cluster aggregate id.
- Picker items show Job title, status, priority, deadline and affected AOI count.
- Selecting a Job from the picker opens the normal Job feature popup.
- The normal Job feature popup remains responsible for `Show Job details`.
- Count, priority pie and priority group clustering modes can use the picker.
- Existing Job filters and AOI-scoped Job map filtering continue to determine which Jobs are included in clusters.
- Default popup actions such as `Zoom to` and `Browse features` are disabled for the map popup.

Rationale:

The picker should behave like the Product Manager overlap picker: show the underlying features first, then open the selected feature popup. This keeps cluster interaction compact and avoids sending users directly into the Jobs panel before they have chosen a specific Job from the map.

## 8.45 Polish hover cleanup and initial Jobs panel state

Status: Done

Small UX polish after Job cluster picker implementation.

Current behavior:

- Map hover highlight clears when the pointer leaves the map container.
- Map hover highlight clears when the browser window loses focus.
- Map hover highlight clears when the document is hidden.
- Stale asynchronous hit-test results cannot re-apply hover highlight after the pointer has left the map.
- The Jobs panel starts closed when the app loads.
- The Jobs panel still opens when the user clicks the Jobs navbar button.
- The Jobs panel still opens from AOI `Show related Jobs`.
- The Jobs panel still opens from Job `Show Job details`.

Rationale:

Hover highlight should behave as transient pointer feedback and must not remain visible after the pointer leaves the map. Starting with the Jobs panel closed gives the map-first workspace more room on load while preserving all explicit Jobs workflows.

## 8.46 Add manual refresh coordination

Status: Done

Manual refresh now coordinates the Jobs panel and map-derived Job data.

Current behavior:

- Clicking `Refresh` in the Jobs panel reloads Jobs through the Jobs service/store.
- Reopening the Jobs panel from the navbar also refreshes Jobs through the same path.
- A successful Jobs refresh triggers map Job layer refresh using the refreshed Jobs already returned to the Jobs panel.
- Map Job point, priority point and polygon layers are repopulated from the refreshed Jobs.
- Existing Job filters remain active after refresh.
- Existing Job point clustering settings remain active after refresh.
- AOI renderer summaries are rebuilt after refresh.
- If an AOI scope is active, related Job ids are resolved again and map Job layer scope is reapplied.
- If a Job is selected, selected Job and related AOI highlights are reapplied best-effort.
- If Jobs refresh fails, map refresh is not attempted.
- If map refresh fails after Jobs refresh, a user-facing notice is shown.

Rationale:

Manual refresh should not only update the Jobs panel. It should keep the map/list workflow coherent by refreshing map Job layers, derived AOI severity and active scope/highlight state without resetting filters or forcing a full app reload.

## 8.47 Add theme foundation and dark mode

Status: Done

DataCatalogue now has a basic light/dark theme foundation.

Current behavior:

- Theme state lives under `features/theme`.
- The app applies `calcite-mode-light` or `calcite-mode-dark` to the root `html` element.
- The selected theme is persisted in browser storage.
- If no persisted theme exists, the app follows the system color-scheme preference.
- The navbar includes a theme toggle action.
- Calcite components follow the active Calcite mode.
- Custom UI surfaces use semantic DataCatalogue CSS tokens.
- Jobs panel, Filters popover, notices, map status, popup custom content and cluster picker use theme-aware tokens.
- ArcGIS Maps SDK theme CSS is switched at runtime between light and dark mode instead of statically importing only the light ArcGIS theme.

Rationale:

Theme behavior is cross-cutting UI state and should be centralized before more panels and backend-driven states are added. Using Calcite mode classes keeps DataCatalogue aligned with the Product Manager theme token pattern while allowing DataCatalogue-specific colors and surfaces.

## 8.48 Harden AOI Feature Service readiness checks

Status: Done

AOI Feature Service integration now performs a lightweight readiness check when the map starts.

Current behavior:

- AOI FeatureLayer still owns map display of AOIs.
- AOI service exposes a readiness validation helper for the configured FeatureLayer.
- Missing AOI Feature Service configuration shows a map warning.
- AOI layer load failure keeps the map usable and shows a user-facing notice.
- AOI field metadata is validated after the FeatureLayer loads.
- Required provisional AOI fields are `GlobalID` and `PRODUCTNAME`.
- Recommended test-service metadata fields are checked and reported as warnings.
- AOI feature count is checked best-effort.
- Empty AOI sources show a map warning.
- AOI popup field rows are filtered to fields that actually exist in the loaded service.
- AOI `outFields` uses `*` while the AOI service contract remains provisional.

Rationale:

The current AOI service is still provisional, but the map should fail gracefully when configuration, service loading or field assumptions do not match expectations. Validation belongs in the AOI feature boundary, while ArcGIS layer lifecycle and map status remain owned by the map controller.

## 8.49 Fix hover coalescing and click highlight transition

Status: Done

Map hover feedback now avoids the delayed feel introduced by stale hit-test cancellation.

Current behavior:

- Hover hit testing runs at most one ArcGIS hit test at a time.
- Pointer moves are coalesced while a hit test is in flight.
- Completed hit-test results can update hover state even if the pointer moved during the async hit test.
- A queued pointer move triggers the next hit test after the current one finishes.
- Clicking a hovered AOI or Job no longer clears hover immediately.
- Hover highlight is cleared after selected highlight has taken over, reducing visible blink between hover and selected state.
- Drag, wheel, pointer exit, window blur, document hidden and controller destroy still clear hover immediately.

Rationale:

Discarding every hit-test result when `pointerEvent` changed made hover appear only after the pointer stopped moving. Clearing hover on click before selected highlight was ready caused a visual blink. The hover controller should coalesce pointer work without making pointer feedback feel delayed.

## 8.50 Add startup loader and required data gate

Status: Done

DataCatalogue now blocks initial app access until required startup data is available.

Current behavior:

- Startup is coordinated from app composition instead of being split between map startup and Jobs UI startup.
- The app shell is rendered behind a full-screen startup loader, but remains inert until startup succeeds.
- Jobs are loaded once through a shared Jobs store during startup.
- The Jobs panel consumes the shared startup-loaded Jobs store instead of triggering its own initial load.
- AOI Feature Service readiness is required during startup.
- Missing AOI Feature Service configuration blocks startup.
- AOI layer load failure blocks startup.
- AOI readiness warning states that mean the AOI source is not usable block startup.
- Job map layer population is required during startup and uses the Jobs snapshot already loaded by the startup flow.
- Startup failures retry automatically with exponential backoff and countdown text in the loader.
- After retries are exhausted, the loader remains visible and offers `Retry now`.
- User-facing app controls are unavailable until startup succeeds.
- Post-startup manual Jobs refresh remains non-blocking and can still show an inline refresh failure while stale Jobs are available.
- Startup loader styling now follows the Product Manager glass-overlay pattern so the app/map can be seen loading behind the required startup gate.
- Startup order now matches the Product Manager pattern more closely: the map workspace starts behind the transparent loader before required Jobs are loaded and rendered.
- Map status UI is suppressed during startup so the loader remains the only startup status surface.

Cleanup:

- Removed the old map status retry action path from startup-related map errors.
- Kept Jobs inline retry only for post-startup refresh failures where stale Jobs are still available.
- Defensive empty Jobs error state no longer exposes an alternate initial retry path because initial Jobs loading is owned by the startup gate.
- Startup retry now runs per startup stage. Once the map/AOI workspace is ready, later Jobs load retries no longer recreate the map. Once Jobs are loaded, later Job map rendering retries reuse the loaded Jobs snapshot.
- Removed stale startup/map-status action styling and unused loader destroy cleanup code after the startup retry surface moved fully into the loader.

Rationale:

DataCatalogue cannot be used meaningfully without both AOIs and Jobs. Initial load failures should therefore be handled before the user enters the app, instead of exposing a partial map/list workspace. Non-blocking inline refresh errors still make sense after a successful startup because the app already has a valid previous data snapshot.

## 9. Backend assumptions

Status: Integration contracts unverified; backend development is owned separately.

The repository input identifies a DataCatalogue API project, but the frontend export is not a backend contract review. Do not describe the backend as nonexistent or claim its endpoints are ready.

Expected roles from accepted scoping:

- Package API supplies Features after splitting incoming packages.
- The external Workspace API is expected to supply data adapted by the frontend into Work streams, plus work areas. The API contract name is unchanged.
- Assignment/comment ownership and retained-history semantics remain undecided.
- Production ArcGIS service-account access and AD identity/authorization belong behind the backend.
- Direct browser access to the live map service is required for the initial assignment-page test, with no embedded or persisted credentials/tokens.

Existing Jobs use the unchanged mock adapter. The final Job HTTP adapter, authoritative spatial relations and multi-user conflict behavior still need verified inputs. See `BACKEND_CONTRACTS.md` for the input gates. No API implementation or endpoint change is included in the rename.

## 10. Mock backend requirements

The mock backend must support:

- loading Jobs
- loading AOI/Job relations
- latency simulation
- status mutation
- mutation failure simulation
- cyclic Job creation
- partial failure scenarios, if useful
- predictable development behavior where possible

Mock backend rules:

- must live under `features/jobs/mock`
- must not be imported by UI components
- must be accessed through service functions
- must have clear comments explaining what behavior is mock-only and why
- must be easy to remove when real backend is introduced

Mock Jobs must include at least:

- title
- created date
- priority
- status
- geometry within Denmark or surrounding Danish waters
- related AOI ids for initial UI testing

Suggested initial mock configuration:

```txt
latencyMinMs: 250
latencyMaxMs: 1000
loadFailureRate: 0.05
mutationFailureRate: 0.15
cyclicJobCreationRate: 0.85
```

These values are tuned for frontend UX testing and are not final backend behavior.

## 11. Data model draft

## 11.1 Job frontend model

Draft shape:

```js
{
  id: "job-001",
  title: "Review affected AOIs",
  summary: "Short user-facing description of the work.",
  createdAt: "2026-06-15T10:00:00.000Z",
  deadline: "2026-06-30T00:00:00.000Z",
  priority: "medium",
  status: "todo",
  relatedAoiIds: ["aoi-001", "aoi-002"]
}
```

## 11.2 AOI frontend model

Draft shape:

```js
{
  id: "aoi-001",
  name: "Area of Interest 001",
  geometry: null,
  attributes: {},
  jobSummary: {
    total: 2,
    active: 1,
    highPriority: 1
  }
}
```

## 11.3 Relation model

Draft shape:

```js
{
  jobId: "job-001",
  aoiIds: ["aoi-001", "aoi-002"],
  source: "mock"
}
```

Possible `source` values:

```txt
mock
frontendGeometry
backend
```

The `source` field is useful for diagnostics and development, but should normally not be displayed to users.

## 12. Original Jobs/AOI implementation roadmap

The following phases preserve the earlier delivery history. Section 20 defines the current DataCatalogue delivery order. Previous validation statements are historical, not new candidate test results.

## Phase 0 - Project foundation

Goal:

Create the project shell and establish the source-of-truth documentation.

Tasks:

| ID      | Task                                                        | Status | Notes                                                                                        |
| ------- | ----------------------------------------------------------- | -----: | -------------------------------------------------------------------------------------------- |
| JM-0001 | Create DataCatalogue Vite project under `src/DataCatalogue` |   Done | Initial shell created and pushed.                                                            |
| JM-0002 | Align package versions with Product Manager baseline        |   Done | Vite range corrected to avoid Vite 8 drift.                                                  |
| JM-0003 | Create initial feature-based folder structure               |   Done | AOI, Jobs, Map, Notices, Theme and Shared folders created.                                   |
| JM-0004 | Create project tracker/source-of-truth document             |   Done | This document is now the active source of truth and is updated during implementation phases. |
| JM-0005 | Create backend contract notes document                      |   Done | Initial skeleton created in `docs/BACKEND_CONTRACTS.md`.                                     |
| JM-0006 | Create architecture notes document                          |   Done | Initial skeleton created in `docs/ARCHITECTURE.md`.                                          |

Exit criteria:

- app shell builds
- tracker exists
- folder structure is documented
- initial decisions are recorded

## Phase 1 - App shell and shared foundations

Goal:

Create a maintainable app shell with shared helpers before adding domain-heavy map logic.

Status: Done

Tasks:

| ID      | Task                                             | Status | Notes                                                                                                                                                                                    |
| ------- | ------------------------------------------------ | -----: | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| JM-0101 | Create root app layout shell                     |   Done | Root layout uses Product Manager-style navbar template, GST logo, map-first workspace, native Jobs panel toggle with Calcite icon, closable left Jobs panel and Calcite Filters popover. |
| JM-0102 | Add shared config helper                         |   Done | Runtime config reads safe `VITE_` values from `import.meta.env`.                                                                                                                         |
| JM-0103 | Add shared API result helper                     |   Done | Added success/error result helpers for future services.                                                                                                                                  |
| JM-0104 | Add shared error normalization                   |   Done | Added normalized frontend error shape for mock and future backend errors.                                                                                                                |
| JM-0105 | Add notice service shell                         |   Done | Added notice service and UI container for user-visible messages. Notice UI is currently custom and should be reviewed against Calcite alert/notice options before hardening.             |
| JM-0106 | Add basic dark/light theme foundation            |   Done | Theme state, persisted preference, Calcite mode classes and navbar theme toggle are implemented.                                                                                         |
| JM-0107 | Extract app-shell UI modules from `createApp.js` |   Done | Navbar/filter/clustering UI, Jobs overlay shell and map workspace DOM helpers now live under `src/app/ui`.                                                                               |

Exit criteria:

- app has stable layout
- notices can be shown
- config is centralized
- errors can be normalized
- theme foundation is ready

## Phase 2 - Mock Jobs domain and service

Goal:

Implement Jobs without UI depending directly on mock data.

Tasks:

| ID      | Task                                            | Status | Notes                                                                                                                                                                          |
| ------- | ----------------------------------------------- | -----: | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| JM-0201 | Define Job status and priority domain constants |   Done | Added stable internal status and priority values with user-facing labels.                                                                                                      |
| JM-0202 | Define Job model normalization helpers          |   Done | Added normalization for Job fields and point/polygon geometry.                                                                                                                 |
| JM-0203 | Implement mock Job data                         |   Done | Mock Jobs include titles, dates, priority, status, point/polygon geometry and related AOI ids.                                                                                 |
| JM-0204 | Implement mock Job backend adapter              |   Done | Mock backend supports latency, failures, status mutation, cyclic Job creation and both follow-up/separate generated Jobs. Generated Jobs appear after refresh or panel reopen. |
| JM-0205 | Implement Job service facade                    |   Done | UI consumes Job service/store instead of importing mock backend directly.                                                                                                      |
| JM-0206 | Implement status update service flow            |   Done | Status updates return API result objects and support created follow-up Jobs.                                                                                                   |

Exit criteria:

- Jobs can be loaded through service
- Job status can be changed through service
- failures can be simulated
- completing a Job can sometimes create a new Job
- UI has no direct mock imports

Phase 12 polish notes:

- In Job details mode, Back to Jobs belongs in the sticky Jobs panel header as an icon action next to Close.
- Details mode should avoid nested box-in-box styling. Use one main details surface with section headers and thin separators.
- `Refresh` in details mode intentionally refreshes all Jobs for now because no single-Job backend endpoint exists yet.
- Mouse/programmatic focus should not show a large blue outline around Job cards or details surfaces. Keyboard focus should still use `:focus-visible`.
- Jobs panel header remains sticky and flush to the top of the scroll area.
- In details mode, the Selected Job summary header remains sticky under the panel header so key Job context stays visible while scrolling.
- Status buttons suppress mouse/click outlines while preserving keyboard `:focus-visible` behavior.
- Jobs panel header is sticky and flush to the top of the panel scroll area.
- Jobs panel header actions stay right-aligned in both list mode and details mode.
- Selected Job header remains sticky below the panel header in details mode.
- Status button click focus is suppressed for pointer interactions while keyboard focus remains visible.
- Selected Job sticky header spacing has been tightened so the details view keeps context visible without taking excessive vertical space.
- Jobs overlay overrides the generic panel flex layout because the shared panel gap creates unwanted spacing below the sticky Jobs header.

## Phase 3 - Job list UI

Goal:

Provide list-based work access before complex map interaction.

Tasks:

| ID      | Task                                         | Status | Notes                                                                                                                                                                                                                                                                                            |
| ------- | -------------------------------------------- | -----: | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| JM-0301 | Create Job list component                    |   Done | Jobs panel now renders active mock Jobs with compact collapsible cards using separate title/badge and date/action rows, fixed-width date chips, fixed-width priority/AOI badges and Calcite brand status actions. Done Jobs remain visible until refresh or panel close after being marked Done. |
| JM-0302 | Create Job detail/selection component        |   Done | Dedicated Job details mode is implemented in the Jobs panel. Compact card expansion remains available for list scanning.                                                                                                                                                                         |
| JM-0303 | Add Job status buttons                       |   Done | Added To do, In Progress and Done buttons per Job.                                                                                                                                                                                                                                               |
| JM-0304 | Add per-Job mutation loading state           |   Done | Replaced visible per-Job loading text with a local pending guard to avoid card flashing while still preventing duplicate status updates.                                                                                                                                                         |
| JM-0305 | Show success/failure notices for Job updates |   Done | Status updates show success and error notices.                                                                                                                                                                                                                                                   |
| JM-0306 | Show cyclic Job creation notice              |   Done | Mock-created follow-up Jobs show an info notice.                                                                                                                                                                                                                                                 |
| JM-0307 | Add selected AOI Jobs scope                  |   Done | AOI popup action opens the Jobs panel and scopes map Job layers to Jobs related to the selected AOI.                                                                                                                                                                                             |

Exit criteria:

- user can view Jobs
- user can update Job status
- mutation failures are visible
- cyclic mock behavior is visible
- list has loading/error/empty states

## Phase 4 - AOI Feature Service foundation

Goal:

Load AOIs through a service layer and prepare them for map display and relation mapping.

Tasks:

| ID      | Task                                | Status | Notes                                                                                                                                          |
| ------- | ----------------------------------- | -----: | ---------------------------------------------------------------------------------------------------------------------------------------------- |
| JM-0401 | Add AOI Feature Service config      |   Done | Added AOI Feature Service config helper using safe runtime config from `VITE_AOI_FEATURE_SERVICE_URL`. No private URL or credential is stored. |
| JM-0402 | Implement AOI service facade        |   Done | AOI service exposes FeatureLayer readiness validation. Real queried AOI state remains deferred while FeatureLayer owns map display.            |
| JM-0403 | Implement AOI normalization helpers |   Done | AOI normalization helpers and centralized field validation metadata are implemented for the current test Feature Service.                      |
| JM-0404 | Add AOI loading state               |   Done | Map status handles missing AOI config, AOI layer load failure, field validation warnings and empty source count.                               |
| JM-0405 | Document required AOI fields        |   Done | Required and recommended provisional AOI fields are centralized and documented. Final service fields remain open.                              |

Exit criteria:

- AOI config is centralized
- AOIs can be loaded
- AOI data is normalized
- errors are user-visible
- no secrets or private URLs are committed

## Phase 5 - AOI/Job relation service

Goal:

Make AOI/Job relations available without coupling UI to relation source.

Tasks:

| ID      | Task                                  | Status | Notes                                                                                                                      |
| ------- | ------------------------------------- | -----: | -------------------------------------------------------------------------------------------------------------------------- |
| JM-0501 | Define relation model                 |   Done | Added relation model helpers with `jobId`, `aoiIds` and `source`.                                                          |
| JM-0502 | Implement mock relation lookup        |   Done | Relations are derived from normalized Jobs using `relatedAoiIds`.                                                          |
| JM-0503 | Implement AOI summary derivation      |   Done | Added total, active, high-priority and active high-priority Job summary derivation per AOI.                                |
| JM-0504 | Implement Job related AOI lookup      |   Done | Relation helpers support Job-to-AOI lookup. Selected Job map highlight currently uses related AOI ids carried on Job data. |
| JM-0505 | Implement AOI related Jobs lookup     |   Done | Jobs panel and AOI-scoped map filtering can resolve Jobs related to a selected AOI.                                        |
| JM-0506 | Document backend relation assumptions |   Done | Relation implementation uses source markers so mock, frontend geometry and backend relations can be swapped later.         |

Exit criteria:

- AOIs can show related Job counts.
- Jobs can show related AOIs.
- Relation source is abstracted.
- UI does not care whether relations are mocked, frontend-derived or backend-provided.

## Phase 6 - Map foundation

Goal:

Create the ArcGIS map and layer architecture.

Tasks:

| ID      | Task                                    | Status | Notes                                                                                                                                |
| ------- | --------------------------------------- | -----: | ------------------------------------------------------------------------------------------------------------------------------------ |
| JM-0601 | Implement ArcGIS Map/MapView creation   |   Done | Added isolated ArcGIS Map/MapView creation under `features/map/core`.                                                                |
| JM-0602 | Add map container to app shell          |   Done | Replaced the map placeholder with a real MapView container while preserving the overlay Jobs panel layout.                           |
| JM-0603 | Add AOI layer creation                  |   Done | Added AOI `FeatureLayer` creation from configured service URL and connected popup/outFields/actions to centralized AOI field config. |
| JM-0604 | Add AOI renderer foundation             |   Done | Added neutral AOI renderer and best-effort Job summary renderer support using relation summaries matched by AOI id.                  |
| JM-0605 | Add map loading/error state integration |   Done | Added loading, warning and error status surface for the map. Renderer and Job layer enrichment failures do not block map loading.    |
| JM-0606 | Add basic view cleanup                  |   Done | Added MapView cleanup through the app lifecycle destroy flow.                                                                        |
| JM-0607 | Add read-only Job geometry layers       |   Done | Added client-side point and polygon FeatureLayers populated from Job service geometry.                                               |

Exit criteria:

- map loads
- AOIs are visible when a service URL is configured
- map lifecycle is isolated
- AOI layer creation is not mixed into app bootstrap
- Job geometry layers are isolated under map/layers

## Phase 7 - Map selection, hover and popup

Goal:

Make AOIs inspectable from the map.

Tasks:

| ID      | Task                                  | Status | Notes                                                                                                                                     |
| ------- | ------------------------------------- | -----: | ----------------------------------------------------------------------------------------------------------------------------------------- |
| JM-0701 | Add AOI hover feedback                |   Done | Map hover now highlights Jobs or AOIs using hit-test order, with Job geometry taking priority over AOIs underneath.                       |
| JM-0702 | Add AOI selection feedback            |   Done | `Show related Jobs` now stores selected AOI state, opens the scoped Jobs panel and highlights the selected AOI on the map.                |
| JM-0703 | Add AOI popup shell                   |   Done | Added ArcGIS popup template using current test Feature Service metadata, related Job summary content and a Show related Jobs action.      |
| JM-0704 | Show related Job summary in popup     |   Done | AOI popup now shows related, active and high-priority active Job counts using relation summaries and current Job filters where available. |
| JM-0705 | Add popup action to open related Jobs |   Done | AOI popup action opens the Jobs panel scoped to Jobs related to the selected AOI.                                                         |
| JM-0706 | Document popup flow                   |   Done | AOI popup relation summary content and `Show related Jobs` action flow are documented in `ARCHITECTURE.md`.                               |

Exit criteria:

- user can click AOI
- popup shows useful AOI and Job summary
- popup can open related Jobs
- popup flow is documented

## Phase 8 - Filtering and quick filters

Goal:

Create shared filtering used by map and list.

Tasks:

| ID      | Task                             |      Status | Notes                                                                                                                              |
| ------- | -------------------------------- | ----------: | ---------------------------------------------------------------------------------------------------------------------------------- |
| JM-0801 | Define filter state model        |        Done | Job filter state lives in `features/jobs/state/jobFilterStore.js`.                                                                 |
| JM-0802 | Implement Job filter predicates  |        Done | Job filter predicates and summaries live in `features/jobs/domain/jobFilters.js`.                                                  |
| JM-0803 | Implement AOI filter predicates  |        Done | AOI overview filter modes and map filter state are implemented under `features/map`; relation membership remains service-derived.  |
| JM-0804 | Add quick filter UI              |        Done | Navbar Filters popover exposes Job quick filters and explicit status/priority filters.                                             |
| JM-0805 | Apply filters to Job list        |        Done | Jobs panel consumes shared Job filter state.                                                                                       |
| JM-0806 | Apply filters to AOI map layer   |        Done | AOI overview filters can apply AOI FeatureLayer `definitionExpression` when relation AOI ids are compatible with the AOI id field. |
| JM-0807 | Add filter-by-selected-Job flow  | In progress | Selecting a Job highlights related AOIs. Persistent AOI layer filtering for selected Job remains deferred.                         |
| JM-0808 | Apply filters to Job map layers  |        Done | Map Job point, polygon and priority point layers use shared Job filter definition expressions.                                     |
| JM-0809 | Add AOI-scoped Job map filtering |        Done | AOI `Show related Jobs` scopes map Job layers to Jobs related to the selected AOI while preserving active filters.                 |

Exit criteria:

- quick filters work
- Job map and list filtering are consistent
- selected AOI can scope related Jobs in both list and map
- empty states are clear
- AOI-specific filtering is documented as a later step where still deferred

## Phase 9 - Clustering and geographic overview

Goal:

Implement geographic overview without misleading AOI geometry.

Tasks:

| ID      | Task                                       |      Status | Notes                                                                                                     |
| ------- | ------------------------------------------ | ----------: | --------------------------------------------------------------------------------------------------------- |
| JM-0901 | Inspect real AOI geometry characteristics  |     Blocked | Requires actual Feature Service or representative sample data.                                            |
| JM-0902 | Decide AOI cluster strategy                |     Blocked | Direct polygon clustering vs derived representative points depends on real AOI geometry.                  |
| JM-0903 | Implement Job point cluster layer/config   |        Done | Job point clustering is implemented through ArcGIS FeatureLayer `featureReduction`.                       |
| JM-0904 | Add Job cluster labels                     |        Done | Job point cluster labels show cluster count.                                                              |
| JM-0905 | Add Job cluster popup/picker               |        Done | Job point clusters open a compact picker that lists cluster member Jobs and opens the selected Job popup. |
| JM-0906 | Disable/change clustering at detailed zoom | Not started | Deferred until clustering behavior has been tested with real AOI and Job density.                         |
| JM-0907 | Document clustering decision               |        Done | Job point clustering is documented. AOI clustering decision remains blocked by real geometry.             |
| JM-0908 | Add Job cluster UI settings                |        Done | Navbar clustering controls support Off, Low, Medium and High presets.                                     |
| JM-0909 | Add priority-aware Job clustering modes    |        Done | Count, priority pie and priority group modes are implemented.                                             |

Exit criteria:

- users can identify dense Job areas
- Job clustering does not hide polygon Job footprints
- AOI clustering remains explicitly deferred until geometry is understood
- cluster implementation is isolated

## Phase 10 - Refresh, resilience and UX hardening

Goal:

Make the app resilient to realistic loading, mutation and refresh scenarios.

Tasks:

| ID      | Task                                         |      Status | Notes                                                                                                                                                                |
| ------- | -------------------------------------------- | ----------: | -------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| JM-1001 | Add manual refresh flow                      |        Done | Jobs panel refresh also refreshes map Job layers, AOI renderer summaries, filters, clustering and active scope/highlight state best-effort.                          |
| JM-1002 | Add silent refresh plan                      |    Deferred | Manual refresh and startup retry cover current needs. Revisit when backend behavior and auto-refresh requirements are clearer.                                       |
| JM-1003 | Preserve selected AOI/Job across refresh     |        Done | Manual refresh reapplies active AOI scope or selected Job highlight best-effort. Stale/deleted selection policy is deferred to backend work.                         |
| JM-1004 | Add mutation conflict handling placeholder   | Not started | Backend future.                                                                                                                                                      |
| JM-1005 | Add startup loader and automatic retry gate  |        Done | Initial startup blocks app access until Jobs, AOI readiness and Job map layer data are available. Retry runs per startup stage in loader.                            |
| JM-1006 | Review loading states across app             |        Done | Startup loading is gated. Post-startup manual refresh and AOI popup summary refresh are non-blocking. Backend-driven states are deferred.                            |
| JM-1007 | Polish hover cleanup and initial panel state |        Done | Hover clears on map exit/stale hit-test, and Jobs panel starts closed on app load.                                                                                   |
| JM-1008 | Add AOI popup live-refresh for Job summaries |        Done | Open AOI popup summary counts refresh after Job filter changes, successful Jobs refresh and Job status changes.                                                      |
| JM-1009 | Sync map presentation after Job mutation     |        Done | Successful Job status mutations now refresh map Job layers, AOI renderer summaries, AOI popup summaries and active scope/highlight state from the shared Jobs store. |

Exit criteria:

- refresh does not destroy user context unnecessarily
- failures are visible
- loading states are consistent
- mock failure scenarios are handled

Current known limitations:

- Generated mock Jobs are still queued in the mock backend and intentionally become visible only after refresh or panel reopen.
- Silent/auto refresh remains deferred until backend behavior and freshness requirements are clearer.
- Backend conflict handling remains deferred until a real backend contract exists.

## Phase 11 - Documentation and backend preparation

Goal:

Prepare for backend integration and reduce future rework.

Tasks:

| ID      | Task                                                    | Status | Notes                                                                                                                                            |
| ------- | ------------------------------------------------------- | -----: | ------------------------------------------------------------------------------------------------------------------------------------------------ |
| JM-1101 | Create `docs/BACKEND_CONTRACTS.md`                      |   Done | Draft backend assumptions, frontend models, AOI fields and open questions are documented.                                                        |
| JM-1102 | Create `docs/ARCHITECTURE.md`                           |   Done | Folder ownership, state rules, service rules and map flows are documented.                                                                       |
| JM-1103 | Document mock backend behavior                          |   Done | Mock loading, latency, failures, status mutation, cyclic Job creation and generated Job visibility rules are documented.                         |
| JM-1104 | Document AOI Feature Service requirements               |   Done | Current test service fields and provisional readiness rules are documented. Final service fields, auth and geometry characteristics remain open. |
| JM-1105 | Document clustering decision                            |   Done | Job point clustering is documented. AOI clustering remains blocked by real geometry.                                                             |
| JM-1106 | Review for secrets before backend config work           |   Done | `.env.example` uses placeholders, and runtime config only exposes safe `VITE_` browser values.                                                   |
| JM-1107 | Review AOI service and backend readiness after Phase 10 |   Done | Current service seams are ready for later adapter work. AOI FeatureLayer ownership remains the right current approach.                           |

Exit criteria:

- backend assumptions are documented
- mock behavior is documented
- architecture decisions are recorded
- future backend integration path is clear

Phase 11 readiness review:

- Keep AOI FeatureLayer ownership for map display until real AOI geometry, field stability, auth and service size are confirmed.
- Do not introduce normalized canonical AOI state yet. The current AOI service skeleton and FeatureLayer readiness validation are sufficient for the current UI.
- Keep `GlobalID` and `PRODUCTNAME` as provisional test-service assumptions only.
- Keep mock Jobs behind `features/jobs/services/jobService.js` until a real backend adapter exists.
- Keep relation source flexibility through `mock`, `frontendGeometry` and `backend`.
- Do not add backend API environment variables until a real backend endpoint is known.

Mock backend behavior review:

- Mock Jobs are accessed through `features/jobs/services/jobService.js`.
- UI code must not import from `features/jobs/mock`.
- Mock Jobs are normalized before they reach store/UI consumers.
- Mock loading simulates latency and load failures.
- Mock status mutation simulates latency and mutation failures.
- Completing a Job can create a generated Job.
- Generated Jobs are stored in the mock backend immediately and returned as `createdJobs`.
- The current Jobs store updates the mutated Job in the visible state but does not immediately insert generated Jobs.
- Generated Jobs become visible after refresh or panel reopen, matching the intended slower backend-like workflow.
- Mock relations are derived from normalized Job `relatedAoiIds` through the relation service/domain layer.
- Mock relation behavior can later be replaced by backend-provided relations without changing UI ownership.

## Phase 12 - Job details workflow polish

Goal:

Improve the Job details workflow without introducing heavy editing or final backend assumptions.

Tasks:

| ID      | Task                                          | Status | Notes                                                                                                                          |
| ------- | --------------------------------------------- | -----: | ------------------------------------------------------------------------------------------------------------------------------ |
| JM-1201 | Define Job details panel scope                |   Done | Details view remains read-only except for existing status buttons. Deadline editing remains deferred.                          |
| JM-1202 | Implement dedicated Job details view          |   Done | Jobs panel supports list mode and a dedicated selected Job details mode.                                                       |
| JM-1203 | Wire map/list Job selection to details mode   |   Done | Map popup flow opens details mode with Job/related AOI highlights. Job list cards can open details mode without map selection. |
| JM-1204 | Preserve status mutation and notices          |   Done | Details view reuses existing status mutation flow, notices and mock-created Job queue notice behavior.                         |
| JM-1205 | Defer AOI details until real AOI fields exist |   Done | AOI details panel is deferred until final AOI Feature Service fields/auth/geometry are confirmed.                              |

Exit criteria:

- Jobs panel supports list mode and details mode
- selected Job details are readable and focused
- status changes work from details mode
- map-selected Jobs still highlight Job geometry and related AOIs
- backing out of details mode clears map selection only when the details view was opened from the map
- no new backend contract is introduced

Phase 12 implementation notes:

- Job details mode uses the existing normalized frontend Job model.
- Job details mode is read-only except for existing Job status mutation buttons.
- Deadline editing remains deferred until workflow and backend ownership are confirmed.
- The Jobs panel header remains sticky and flush to the top of the panel scroll area.
- In details mode, `Back to Jobs` is shown as a header icon action beside `Close`.
- In details mode, selected Job context remains sticky under the panel header.
- Details content uses one main surface with section dividers instead of nested card boxes.
- Status mutation controls are placed near the top of details mode, directly under selected Job context.
- Pointer/click focus outlines are suppressed on non-interactive details surfaces and status buttons, while keyboard focus remains visible through `:focus-visible`.
- Details refresh intentionally uses the shared all-Jobs refresh flow for now because no single-Job backend endpoint exists yet.
- AOI details remain deferred until real AOI fields, auth and geometry are confirmed.

## Phase 13 - Selected Job map focus / filtering

Goal:

Improve the Job details map workflow by making it possible to focus the map on the selected Job and its related AOIs without introducing AOI details or a final backend/AOI relation contract.

Tasks:

| ID      | Task                                       | Status | Notes                                                                                          |
| ------- | ------------------------------------------ | -----: | ---------------------------------------------------------------------------------------------- |
| JM-1301 | Define selected Job map focus scope        |   Done | Initial focus scope filters Job layers to the selected Job and highlights related AOIs.        |
| JM-1302 | Add Job details map focus controls         |   Done | Job details includes explicit `Focus map` and `Clear map focus` controls.                      |
| JM-1303 | Reuse existing Job layer filtering         |   Done | Selected Job focus reuses the existing Job layer definition-expression scope path.             |
| JM-1304 | Preserve focus state across manual refresh |   Done | Manual refresh reapplies selected Job map focus when it is active.                             |
| JM-1305 | Clear focus when backing out of details    |   Done | `Back to Jobs` clears selected Job map focus after `Focus map` has been used from Job details. |
| JM-1306 | Keep AOI details deferred                  |   Done | Related AOIs are highlighted only; AOI details and permanent AOI filtering remain deferred.    |

Exit criteria:

- Job details can request selected Job map focus
- related AOIs remain highlighted for selected Job context
- Job layers can be scoped to the selected Job
- clearing map focus restores normal Job layer filtering
- backing out of details mode clears selected Job map focus when focus was active
- existing shared Job filters still combine with selected Job map scope
- manual refresh preserves active selected Job map focus
- existing AOI `Show related Jobs` and Job `Show Job details` flows continue to work
- no new backend or AOI details contract is introduced

Phase 13 implementation notes:

- `Focus map` is intentionally explicit for now instead of automatic when Job details opens. This makes the behavior easier to demo and avoids surprising map context changes from list-opened details.
- `Clear map focus` restores normal Job layer filtering while keeping Job details open.
- `Back to Jobs` clears selected Job map focus after `Focus map` has been used, because the user is leaving the focused details context.
- Selected Job map focus is coordinated by app composition. Job details UI only raises events and does not import map controller logic.
- Selected Job map focus uses the same map filtering path as AOI-scoped Job filtering, so filters and clustering continue to operate on the scoped visible Job set.
- Related AOIs are highlighted, not hidden/filtered, until real AOI Feature Service identifiers, geometry behavior and UX expectations are confirmed.

## Phase 14 - AOI overview/filtering foundation

Goal:

Add a controlled AOI map overview/filtering foundation without introducing AOI details, AOI clustering or a final backend/AOI relation contract.

Tasks:

| ID      | Task                                     | Status | Notes                                                                                                                     |
| ------- | ---------------------------------------- | -----: | ------------------------------------------------------------------------------------------------------------------------- |
| JM-1401 | Define AOI map filter modes              |   Done | Added AOI map filter modes for all AOIs, visible Jobs, active Jobs and high-priority Jobs.                                |
| JM-1402 | Add AOI map filter state                 |   Done | AOI map filter state is map presentation state under `features/map/state`.                                                |
| JM-1403 | Add AOI FeatureLayer filter translation  |   Done | AOI map filter state is translated into AOI FeatureLayer `definitionExpression` when relation AOI ids are compatible.     |
| JM-1404 | Wire AOI map filters into navbar and map |   Done | Filters popover controls AOI map overview filtering through app composition and map controller.                           |
| JM-1405 | Keep AOI details deferred                |   Done | Phase 14 does not add AOI details panel or canonical queried AOI state.                                                   |
| JM-1406 | Keep backend/AOI contract provisional    |   Done | AOI filtering uses provisional `GlobalID` matching and relation summaries behind services.                                |
| JM-1407 | Validate AOI filter UX with current data |   Done | Current AOI overview filters work with the current service/mock data and showed no observed regression in manual testing. |

Exit criteria:

- AOI map filter modes are represented as explicit frontend state
- AOI filtering can be applied to the AOI FeatureLayer without UI knowing relation source
- current Job filters can be reused when deriving AOI filter membership
- default AOI display remains unchanged
- AOI details remain deferred
- no final backend/AOI contract is introduced

Implementation notes:

- AOI overview filters are exposed from the Filters popover.
- Current modes are `All AOIs`, `AOIs with visible Jobs`, `AOIs with active Jobs` and `AOIs with high-priority Jobs`.
- AOI map filter state is map presentation state, not Job-domain state.
- AOI membership is derived from relation service snapshots, not from direct mock imports.
- Current Job filters are applied before AOI filter membership is calculated, so AOI overview follows the same visible Job set as the map/list workflow.
- AOI filtering applies an AOI FeatureLayer `definitionExpression` only when relation AOI ids look compatible with the provisional `GlobalID` AOI id field.
- Mock or incompatible relation ids fall back to showing all AOIs instead of hiding the AOI layer.
- AOI overview filtering does not validate active filters through ArcGIS `queryFeatures`, because the current AOI Feature Service can fail tile/query operations for generated relation expressions.
- AOI overview filtering worked in manual validation after the non-destructive matching change, with no observed regression in existing AOI, Job details, Job filter or map focus flows.
- AOI details, canonical queried AOI state, AOI clustering and final backend/AOI relation ownership remain deferred.

## Phase 15 - Mutation-to-map sync

Goal:

Keep map-derived Job presentation in sync after successful Job status mutations without introducing a new backend contract or moving map responsibility into Jobs UI.

Tasks:

| ID      | Task                                          | Status | Notes                                                                                                  |
| ------- | --------------------------------------------- | -----: | ------------------------------------------------------------------------------------------------------ |
| JM-1501 | Track Job store mutation changes              |   Done | Job store snapshots expose a `lastChange` marker for successful and failed status mutation results.    |
| JM-1502 | Sync map after successful Job status mutation |   Done | App composition refreshes map Job layers from the shared Jobs store after successful status mutations. |
| JM-1503 | Preserve active map context after mutation    |   Done | Active AOI scope, selected Job focus and selected/related AOI highlights are reapplied best-effort.    |
| JM-1504 | Keep generated mock Jobs queued               |   Done | Generated mock Jobs remain backend-queued and become visible after refresh or panel reopen.            |
| JM-1505 | Keep Job UI free of map controller dependency |   Done | Status buttons still call the Jobs store only; map sync is coordinated by app composition.             |

Exit criteria:

- successful status mutations update visible Job map layers
- AOI renderer summaries update after mutation
- AOI popup summaries continue to update from shared Jobs state
- active AOI scope is reapplied after mutation
- active selected Job map focus is reapplied after mutation
- generated mock Jobs remain queued until refresh or panel reopen
- Job UI does not import map controller code
- no new backend contract is introduced

Implementation notes:

- `jobStore` exposes `lastChange` metadata so app composition can distinguish status mutations from startup/manual refresh loads.
- App composition only syncs map presentation for `jobStatusUpdated` changes.
- Startup `loadJobs()` and manual refresh still use their existing map refresh paths and do not trigger duplicate mutation sync.
- Map sync after mutation uses the current shared Jobs store snapshot, so the map receives the same Job data as the Jobs panel.
- If map sync fails after a successful mutation, a non-blocking `Map sync failed` notice is shown.
- Generated mock Jobs remain intentionally excluded from the visible Jobs store until refresh or panel reopen.
- AOI renderer refresh after Job status mutation keeps the existing AOI renderer visible while new relation summaries are calculated. This avoids a brief neutral-color flash on AOIs with related Jobs.
- AOI renderer refresh now uses the shared Jobs store snapshot when available, matching the Jobs panel and mutation-to-map sync behavior.
- Manual validation confirmed that setting a Job to `Done` removes it from the map without manual refresh.
- Manual validation confirmed that existing Job filters and AOI overview filters still work after mutation-to-map sync.
- Manual validation confirmed that generated mock Jobs remain queued and only become visible after refresh or panel reopen.
- Manual validation confirmed that AOI renderer flash after Job status mutation was removed by keeping the existing renderer visible until replacement summaries are ready.

## Phase 16 - Docs/status cleanup

Goal:

Clean tracker, architecture and backend-contract status drift after the completed map/list foundation phases before selecting the next feature phase.

Tasks:

| ID      | Task                                     | Status | Notes                                                                                         |
| ------- | ---------------------------------------- | -----: | --------------------------------------------------------------------------------------------- |
| JM-1601 | Align tracker phase statuses             |   Done | Early foundation phases and documented map/list flows now reflect implemented status.         |
| JM-1602 | Clean current known limitations          |   Done | Limitations now focus on remaining AOI/backend/polygon-clustering/silent-refresh constraints. |
| JM-1603 | Clean backend-contract duplication       |   Done | Duplicate generated Job backend implication text was consolidated.                            |
| JM-1604 | Fix stale wording and encoding artifacts |   Done | Open questions and backend notes use plain ASCII quotes/apostrophes to avoid mojibake.        |
| JM-1605 | Keep next feature choice explicit        |   Done | Next phase remains open and should be selected from a clean baseline.                         |

Exit criteria:

- tracker statuses match the current implemented state
- known limitations describe remaining constraints instead of completed work
- backend-contract notes do not duplicate generated Job behavior
- architecture notes remain aligned with implemented app composition and map ownership
- no code behavior changes are introduced

## Phase 17 - AOI overview polish

Goal:

Make the existing AOI overview filtering easier to understand and safer to operate without introducing AOI details, AOI clustering or a final AOI/backend relation contract.

Tasks:

| ID      | Task                                              | Status | Notes                                                                                                                                        |
| ------- | ------------------------------------------------- | -----: | -------------------------------------------------------------------------------------------------------------------------------------------- |
| JM-1701 | Clarify AOI overview controls                     |   Done | Filters popover now exposes AOI overview as compact button controls with a dedicated clear action.                                           |
| JM-1702 | Separate Job and AOI filter summaries             |   Done | Combined filter summary prefixes Job filters and AOI overview state so active filters are easier to read.                                    |
| JM-1703 | Add AOI overview no-match map feedback            |   Done | Map status warns when active AOI overview filters produce no matching AOIs.                                                                  |
| JM-1704 | Add AOI relation-id fallback map feedback         |   Done | Map status warns when relation AOI ids cannot safely filter the current AOI FeatureLayer and all AOIs are shown.                             |
| JM-1705 | Keep deferred AOI work explicit                   |   Done | Phase 17 does not add AOI details, canonical queried AOI state, AOI clustering or final backend relation assumptions.                        |
| JM-1706 | Keep filter actions accessible in small viewports |   Done | Filters popover uses a fixed header, stable summary and scrollable filter body so actions remain reachable.                                  |
| JM-1707 | Compact filter popover controls                   |   Done | Filter popover controls now use compact button groups for AOI overview, quick filters, Job status, Job priority and Job point cluster style. |
| JM-1708 | Stabilize filter summary and add section hints    |   Done | Filter summary remains visible with `No filters active`, and compact section headers expose hover hints without adding visible text.         |
| JM-1709 | Polish filter popover actions and focus behavior  |   Done | `Clear filters` moved to the header and pointer-activated filter buttons no longer keep persistent focus highlight.                          |

Exit criteria:

- AOI overview controls are understandable without opening docs
- active AOI overview state is visibly separate from Job filters
- `Clear AOI overview` resets only AOI overview filtering
- global `Clear filters` still clears both Job filters and AOI overview filtering
- no-match AOI overview states are communicated on the map
- incompatible relation-id fallback is communicated on the map
- AOI details remain deferred
- AOI clustering remains deferred
- no final backend/AOI relation contract is introduced

Implementation notes:

- `createNavbarController` still owns Filters popover composition and does not own AOI filter rules.
- AOI overview mode state remains owned by `features/map/state/aoiMapFilterStore.js`.
- AOI overview filtering still uses `features/map/filters/applyAoiLayerFilters.js`.
- Map controller restores the normal AOI readiness status after AOI overview filters are cleared or successfully applied.
- The map warning for incompatible AOI relation ids is informational and preserves the non-destructive fallback to all AOIs.
- The map warning for no matching AOIs is shown only when the active filter safely produced an empty AOI set.
- Filters popover layout keeps the header and current filter summary outside the scrollable filter body.
- `Clear filters` lives in the filter popover header next to the close action and remains reachable without using the scroll body.
- `Clear AOI overview` remains inside the AOI overview section and only resets AOI overview filtering.
- Filter popover sections use compact toggle button groups instead of checkbox rows where the choices are short and known.
- Quick filters, Job status and Job priority remain multi-select filters even though they are rendered as button groups.
- AOI overview duplicate status/hint text was removed because the active state is already shown in the popover summary.
- Filter summary space is always rendered so the popover layout does not jump when filters are toggled.
- Section descriptions are available through hover hints on section headers instead of visible helper text blocks.
- Pointer-activated filter buttons blur after click to avoid persistent focus highlight.
- Keyboard focus remains available through `:focus-visible`.
- The Phase 17 changes are UI/map-status polish only and do not change Job filter, AOI overview filter or clustering state ownership.

## Phase 18 - Backend adapter preparation

Goal:

Prepare the Job service layer for a future backend adapter without introducing a final backend contract, endpoint configuration or authentication assumptions.

Tasks:

| ID      | Task                                  | Status | Notes                                                                                                      |
| ------- | ------------------------------------- | -----: | ---------------------------------------------------------------------------------------------------------- |
| JM-1801 | Define Job service adapter source ids |   Done | Job service adapter sources are centralized as `mock` and `http`.                                          |
| JM-1802 | Move mock backend behind adapter      |   Done | `jobService.js` now depends on a Job service adapter instead of importing mock backend functions directly. |
| JM-1803 | Preserve existing Job service API     |   Done | Existing `loadJobs()` and `updateJobStatus(jobId, status)` exports remain available for current callers.   |
| JM-1804 | Add future HTTP adapter seam          |   Done | An unavailable HTTP adapter placeholder exists but is not wired to runtime config or endpoints.            |
| JM-1805 | Avoid premature backend contract      |   Done | No backend URL, auth config, endpoint path or response contract beyond the existing draft is introduced.   |

Exit criteria:

- current app behavior remains mock-backed by default
- UI and Jobs store continue using the same Job service methods
- mock backend is explicitly one adapter implementation
- future backend adapter work has a clear file seam
- no private endpoints, credentials or auth assumptions are introduced
- no final backend response contract is implied

Implementation notes:

- `features/jobs/services/jobService.js` owns API result wrapping and the service-facing methods consumed by stores/UI.
- `features/jobs/services/mockJobServiceAdapter.js` owns the current mock adapter implementation.
- `features/jobs/services/unavailableHttpJobServiceAdapter.js` is a deliberate placeholder for future backend work and should not be wired into runtime until a real backend exists.
- `features/jobs/services/jobServiceAdapter.js` chooses adapter implementations by source id.
- The default adapter remains `mock`.
- The HTTP adapter placeholder returns normalized service errors through the existing `toApiResult` path if used accidentally.
- Phase 18 does not introduce `VITE_JOB_API_BASE_URL`, endpoint paths, auth behavior or backend response normalization rules.

## Phase 19 - AOI service readiness review

Goal:

Review the current AOI service, configuration and map readiness boundary after backend adapter preparation without introducing AOI details, AOI clustering, canonical queried AOI state or final AOI/backend contract assumptions.

Tasks:

| ID      | Task                                         | Status | Notes                                                                                                                     |
| ------- | -------------------------------------------- | -----: | ------------------------------------------------------------------------------------------------------------------------- |
| JM-1901 | Review AOI FeatureLayer ownership            |   Done | AOI FeatureLayer should continue to own map AOI display until real service fields, auth, geometry and size are confirmed. |
| JM-1902 | Review AOI service responsibility            |   Done | AOI service should continue to own readiness validation and normalization helpers, not canonical AOI state yet.           |
| JM-1903 | Review provisional AOI field assumptions     |   Done | `GlobalID` and `PRODUCTNAME` remain provisional test-service assumptions only.                                            |
| JM-1904 | Avoid premature AOI backend/config expansion |   Done | No new AOI env vars, auth config, endpoint assumptions or backend relation assumptions are introduced.                    |
| JM-1905 | Keep deferred AOI work explicit              |   Done | AOI details, AOI clustering and selected-Job AOI filtering remain blocked by real AOI/backend inputs.                     |

Exit criteria:

- AOI FeatureLayer ownership is still explicitly accepted
- AOI service readiness/validation boundary is still explicitly accepted
- canonical queried AOI state remains deferred
- current test-service field mapping remains provisional
- no new AOI backend contract is introduced
- blocked AOI/backend inputs remain visible in tracker

Implementation notes:

- Phase 19 is a readiness review only.
- No code behavior changes are needed from the current uploaded context.
- `features/aoi/services/aoiService.js` remains a readiness/validation service while `features/map/layers/createAoiLayer.js` owns the ArcGIS FeatureLayer construction.
- `loadAois()` remains a stable service facade skeleton and should not become a full AOI query path before a concrete UI/backend need appears.
- `validateAoiFeatureLayer()` remains the current startup readiness boundary for configured AOI FeatureLayers.
- AOI popup, hover, highlight, renderer enrichment and AOI overview filtering continue to use the FeatureLayer path.
- AOI relation ids still depend on provisional `GlobalID` compatibility for destructive AOI layer filtering.
- The next AOI implementation step is blocked until final AOI Feature Service fields, auth requirements, geometry characteristics, spatial reference, service size and backend relation ownership are confirmed.

## Phase 20 - Test and resilience hardening

Goal:

Harden regression coverage around service boundaries, store mutation metadata and AOI/map filter resilience without adding new UI, backend contracts, AOI details or clustering behavior.

Tasks:

| ID      | Task                                      | Status | Notes                                                                                                          |
| ------- | ----------------------------------------- | -----: | -------------------------------------------------------------------------------------------------------------- |
| JM-2001 | Test Job service adapter boundary         |   Done | `createJobService()` is covered with injected adapters and unavailable HTTP adapter behavior.                  |
| JM-2002 | Test Job service adapter source selection |   Done | Mock default, HTTP seam and unsupported source behavior are covered.                                           |
| JM-2003 | Test Job store mutation metadata          |   Done | Load, successful status update and failed status update paths are covered, including queued `createdJobs`.     |
| JM-2004 | Test AOI readiness validation edge cases  |   Done | Missing layer, load failure, ready layer, missing required fields and feature count warning paths are covered. |
| JM-2005 | Test AOI overview filter resilience       |   Done | AOI layer fallback, compatible no-match and incompatible relation-id behavior are covered.                     |

Exit criteria:

- service adapter seams are covered by tests
- unavailable HTTP adapter behavior is covered without adding backend config
- Job store mutation metadata is covered
- generated/created Jobs remain queued in visible state tests
- AOI readiness validation edge cases are covered
- AOI overview fallback and no-match behavior are covered
- runtime app behavior is unchanged

Implementation notes:

- Phase 20 adds tests only.
- No production source files are changed.
- Tests use injected services/adapters where possible to avoid coupling to mock internals.
- The HTTP adapter remains unavailable and unconfigured.
- AOI readiness tests use lightweight FeatureLayer stubs instead of ArcGIS runtime objects.
- AOI overview filter tests exercise definition-expression behavior through simple layer/relation stubs.

## Phase 21 - Startup/map coordination test hardening

Goal:

Harden startup coordination coverage without adding new UI, backend contracts, AOI details, AOI clustering or ArcGIS-heavy integration tests.

Tasks:

| ID      | Task                               | Status | Notes                                                                                                        |
| ------- | ---------------------------------- | -----: | ------------------------------------------------------------------------------------------------------------ |
| JM-2101 | Extract startup stage coordination |   Done | Startup stage orchestration now lives in `app/startup/createStartupController.js`.                           |
| JM-2102 | Preserve app composition ownership |   Done | `createApp.js` still owns app shell composition, feature wiring and startup shell blocking/unblocking.       |
| JM-2103 | Test startup stage order           |   Done | Tests cover map workspace, Jobs load and Job map rendering order.                                            |
| JM-2104 | Test startup retry stage reuse     |   Done | Tests cover retry after Jobs load failure and Job map rendering failure without restarting completed stages. |
| JM-2105 | Test invalid Jobs startup result   |   Done | Invalid Jobs load data fails startup before Job map rendering.                                               |
| JM-2106 | Avoid ArcGIS-heavy startup tests   |   Done | Startup tests use injected map/job/loader stubs instead of ArcGIS runtime objects.                           |

Exit criteria:

- startup coordination is testable outside `createApp.js`
- retry after Jobs load failure reuses the ready map workspace
- retry after Job map rendering failure reuses loaded map and Jobs
- invalid Jobs load results fail before Job map rendering
- startup shell blocking remains owned by app composition
- no UI, backend, AOI or ArcGIS runtime behavior is intentionally changed

Implementation notes:

- `createStartupController` owns startup stage orchestration and stage-local loader updates.
- `createApp.js` owns shell blocking/unblocking through callbacks passed to the startup controller.
- The startup controller keeps startup state across retry attempts so completed stages are not repeated unnecessarily.
- Tests use injected `mapController`, `jobStore`, `startupLoader`, `runWithRetry` and `waitForNextPaint` dependencies.
- The refactor keeps the existing required startup sequence: map/AOI readiness, Jobs load, Job map rendering.
- Phase 21 does not add endpoint assumptions, auth behavior, AOI details, AOI clustering or new map presentation behavior.

## Phase 22 - Map refresh and selection coordination hardening

Goal:

Harden map refresh and selection restore coordination coverage without adding new UI, backend contracts, AOI details, AOI clustering or ArcGIS-heavy integration tests.

Tasks:

| ID      | Task                                    | Status | Notes                                                                                                             |
| ------- | --------------------------------------- | -----: | ----------------------------------------------------------------------------------------------------------------- |
| JM-2201 | Extract map sync coordination           |   Done | Manual refresh and mutation-to-map sync coordination now lives in `app/coordination/createMapSyncCoordinator.js`. |
| JM-2202 | Preserve app composition ownership      |   Done | `createApp.js` still owns app composition, feature event wiring and panel/map state transitions.                  |
| JM-2203 | Test selected AOI restore after refresh |   Done | Tests cover selected AOI map scope and highlight restore after Jobs refresh.                                      |
| JM-2204 | Test selected Job restore after refresh |   Done | Tests cover selected Job map focus and related AOI highlight restore from refreshed Jobs snapshots.               |
| JM-2205 | Test mutation-to-map sync gating        |   Done | Tests cover startup-time mutation sequence handling and post-startup mutation sync behavior.                      |
| JM-2206 | Test stale refresh guard                |   Done | Tests cover that stale map refresh results cannot restore old selection state.                                    |
| JM-2207 | Test map refresh failure handling       |   Done | Tests cover user-facing notice behavior and skipped selection restore after map refresh failure.                  |
| JM-2208 | Avoid ArcGIS-heavy coordination tests   |   Done | Tests use injected map/store/notice stubs instead of ArcGIS runtime objects.                                      |

Exit criteria:

- map refresh coordination is testable outside `createApp.js`
- manual Jobs refresh still refreshes map Job layers
- selected AOI scope/highlight is restored after refresh
- selected Job focus/highlight is restored after refresh
- mutation-to-map sync remains gated by startup completion and change sequence
- stale refresh results cannot overwrite newer map selection state
- refresh failure shows a user-facing notice and does not restore stale selection state
- no UI, backend, AOI or ArcGIS runtime behavior is intentionally changed

Implementation notes:

- `createMapSyncCoordinator` owns map refresh and restore orchestration.
- `createApp.js` still owns user events, selected AOI/Job transitions, Jobs panel visibility and feature wiring.
- The coordinator uses injected `mapController`, selected AOI/Job stores and notice function so tests can avoid ArcGIS runtime objects.
- The coordinator keeps the existing restore precedence: selected AOI scope first, then selected Job context.
- The coordinator keeps the existing behavior where a startup-time mutation sequence is recorded even when map sync is skipped before startup completion.
- Phase 22 does not add endpoint assumptions, auth behavior, AOI details, AOI clustering or new map presentation behavior.

## Phase 23 - Hardened baseline review and next feature selection

Goal:

Review the hardened baseline after service, startup and map refresh coordination test hardening, clean documentation drift and identify the next safe feature direction without adding backend, AOI contract or ArcGIS-heavy assumptions.

Tasks:

| ID      | Task                                    | Status | Notes                                                                                                          |
| ------- | --------------------------------------- | -----: | -------------------------------------------------------------------------------------------------------------- |
| JM-2301 | Review tracker status after Phase 20-22 |   Done | Current status and next-task rows are aligned with the committed test-hardening phases.                        |
| JM-2302 | Review architecture status drift        |   Done | Duplicate map refresh coordination text is removed and Job service adapter status is aligned as `Done`.        |
| JM-2303 | Confirm backend/AOI blockers            |   Done | Job HTTP adapter contract and final AOI inputs remain blocked by real backend/AOI decisions.                   |
| JM-2304 | Select next safe work direction         |   Done | Next recommended work is small UI/UX polish that does not depend on backend or final AOI Feature Service data. |
| JM-2305 | Keep Phase 23 docs-only                 |   Done | No runtime behavior, backend contract or feature implementation is introduced.                                 |

Exit criteria:

- tracker status reflects the hardened baseline
- Phase 20, Phase 21 and Phase 22 remain documented as completed
- architecture duplication introduced during Phase 22 docs update is removed
- backend and final AOI blockers remain explicit
- next feature direction is selected without requiring unavailable backend/AOI inputs
- no runtime code behavior changes are introduced

Implementation notes:

- Phase 23 is a docs/status cleanup and next-feature selection pass.
- The current internal technical risk is lower after targeted tests for service boundaries, startup coordination and map refresh/selection restore coordination.
- Backend adapter implementation remains blocked until real endpoint shape, authentication behavior and guaranteed Job fields are known.
- AOI details, canonical queried AOI state, selected-Job permanent AOI filtering and AOI clustering remain blocked until final AOI Feature Service inputs are known.
- The next recommended implementation direction is UI/UX polish around existing map/list behavior, because it can be validated without locking backend or AOI contracts.

## Phase 24 - Cluster picker popup state polish

Goal:

Polish the existing Job cluster picker edge case where stale cluster popup content could remain visible after Job filter, AOI-scope, cluster setting or Job data changes.

Tasks:

| ID      | Task                                  | Status | Notes                                                                                                  |
| ------- | ------------------------------------- | -----: | ------------------------------------------------------------------------------------------------------ |
| JM-2401 | Extract aggregate popup detection     |   Done | Aggregate popup detection now lives in `features/map/core/mapPopupState.js`.                           |
| JM-2402 | Harden cluster popup close behavior   |   Done | Cluster popups are closed through robust popup selected-feature and feature-collection detection.      |
| JM-2403 | Preserve normal Job popup behavior    |   Done | Normal Job popups are not closed by the aggregate popup helper.                                        |
| JM-2404 | Add targeted popup-state tests        |   Done | Tests cover aggregate detection through `isAggregate`, `cluster_count`, popup template and view model. |
| JM-2405 | Fix cluster picker subtitle separator |   Done | The subtitle separator no longer contains mojibake.                                                    |

Exit criteria:

- open cluster picker popups are closed when visible Job layer membership changes
- normal Job popups are not closed by aggregate popup cleanup
- cluster popup detection is covered without ArcGIS-heavy tests
- no backend, AOI contract, AOI details or new feature scope is introduced

Implementation notes:

- `mapController.js` still owns when popup cleanup happens.
- `mapPopupState.js` only owns pure popup aggregate detection and close fallback behavior.
- Detection checks popup selected feature, popup view model selected feature and popup feature collections.
- The implementation avoids relying only on `selectedFeature.isAggregate`, because ArcGIS popup state can expose aggregate graphics through different popup/view model properties.

## Phase 25 - Job popup and Jobs panel interaction polish

Goal:

Polish the interaction between normal Job popups and the Jobs panel without changing backend contracts, AOI contracts, clustering behavior or the core map/list workflow.

Tasks:

| ID      | Task                                      | Status | Notes                                                                                                        |
| ------- | ----------------------------------------- | -----: | ------------------------------------------------------------------------------------------------------------ |
| JM-2501 | Add Job popup state detection             |   Done | Job popup detection now lives in `features/map/core/mapPopupState.js` beside aggregate popup detection.      |
| JM-2502 | Preserve popup while Job details is used  |   Done | Normal Job popup can remain open while the selected Job details panel is active.                             |
| JM-2503 | Close popup when selected context is left |   Done | Job popup closes when Back to Jobs, Clear map focus or Jobs panel close leaves the selected-Job context.     |
| JM-2504 | Keep cluster popup cleanup unchanged      |   Done | Existing aggregate/cluster popup cleanup remains intact.                                                     |
| JM-2505 | Add targeted popup-state tests            |   Done | Tests cover Job popup detection, specific Job id matching and close behavior without ArcGIS runtime objects. |
| JM-2506 | Remove Jobs panel bottom gap              |   Done | Jobs overlay CSS now fills the workspace height without reserving bottom space.                              |

Exit criteria:

- normal Job popup can stay open while Job details panel is used
- leaving selected-Job context closes stale Job popup state
- aggregate/cluster popup cleanup still works
- Jobs panel fills the available map workspace height in list and details mode
- tests cover popup-state helper behavior without ArcGIS-heavy tests
- no backend, AOI contract, clustering mode or new feature scope is introduced

Implementation notes:

- `mapController.js` exposes a focused `closeJobPopup` method for app-level selected-Job lifecycle wiring.
- `createApp.js` decides when selected-Job panel context is left.
- `mapPopupState.js` keeps popup detection pure and testable.
- Job popup detection checks popup selected feature, popup view model selected feature and popup feature collections.
- The Jobs overlay uses top/bottom insets and border-box sizing so panel padding does not create a bottom gap.
- Manual validation confirmed that the Jobs panel can be used while a normal Job popup is open, selected-context cleanup works, cluster modes still work and the panel bottom gap is removed.

## Phase 26 - Filters popover small viewport polish

Goal:

Polish the existing Filters popover layout, scroll behavior and close/focus behavior for laptop/desktop browser use without changing filter state ownership, AOI overview rules, Job clustering behavior or backend/AOI contracts.

Tasks:

| ID      | Task                                        | Status | Notes                                                                                                       |
| ------- | ------------------------------------------- | -----: | ----------------------------------------------------------------------------------------------------------- |
| JM-2601 | Harden Filters popover viewport sizing      |   Done | Popover sizing uses dynamic viewport height with a fallback and tighter viewport margins.                   |
| JM-2602 | Improve small-width filter control wrapping |   Done | Button grids collapse earlier, with a one-column fallback on very narrow viewports.                         |
| JM-2603 | Improve low-height scroll behavior          |   Done | Low-height viewport behavior was manually validated and behaves as expected.                                |
| JM-2604 | Add keyboard close behavior                 |   Done | Escape closes the Filters popover.                                                                          |
| JM-2605 | Preserve laptop/desktop scope               |   Done | Very narrow/mobile layout is not a primary target because the app is expected to be used on laptop/desktop. |

Exit criteria:

- Filters popover remains usable on laptop/desktop viewports
- filter header and active-filter summary remain visible while the body scrolls on low-height viewports
- Escape closes the popover
- Job filters, AOI overview filters and Job point clustering settings still behave as before
- very narrow/mobile behavior is documented as accepted non-primary scope
- no backend, AOI contract or new filter-domain behavior is introduced

Implementation notes:

- The Filters popover continues to use `calcite-popover`.
- `createNavbarController.js` owns popover close/focus behavior and forwards state changes to feature stores.
- `filterPopover.css` owns viewport sizing, scroll containment and filter control wrapping.
- The header and active-filter summary remain outside the scroll body.
- Manual validation confirmed that filters work, low-height behavior works and Escape closes the popover.
- Manual validation confirmed that very narrow browser widths are constrained by the practical popover minimum width; this is acceptable for the current laptop/desktop target.

## Phase 27 - Map/list state transition polish

Goal:

Polish existing state transitions between AOI popup scope, Jobs panel, filters, Job details and map focus without changing backend contracts, AOI contracts, filter ownership or relation ownership.

Tasks:

| ID      | Task                                             | Status | Notes                                                                                                        |
| ------- | ------------------------------------------------ | -----: | ------------------------------------------------------------------------------------------------------------ |
| JM-2701 | Cancel stale map refresh restores on transitions |   Done | User-driven map/list transitions now invalidate pending async refresh restore work.                          |
| JM-2702 | Preserve current AOI/Job transition behavior     |   Done | Existing AOI scoped Jobs, Job details, Focus map, Clear map focus, Back and panel close flows are preserved. |
| JM-2703 | Add targeted stale-restore regression tests      |   Done | Tests cover cancellation before selected AOI restore and before selected AOI highlight restore.              |
| JM-2704 | Validate map/list transition behavior            |   Done | Manual validation found no issues in the tested AOI scope, filter, Job details and map focus flows.          |

Exit criteria:

- AOI popup to scoped Jobs still opens the Jobs panel and scopes map Jobs
- clearing AOI scope cannot be undone by a stale refresh restore
- Job details and map focus transitions still work
- Back, Clear map focus and panel close still clear selected map context
- pending refresh/mutation sync cannot reapply stale AOI/Job scope or highlights after user context changes
- no backend, AOI contract, filter-domain or relation-source behavior is introduced

Implementation notes:

- App composition calls `mapSyncCoordinator.cancelPendingRefreshes()` before user-driven context transitions that replace AOI scope, selected Job context, map focus or panel state.
- The map sync coordinator remains responsible for async refresh/restore orchestration.
- The app composition remains responsible for deciding when the user has changed context.
- Pending refresh work is invalidated before it can reapply selected AOI scope, selected Job scope or related highlights.
- Targeted tests cover cancellation before selected AOI scope restore and before selected AOI highlight restore.
- Manual validation found no issues in the tested map/list state transition flows.
- Phase 27 does not change filter rules, relation lookup, backend assumptions or AOI service assumptions.

## Phase 28 - Baseline review and backend/AOI readiness gate

Goal:

Review the stable Phase 27 baseline, close the current open-ended UI-polish track, and make the next work gate explicit: either confirmed backend/AOI inputs or a concrete reproducible manual issue.

Tasks:

| ID      | Task                                   | Status | Notes                                                                                                       |
| ------- | -------------------------------------- | -----: | ----------------------------------------------------------------------------------------------------------- |
| JM-2801 | Review current frontend baseline       |   Done | Current map/list, popup, panel, filter, startup and refresh polish is documented through Phase 27.          |
| JM-2802 | Confirm backend/AOI readiness blockers |   Done | Real Job endpoint/auth/fields and final AOI service fields/auth/geometry/relation ownership remain open.    |
| JM-2803 | Decide next work gate                  |   Done | Further UI polish should wait for a concrete reproducible manual finding; backend/AOI work waits on inputs. |
| JM-2804 | Keep Phase 28 docs-only                |   Done | No runtime behavior, Calcite usage, backend contract or feature implementation is introduced.               |

Exit criteria:

- current frontend baseline is documented as stable after Phase 27
- no new UI-polish target is selected without a reproducible issue
- backend/AOI-dependent work remains explicitly blocked by missing external inputs
- tracker next-task status reflects the readiness gate
- no runtime behavior, backend contract, AOI contract or Calcite usage is changed

Implementation notes:

- Phase 28 is a docs/status review only.
- Current laptop/desktop UI polish is considered sufficient unless manual testing finds a concrete issue.
- Backend implementation remains blocked until real Job endpoint shape, authentication behavior, guaranteed Job fields and mutation semantics are known.
- Final AOI work remains blocked until real AOI Feature Service fields, auth requirements, geometry characteristics, spatial reference, service size and relation identifier ownership are confirmed.
- Additional frontend work should be selected from one of two inputs: confirmed backend/AOI information or a reproducible problem from manual testing.

## Phase 29 - Backend/AOI input checklist

Goal:

Convert the Phase 28 readiness gate into a concrete checklist that can be used when backend and final AOI inputs become available, without introducing runtime behavior, endpoint assumptions, auth assumptions or final AOI contract assumptions.

Tasks:

| ID      | Task                                       | Status | Notes                                                                                                              |
| ------- | ------------------------------------------ | -----: | ------------------------------------------------------------------------------------------------------------------ |
| JM-2901 | Define Job backend input checklist         |   Done | Required Job API, auth, model, geometry, mutation and error-shape inputs are documented.                           |
| JM-2902 | Define AOI Feature Service input checklist |   Done | Required AOI service URL, auth, field, geometry, query, scale and relation-id compatibility inputs are documented. |
| JM-2903 | Define unblock criteria                    |   Done | Minimum inputs for Job HTTP adapter work, AOI details work and AOI clustering decisions are listed explicitly.     |
| JM-2904 | Keep Phase 29 docs-only                    |   Done | No runtime behavior, endpoint path, auth behavior, Calcite usage or final backend/AOI contract is introduced.      |

Exit criteria:

- backend/AOI input needs are concrete enough to send to backend/AOI stakeholders
- future Job HTTP adapter work has clear minimum input requirements
- future AOI details, AOI clustering and relation-id work have clear minimum input requirements
- open backend/AOI blockers remain visible
- no runtime behavior or final backend/AOI contract is introduced

Implementation notes:

- Phase 29 is a docs/status preparation pass only.
- The checklist is intentionally written as required inputs, not as final answers.
- The future Job HTTP adapter remains blocked until real endpoint shape, authentication behavior, guaranteed Job fields, geometry format, mutation semantics and error shapes are confirmed.
- AOI details, canonical queried AOI state and AOI clustering remain blocked until final AOI Feature Service fields, auth behavior, geometry type, spatial reference, service size and relation-id ownership are confirmed.
- If manual testing finds a concrete reproducible frontend issue before backend/AOI inputs arrive, that issue can still become the next focused implementation phase.

## 13. Original Jobs/AOI implementation order (historical)

Recommended order:

1. Finish tracker and docs skeleton.
2. Build app shell and shared foundations.
3. Implement notices early.
4. Implement mock Jobs service.
5. Implement Job list and status mutations.
6. Add ArcGIS MapView foundation.
7. Continue AOI service and normalization.
8. Implement AOI/Job relation service.
9. Connect AOI Feature Service loading to AOI state.
10. Implement AOI popup and related Jobs flow.
11. Implement filters and quick filters.
12. Implement clustering/overview after AOI geometry is understood.
13. Harden refresh, errors and UX.
14. Prepare backend contracts.

Reasoning:

The Job service and list came before map complexity because they validate domain behavior, mutation flow, notices and mock backend behavior without being blocked by ArcGIS geometry details.

The initial MapView foundation is now in place before full AOI loading so future AOI layer, popup, selection and filtering work can be added inside `features/map` and `features/aoi` without putting ArcGIS lifecycle details in `src/app`.

Clustering should not be implemented too early because the correct approach depends on real AOI geometry.

## 14. Open questions

| ID     | Question                                                          |      Status | Notes                                                                                                                                 |
| ------ | ----------------------------------------------------------------- | ----------: | ------------------------------------------------------------------------------------------------------------------------------------- |
| OQ-001 | What is the actual AOI geometry type?                             |        Open | Test service exposes geometry, but final geometry type and density must still be verified against the real service.                   |
| OQ-002 | Are AOIs small/uniform enough for direct polygon clustering?      |        Open | Important for AOI clustering strategy. Job point clustering is already implemented separately.                                        |
| OQ-003 | Which AOI fields are stable and user-friendly?                    | In progress | Test service uses `GlobalID` as provisional id and `PRODUCTNAME` as provisional display name. Final service fields are not confirmed. |
| OQ-004 | Will AOI Feature Service require authentication?                  |        Open | Must avoid committing secrets. Current test integration does not settle final auth requirements.                                      |
| OQ-005 | Will backend return AOI/Job relations directly?                   |        Open | Frontend should remain flexible.                                                                                                      |
| OQ-006 | Will backend calculate spatial intersections?                     |        Open | Preferred for authoritative relation logic.                                                                                           |
| OQ-007 | What counts as "due soon"?                                        |        Open | Suggested default: deadline within 7 days.                                                                                            |
| OQ-008 | Should `Done` Jobs remain visible by default?                     |    Resolved | Done Jobs are hidden by default. The explicit `Done` status filter reveals them.                                                      |
| OQ-009 | Should cyclic mock Job creation be deterministic in dev?          |        Open | A seed option may make testing easier.                                                                                                |
| OQ-010 | Should the app use Product Manager's server/SSPI setup initially? |        Open | Only if needed for auth or deployment.                                                                                                |
| OQ-011 | Should users be able to edit Job deadlines in the frontend?       |        Open | Display deadline now, but defer editing until workflow/backend ownership is confirmed.                                                |

## 15. Risks and mitigations

## 15.1 Risk: folder structure becomes unclear

Mitigation:

- keep feature ownership explicit
- update this document when folders are added
- avoid generic dumping grounds
- add feature README files for non-trivial flows

## 15.2 Risk: mock backend leaks into UI

Mitigation:

- enforce service facade
- forbid UI imports from `features/jobs/mock`
- keep mock-only behavior documented

## 15.3 Risk: clustering misrepresents AOIs

Mitigation:

- inspect real geometry first
- consider representative-point clustering
- preserve polygon layer for detail
- disable clusters at detailed zoom levels
- document cluster decision

## 15.4 Risk: future backend contract forces UI refactor

Mitigation:

- normalize data before UI
- keep relation mapping in services/domain
- use stable frontend models
- document backend assumptions

## 15.5 Risk: app becomes too complex

Mitigation:

- keep Jobs simple
- avoid heavy workflow
- prioritize map/list/filter/status basics
- require explicit decision before adding large new features

## 16. Validation checklist

Use relevant steps depending on the change.

Common commands:

```powershell
npm install
npm run format:check
npm run lint
npm run test
npm run build
```

Preferred full local readiness command:

```powershell
npm run rdy
```

`npm run rdy` formats, lints, tests, builds and starts the dev server.

Use `npm run check` when the dev server should not be started.

Manual validation flows:

- app loads without console errors
- Jobs panel starts closed on app load
- Jobs panel opens from navbar
- Job list shows loading, data, empty and error states
- Job status can be changed
- failed Job update shows notice
- completing a Job can trigger mock cyclic Job creation
- AOIs load from configured source
- AOI popup shows related Job summary
- opening related Jobs from AOI scopes both Jobs panel and map Job layers
- selecting a Job opens the Jobs panel and highlights related AOIs
- quick filters affect Job list and Job map layers consistently
- Job point clustering works in Count, Priority pie and Priority groups modes
- Job cluster picker opens normal Job popup for selected Job
- hover highlight clears when the pointer leaves the map
- dark/light mode remains readable when theme work is introduced
- no secrets are present in committed files

## 17. Definition of done for implementation tasks

A task is only `Done` when:

- code is implemented
- relevant UI state is handled
- relevant error state is handled
- user-facing text is English
- no secrets are introduced
- build passes
- manual validation steps are described or completed
- tracker is updated if the task changes requirements, architecture or status

## 18. Future documentation split

This document is the primary source of truth for now.

Split into separate documents only when useful:

```txt
docs/PROJECT_TRACKER.md
  Goals, requirements, decisions, roadmap, task status.

docs/BACKEND_CONTRACTS.md
  Backend assumptions, endpoint drafts, data contracts, unresolved backend questions.

docs/ARCHITECTURE.md
  Folder structure, data flow, map/layer architecture, important implementation patterns.
```

Do not duplicate content across documents. Link or summarize instead.

## 19. Previous Jobs/AOI next-step history

Retain these IDs and their historical status for traceability. Use section 20 when choosing new work:

| ID          | Task                                                     |      Status | Notes                                                                                                                              |
| ----------- | -------------------------------------------------------- | ----------: | ---------------------------------------------------------------------------------------------------------------------------------- |
| JM-NEXT-001 | Add `docs/BACKEND_CONTRACTS.md` skeleton                 |        Done | Initial backend assumptions and open questions documented.                                                                         |
| JM-NEXT-002 | Add `docs/ARCHITECTURE.md` skeleton                      |        Done | Initial architecture boundaries and data flow documented.                                                                          |
| JM-NEXT-003 | Implement app shell layout                               |        Done | Product Manager-style navbar, map-first workspace, Jobs panel and notices are implemented.                                         |
| JM-NEXT-004 | Implement notice service foundation                      |        Done | Notice service and UI container are implemented.                                                                                   |
| JM-NEXT-005 | Implement mock Jobs service                              |        Done | Mock Jobs service supports loading, failures, status mutation and cyclic mock Job creation.                                        |
| JM-NEXT-006 | Connect AOI Feature Service loading                      | In progress | AOI FeatureLayer is wired from runtime config. Dedicated AOI service querying remains deferred.                                    |
| JM-NEXT-007 | Add AOI/Job relation service                             |        Done | Mock `relatedAoiIds` are exposed through relation helpers and snapshots.                                                           |
| JM-NEXT-008 | Add AOI renderer and popup foundation                    |        Done | AOI renderer and popup related Job summary are implemented.                                                                        |
| JM-NEXT-009 | Extract navbar/filter/clustering UI from `createApp.js`  |        Done | App-shell navbar UI now lives in `src/app/ui/createNavbarController.js`.                                                           |
| JM-NEXT-010 | Extract Jobs overlay and map workspace DOM helpers       |        Done | Jobs overlay and map workspace DOM helpers now live under `src/app/ui`.                                                            |
| JM-NEXT-011 | Clean up tracker/docs status drift                       |        Done | Phase 8/9 and latest map/list interaction statuses have been aligned with implementation.                                          |
| JM-NEXT-012 | Add manual refresh flow                                  |        Done | Jobs panel refresh now refreshes map Job layers, derived AOI renderer state and active scope/highlight state best-effort.          |
| JM-NEXT-013 | Add theme foundation / dark mode                         |        Done | Theme foundation, persisted preference and navbar toggle are implemented.                                                          |
| JM-NEXT-014 | Review final AOI Feature Service field/auth requirements |     Blocked | Requires confirmation of real AOI Feature Service fields, auth requirements, geometry type, spatial reference and data volume.     |
| JM-NEXT-015 | Phase 10 wrap-up and backend preparation review          |        Done | Refresh, retry, loading and popup consistency are wrapped. Remaining mutation-to-map sync is deferred unless needed.               |
| JM-NEXT-016 | Start backend/AOI-service preparation                    |        Done | Phase 11 readiness review completed. Next implementation should focus on docs alignment and confirmed external AOI/backend inputs. |
| JM-NEXT-017 | Clean Phase 11 docs drift                                |        Done | Mock backend behavior is documented and stale docs placement/status drift has been cleaned.                                        |
| JM-NEXT-018 | Await final AOI/backend inputs                           |     Blocked | Requires real AOI Feature Service fields, auth requirements, geometry characteristics and backend contract direction.              |
| JM-NEXT-019 | Start Phase 12 Job details workflow polish               |        Done | Dedicated Job details mode is implemented and polished.                                                                            |
| JM-NEXT-020 | Start Phase 13 selected Job map focus                    |        Done | Job details now provides explicit map focus controls that scope Job layers to the selected Job and highlight related AOIs.         |
| JM-NEXT-021 | Review selected Job AOI filtering after real AOI inputs  |     Blocked | Requires confirmed AOI Feature Service identifiers, geometry characteristics and UX decision on hiding vs highlighting AOIs.       |
| JM-NEXT-022 | Wire Phase 14 AOI map filters into UI and map            |        Done | Filters popover now exposes AOI overview modes and applies them to the AOI FeatureLayer.                                           |
| JM-NEXT-023 | Validate Phase 14 AOI filter UX                          |        Done | AOI overview filters work with current service/mock data and no regression was observed in existing map/list flows.                |
| JM-NEXT-024 | Implement mutation-to-map sync                           |        Done | Successful Job status mutations now refresh map Job layers, AOI renderer summaries and active map context.                         |
| JM-NEXT-025 | Clean final docs/status drift after Phase 15             |        Done | Tracker, architecture and backend-contract status drift has been cleaned after mutation-to-map sync.                               |
| JM-NEXT-026 | Polish AOI overview filters from clean baseline          |        Done | AOI overview controls and map feedback have been clarified without adding AOI details or AOI clustering.                           |
| JM-NEXT-027 | Choose next feature phase after AOI overview polish      |        Done | Backend adapter preparation was selected as the next recommended feature direction.                                                |
| JM-NEXT-028 | Start backend adapter preparation                        |        Done | Job service now has an explicit adapter boundary with mock as the default adapter and an unavailable HTTP seam for future work.    |
| JM-NEXT-029 | Define future Job HTTP adapter contract                  |     Blocked | Blocked until real backend endpoint shape, auth behavior and guaranteed Job fields are known.                                      |
| JM-NEXT-031 | Continue test hardening for startup/map coordination     |        Done | Startup coordination was extracted and covered with targeted stage-order and retry-reuse tests.                                    |
| JM-NEXT-032 | Review map refresh and selection coordination tests      |        Done | Map refresh and selected AOI/Job restore coordination was extracted and covered with targeted tests.                               |
| JM-NEXT-033 | Choose next feature phase from hardened baseline         |        Done | Backend/AOI-dependent work remains blocked; next safe direction is UI/UX polish against existing map/list behavior.                |
| JM-NEXT-034 | Start small UI polish from hardened baseline             |        Done | Cluster picker popup state cleanup was hardened without adding backend, AOI details or new contract assumptions.                   |
| JM-NEXT-035 | Continue small UI polish from hardened baseline          |        Done | Job popup and Jobs panel selected-context cleanup was polished without adding backend, AOI details or new contract assumptions.    |
| JM-NEXT-036 | Choose next polish target from manual testing            |        Done | Phase 25 validation found a Jobs panel bottom gap, which was fixed as a small CSS-only follow-up.                                  |
| JM-NEXT-037 | Choose next polish target from current UI baseline       |        Done | Filters popover small viewport and close/focus behavior was selected as the next polish target.                                    |
| JM-NEXT-038 | Choose next polish target after Phase 26 validation      |        Done | Map/list state transition polish was selected after Phase 26 validation.                                                           |
| JM-NEXT-039 | Choose next polish target after Phase 27 validation      |        Done | Phase 28 baseline review selected pause/readiness gate instead of another open-ended UI-polish task.                               |
| JM-NEXT-040 | Prepare backend/AOI input checklist                      |        Done | Phase 29 converted the readiness gate into a concrete checklist for Job backend, AOI service and relation-ownership inputs.        |
| JM-NEXT-041 | Await backend/AOI inputs or concrete manual issue        |     Blocked | Continue only when real backend/AOI inputs are available or manual testing finds a concrete reproducible frontend issue.           |

## 20. DataCatalogue delivery plan

This section takes precedence over the original Jobs/AOI-only implementation order. DC-001 implements the existing DC-UI-001, DC-MOCK-001 and DC-MAP-001 delivery entries together; these are not duplicated under another task row.

| ID              | Task                                                               | Status      | Acceptance or dependency                                                                                                                                                                                                                                                                                                                |
| --------------- | ------------------------------------------------------------------ | ----------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| DC-REN-001      | Rename the frontend directory, branding and internal namespace     | Done        | Accepted input at DC-001 baseline `184fdca6f5f8d87dc7a3a878c867b6714ec873f8`; no backend rename.                                                                                                                                                                                                                                        |
| DC-SCOPE-001    | Record accepted Feature/Work stream scope                          | Done        | `FEATURE_WORK_STREAM_SCOPE.md` records the agreed scope, boundaries and temporary decisions.                                                                                                                                                                                                                                            |
| DC-DOC-001      | Align docs and ChatGPT project instructions                        | In progress | Repository candidate updated; user application of the replacement ChatGPT instructions is pending.                                                                                                                                                                                                                                      |
| DC-UI-001       | Implement the four-panel assignment page and navbar entry          | In progress | DC-001 v5 keeps the four accessible regions, lets left/right columns own independent vertical splits so the map receives about 57% of the right column, and replaces the map toolbar with a compact Retry icon action. Browser acceptance and full dependency-backed checks remain pending.                                             |
| DC-MOCK-001     | Implement Feature/Work stream mocks and assignment history         | In progress | DC-001 v5 keeps Feature pagination, removes Work stream pagination/search, returns the complete applicable Work stream list for internal scrolling, preserves Show active/Show all behavior, and retains immutable history fixtures on `NM260004` and `NM260005`. Verify persistence, dirty navigation and native focus in the browser. |
| DC-MAP-001      | Integrate live DK1-DK5 context directly in the browser for testing | In progress | Configurable adapter implemented; live metadata, layer rendering, browser CORS and session auth remain unverified in this environment. No synthetic fallback.                                                                                                                                                                           |
| DC-API-001      | Replace mock sources with Package/Workspace API adapters           | Deferred    | Frontend Work stream terminology does not rename the external Workspace API contract. Confirm routes, response shapes, catalogue semantics and ownership of assignments/comments first.                                                                                                                                                 |
| DC-AUTH-001     | Use backend-mediated ArcGIS access and AD authorization            | Deferred    | Requires the colleague's backend contract; no application login page or embedded service credentials.                                                                                                                                                                                                                                   |
| DC-CONFLICT-001 | Handle concurrent assignment edits                                 | Deferred    | Requires API concurrency/error semantics; first prototype assumes one user at a time.                                                                                                                                                                                                                                                   |
| DC-ENC-001      | Track completion independently for each affected ENC               | Deferred    | Keep chart completion separate from Work stream assignment status.                                                                                                                                                                                                                                                                      |
| DC-WORK-001     | Connect work areas and locking to the future main-map workflow     | Deferred    | Work areas span Work streams; do not reuse a Work stream or ENC as the work-area identity.                                                                                                                                                                                                                                              |
| DC-PIXEL-001    | Add pixel-data assessment                                          | Deferred    | Initial prototype contains only geographic NM/KP Features.                                                                                                                                                                                                                                                                              |
| DC-AUTO-001     | Add automated ingestion or Work stream assignment                  | Deferred    | First assessment workflow is manual.                                                                                                                                                                                                                                                                                                    |

Next order: validate the DC-001 candidate locally, verify live test-map access and accept the user workflow; integrate verified APIs later. The API owner remains responsible for backend implementation.

### Rename acceptance and compatibility

The app display name is DataCatalogue, the npm package name is `data-catalogue`, DOM/class/event/layer prefixes use `data-catalogue`, and CSS variables use `--dc-*`. Domain names such as Jobs and AOIs are unchanged.

The only retained legacy runtime key is the read-only fallback for the pre-rename theme preference. A valid new key wins, an old valid value is migrated best-effort, and writes target only the new key. The old value remains intact for rollback. Historical `JM-*` task IDs and ignored pre-rename local artifacts are deliberate documentation/safety exceptions, not active branding.

Historical rename validation and migration boundaries remain in `RENAME_NOTES.md`. DC-001 uses the accepted renamed baseline. DC-DOC-001 retains its previous status because acceptance of the separate instruction update is not established here. Assignment-page, live-map and API acceptance remain separate.

### DC-API-04 v4 correction — map controls, local preferences and Package identifiers (2026-10-29)

- Keep the Action Bar docked beside the MapView; use Calcite Shell Panel `float-content` to overlay the single active Pipelines/Jobs content panel on the map. Neither panel may obscure the map's built-in zoom controls.
- Pipeline and Workspace visibility are presentation-only. On a checkbox change, retain all fetched Workspace graphics, current map viewpoint and Job membership; update `Graphic.visible` instead of reloading geometry. Explicit Reload still refreshes the Workspace catalogue.
- Use the ArcGIS Basemap Gallery inside ArcGIS Expand, attached via their public `view` properties to the existing MapView. Two light styles (Topographic, Oceans) and two dark styles (Dark Gray, Human Geography Dark) are configured. Theme changes select the corresponding saved light/dark basemap. The Gallery applies to both main and assignment maps.
- Introduce a compact Preferences popover: theme selection and independent controls for remembering theme, basemap and map location/zoom. Map location is opt-in and stored separately for main and assignment maps. Disabling a persistence option deletes its stored value without disrupting the active session.
- Use `shortId` as the Package list identity in live mode, falling back to canonical Package ID if missing. Hide unsupported Package name search. Canonical Package ID remains the API and deep-link key. Package `Title` metadata is separate from Package identity.
- Selected Package geometry must be displayed only for the selected Package when a verified coordinate API is supplied. Do not create substitute Package polygons from Workspace geometry or geometry references.
- **Backend follow-up OVERRIDE-01:** retain automatic AOI-overlap membership while supporting authorized, durable manual Workspace inclusions/exclusions per Package/Pipeline. No frontend-only edit UI until backend contract exists.
- **Backend follow-up GEO-01/GEO-04:** require generalized and detailed Package coordinates from backend. No direct browser geodatabase or Feature Service requirement.
- **Local dependency gate:** install `@arcgis/map-components@5.0.9` via npm in `src/DataCatalogue`; npm must generate `package-lock.json`. No lockfile is authored by the candidate.
- Verify `npm run format`, `npm run check`, and browser map behavior on both pages before commit.

### DC-API-05 v2 — Jobs Refresh affordance (candidate, 2026-10-30)

- Standardize Jobs list, Job Details and missing-Job Refresh controls as
  compact icon-only buttons with a public Calcite refresh icon, native accessible
  label, tooltip and disabled state. Keep the existing refresh lifecycle.
- Local browser screenshots of the first DC-API-05 candidate still showed
  pre-candidate live card expansion/date controls and older Job Details facts;
  verify that the candidate files are actually installed before acceptance.

### DC-STAB-02D — Binding reliability and keyboard focus (candidate, 2026-11-04)

Status: **implemented candidate; local acceptance and full `npm run check` pending**.
Authoritative requested commit: `25f21f0959385704ef24913b4c894d127a398174`.
The source of that commit is not independently mounted in the implementation environment;
preimage validation against the exact Git commit is mandatory before installation.

- **F06 (P2):** Bound each live binding preflight, mutation, reconciliation and
  response-body read. Stop later mutations after an uncertain outcome; preserve the
  draft and require read-only verification before Save can run again. Offer an explicit
  local-only draft discard with a warning about possible late server completion.
  Normal independent definitive failures continue to reconcile as before. No backend
  contract, persistent status model, or authentication flow is changed.
- **F07 (P2):** Preserve logical Jobs keyboard focus through loading, status changes,
  refresh and disappearance; do not steal focus from other page controls or pointer
  interaction. Retain the accepted compact Jobs presentation and refresh icons.
- Remaining backend gap: without an operation result/idempotency or version token,
  an aborted write can commit after the next read. The frontend does not claim to
  prevent that cross-request race; explicit verification and user review are required.
- Scope protection: DC-STAB-02C Package selection, Workspace color retention,
  F03/F04 mock map lifecycle, and prior DC-STAB-02A/02B fixes remain unchanged.
- Required local validation: exact baseline/preimage check, `npm run format`,
  `npm run check`, controlled pending API requests (preflight/write/reload),
  read-only recovery, manual local discard, and keyboard status/Refresh focus in
  both Jobs views. The manual checklist is provided directly in the conversation.
