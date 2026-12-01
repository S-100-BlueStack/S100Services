-- Read-only preflight (@ExpectEnc=0 after 015) or verification (@ExpectEnc=1 after 016).
SET NOCOUNT ON;
DECLARE @ExpectEnc bit = 1;

IF DB_ID() <= 4 OR OBJECT_ID(N'dbo.ScheduledJobEmptyScan', N'U') IS NULL OR
    NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.ProductExportTrack') AND name = N'row_version'
                AND system_type_id = 189 AND max_length = 8 AND is_nullable = 0) OR
    COL_LENGTH(N'dbo.ProductRevision', N'external_published_edition') <> 4 OR
    COL_LENGTH(N'dbo.ProductRevision', N'external_published_update') <> 4 OR
    COL_LENGTH(N'dbo.ProductRevision', N'external_published_edition') IS NULL OR
    COL_LENGTH(N'dbo.ProductRevision', N'external_published_update') IS NULL
    THROW 51610, 'The ProductCatalogue System database is missing a scheduling or version-fence prerequisite.', 1;

IF @ExpectEnc = 0 AND
    (OBJECT_ID(N'dbo.ScheduledEncMember') IS NOT NULL OR OBJECT_ID(N'dbo.ScheduledEncReceipt') IS NOT NULL)
    THROW 51611, 'Expected the System schema after 015 and before 016.', 1;

IF @ExpectEnc = 1 AND (
    OBJECT_ID(N'dbo.ScheduledEncMember', N'U') IS NULL OR OBJECT_ID(N'dbo.ScheduledEncReceipt', N'U') IS NULL OR
    NOT EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE object_id = OBJECT_ID(N'dbo.ScheduledJob') AND name = N'UX_ScheduledJob_ActiveType' AND is_unique = 1 AND is_disabled = 0
          AND LOWER(REPLACE(REPLACE(REPLACE(REPLACE(filter_definition, N'[', N''), N']', N''), N'(', N''), N')', N''))
            LIKE N'%finished_at_utc is null%job_type%=%1%'
    ) OR NOT EXISTS (
        SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.ScheduledEncMember')
          AND name = N'UX_ScheduledEncMember_Validation' AND is_unique = 1 AND has_filter = 1 AND is_disabled = 0
    ) OR (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID(N'dbo.ScheduledEncMember')
        AND is_disabled = 0 AND is_not_trusted = 0) <> 4
)
    THROW 51612, 'Required ENC queue tables, filtered indexes or ownership keys are missing or invalid.', 1;

SELECT DB_NAME() AS SystemDatabase, @ExpectEnc AS ExpectedEncQueueSchema;
