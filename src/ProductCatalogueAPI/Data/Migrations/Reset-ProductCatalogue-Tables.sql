/*
    ProductCatalogue operational database reset
    Schema source: Create-All-Tables.sql. Keep the recreation DDL and
    historical table signatures in sync when changing the database schema.

    STOP the API, Scheduler and any producers; back up the selected database and
    resolve all live transfers and accepted registrations before resetting.

    Right-click the intended database in SSMS, select New Query and execute
    this entire script. It immediately resets the selected database; there is
    no preview or confirmation. Verify the selected server and database first.
    This is intentionally destructive: known
    ProductCatalogue rows, job history, artifacts, checkpoints and table grants
    are lost. There is no migration or reseeding. Review grants before restart.

    Only allowlisted dbo application tables with recognized column signatures
    can be removed. S100, sde, Hangfire (separate schema), spatial tables and
    unrelated dbo objects are not reset. Unknown matching names or cross-boundary
    foreign keys or known external SQL dependencies abort the entire operation. Never use on registered GIS datasets.
*/
SET NOCOUNT ON;
IF @@TRANCOUNT <> 0 OR (@@OPTIONS & 2) <> 0
    THROW 51400, 'Use a new query window with implicit transactions OFF and no open transaction.', 1;
IF DB_ID() <= 4 OR DB_NAME() IS NULL
    THROW 51401, 'Select the intended application database in SSMS.', 1;
IF ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DEFINITION'), 0) <> 1
    THROW 51403, 'Database VIEW DEFINITION is required to verify the reset boundary.', 1;

SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;

DECLARE @Known TABLE (
    table_name sysname NOT NULL,
    column1 sysname NOT NULL,
    column2 sysname NOT NULL,
    column3 sysname NULL,
    column4 sysname NULL
);
-- Multiple signatures for one name account for different historical schemas.
INSERT @Known VALUES
    (N'JobTable', N'id', N'name', N'date_from', N'product_specification'),
    (N'JobTable_Legacy', N'id', N'name', N'date_from', N'product_specification'),
    (N'JobRunState', N'job_name', N'last_successful_run_utc', NULL, NULL),
    (N'JobRunState', N'job_name', N'through_utc', NULL, NULL),
    (N'Product', N'product_id', N'dataset_name', N'created_at_utc', NULL),
    (N'Product', N'product_id', N'dataset_name', N'package_id', N'product_specification'),
    (N'ProductExportTrack', N'product_export_track_id', N'product_id', N'product_specification', N'export_engine'),
    (N'ProductStateHistory', N'product_state_history_id', N'product_export_track_id', N'state', N'occurred_at_utc'),
    (N'ProductRevision', N'product_revision_id', N'product_export_track_id', N'revision_type', N'edition_number'),
    (N'ProductArtifact', N'product_artifact_id', N'product_export_track_id', N'artifact_kind', N'sha256'),
    (N'ProductChangeSummary', N'product_change_summary_id', N'product_export_track_id', N'work_date', N'summary_yaml'),
    (N'ProductChange', N'product_change_id', N'product_change_summary_id', N'feature_id', N'attribute_path'),
    (N'ProductExportTrackFreezeHold', N'product_export_track_id', N'frozen_at_utc', N'frozen_by', NULL),
    (N'EncPackage', N'package_id', N'source_dataset_name', N's57_dataset_name', N'scan_from_utc'),
    (N'EncPackageReplay', N'source_dataset_name', N'scan_from_utc', N'last_snapshot_attempt_utc', NULL),
    (N'ProductIcEncDelivery', N'delivery_id', N'product_export_track_id', N'product_revision_id', N'job_id'),
    (N'EncPackageControl', N'source_dataset_name', N'is_paused', N'paused_at_utc', N'updated_at_utc'),
    (N'ProductHistoryEvent', N'Id', N'OperationId', N'StateRecordId', N'DatasetName'),
    (N'ProductIcEncDeliveryFile', N'delivery_id', N'file_name', N'sha256', N'crc'),
    (N'IcEncMailboxSync', N'mailbox_key', N'initial_from_utc', N'cursor_url', N'next_poll_at_utc'),
    (N'IcEncInboundEmail', N'inbound_id', N'mailbox_key', N'transport_id_hash', N'received_at_utc'),
    (N'ScheduledJob', N'job_id', N'operation_id', N'job_type', N'scan_after_utc'),
    (N'ScheduledJobAttempt', N'lease_id', N'job_id', N'instance_id', N'claimed_at_utc'),
    (N'ScheduledEncMember', N'export_job_id', N'package_id', N'track_id', N'revision_id'),
    (N'ScheduledEncValidation', N'validation_job_id', N'export_job_id', N'workflow_version', N'exchange_set_id'),
    (N'ScheduledEncReceipt', N'lease_id', N'result_sha256', NULL, NULL),
    (N'ScheduledMailboxAttempt', N'lease_id', N'mailbox_key', N'configuration_stamp', N'read_graph'),
    (N'ScheduledMailboxPage', N'page_id', N'lease_id', N'expected_cursor', N'next_cursor'),
    (N'ScheduledMailboxMessage', N'page_id', N'transport_id_hash', N'accounted', NULL),
    (N'ScheduledWorkflow', N'job_id', N'job_type', N'work_key', N'payload'),
    (N'ScheduledWorkflowReceipt', N'lease_id', N'result_sha256', NULL, NULL),
    (N'ProductDelivery', N'delivery_id', N'product_revision_id', N'exchange_set_id', N'product_export_track_id'),
    (N'Job', N'job_id', N'operation_id', N'job_type', N'payload'),
    (N'JobReceipt', N'lease_id', N'job_id', N'instance_id', N'request_id'),
    (N'Package', N'package_id', N'package_name', N'held', N'catalogue_conflict'),
    (N'EncSnapshot', N'snapshot_id', N'package_id', N'dataset_yaml', N'summary_yaml'),
    (N'Candidate', N'candidate_id', N'product_id', N'package_id', N'edition'),
    (N'CandidateArtifact', N'artifact_id', N'candidate_id', N'kind', N'sha256'),
    (N'CandidateDelivery', N'delivery_id', N'candidate_id', N'job_id', N'decision'),
    (N'PackageHistory', N'event_id', N'package_id', N'product_id', N'operation'),
    (N'PendingObservation', N'package_id', N'through_utc', N'changes', NULL);

