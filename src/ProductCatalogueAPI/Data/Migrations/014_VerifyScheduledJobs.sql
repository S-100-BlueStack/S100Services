-- Read-only. Set @ExpectScheduler to 0 for a pre-upgrade check, or leave 1 for the post-upgrade check.
SET NOCOUNT ON;
DECLARE @ExpectScheduler bit = 1;

IF DB_ID() <= 4 OR OBJECT_ID(N'dbo.JobRunState', N'U') IS NULL OR
    OBJECT_ID(N'dbo.EncPackageReplay', N'U') IS NULL OR
    OBJECT_ID(N'dbo.IcEncInboundEmail', N'U') IS NULL OR
    COL_LENGTH(N'dbo.ProductRevision', N'external_operation_id') IS NULL
    THROW 51410, 'Select the System database and verify the prerequisite migrations.', 1;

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
    THROW 51413, 'JobRunState requires the full-precision UTC column and enabled checkpoint key index.', 1;

IF @ExpectScheduler = 0 AND
    (OBJECT_ID(N'dbo.ScheduledJob') IS NOT NULL OR OBJECT_ID(N'dbo.ScheduledJobAttempt') IS NOT NULL)
    THROW 51411, 'Expected a pre-upgrade System database without scheduling objects.', 1;

IF @ExpectScheduler = 1 AND (
    OBJECT_ID(N'dbo.ScheduledJob', N'U') IS NULL OR OBJECT_ID(N'dbo.ScheduledJobAttempt', N'U') IS NULL OR
    NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.ScheduledJob')
        AND name = N'UX_ScheduledJob_ActiveType' AND is_unique = 1 AND has_filter = 1 AND is_disabled = 0) OR
    NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.ScheduledJobAttempt')
        AND name = N'UQ_ScheduledJobAttempt_ClaimRequest' AND is_unique = 1 AND is_disabled = 0) OR
    NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.JobRunState')
        AND name = N'IX_JobRunState_JobNameId' AND is_disabled = 0) OR
    NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID(N'dbo.ScheduledJobAttempt')
        AND referenced_object_id = OBJECT_ID(N'dbo.ScheduledJob') AND is_disabled = 0 AND is_not_trusted = 0)
)
    THROW 51412, 'Required queue tables, indexes, or attempt ownership constraints are missing or invalid.', 1;

SELECT DB_NAME() AS SystemDatabase, @ExpectScheduler AS ExpectedSchedulerSchema;
SELECT COUNT_BIG(*) AS BathymetricCheckpointRows, MAX(last_successful_run_utc) AS LatestBathymetricCheckpointUtc
FROM dbo.JobRunState WHERE job_name = N'DetectBathymetricSurfaceChangesJob';
