-- Expand the durable queue for already verified paired ENC snapshots. Run after migration 015.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET QUOTED_IDENTIFIER ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;

IF DB_ID() <= 4 OR @@TRANCOUNT <> 0 OR OBJECT_ID(N'dbo.ScheduledJobEmptyScan', N'U') IS NULL OR
    COL_LENGTH(N'dbo.ProductExportTrack', N'row_version') IS NULL
    THROW 51600, 'Select the System database with migration 015 and run outside a transaction.', 1;
IF OBJECT_ID(N'dbo.ScheduledEncMember') IS NOT NULL OR OBJECT_ID(N'dbo.ScheduledEncReceipt') IS NOT NULL
    THROW 51601, 'ENC scheduling objects already exist. Verify the installed schema.', 1;

BEGIN TRY
    BEGIN TRANSACTION;
ALTER TABLE dbo.ScheduledJob DROP CONSTRAINT CK_ScheduledJob_Type;
ALTER TABLE dbo.ScheduledJob ADD CONSTRAINT CK_ScheduledJob_Type CHECK (job_type IN (1, 2, 3));
DROP INDEX UX_ScheduledJob_ActiveType ON dbo.ScheduledJob;
CREATE UNIQUE INDEX UX_ScheduledJob_ActiveType ON dbo.ScheduledJob(job_type)
    WHERE finished_at_utc IS NULL AND job_type = 1;

CREATE TABLE dbo.ScheduledEncMember (
    export_job_id uniqueidentifier NOT NULL CONSTRAINT PK_ScheduledEncMember PRIMARY KEY
        CONSTRAINT FK_ScheduledEncMember_Export REFERENCES dbo.ScheduledJob(job_id),
    validation_job_id uniqueidentifier NULL CONSTRAINT FK_ScheduledEncMember_Validation REFERENCES dbo.ScheduledJob(job_id),
    package_id uniqueidentifier NOT NULL,
    track_id uniqueidentifier NOT NULL CONSTRAINT FK_ScheduledEncMember_Track REFERENCES dbo.ProductExportTrack(product_export_track_id),
    revision_id uniqueidentifier NOT NULL CONSTRAINT FK_ScheduledEncMember_Revision REFERENCES dbo.ProductRevision(product_revision_id),
    published_edition int NOT NULL,
    published_update int NOT NULL,
    edition int NOT NULL,
    update_number int NOT NULL,
    workflow_version binary(8) NOT NULL,
    exchange_set_id uniqueidentifier NULL,
    CONSTRAINT UQ_ScheduledEncMember_PackageTrack UNIQUE(package_id, track_id),
    CONSTRAINT UQ_ScheduledEncMember_Revision UNIQUE(revision_id),
    CONSTRAINT CK_ScheduledEncMember_Version CHECK(published_edition >= 0 AND published_update >= 0 AND edition > published_edition AND update_number = 0),
    CONSTRAINT CK_ScheduledEncMember_Validation CHECK(validation_job_id IS NULL OR exchange_set_id IS NOT NULL)
);
CREATE UNIQUE INDEX UX_ScheduledEncMember_Validation ON dbo.ScheduledEncMember(validation_job_id) WHERE validation_job_id IS NOT NULL;
CREATE INDEX IX_ScheduledJob_Claim ON dbo.ScheduledJob(job_type, available_at_utc, created_at_utc) WHERE finished_at_utc IS NULL;

CREATE TABLE dbo.ScheduledEncReceipt (
    lease_id uniqueidentifier NOT NULL CONSTRAINT PK_ScheduledEncReceipt PRIMARY KEY
        CONSTRAINT FK_ScheduledEncReceipt_Attempt REFERENCES dbo.ScheduledJobAttempt(lease_id),
    result_sha256 binary(32) NOT NULL
);
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