DECLARE @Current TABLE (table_name sysname PRIMARY KEY);
INSERT @Current VALUES
    (N'Package'),
    (N'Product'),
    (N'EncSnapshot'),
    (N'Candidate'),
    (N'CandidateArtifact'),
    (N'Job'),
    (N'JobReceipt'),
    (N'CandidateDelivery'),
    (N'PackageHistory'),
    (N'JobRunState'),
    (N'PendingObservation');

DECLARE @Targets TABLE (
    object_id int PRIMARY KEY,
    table_name sysname NOT NULL,
    qualified_name nvarchar(517) NOT NULL,
    recognized bit NOT NULL
);

BEGIN TRY
    BEGIN TRANSACTION;
    DECLARE @LockResult int;
    EXEC @LockResult = sys.sp_getapplock @Resource = N'ProductCatalogue.Workflow',
         @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000;
    IF @LockResult < 0
        THROW 51404, 'Could not acquire the ProductCatalogue workflow lock.', 1;

    INSERT @Targets (object_id, table_name, qualified_name, recognized)
    SELECT t.object_id, t.name, QUOTENAME(N'dbo') + N'.' + QUOTENAME(t.name),
        CASE WHEN t.is_ms_shipped = 0 AND t.temporal_type = 0
                  AND t.is_replicated = 0 AND t.is_merge_published = 0
                  AND t.is_tracked_by_cdc = 0 AND t.is_memory_optimized = 0
                  AND NOT EXISTS (
                      SELECT 1 FROM sys.columns AS c
                      WHERE c.object_id = t.object_id
                        AND (UPPER(c.name) IN (N'OBJECTID', N'GLOBALID', N'SHAPE')
                             OR TYPE_NAME(c.user_type_id) IN (N'geometry', N'geography'))
                  )
                  AND EXISTS (
                      SELECT 1 FROM @Known AS k
                      WHERE k.table_name = t.name
                        AND EXISTS (SELECT 1 FROM sys.columns AS c WHERE c.object_id = t.object_id AND c.name = k.column1)
                        AND EXISTS (SELECT 1 FROM sys.columns AS c WHERE c.object_id = t.object_id AND c.name = k.column2)
                        AND (k.column3 IS NULL OR EXISTS (SELECT 1 FROM sys.columns AS c WHERE c.object_id = t.object_id AND c.name = k.column3))
                        AND (k.column4 IS NULL OR EXISTS (SELECT 1 FROM sys.columns AS c WHERE c.object_id = t.object_id AND c.name = k.column4))
                  )
             THEN 1 ELSE 0 END
    FROM sys.tables AS t
    WHERE t.schema_id = SCHEMA_ID(N'dbo')
      AND EXISTS (SELECT 1 FROM @Known AS k WHERE k.table_name = t.name);

    SELECT SERVERPROPERTY('ServerName') AS server_name, DB_NAME() AS selected_database,
           'RESET REQUESTED' AS requested_mode;
    SELECT t.qualified_name AS drop_table, t.recognized, p.approx_rows
    FROM @Targets AS t
    OUTER APPLY (SELECT SUM(part.rows) AS approx_rows FROM sys.partitions AS part
                 WHERE part.object_id = t.object_id AND part.index_id IN (0,1)) AS p
    ORDER BY t.table_name;
    SELECT N'dbo.' + table_name AS create_table FROM @Current ORDER BY table_name;

    IF EXISTS (SELECT 1 FROM @Targets WHERE recognized = 0)
        THROW 51405, 'A known name has an unrecognized or protected table structure. No reset performed.', 1;

    IF EXISTS (
        SELECT 1 FROM sys.objects AS o
        WHERE o.schema_id = SCHEMA_ID(N'dbo') AND o.type <> 'U'
          AND EXISTS (SELECT 1 FROM @Known AS k WHERE k.table_name = o.name)
    )
        THROW 51406, 'A non-table object uses a known table name. No reset performed.', 1;

    IF EXISTS (
        SELECT 1 FROM sys.foreign_keys AS fk
        LEFT JOIN @Targets AS src ON src.object_id = fk.parent_object_id
        LEFT JOIN @Targets AS dst ON dst.object_id = fk.referenced_object_id
        WHERE (src.object_id IS NULL AND dst.object_id IS NOT NULL)
           OR (src.object_id IS NOT NULL AND dst.object_id IS NULL)
    )
        THROW 51407, 'A foreign key crosses the ProductCatalogue reset boundary. No reset performed.', 1;

    -- An unrelated view, function, procedure or trigger explicitly referencing
    -- an affected table could otherwise be left invalid after a reset.
    IF EXISTS (
        SELECT 1 FROM sys.sql_expression_dependencies AS d
        JOIN @Targets AS dst ON dst.object_id = d.referenced_id
        JOIN sys.objects AS o ON o.object_id = d.referencing_id
        LEFT JOIN @Targets AS src ON src.object_id = o.object_id
        LEFT JOIN @Targets AS owner_table ON owner_table.object_id = o.parent_object_id
        WHERE d.referencing_class = 1 AND o.is_ms_shipped = 0
          AND src.object_id IS NULL AND owner_table.object_id IS NULL
    )
        THROW 51410, 'An external database object references a reset table. No reset performed.', 1;

    -- Drop only internal foreign keys; this also resolves cyclic dependencies
    -- such as Product.current_candidate_id and Candidate.product_id.
    DECLARE @Sql nvarchar(max);
    DECLARE @QualifiedName nvarchar(517);
    DECLARE @ForeignKey sysname;
    WHILE 1 = 1
    BEGIN
        SET @ForeignKey = NULL;
        SELECT TOP (1) @QualifiedName = src.qualified_name, @ForeignKey = fk.name
        FROM sys.foreign_keys AS fk
        JOIN @Targets AS src ON src.object_id = fk.parent_object_id
        JOIN @Targets AS dst ON dst.object_id = fk.referenced_object_id
        ORDER BY fk.object_id;

        IF @ForeignKey IS NULL BREAK;
        SET @Sql = N'ALTER TABLE ' + @QualifiedName + N' DROP CONSTRAINT ' + QUOTENAME(@ForeignKey) + N';';
        EXEC sys.sp_executesql @Sql;
    END;

    -- Recheck object identity before removing each reviewed table.
    DECLARE @ObjectId int;
    WHILE EXISTS (SELECT 1 FROM @Targets)
    BEGIN
        SELECT TOP (1) @ObjectId = object_id, @QualifiedName = qualified_name
        FROM @Targets ORDER BY table_name;
        IF ISNULL(OBJECT_ID(@QualifiedName, N'U'), -1) <> @ObjectId
            THROW 51408, 'Table identity changed during reset. Rolling back.', 1;
        SET @Sql = N'DROP TABLE ' + @QualifiedName + N';';
        EXEC sys.sp_executesql @Sql;
        DELETE FROM @Targets WHERE object_id = @ObjectId;
    END;

    -- Compile the authoritative DDL in a separate batch after the drops.
    -- The outer transaction still owns every drop and create.
    SET @Sql = N'
    ------------------------------------------------------------
    -- Package
    ------------------------------------------------------------

    CREATE TABLE [dbo].[Package]
    (
        [package_id] UNIQUEIDENTIFIER NOT NULL,
        [package_name] NVARCHAR(64) COLLATE Latin1_General_100_CI_AS NOT NULL,
        [held] BIT NOT NULL DEFAULT (0),
        [catalogue_conflict] BIT NOT NULL DEFAULT (0),
        [source_through_utc] DATETIMEOFFSET(7) NULL,
        [scan_through_utc] DATETIMEOFFSET(7) NULL,
        [live_replay_from_utc] DATETIMEOFFSET(7) NULL,
        [replay_from_utc] DATETIMEOFFSET(7) NULL,
        [export_failed] BIT NOT NULL DEFAULT (0),

        CONSTRAINT [PK_Package]
            PRIMARY KEY ([package_id]),

        CONSTRAINT [UQ_Package_Name]
            UNIQUE ([package_name])
    );

    ------------------------------------------------------------
    -- Product
    ------------------------------------------------------------

    CREATE TABLE [dbo].[Product]
    (
        [product_id] UNIQUEIDENTIFIER NOT NULL,
        [package_id] UNIQUEIDENTIFIER NOT NULL,
        [dataset_name] NVARCHAR(64) COLLATE Latin1_General_100_CI_AS NOT NULL,
        [product_specification] VARCHAR(5) NOT NULL,
        [published_edition] INT NOT NULL,
        [published_update] INT NOT NULL,
        [current_candidate_id] UNIQUEIDENTIFIER NULL,

        CONSTRAINT [PK_Product]
            PRIMARY KEY ([product_id]),

        CONSTRAINT [UQ_Product_DatasetName]
            UNIQUE ([dataset_name]),

        CONSTRAINT [FK_Product_Package]
            FOREIGN KEY ([package_id])
            REFERENCES [dbo].[Package] ([package_id]),

        CONSTRAINT [CK_Product_Specification]
            CHECK ([product_specification] IN (''S-101'', ''S-57'', ''S-102'')),

        CONSTRAINT [CK_Product_PublishedEdition]
            CHECK ([published_edition] >= 0),

        CONSTRAINT [CK_Product_PublishedUpdate]
            CHECK
            (
                [published_update] >= 0
                AND
                (
                    [product_specification] <> ''S-102''
                    OR [published_update] = 0
                )
            )
    );

    CREATE INDEX [IX_Product_Package]
        ON [dbo].[Product] ([package_id], [product_specification]);

    ------------------------------------------------------------
    -- ENC Snapshot
    ------------------------------------------------------------

    CREATE TABLE [dbo].[EncSnapshot]
    (
        [snapshot_id] UNIQUEIDENTIFIER NOT NULL,
        [package_id] UNIQUEIDENTIFIER NOT NULL,
        [source_through_utc] DATETIMEOFFSET(7) NOT NULL,
        [admission_order] BIGINT IDENTITY(1,1) NOT NULL,
        [dataset_yaml] NVARCHAR(MAX) NOT NULL,
        [summary_yaml] NVARCHAR(MAX) NOT NULL,
        [s101_product_id] UNIQUEIDENTIFIER NOT NULL,
        [s57_product_id] UNIQUEIDENTIFIER NOT NULL,

        CONSTRAINT [PK_EncSnapshot]
            PRIMARY KEY ([snapshot_id]),

        CONSTRAINT [UQ_EncSnapshot_Package]
            UNIQUE ([snapshot_id], [package_id]),

        CONSTRAINT [FK_EncSnapshot_Package]
            FOREIGN KEY ([package_id])
            REFERENCES [dbo].[Package] ([package_id]),

        CONSTRAINT [FK_EncSnapshot_S101Product]
            FOREIGN KEY ([s101_product_id])
            REFERENCES [dbo].[Product] ([product_id]),

        CONSTRAINT [FK_EncSnapshot_S57Product]
            FOREIGN KEY ([s57_product_id])
            REFERENCES [dbo].[Product] ([product_id])
    );

    CREATE INDEX [IX_EncSnapshot_PackageAdmission]
        ON [dbo].[EncSnapshot] ([package_id], [admission_order] DESC);

    ------------------------------------------------------------
    -- Candidate
    ------------------------------------------------------------

    CREATE TABLE [dbo].[Candidate]
    (
        [candidate_id] UNIQUEIDENTIFIER NOT NULL,
        [product_id] UNIQUEIDENTIFIER NOT NULL,
        [package_id] UNIQUEIDENTIFIER NOT NULL,
        [snapshot_id] UNIQUEIDENTIFIER NULL,
        [base_edition] INT NOT NULL,
        [base_update] INT NOT NULL,
        [edition] INT NOT NULL,
        [update_number] INT NOT NULL,
        [source_through_utc] DATETIMEOFFSET(7) NOT NULL,
        [status] INT NOT NULL,
        [validation_passed] BIT NULL,
        [registration_evidence] NVARCHAR(MAX) NULL,
        [outcome] INT NULL,

        CONSTRAINT [PK_Candidate]
            PRIMARY KEY ([candidate_id]),

        CONSTRAINT [UQ_Candidate_ProductPackage]
            UNIQUE ([product_id], [package_id], [candidate_id]),

        CONSTRAINT [FK_Candidate_Product]
            FOREIGN KEY ([product_id])
            REFERENCES [dbo].[Product] ([product_id]),

        CONSTRAINT [FK_Candidate_Package]
            FOREIGN KEY ([package_id])
            REFERENCES [dbo].[Package] ([package_id]),

        CONSTRAINT [FK_Candidate_EncSnapshot]
            FOREIGN KEY ([snapshot_id], [package_id])
            REFERENCES [dbo].[EncSnapshot] ([snapshot_id], [package_id]),

        CONSTRAINT [CK_Candidate_Edition]
            CHECK ([edition] > [base_edition]),

        CONSTRAINT [CK_Candidate_UpdateNumber]
            CHECK ([update_number] >= 0),

        CONSTRAINT [CK_Candidate_Status]
            CHECK ([status] BETWEEN 2 AND 10),

        CONSTRAINT [CK_Candidate_RegistrationEvidence]
            CHECK (ISJSON([registration_evidence]) = 1),

        CONSTRAINT [CK_Candidate_Outcome]
            CHECK ([outcome] BETWEEN 0 AND 5)
    );

    CREATE INDEX [IX_Candidate_History]
        ON [dbo].[Candidate] ([product_id], [source_through_utc])
        INCLUDE ([outcome], [edition]);

    CREATE UNIQUE INDEX [UX_Candidate_Current]
        ON [dbo].[Candidate] ([product_id])
        WHERE [outcome] IS NULL;

    ALTER TABLE [dbo].[Product]
        ADD CONSTRAINT [FK_Product_CurrentCandidate]
        FOREIGN KEY ([product_id], [package_id], [current_candidate_id])
        REFERENCES [dbo].[Candidate] ([product_id], [package_id], [candidate_id]);

    ------------------------------------------------------------
    -- Candidate Artifact
    ------------------------------------------------------------

    CREATE TABLE [dbo].[CandidateArtifact]
    (
        [artifact_id] UNIQUEIDENTIFIER NOT NULL,
        [candidate_id] UNIQUEIDENTIFIER NOT NULL,
        [kind] VARCHAR(32) NOT NULL,
        [file_name] NVARCHAR(200) NOT NULL,
        [content] VARBINARY(MAX) NOT NULL,
        [sha256] CHAR(64) NOT NULL,
        [created_at_utc] DATETIMEOFFSET(7) NOT NULL DEFAULT (SYSUTCDATETIME()),

        CONSTRAINT [PK_CandidateArtifact]
            PRIMARY KEY ([artifact_id]),

        CONSTRAINT [FK_CandidateArtifact_Candidate]
            FOREIGN KEY ([candidate_id])
            REFERENCES [dbo].[Candidate] ([candidate_id]),

        CONSTRAINT [CK_CandidateArtifact_Content]
            CHECK (DATALENGTH([content]) > 0)
    );

    CREATE INDEX [IX_CandidateArtifact_Lookup]
        ON [dbo].[CandidateArtifact] ([candidate_id], [kind]);

    CREATE UNIQUE INDEX [UX_CandidateArtifact_Exchange]
        ON [dbo].[CandidateArtifact] ([candidate_id])
        WHERE [kind] = ''ExchangeSet'';

    ------------------------------------------------------------
    -- Job
    ------------------------------------------------------------

    CREATE TABLE [dbo].[Job]
    (
        [job_id] UNIQUEIDENTIFIER NOT NULL,
        [operation_id] UNIQUEIDENTIFIER NOT NULL,
        [package_id] UNIQUEIDENTIFIER NULL,
        [candidate_id] UNIQUEIDENTIFIER NULL,
        [job_type] INT NOT NULL,
        [payload] NVARCHAR(MAX) NOT NULL,
        [state] INT NOT NULL DEFAULT (0),
        [created_at_utc] DATETIMEOFFSET(7) NOT NULL DEFAULT (SYSUTCDATETIME()),
        [available_at_utc] DATETIMEOFFSET(7) NOT NULL DEFAULT (SYSUTCDATETIME()),
        [finished_at_utc] DATETIMEOFFSET(7) NULL,
        [attempt] INT NOT NULL DEFAULT (0),
        [max_attempts] INT NOT NULL,
        [cancellation_requested] BIT NOT NULL DEFAULT (0),
        [last_failure] INT NULL,
        [prepared] BIT NOT NULL DEFAULT (0),

        CONSTRAINT [PK_Job]
            PRIMARY KEY ([job_id]),

        CONSTRAINT [UQ_Job_Operation]
            UNIQUE ([operation_id]),

        CONSTRAINT [FK_Job_Package]
            FOREIGN KEY ([package_id])
            REFERENCES [dbo].[Package] ([package_id]),

        CONSTRAINT [FK_Job_Candidate]
            FOREIGN KEY ([candidate_id])
            REFERENCES [dbo].[Candidate] ([candidate_id]),

        CONSTRAINT [CK_Job_Type]
            CHECK ([job_type] IN (1, 2, 3, 6, 7, 10, 11, 12)),

        CONSTRAINT [CK_Job_Payload]
            CHECK (ISJSON([payload]) = 1),

        CONSTRAINT [CK_Job_State]
            CHECK ([state] BETWEEN 0 AND 4),

        CONSTRAINT [CK_Job_MaxAttempts]
            CHECK ([max_attempts] > 0),

        CONSTRAINT [CK_Job_Finished]
            CHECK
            (
                ([state] IN (0, 1) AND [finished_at_utc] IS NULL)
                OR
                ([state] IN (2, 3, 4) AND [finished_at_utc] IS NOT NULL)
            ),

        CONSTRAINT [CK_Job_Target]
            CHECK
            (
                (
                    [job_type] IN (1, 7)
                    AND [package_id] IS NULL
                    AND [candidate_id] IS NULL
                )
                OR
                (
                    [job_type] NOT IN (1, 7)
                    AND [package_id] IS NOT NULL
                )
            )
    );

    CREATE UNIQUE INDEX [UX_Job_Active]
        ON [dbo].[Job] ([job_type], [package_id], [candidate_id])
        WHERE [finished_at_utc] IS NULL;

    CREATE INDEX [IX_Job_Claim]
        ON [dbo].[Job] ([job_type], [state], [available_at_utc]);

    ------------------------------------------------------------
    -- Job Receipt
    ------------------------------------------------------------

    CREATE TABLE [dbo].[JobReceipt]
    (
        [lease_id] UNIQUEIDENTIFIER NOT NULL,
        [job_id] UNIQUEIDENTIFIER NOT NULL,
        [attempt] INT NOT NULL,
        [instance_id] UNIQUEIDENTIFIER NOT NULL,
        [request_id] UNIQUEIDENTIFIER NOT NULL,
        [worker_sid] NVARCHAR(184) NOT NULL,
        [expires_at_utc] DATETIMEOFFSET(7) NOT NULL,
        [received_at_utc] DATETIMEOFFSET(7) NULL,
        [result_hash] CHAR(64) NULL,
        [state] INT NULL,
        [failure] INT NULL,

        CONSTRAINT [PK_JobReceipt]
            PRIMARY KEY ([lease_id]),

        CONSTRAINT [UQ_JobReceipt_Request]
            UNIQUE ([request_id]),

        CONSTRAINT [UQ_JobReceipt_Attempt]
            UNIQUE ([job_id], [attempt]),

        CONSTRAINT [FK_JobReceipt_Job]
            FOREIGN KEY ([job_id])
            REFERENCES [dbo].[Job] ([job_id])
    );

    CREATE INDEX [IX_JobReceipt_Expiry]
        ON [dbo].[JobReceipt] ([expires_at_utc])
        WHERE [received_at_utc] IS NULL;

    ------------------------------------------------------------
    -- Candidate Delivery
    ------------------------------------------------------------

    CREATE TABLE [dbo].[CandidateDelivery]
    (
        [delivery_id] UNIQUEIDENTIFIER NOT NULL,
        [candidate_id] UNIQUEIDENTIFIER NOT NULL,
        [job_id] UNIQUEIDENTIFIER NOT NULL,
        [mode] INT NOT NULL,
        [state] INT NOT NULL DEFAULT (0),
        [decision] INT NULL,
        [reserved_at_utc] DATETIMEOFFSET(7) NOT NULL DEFAULT (SYSUTCDATETIME()),
        [completed_at_utc] DATETIMEOFFSET(7) NULL,
        [acknowledged_at_utc] DATETIMEOFFSET(7) NULL,
        [evidence_reference] NVARCHAR(128) NULL,
        [notice_reference] NVARCHAR(128) NULL,
        [reason] NVARCHAR(500) NULL,

        CONSTRAINT [PK_CandidateDelivery]
            PRIMARY KEY ([delivery_id]),

        CONSTRAINT [UQ_CandidateDelivery_JobCandidate]
            UNIQUE ([job_id], [candidate_id]),

        CONSTRAINT [FK_CandidateDelivery_Candidate]
            FOREIGN KEY ([candidate_id])
            REFERENCES [dbo].[Candidate] ([candidate_id]),

        CONSTRAINT [FK_CandidateDelivery_Job]
            FOREIGN KEY ([job_id])
            REFERENCES [dbo].[Job] ([job_id]),

        CONSTRAINT [CK_CandidateDelivery_Mode]
            CHECK ([mode] IN (1, 2)),

        CONSTRAINT [CK_CandidateDelivery_State]
            CHECK ([state] BETWEEN 0 AND 3),

        CONSTRAINT [CK_CandidateDelivery_Decision]
            CHECK ([decision] IN (0, 1)),

        CONSTRAINT [CK_CandidateDelivery_Acknowledgement]
            CHECK
            (
                [decision] IS NULL
                OR
                (
                    [state] = 3
                    AND [acknowledged_at_utc] IS NOT NULL
                    AND [notice_reference] IS NOT NULL
                )
            )
    );

    CREATE UNIQUE INDEX [UX_CandidateDelivery_Protected]
        ON [dbo].[CandidateDelivery] ([candidate_id])
        WHERE [state] <> 2;

    CREATE UNIQUE INDEX [UX_CandidateDelivery_Notice]
        ON [dbo].[CandidateDelivery] ([notice_reference])
        WHERE [notice_reference] IS NOT NULL;

    ------------------------------------------------------------
    -- Package History
    ------------------------------------------------------------

    CREATE TABLE [dbo].[PackageHistory]
    (
        [event_id] BIGINT IDENTITY(1,1) NOT NULL,
        [package_id] UNIQUEIDENTIFIER NOT NULL,
        [product_id] UNIQUEIDENTIFIER NOT NULL,
        [candidate_id] UNIQUEIDENTIFIER NULL,
        [operation] VARCHAR(64) NOT NULL,
        [status] INT NOT NULL,
        [at_utc] DATETIMEOFFSET(7) NOT NULL DEFAULT (SYSUTCDATETIME()),
        [actor] NVARCHAR(184) NOT NULL,

        CONSTRAINT [PK_PackageHistory]
            PRIMARY KEY ([event_id]),

        CONSTRAINT [FK_PackageHistory_Package]
            FOREIGN KEY ([package_id])
            REFERENCES [dbo].[Package] ([package_id]),

        CONSTRAINT [FK_PackageHistory_Product]
            FOREIGN KEY ([product_id])
            REFERENCES [dbo].[Product] ([product_id]),

        CONSTRAINT [FK_PackageHistory_Candidate]
            FOREIGN KEY ([product_id], [package_id], [candidate_id])
            REFERENCES [dbo].[Candidate] ([product_id], [package_id], [candidate_id]),

        CONSTRAINT [CK_PackageHistory_Status]
            CHECK ([status] BETWEEN 0 AND 10)
    );

    CREATE INDEX [IX_PackageHistory_Product]
        ON [dbo].[PackageHistory] ([product_id], [event_id]);

    ------------------------------------------------------------
    -- Job Run State
    ------------------------------------------------------------

    CREATE TABLE [dbo].[JobRunState]
    (
        [job_name] VARCHAR(64) NOT NULL,
        [through_utc] DATETIMEOFFSET(7) NOT NULL,

        CONSTRAINT [PK_JobRunState]
            PRIMARY KEY ([job_name])
    );

    ------------------------------------------------------------
    -- Pending Observation
    ------------------------------------------------------------

    CREATE TABLE [dbo].[PendingObservation]
    (
        [package_id] UNIQUEIDENTIFIER NOT NULL,
        [through_utc] DATETIMEOFFSET(7) NOT NULL,
        [changes] NVARCHAR(MAX) NULL,

        CONSTRAINT [PK_PendingObservation]
            PRIMARY KEY ([package_id], [through_utc]),

        CONSTRAINT [FK_PendingObservation_Package]
            FOREIGN KEY ([package_id])
            REFERENCES [dbo].[Package] ([package_id]),

        CONSTRAINT [CK_PendingObservation_Changes]
            CHECK (ISJSON([changes]) = 1)
    );
';
    EXEC sys.sp_executesql @Sql;

    IF EXISTS (
        SELECT 1 FROM @Current AS c
        WHERE OBJECT_ID(N'dbo.' + QUOTENAME(c.table_name), N'U') IS NULL
    )
        THROW 51409, 'One or more current tables were not recreated. Rolling back.', 1;

    COMMIT TRANSACTION;
    PRINT 'ProductCatalogue reset complete. Current operational tables recreated.';
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
