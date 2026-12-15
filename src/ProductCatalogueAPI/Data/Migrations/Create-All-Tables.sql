-- Run once in a new, empty ProductCatalogue System database. No S-128 objects are created here.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

CREATE TABLE dbo.Package (
    package_id uniqueidentifier PRIMARY KEY,
    package_name nvarchar(64) COLLATE Latin1_General_100_CI_AS NOT NULL UNIQUE,
    held bit NOT NULL DEFAULT 0,
    catalogue_conflict bit NOT NULL DEFAULT 0,
    version_stamp rowversion NOT NULL,
    replay_from_utc datetimeoffset(7) NULL,
    export_failed bit NOT NULL DEFAULT 0
);

CREATE TABLE dbo.Product (
    product_id uniqueidentifier PRIMARY KEY,
    package_id uniqueidentifier NOT NULL REFERENCES dbo.Package,
    dataset_name nvarchar(64) COLLATE Latin1_General_100_CI_AS NOT NULL UNIQUE,
    product_specification varchar(5) NOT NULL CHECK (product_specification IN ('S-101','S-57','S-102')),
    published_edition int NOT NULL CHECK (published_edition >= 0),
    published_update int NOT NULL CHECK (published_update >= 0 AND (product_specification <> 'S-102' OR published_update = 0)),
    current_candidate_id uniqueidentifier NULL,
    repair bit NOT NULL DEFAULT 0
);

CREATE INDEX IX_Product_Package ON dbo.Product(package_id,product_specification);

CREATE TABLE dbo.EncSnapshot (
    snapshot_id uniqueidentifier PRIMARY KEY,
    package_id uniqueidentifier NOT NULL REFERENCES dbo.Package,
    source_through_utc datetimeoffset(7) NOT NULL,
    dataset_yaml nvarchar(max) NOT NULL,
    summary_yaml nvarchar(max) NOT NULL,
    s101_product_id uniqueidentifier NOT NULL REFERENCES dbo.Product,
    s57_product_id uniqueidentifier NULL REFERENCES dbo.Product,
    UNIQUE(snapshot_id, package_id)
);

CREATE TABLE dbo.Candidate (
    candidate_id uniqueidentifier PRIMARY KEY,
    product_id uniqueidentifier NOT NULL REFERENCES dbo.Product,
    package_id uniqueidentifier NOT NULL REFERENCES dbo.Package,
    snapshot_id uniqueidentifier NULL,
    base_edition int NOT NULL,
    base_update int NOT NULL,
    edition int NOT NULL CHECK (edition > base_edition),
    update_number int NOT NULL CHECK (update_number >= 0),
    source_through_utc datetimeoffset(7) NOT NULL,
    status int NOT NULL CHECK (status BETWEEN 2 AND 10),
    validation_passed bit NULL,
    repaired bit NOT NULL DEFAULT 0,
    registration_evidence nvarchar(max) NULL CHECK (ISJSON(registration_evidence) = 1),
    outcome int NULL CHECK (outcome BETWEEN 0 AND 4),
    FOREIGN KEY(snapshot_id,package_id) REFERENCES dbo.EncSnapshot(snapshot_id,package_id),
    UNIQUE(product_id,package_id,candidate_id)
);
CREATE INDEX IX_Candidate_History ON dbo.Candidate(product_id,source_through_utc) INCLUDE (outcome,edition);
CREATE UNIQUE INDEX UX_Candidate_Current ON dbo.Candidate(product_id) WHERE outcome IS NULL;
ALTER TABLE dbo.Product ADD CONSTRAINT FK_Product_CurrentCandidate FOREIGN KEY(product_id,package_id,current_candidate_id)
    REFERENCES dbo.Candidate(product_id,package_id,candidate_id);

CREATE TABLE dbo.CandidateArtifact (
    artifact_id uniqueidentifier PRIMARY KEY,
    candidate_id uniqueidentifier NOT NULL REFERENCES dbo.Candidate,
    kind varchar(32) NOT NULL,
    file_name nvarchar(200) NOT NULL,
    content varbinary(max) NOT NULL,
    sha256 char(64) NOT NULL,
    created_at_utc datetimeoffset(7) NOT NULL DEFAULT SYSUTCDATETIME(),
    CHECK (DATALENGTH(content) > 0)
);
CREATE INDEX IX_CandidateArtifact_Lookup ON dbo.CandidateArtifact(candidate_id,kind);
CREATE UNIQUE INDEX UX_CandidateArtifact_Exchange ON dbo.CandidateArtifact(candidate_id) WHERE kind='ExchangeSet';

