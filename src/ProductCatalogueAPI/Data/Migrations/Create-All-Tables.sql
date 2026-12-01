/*
ProductCatalogue System schema for a SQL Server database without ProductCatalogue tables.
Select the intended database in SSMS and run the complete file as its owner.
Existing objects outside the ProductCatalogue table names can coexist, including S-128 objects.
The script creates ProductCatalogue tables and indexes in dbo. It never drops or migrates data.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET ARITHABORT ON;
SET NUMERIC_ROUNDABORT OFF;

IF DB_ID() <= 4
    THROW 51100, 'Select the intended ProductCatalogue System database, not a SQL Server system database.', 1;
IF @@TRANCOUNT <> 0
    THROW 51101, 'Run this schema creation script outside an existing transaction.', 1;

DECLARE @ApplicationTables TABLE (TableName sysname NOT NULL PRIMARY KEY);
INSERT @ApplicationTables (TableName) VALUES
    (N'JobRunState'),
    (N'Product'),
    (N'ProductExportTrack'),
    (N'ProductStateHistory'),
    (N'ProductRevision'),
    (N'ProductArtifact'),
    (N'ProductExportTrackFreezeHold'),
    (N'EncPackage'),
    (N'EncPackageReplay'),
    (N'ProductIcEncDelivery'),
    (N'EncPackageControl'),
    (N'ProductHistoryEvent'),
    (N'ProductIcEncDeliveryFile'),
    (N'IcEncMailboxSync'),
    (N'IcEncInboundEmail'),
    (N'ScheduledJob'),
    (N'ScheduledJobAttempt'),
    (N'ScheduledEncMember'),
    (N'ScheduledEncReceipt'),
    (N'ScheduledMailboxAttempt'),
    (N'ScheduledMailboxPage'),
    (N'ScheduledMailboxMessage'),
    (N'ScheduledWorkflow'),
    (N'ScheduledWorkflowReceipt'),
    (N'ScheduledEncValidation');

BEGIN TRY
    BEGIN TRANSACTION;

    -- An occupied target name can indicate a partial installation or an unrelated object.
    -- Check the exact dbo names before any DDL so neither kind of object is reused.
    DECLARE @ConflictingTableName sysname;
    SELECT TOP (1) @ConflictingTableName = expected.TableName
    FROM @ApplicationTables AS expected
    WHERE OBJECT_ID(N'dbo.' + QUOTENAME(expected.TableName)) IS NOT NULL
    ORDER BY expected.TableName;

    IF @ConflictingTableName IS NOT NULL
    BEGIN
        DECLARE @ConflictMessage nvarchar(2048) = N'Cannot create the ProductCatalogue schema because '
            + QUOTENAME(N'dbo') + N'.' + QUOTENAME(@ConflictingTableName)
            + N' already exists. No tables were created.';
        THROW 51102, @ConflictMessage, 1;
    END;

-- dbo.JobRunState
CREATE TABLE dbo.JobRunState (
    id bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_JobRunState PRIMARY KEY,
    job_name nvarchar(256) NOT NULL,
    last_successful_run_utc datetime2(7) NOT NULL
);

CREATE INDEX IX_JobRunState_JobNameId ON dbo.JobRunState(job_name, id DESC);

-- dbo.Product
CREATE TABLE dbo.Product (
    product_id uniqueidentifier NOT NULL CONSTRAINT PK_Product PRIMARY KEY,
    dataset_name nvarchar(64) NOT NULL,
    created_at_utc datetime2(7) NOT NULL,
    CONSTRAINT UQ_Product_DatasetName UNIQUE (dataset_name)
);

-- dbo.ProductExportTrack
CREATE TABLE dbo.ProductExportTrack (
    product_export_track_id uniqueidentifier NOT NULL CONSTRAINT PK_ProductExportTrack PRIMARY KEY,
    product_id uniqueidentifier NOT NULL,
    product_specification varchar(8) NOT NULL,
    export_engine varchar(16) NOT NULL,
    state int NOT NULL,
    published_edition int NOT NULL,
    published_update int NOT NULL,
    candidate_edition int NULL,
    candidate_update int NULL,
    candidate_previous_state int NULL,
    updated_at_utc datetime2(7) NOT NULL,
    row_version rowversion NOT NULL,
    CONSTRAINT FK_ProductExportTrack_Product FOREIGN KEY (product_id) REFERENCES dbo.Product(product_id),
    CONSTRAINT UQ_ProductExportTrack_ProductSpecification UNIQUE (product_id, product_specification),
    CONSTRAINT CK_ProductExportTrack_ProductSpecification CHECK (product_specification IN ('S57', 'S101', 'S102', 'S122')),
    CONSTRAINT CK_ProductExportTrack_ExportEngine CHECK (export_engine IN ('IsoIec8211', 'Hdf5', 'Gml')),
    CONSTRAINT CK_ProductExportTrack_State CHECK (state IN (1, 2, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15)),
    CONSTRAINT CK_ProductExportTrack_PreviousState CHECK (candidate_previous_state IN (1, 2, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15)),
    CONSTRAINT CK_ProductExportTrack_PublishedVersion CHECK (published_edition >= 0 AND published_update >= 0),
    CONSTRAINT CK_ProductExportTrack_CandidateVersion CHECK ((candidate_edition IS NULL AND candidate_update IS NULL) OR (candidate_edition IS NOT NULL AND candidate_update IS NOT NULL AND candidate_edition >= 0 AND candidate_update >= 0))
);

-- dbo.ProductStateHistory
CREATE TABLE dbo.ProductStateHistory (
    product_state_history_id uniqueidentifier NOT NULL CONSTRAINT PK_ProductStateHistory PRIMARY KEY,
    product_export_track_id uniqueidentifier NOT NULL,
    state int NOT NULL,
    edition_number int NOT NULL,
    update_number int NOT NULL,
    owner nvarchar(256) NULL,
    occurred_at_utc datetime2(7) NOT NULL,
    error_code nvarchar(64) NULL,
    error_message nvarchar(1024) NULL,
    CONSTRAINT FK_ProductStateHistory_ProductExportTrack FOREIGN KEY (product_export_track_id) REFERENCES dbo.ProductExportTrack(product_export_track_id),
    CONSTRAINT CK_ProductStateHistory_State CHECK (state IN (1, 2, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15)),
    CONSTRAINT CK_ProductStateHistory_Version CHECK (edition_number >= 0 AND update_number >= 0)
);

CREATE INDEX IX_ProductStateHistory_TrackOccurredAt ON dbo.ProductStateHistory(product_export_track_id, occurred_at_utc DESC);
CREATE INDEX IX_ProductStateHistory_OccurredAt ON dbo.ProductStateHistory(occurred_at_utc DESC);

-- dbo.ProductRevision
CREATE TABLE dbo.ProductRevision (
    product_revision_id uniqueidentifier NOT NULL CONSTRAINT PK_ProductRevision PRIMARY KEY,
    product_export_track_id uniqueidentifier NOT NULL,
    revision_type varchar(16) NOT NULL,
    edition_number int NOT NULL,
    update_number int NOT NULL,
    dataset_yaml nvarchar(max) NOT NULL,
    change_summary_yaml nvarchar(max) NULL,
    created_by nvarchar(256) NULL,
    created_at_utc datetime2(7) NOT NULL,
    external_operation_id uniqueidentifier NULL,
    CONSTRAINT FK_ProductRevision_ProductExportTrack FOREIGN KEY (product_export_track_id) REFERENCES dbo.ProductExportTrack(product_export_track_id),
    CONSTRAINT UQ_ProductRevision_IdTrack UNIQUE (product_revision_id, product_export_track_id),
    CONSTRAINT CK_ProductRevision_Type CHECK (revision_type IN ('NewEdition', 'Update')),
    CONSTRAINT CK_ProductRevision_Version CHECK (edition_number >= 0 AND update_number >= 0)
);

CREATE INDEX IX_ProductRevision_TrackVersionCreatedAt ON dbo.ProductRevision(product_export_track_id, edition_number, update_number, created_at_utc DESC);

CREATE UNIQUE INDEX UX_ProductRevision_ExternalOperation
    ON dbo.ProductRevision(product_export_track_id, external_operation_id)
    WHERE external_operation_id IS NOT NULL;

-- dbo.ProductArtifact
CREATE TABLE dbo.ProductArtifact (
    product_artifact_id uniqueidentifier NOT NULL CONSTRAINT PK_ProductArtifact PRIMARY KEY,
    product_export_track_id uniqueidentifier NOT NULL,
    product_revision_id uniqueidentifier NULL,
    artifact_kind varchar(32) NOT NULL,
    file_name nvarchar(260) NOT NULL,
    media_type nvarchar(128) NOT NULL,
    content varbinary(max) NOT NULL,
    sha256 binary(32) NOT NULL,
    metadata_json nvarchar(max) NULL,
    created_at_utc datetime2(7) NOT NULL,
    CONSTRAINT FK_ProductArtifact_ProductExportTrack FOREIGN KEY (product_export_track_id) REFERENCES dbo.ProductExportTrack(product_export_track_id),
    CONSTRAINT FK_ProductArtifact_ProductRevision FOREIGN KEY (product_revision_id, product_export_track_id) REFERENCES dbo.ProductRevision(product_revision_id, product_export_track_id),
    CONSTRAINT CK_ProductArtifact_MetadataJson CHECK (metadata_json IS NULL OR ISJSON(metadata_json) = 1)
);

CREATE INDEX IX_ProductArtifact_TrackKindCreatedAt ON dbo.ProductArtifact(product_export_track_id, artifact_kind, created_at_utc DESC);

-- dbo.ProductExportTrackFreezeHold
CREATE TABLE dbo.ProductExportTrackFreezeHold (
    product_export_track_id uniqueidentifier NOT NULL CONSTRAINT PK_ProductExportTrackFreezeHold PRIMARY KEY,
    frozen_at_utc datetime2(7) NOT NULL,
    frozen_by nvarchar(256) NULL,
    CONSTRAINT FK_ProductExportTrackFreezeHold_ProductExportTrack
        FOREIGN KEY (product_export_track_id) REFERENCES dbo.ProductExportTrack(product_export_track_id)
);

-- dbo.EncPackage
CREATE TABLE dbo.EncPackage (
    package_id uniqueidentifier NOT NULL CONSTRAINT PK_EncPackage PRIMARY KEY,
    source_dataset_name nvarchar(64) NOT NULL,
    s57_dataset_name nvarchar(64) NOT NULL,
    scan_from_utc datetime2(7) NOT NULL,
    detected_at_utc datetime2(7) NOT NULL,
    dataset_yaml nvarchar(max) NOT NULL,
    summary_yaml nvarchar(max) NOT NULL,
    s57_discarded bit NOT NULL CONSTRAINT DF_EncPackage_S57Discarded DEFAULT (0),
    s101_discarded bit NOT NULL CONSTRAINT DF_EncPackage_S101Discarded DEFAULT (0),
    error_message nvarchar(1024) NULL,
    CONSTRAINT UQ_EncPackage_SourceDataset UNIQUE (source_dataset_name),
    built_at_utc datetime2(7) NULL CONSTRAINT DF_EncPackage_BuiltAtUtc DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT CK_EncPackage_ScanWindow CHECK (scan_from_utc <= detected_at_utc)
);

CREATE UNIQUE INDEX UX_EncPackage_S57Dataset ON dbo.EncPackage(s57_dataset_name);

-- dbo.EncPackageReplay
CREATE TABLE dbo.EncPackageReplay (
    source_dataset_name nvarchar(64) NOT NULL CONSTRAINT PK_EncPackageReplay PRIMARY KEY,
    scan_from_utc datetime2(7) NOT NULL,
    last_snapshot_attempt_utc datetime2(7) NULL,
    observed_through_utc datetime2(7) NULL,
    CONSTRAINT CK_EncPackageReplay_SnapshotAttempt CHECK (
        last_snapshot_attempt_utc IS NULL OR last_snapshot_attempt_utc >= scan_from_utc
    )
);

-- dbo.ProductIcEncDelivery
CREATE TABLE dbo.ProductIcEncDelivery (
    delivery_id uniqueidentifier NOT NULL CONSTRAINT PK_ProductIcEncDelivery PRIMARY KEY,
    product_export_track_id uniqueidentifier NOT NULL,
    product_revision_id uniqueidentifier NOT NULL,
    job_id nvarchar(100) NOT NULL,
    is_simulation bit NOT NULL CONSTRAINT DF_ProductIcEncDelivery_IsSimulation DEFAULT (0),
    status varchar(16) NOT NULL,
    reserved_at_utc datetime2 NOT NULL,
    completed_at_utc datetime2 NULL,
    error_message nvarchar(1000) NULL,
    acknowledged_at_utc datetime2(7) NULL,
    acknowledgement_source varchar(16) NULL,
    source_event_id nvarchar(256) NULL,
    notice_reference nvarchar(256) NULL,
    rejection_reason nvarchar(1000) NULL,
    CONSTRAINT FK_ProductIcEncDelivery_Track FOREIGN KEY (product_export_track_id) REFERENCES dbo.ProductExportTrack(product_export_track_id),
    CONSTRAINT FK_ProductIcEncDelivery_Revision FOREIGN KEY (product_revision_id, product_export_track_id) REFERENCES dbo.ProductRevision(product_revision_id, product_export_track_id),
    CONSTRAINT CK_ProductIcEncDelivery_Status CHECK (status IN ('Sending', 'Delivered', 'Uncertain', 'NotDelivered', 'Accepted', 'Rejected')),
    CONSTRAINT CK_ProductIcEncDelivery_AcknowledgementSource CHECK (acknowledgement_source IS NULL OR acknowledgement_source IN ('Email', 'Manual', 'Simulation'))
);

CREATE UNIQUE INDEX UX_ProductIcEncDelivery_ActiveRevision ON dbo.ProductIcEncDelivery(product_revision_id)
        WHERE status <> 'NotDelivered';
CREATE INDEX IX_ProductIcEncDelivery_Track ON dbo.ProductIcEncDelivery(product_export_track_id, reserved_at_utc DESC);
CREATE UNIQUE INDEX UX_ProductIcEncDelivery_SourceEvent
    ON dbo.ProductIcEncDelivery(acknowledgement_source, source_event_id, product_export_track_id)
    WHERE source_event_id IS NOT NULL;

-- dbo.EncPackageControl
CREATE TABLE dbo.EncPackageControl (
    source_dataset_name nvarchar(64) NOT NULL CONSTRAINT PK_EncPackageControl PRIMARY KEY,
    is_paused bit NOT NULL CONSTRAINT DF_EncPackageControl_IsPaused DEFAULT (0),
    paused_at_utc datetime2(7) NULL,
    updated_at_utc datetime2(7) NOT NULL,
    row_version rowversion NOT NULL,
    CONSTRAINT CK_EncPackageControl_PauseTimestamp CHECK (
        (is_paused = 1 AND paused_at_utc IS NOT NULL)
        OR (is_paused = 0 AND paused_at_utc IS NULL)
    )
);

-- dbo.ProductHistoryEvent
CREATE TABLE [dbo].[ProductHistoryEvent]
(
    [Id] uniqueidentifier NOT NULL,
    [OperationId] uniqueidentifier NOT NULL,
    [StateRecordId] uniqueidentifier NULL,
    [DatasetName] nvarchar(256) NOT NULL,
    [EventType] nvarchar(64) NOT NULL,
    [Outcome] nvarchar(32) NULL,
    [Code] nvarchar(128) NULL,
    [SafeMessage] nvarchar(1024) NULL,
    [CorrelationId] nvarchar(128) NULL,
    [JobId] nvarchar(128) NULL,
    [ExportTarget] nvarchar(32) NULL,
    [OperationMetadataJson] nvarchar(4000) NULL,
    [CreatedAtUtc] datetime2(7) NOT NULL,
    [UpdatedAtUtc] datetime2(7) NOT NULL,
    [ExecutionStartedAtUtc] datetime2(7) NULL,
    [FinalizedAtUtc] datetime2(7) NULL,
    [OccurredAtUtc] datetime2(7) NULL,
    CONSTRAINT [PK_ProductHistoryEvent] PRIMARY KEY CLUSTERED ([Id] ASC),
    CONSTRAINT [UQ_ProductHistoryEvent_OperationId] UNIQUE NONCLUSTERED ([OperationId] ASC)
);

CREATE NONCLUSTERED INDEX [IX_ProductHistoryEvent_DatasetName_OccurredAtUtc]
        ON [dbo].[ProductHistoryEvent] ([DatasetName] ASC, [OccurredAtUtc] DESC);
CREATE NONCLUSTERED INDEX [IX_ProductHistoryEvent_Pending]
        ON [dbo].[ProductHistoryEvent] ([UpdatedAtUtc] ASC, [OperationId] ASC)
        INCLUDE ([FinalizedAtUtc]) WHERE [FinalizedAtUtc] IS NULL;

CREATE TABLE dbo.ProductIcEncDeliveryFile (
    delivery_id uniqueidentifier NOT NULL,
    file_name varchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
    sha256 binary(32) NOT NULL,
    crc varchar(8) COLLATE Latin1_General_100_BIN2 NULL,
    CONSTRAINT PK_ProductIcEncDeliveryFile PRIMARY KEY (delivery_id, file_name),
    CONSTRAINT FK_ProductIcEncDeliveryFile_Delivery FOREIGN KEY (delivery_id) REFERENCES dbo.ProductIcEncDelivery(delivery_id)
);
CREATE INDEX IX_ProductIcEncDeliveryFile_Name ON dbo.ProductIcEncDeliveryFile(file_name);

CREATE TABLE dbo.IcEncMailboxSync (
    mailbox_key char(64) NOT NULL CONSTRAINT PK_IcEncMailboxSync PRIMARY KEY,
    initial_from_utc datetimeoffset(7) NOT NULL,
    cursor_url nvarchar(max) NULL,
    next_poll_at_utc datetime2(7) NOT NULL,
    updated_at_utc datetime2(7) NOT NULL
);

CREATE TABLE dbo.IcEncInboundEmail (
    inbound_id uniqueidentifier NOT NULL CONSTRAINT PK_IcEncInboundEmail PRIMARY KEY,
    mailbox_key char(64) NOT NULL,
    transport_id_hash binary(32) NOT NULL,
    received_at_utc datetimeoffset(7) NOT NULL,
    message_json nvarchar(max) NOT NULL,
    result_json nvarchar(max) NULL,
    review_json nvarchar(max) NULL,
    status varchar(16) NOT NULL CONSTRAINT DF_IcEncInboundEmail_Status DEFAULT 'Pending',
    delivery_id uniqueidentifier NULL,
    revision_id uniqueidentifier NULL,
    attempts int NOT NULL CONSTRAINT DF_IcEncInboundEmail_Attempts DEFAULT 0,
    next_attempt_at_utc datetime2(7) NOT NULL,
    last_error_code varchar(64) NULL,
    created_at_utc datetime2(7) NOT NULL,
    updated_at_utc datetime2(7) NOT NULL,
    CONSTRAINT UX_IcEncInboundEmail_Message UNIQUE (mailbox_key, transport_id_hash),
    CONSTRAINT CK_IcEncInboundEmail_MessageJson CHECK (ISJSON(message_json) = 1),
    CONSTRAINT CK_IcEncInboundEmail_ResultJson CHECK (result_json IS NULL OR ISJSON(result_json) = 1),
    CONSTRAINT CK_IcEncInboundEmail_ReviewJson CHECK (review_json IS NULL OR ISJSON(review_json) = 1),
    CONSTRAINT CK_IcEncInboundEmail_Status CHECK (status IN ('Pending', 'Review', 'Applied', 'Recorded', 'DryRun', 'Dismissed'))
);
CREATE INDEX IX_IcEncInboundEmail_Pending ON dbo.IcEncInboundEmail(status, next_attempt_at_utc);
CREATE INDEX IX_IcEncInboundEmail_Delivery ON dbo.IcEncInboundEmail(delivery_id, received_at_utc);

-- Scheduler owns execution via HTTP. These rows remain exclusively in the System database.
CREATE TABLE dbo.ScheduledJob (
    job_id uniqueidentifier NOT NULL CONSTRAINT PK_ScheduledJob PRIMARY KEY,
    operation_id uniqueidentifier NOT NULL CONSTRAINT UQ_ScheduledJob_Operation UNIQUE,
    job_type int NOT NULL,
    state int NOT NULL,
    created_at_utc datetimeoffset(7) NOT NULL,
    available_at_utc datetimeoffset(7) NOT NULL,
    finished_at_utc datetimeoffset(7) NULL,
    scan_after_utc datetimeoffset(7) NULL,
    scan_through_utc datetimeoffset(7) NOT NULL,
    attempt int NOT NULL,
    max_attempts int NOT NULL,
    lease_id uniqueidentifier NULL,
    lease_expires_at_utc datetimeoffset(7) NULL,
    cancellation_requested bit NOT NULL CONSTRAINT DF_ScheduledJob_Cancellation DEFAULT (0),
    last_failure int NULL,
    CONSTRAINT CK_ScheduledJob_Type CHECK (job_type IN (1, 2, 3, 4, 6, 7, 8, 9, 10, 11)),
    CONSTRAINT CK_ScheduledJob_State CHECK (state BETWEEN 0 AND 5),
    CONSTRAINT CK_ScheduledJob_Attempts CHECK (attempt BETWEEN 0 AND max_attempts AND max_attempts BETWEEN 1 AND 10),
    CONSTRAINT CK_ScheduledJob_Window CHECK (scan_after_utc IS NULL OR scan_after_utc < scan_through_utc),
    CONSTRAINT CK_ScheduledJob_Lease CHECK (
        (state = 1 AND lease_id IS NOT NULL AND lease_expires_at_utc IS NOT NULL) OR
        (state <> 1 AND lease_id IS NULL AND lease_expires_at_utc IS NULL)),
    CONSTRAINT CK_ScheduledJob_Terminal CHECK (
        (state IN (0, 1) AND finished_at_utc IS NULL) OR (state IN (2, 3, 4, 5) AND finished_at_utc IS NOT NULL))
);

CREATE UNIQUE INDEX UX_ScheduledJob_ActiveType ON dbo.ScheduledJob(job_type)
    WHERE finished_at_utc IS NULL AND job_type = 1;
CREATE INDEX IX_ScheduledJob_TypeCreated ON dbo.ScheduledJob(job_type, created_at_utc DESC);

CREATE TABLE dbo.ScheduledJobAttempt (
    lease_id uniqueidentifier NOT NULL CONSTRAINT PK_ScheduledJobAttempt PRIMARY KEY,
    job_id uniqueidentifier NOT NULL CONSTRAINT FK_ScheduledJobAttempt_Job REFERENCES dbo.ScheduledJob(job_id),
    instance_id uniqueidentifier NOT NULL,
    request_id uniqueidentifier NOT NULL,
    worker_sid varchar(184) COLLATE Latin1_General_100_BIN2 NOT NULL,
    claimed_at_utc datetimeoffset(7) NOT NULL,
    receipt_kind int NULL,
    receipt_state int NULL,
    receipt_failure int NULL,
    received_at_utc datetimeoffset(7) NULL,
    CONSTRAINT UQ_ScheduledJobAttempt_ClaimRequest UNIQUE (worker_sid, instance_id, request_id),
    CONSTRAINT CK_ScheduledJobAttempt_Receipt CHECK (
        (receipt_kind IS NULL AND receipt_state IS NULL AND received_at_utc IS NULL AND receipt_failure IS NULL) OR
        (receipt_kind IS NOT NULL AND receipt_kind BETWEEN 1 AND 3 AND receipt_state IS NOT NULL
            AND receipt_state BETWEEN 0 AND 5 AND received_at_utc IS NOT NULL AND
            ((receipt_kind = 1 AND receipt_failure IS NULL) OR (receipt_kind IN (2, 3) AND receipt_failure IS NOT NULL))))
);

ALTER TABLE dbo.ProductRevision ADD external_published_edition int NULL, external_published_update int NULL;
ALTER TABLE dbo.ProductRevision ADD CONSTRAINT CK_ProductRevision_ExternalPublishedVersion CHECK (
    (external_published_edition IS NULL AND external_published_update IS NULL) OR
    (external_operation_id IS NOT NULL AND external_published_edition IS NOT NULL AND external_published_update IS NOT NULL
       AND external_published_edition >= 0 AND external_published_update >= 0)
);

CREATE TABLE dbo.ScheduledEncMember (
    export_job_id uniqueidentifier NOT NULL CONSTRAINT PK_ScheduledEncMember PRIMARY KEY
        CONSTRAINT FK_ScheduledEncMember_Export REFERENCES dbo.ScheduledJob(job_id),
    package_id uniqueidentifier NOT NULL,
    track_id uniqueidentifier NOT NULL CONSTRAINT FK_ScheduledEncMember_Track REFERENCES dbo.ProductExportTrack(product_export_track_id),
    revision_id uniqueidentifier NOT NULL,
    CONSTRAINT FK_ScheduledEncMember_Revision FOREIGN KEY (revision_id, track_id) REFERENCES dbo.ProductRevision(product_revision_id, product_export_track_id),
    published_edition int NOT NULL,
    published_update int NOT NULL,
    edition int NOT NULL,
    update_number int NOT NULL,
    workflow_version binary(8) NOT NULL,
    CONSTRAINT UQ_ScheduledEncMember_Revision UNIQUE(revision_id),
    CONSTRAINT CK_ScheduledEncMember_Version CHECK(published_edition >= 0 AND published_update >= 0 AND edition > published_edition AND update_number = 0)
);
CREATE INDEX IX_ScheduledEncMember_PackageTrack ON dbo.ScheduledEncMember(package_id, track_id, edition DESC);

CREATE TABLE dbo.ScheduledEncValidation (
    validation_job_id uniqueidentifier NOT NULL CONSTRAINT PK_ScheduledEncValidation PRIMARY KEY
        CONSTRAINT FK_ScheduledEncValidation_Job REFERENCES dbo.ScheduledJob(job_id),
    export_job_id uniqueidentifier NOT NULL CONSTRAINT FK_ScheduledEncValidation_Export REFERENCES dbo.ScheduledEncMember(export_job_id),
    workflow_version binary(8) NOT NULL,
    exchange_set_id uniqueidentifier NOT NULL CONSTRAINT FK_ScheduledEncValidation_Artifact REFERENCES dbo.ProductArtifact(product_artifact_id)
);
CREATE INDEX IX_ScheduledEncValidation_Export ON dbo.ScheduledEncValidation(export_job_id);

CREATE INDEX IX_ScheduledJob_Claim ON dbo.ScheduledJob(job_type, available_at_utc, created_at_utc) WHERE finished_at_utc IS NULL;

CREATE TABLE dbo.ScheduledEncReceipt (
    lease_id uniqueidentifier NOT NULL CONSTRAINT PK_ScheduledEncReceipt PRIMARY KEY
        CONSTRAINT FK_ScheduledEncReceipt_Attempt REFERENCES dbo.ScheduledJobAttempt(lease_id),
    result_sha256 binary(32) NOT NULL
);

CREATE UNIQUE INDEX UX_ScheduledJob_ActiveMailbox ON dbo.ScheduledJob(job_type)
    WHERE finished_at_utc IS NULL AND job_type = 4;
CREATE UNIQUE INDEX UX_ScheduledJob_ActiveFinalization ON dbo.ScheduledJob(job_type)
    WHERE finished_at_utc IS NULL AND job_type = 6;

CREATE TABLE dbo.ScheduledMailboxAttempt (
    lease_id uniqueidentifier NOT NULL CONSTRAINT PK_ScheduledMailboxAttempt PRIMARY KEY
        CONSTRAINT FK_ScheduledMailboxAttempt_Attempt REFERENCES dbo.ScheduledJobAttempt(lease_id),
    mailbox_key char(64) NULL,
    configuration_stamp char(64) NOT NULL,
    read_graph bit NOT NULL
);

CREATE TABLE dbo.ScheduledMailboxPage (
    page_id uniqueidentifier NOT NULL CONSTRAINT PK_ScheduledMailboxPage PRIMARY KEY,
    lease_id uniqueidentifier NOT NULL CONSTRAINT FK_ScheduledMailboxPage_Attempt REFERENCES dbo.ScheduledMailboxAttempt(lease_id),
    expected_cursor nvarchar(max) NULL,
    next_cursor nvarchar(max) NULL,
    complete bit NOT NULL,
    reset bit NOT NULL,
    declaration_sha256 binary(32) NOT NULL,
    committed_at_utc datetimeoffset(7) NULL,
    CONSTRAINT CK_ScheduledMailboxPage_Cursors CHECK ((reset = 1 AND expected_cursor IS NOT NULL AND next_cursor IS NULL)
        OR (reset = 0 AND next_cursor IS NOT NULL))
);
CREATE UNIQUE INDEX UX_ScheduledMailboxPage_Open ON dbo.ScheduledMailboxPage(lease_id) WHERE committed_at_utc IS NULL;

CREATE TABLE dbo.ScheduledMailboxMessage (
    page_id uniqueidentifier NOT NULL CONSTRAINT FK_ScheduledMailboxMessage_Page REFERENCES dbo.ScheduledMailboxPage(page_id),
    transport_id_hash binary(32) NOT NULL,
    accounted bit NOT NULL CONSTRAINT DF_ScheduledMailboxMessage_Accounted DEFAULT (0),
    CONSTRAINT PK_ScheduledMailboxMessage PRIMARY KEY (page_id, transport_id_hash)
);

CREATE UNIQUE INDEX UX_ScheduledJob_ActiveEncScan ON dbo.ScheduledJob(job_type)
    WHERE job_type = 7 AND finished_at_utc IS NULL;

CREATE UNIQUE INDEX UX_ScheduledJob_ActivePublicationSchedule ON dbo.ScheduledJob(job_type)
    WHERE job_type = 11 AND finished_at_utc IS NULL;

CREATE TABLE dbo.ScheduledWorkflow (
    job_id uniqueidentifier NOT NULL CONSTRAINT PK_ScheduledWorkflow PRIMARY KEY
        CONSTRAINT FK_ScheduledWorkflow_Job REFERENCES dbo.ScheduledJob(job_id),
    job_type int NOT NULL,
    work_key nvarchar(240) NOT NULL,
    payload nvarchar(max) NOT NULL,
    request_id uniqueidentifier NULL,
    CONSTRAINT CK_ScheduledWorkflow_Payload CHECK (ISJSON(payload) = 1)
);
CREATE INDEX IX_ScheduledWorkflow_Work ON dbo.ScheduledWorkflow(job_type, work_key);
CREATE UNIQUE INDEX UX_ScheduledWorkflow_Request ON dbo.ScheduledWorkflow(job_type, work_key, request_id)
    WHERE request_id IS NOT NULL;

CREATE TABLE dbo.ScheduledWorkflowReceipt (
    lease_id uniqueidentifier NOT NULL CONSTRAINT PK_ScheduledWorkflowReceipt PRIMARY KEY
        CONSTRAINT FK_ScheduledWorkflowReceipt_Attempt REFERENCES dbo.ScheduledJobAttempt(lease_id),
    result_sha256 binary(32) NOT NULL
);

    IF EXISTS (
        SELECT 1 FROM @ApplicationTables expected
        WHERE OBJECT_ID(N'dbo.' + QUOTENAME(expected.TableName), N'U') IS NULL
    )
        THROW 51103, 'Application schema creation is incomplete; the transaction will be rolled back.', 1;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;

PRINT N'Created the ProductCatalogue application schema in ' + QUOTENAME(DB_NAME()) + N'.';
SELECT N'dbo.' + expected.TableName AS created_table,
       (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id = t.object_id) AS column_count,
       (SELECT COUNT(*) FROM sys.indexes i WHERE i.object_id = t.object_id AND i.index_id > 0) AS index_count
FROM @ApplicationTables expected
JOIN sys.tables t ON t.schema_id = SCHEMA_ID(N'dbo') AND t.name = expected.TableName
ORDER BY expected.TableName;
