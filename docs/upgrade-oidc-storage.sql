-- SQL Server. Stop Elf and run this script against the existing Elf database.
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.ElfConfiguration', N'U') IS NULL
    THROW 50001, 'Run the upgrade against an existing Elf database.', 1;

IF COL_LENGTH(N'dbo.ElfConfiguration', N'LocalAccountId') IS NULL
BEGIN
    ALTER TABLE dbo.ElfConfiguration ADD LocalAccountId uniqueidentifier NOT NULL
        CONSTRAINT DF_ElfConfiguration_LocalAccountId DEFAULT NEWID();
END;

IF NOT EXISTS (
    SELECT 1 FROM sys.key_constraints
    WHERE parent_object_id = OBJECT_ID(N'dbo.ElfConfiguration') AND name = N'AK_ElfConfiguration_LocalAccountId'
)
BEGIN
    ALTER TABLE dbo.ElfConfiguration ADD CONSTRAINT AK_ElfConfiguration_LocalAccountId UNIQUE (LocalAccountId);
END;

IF OBJECT_ID(N'dbo.DataProtectionKeys', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.DataProtectionKeys (
        Id int IDENTITY(1, 1) NOT NULL CONSTRAINT PK_DataProtectionKeys PRIMARY KEY,
        FriendlyName nvarchar(max) NULL,
        Xml nvarchar(max) NULL
    );
END;

IF OBJECT_ID(N'dbo.OidcProvider', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.OidcProvider (
        Id int NOT NULL CONSTRAINT PK_OidcProvider PRIMARY KEY,
        LocalAccountId uniqueidentifier NOT NULL,
        Revision uniqueidentifier NOT NULL,
        DisplayName nvarchar(100) NOT NULL,
        Authority nvarchar(500) NOT NULL,
        ClientId nvarchar(500) NOT NULL,
        ProtectedSecret nvarchar(max) NOT NULL,
        Issuer nvarchar(500) NULL,
        Subject nvarchar(255) NULL,
        AccountLabel nvarchar(255) NULL,
        SessionRevision uniqueidentifier NULL,
        CONSTRAINT CK_OidcProvider_Slot CHECK (Id = 1),
        CONSTRAINT FK_OidcProvider_ElfConfiguration_LocalAccountId
            FOREIGN KEY (LocalAccountId) REFERENCES dbo.ElfConfiguration (LocalAccountId) ON DELETE CASCADE
    );
END;

COMMIT TRANSACTION;