CREATE TABLE dbo.Job (
    job_id uniqueidentifier PRIMARY KEY,
    operation_id uniqueidentifier NOT NULL UNIQUE,
    package_id uniqueidentifier NULL REFERENCES dbo.Package,
    candidate_id uniqueidentifier NULL REFERENCES dbo.Candidate,
    job_type int NOT NULL CHECK (job_type IN (1,2,3,6,7,10,11,12)),
    payload nvarchar(max) NOT NULL CHECK (ISJSON(payload)=1),
    state int NOT NULL DEFAULT 0 CHECK (state BETWEEN 0 AND 4),
    created_at_utc datetimeoffset(7) NOT NULL DEFAULT SYSUTCDATETIME(),
    available_at_utc datetimeoffset(7) NOT NULL DEFAULT SYSUTCDATETIME(),
    finished_at_utc datetimeoffset(7) NULL,
    attempt int NOT NULL DEFAULT 0,
    max_attempts int NOT NULL CHECK (max_attempts > 0),
    cancellation_requested bit NOT NULL DEFAULT 0,
    last_failure int NULL,
    prepared bit NOT NULL DEFAULT 0,
    CHECK ((state IN (0,1) AND finished_at_utc IS NULL) OR (state IN (2,3,4) AND finished_at_utc IS NOT NULL)),
    CHECK ((job_type IN (1,7) AND package_id IS NULL AND candidate_id IS NULL) OR (job_type NOT IN (1,7) AND package_id IS NOT NULL))
);
CREATE UNIQUE INDEX UX_Job_Active ON dbo.Job(job_type,package_id,candidate_id) WHERE finished_at_utc IS NULL;
CREATE INDEX IX_Job_Claim ON dbo.Job(job_type,state,available_at_utc);

-- Each claim opens one receipt. Completion is conditional on the original worker, lease and operation.
CREATE TABLE dbo.JobReceipt (
    lease_id uniqueidentifier PRIMARY KEY,
    job_id uniqueidentifier NOT NULL REFERENCES dbo.Job,
    attempt int NOT NULL,
    instance_id uniqueidentifier NOT NULL,
    request_id uniqueidentifier NOT NULL UNIQUE,
    worker_sid nvarchar(184) NOT NULL,
    expires_at_utc datetimeoffset(7) NOT NULL,
    received_at_utc datetimeoffset(7) NULL,
    result_hash char(64) NULL,
    state int NULL,
    failure int NULL,
    UNIQUE(job_id,attempt)
);
CREATE INDEX IX_JobReceipt_Expiry ON dbo.JobReceipt(expires_at_utc) WHERE received_at_utc IS NULL;

CREATE TABLE dbo.CandidateDelivery (
    delivery_id uniqueidentifier PRIMARY KEY,
    candidate_id uniqueidentifier NOT NULL REFERENCES dbo.Candidate,
    job_id uniqueidentifier NOT NULL REFERENCES dbo.Job,
    mode int NOT NULL CHECK (mode IN (1,2)),
    state int NOT NULL DEFAULT 0 CHECK (state BETWEEN 0 AND 3),
    decision int NULL CHECK (decision IN (0,1)),
    reserved_at_utc datetimeoffset(7) NOT NULL DEFAULT SYSUTCDATETIME(),
    completed_at_utc datetimeoffset(7) NULL,
    acknowledged_at_utc datetimeoffset(7) NULL,
    evidence_reference nvarchar(128) NULL,
    notice_reference nvarchar(128) NULL,
    reason nvarchar(500) NULL,
    UNIQUE(job_id,candidate_id),
    CHECK (decision IS NULL OR (state=3 AND acknowledged_at_utc IS NOT NULL AND notice_reference IS NOT NULL))
);
CREATE UNIQUE INDEX UX_CandidateDelivery_Protected ON dbo.CandidateDelivery(candidate_id) WHERE state <> 2;
CREATE UNIQUE INDEX UX_CandidateDelivery_Notice ON dbo.CandidateDelivery(notice_reference) WHERE notice_reference IS NOT NULL;

CREATE TABLE dbo.PackageHistory (
    event_id bigint IDENTITY PRIMARY KEY,
    package_id uniqueidentifier NOT NULL REFERENCES dbo.Package,
    product_id uniqueidentifier NOT NULL REFERENCES dbo.Product,
    candidate_id uniqueidentifier NULL,
    operation varchar(64) NOT NULL,
    status int NOT NULL CHECK (status BETWEEN 0 AND 10),
    at_utc datetimeoffset(7) NOT NULL DEFAULT SYSUTCDATETIME(),
    actor nvarchar(184) NOT NULL,
    FOREIGN KEY(product_id,package_id,candidate_id) REFERENCES dbo.Candidate(product_id,package_id,candidate_id)
);
CREATE INDEX IX_PackageHistory_Product ON dbo.PackageHistory(product_id,event_id);
CREATE TABLE dbo.JobRunState (
    job_name varchar(64) PRIMARY KEY,
    through_utc datetimeoffset(7) NOT NULL
);
CREATE TABLE dbo.PendingObservation (
    package_id uniqueidentifier NOT NULL REFERENCES dbo.Package,
    through_utc datetimeoffset(7) NOT NULL,
    changes nvarchar(max) NULL CHECK (ISJSON(changes)=1),
    PRIMARY KEY(package_id,through_utc)
);
COMMIT;
