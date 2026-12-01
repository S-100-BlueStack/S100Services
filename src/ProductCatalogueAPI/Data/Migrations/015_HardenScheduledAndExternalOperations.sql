-- Apply after 014 in the System database. Existing producer revisions retain a null observation.
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF DB_ID() <= 4 OR @@TRANCOUNT <> 0 OR OBJECT_ID(N'dbo.ScheduledJobAttempt', N'U') IS NULL OR
    COL_LENGTH(N'dbo.ProductRevision', N'external_operation_id') IS NULL
    THROW 51500, 'Select the System database with migration 014 and run outside a transaction.', 1;
IF COL_LENGTH(N'dbo.ProductRevision', N'external_published_edition') IS NOT NULL OR
    COL_LENGTH(N'dbo.ProductRevision', N'external_published_update') IS NOT NULL OR
    OBJECT_ID(N'dbo.ScheduledJobEmptyScan') IS NOT NULL
    THROW 51501, 'Migration 015 objects already exist. Verify the installed schema.', 1;

IF NOT EXISTS (
    SELECT 1 FROM sys.columns
    WHERE object_id = OBJECT_ID(N'dbo.JobRunState')
      AND name = N'last_successful_run_utc' AND system_type_id = TYPE_ID(N'datetime2') AND scale = 7 AND is_nullable = 0
) OR NOT EXISTS (
    SELECT 1 FROM sys.indexes i
    JOIN sys.index_columns a ON a.object_id = i.object_id AND a.index_id = i.index_id AND a.key_ordinal = 1
    JOIN sys.index_columns b ON b.object_id = i.object_id AND b.index_id = i.index_id AND b.key_ordinal = 2 AND b.is_descending_key = 1
    JOIN sys.columns ca ON ca.object_id = a.object_id AND ca.column_id = a.column_id
    JOIN sys.columns cb ON cb.object_id = b.object_id AND cb.column_id = b.column_id
    WHERE i.object_id = OBJECT_ID(N'dbo.JobRunState') AND i.name = N'IX_JobRunState_JobNameId'
      AND i.is_disabled = 0 AND i.has_filter = 0 AND ca.name = N'job_name' AND cb.name = N'id'
)
    THROW 51502, 'JobRunState requires the full-precision UTC column and enabled checkpoint key index.', 1;

BEGIN TRY
    BEGIN TRANSACTION;
ALTER TABLE dbo.ProductRevision ADD external_published_edition int NULL, external_published_update int NULL;
EXEC(N'ALTER TABLE dbo.ProductRevision ADD CONSTRAINT CK_ProductRevision_ExternalPublishedVersion CHECK (
    (external_published_edition IS NULL AND external_published_update IS NULL) OR
    (external_operation_id IS NOT NULL AND external_published_edition IS NOT NULL AND external_published_update IS NOT NULL
       AND external_published_edition >= 0 AND external_published_update >= 0)
);');

CREATE TABLE dbo.ScheduledJobEmptyScan (
    lease_id uniqueidentifier NOT NULL CONSTRAINT PK_ScheduledJobEmptyScan PRIMARY KEY
        CONSTRAINT FK_ScheduledJobEmptyScan_Attempt REFERENCES dbo.ScheduledJobAttempt(lease_id),
    recorded_at_utc datetimeoffset(7) NOT NULL
);
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
