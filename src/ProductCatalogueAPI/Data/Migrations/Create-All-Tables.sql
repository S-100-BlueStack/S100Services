SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;

BEGIN TRY
    BEGIN TRANSACTION;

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
            CHECK ([product_specification] IN ('S-101', 'S-57', 'S-102')),

        CONSTRAINT [CK_Product_PublishedEdition]
            CHECK ([published_edition] >= 0),

        CONSTRAINT [CK_Product_PublishedUpdate]
            CHECK
            (
                [published_update] >= 0
                AND
                (
                    [product_specification] <> 'S-102'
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
        WHERE [kind] = 'ExchangeSet';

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

    COMMIT TRANSACTION;

    PRINT 'ProductCatalogue tables created successfully.';

END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;

    THROW;
END CATCH;