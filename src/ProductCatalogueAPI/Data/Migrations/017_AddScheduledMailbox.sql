-- Add the leased Scheduler mailbox without changing the existing provider cursor or evidence.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET QUOTED_IDENTIFIER ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;

IF DB_ID() <= 4 OR @@TRANCOUNT <> 0 OR OBJECT_ID(N'dbo.ScheduledEncMember', N'U') IS NULL OR
    OBJECT_ID(N'dbo.IcEncMailboxSync', N'U') IS NULL OR OBJECT_ID(N'dbo.IcEncInboundEmail', N'U') IS NULL
    THROW 51700, 'Select the System database with migration 016 and run outside a transaction.', 1;
IF OBJECT_ID(N'dbo.ScheduledMailboxAttempt') IS NOT NULL OR OBJECT_ID(N'dbo.ScheduledMailboxPage') IS NOT NULL OR
    OBJECT_ID(N'dbo.ScheduledMailboxMessage') IS NOT NULL
    THROW 51701, 'Mailbox scheduling objects already exist. Verify the installed schema.', 1;

BEGIN TRY
    BEGIN TRANSACTION;
ALTER TABLE dbo.ScheduledJob DROP CONSTRAINT CK_ScheduledJob_Type;
ALTER TABLE dbo.ScheduledJob ADD CONSTRAINT CK_ScheduledJob_Type CHECK (job_type IN (1, 2, 3, 4, 5, 6));
CREATE UNIQUE INDEX UX_ScheduledJob_ActiveMailbox ON dbo.ScheduledJob(job_type)
    WHERE finished_at_utc IS NULL AND job_type = 4;
CREATE UNIQUE INDEX UX_ScheduledJob_ActiveHistory ON dbo.ScheduledJob(job_type)
    WHERE finished_at_utc IS NULL AND job_type = 5;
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
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
