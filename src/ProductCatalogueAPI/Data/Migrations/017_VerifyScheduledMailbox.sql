-- Read-only. Set @ExpectMailbox=0 before the migration or use its default after the migration.
SET NOCOUNT ON;
DECLARE @ExpectMailbox bit = 1;

IF DB_ID() <= 4 OR OBJECT_ID(N'dbo.ScheduledEncMember', N'U') IS NULL OR
    NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.IcEncMailboxSync')
        AND name = N'initial_from_utc' AND system_type_id = TYPE_ID(N'datetimeoffset') AND scale = 7)
    THROW 51710, 'The ProductCatalogue scheduling and mailbox checkpoint prerequisites are unavailable.', 1;

IF @ExpectMailbox = 0 AND
    (OBJECT_ID(N'dbo.ScheduledMailboxAttempt') IS NOT NULL OR OBJECT_ID(N'dbo.ScheduledMailboxPage') IS NOT NULL OR
     OBJECT_ID(N'dbo.ScheduledMailboxMessage') IS NOT NULL)
    THROW 51711, 'Expected the schema before mailbox scheduling migration 017.', 1;

IF @ExpectMailbox = 1 AND (
    OBJECT_ID(N'dbo.ScheduledMailboxAttempt', N'U') IS NULL OR OBJECT_ID(N'dbo.ScheduledMailboxPage', N'U') IS NULL OR
    OBJECT_ID(N'dbo.ScheduledMailboxMessage', N'U') IS NULL OR
    (SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.ScheduledJob')
        AND name IN (N'UX_ScheduledJob_ActiveMailbox', N'UX_ScheduledJob_ActiveHistory', N'UX_ScheduledJob_ActiveFinalization')
        AND is_unique = 1 AND has_filter = 1 AND is_disabled = 0) <> 3 OR
    NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.ScheduledMailboxPage')
        AND name = N'UX_ScheduledMailboxPage_Open' AND is_unique = 1 AND has_filter = 1 AND is_disabled = 0)
)
    THROW 51712, 'Required mailbox scheduling or maintenance boundaries are missing.', 1;

SELECT DB_NAME() AS SystemDatabase, @ExpectMailbox AS ExpectedMailboxScheduling;
