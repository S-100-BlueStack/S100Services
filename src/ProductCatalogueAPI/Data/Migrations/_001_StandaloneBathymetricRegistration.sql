-- Permit standalone S-102 ApplyAcceptedDataset jobs without an ENC package.
-- Run against the intended ProductCatalogue System database before deploying Batch 2.
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF DB_ID() <= 4
    THROW 51100, 'Select the intended ProductCatalogue System database.', 1;
IF @@TRANCOUNT <> 0
    THROW 51101, 'Run this migration outside an existing transaction.', 1;
IF OBJECT_ID(N'dbo.Job', N'U') IS NULL OR NOT EXISTS (
    SELECT 1 FROM sys.check_constraints
    WHERE parent_object_id = OBJECT_ID(N'dbo.Job', N'U')
      AND name = N'CK_Job_ApplicationTarget'
)
    THROW 51102, 'Expected ProductCatalogue Job table and application target constraint not found.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    ALTER TABLE dbo.Job DROP CONSTRAINT CK_Job_ApplicationTarget;
    ALTER TABLE dbo.Job WITH CHECK ADD CONSTRAINT CK_Job_ApplicationTarget CHECK (
        job_type <> 6 OR (revision_id IS NOT NULL AND
            (package_id IS NOT NULL OR (related_revision_id IS NULL AND work_key IS NOT NULL
                AND work_key LIKE 'S102/%' AND payload IS NOT NULL))));

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;
    THROW;
END CATCH;
