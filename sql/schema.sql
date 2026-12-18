IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
BEGIN
    CREATE TABLE [__EFMigrationsHistory] (
        [MigrationId] nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32) NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
    );
END;
GO

BEGIN TRANSACTION;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE TABLE [AspNetRoles] (
        [Id] nvarchar(200) NOT NULL,
        [Name] nvarchar(256) NULL,
        [NormalizedName] nvarchar(256) NULL,
        [ConcurrencyStamp] nvarchar(200) NULL,
        CONSTRAINT [PK_AspNetRoles] PRIMARY KEY ([Id])
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE TABLE [AspNetUsers] (
        [Id] nvarchar(200) NOT NULL,
        [DisplayName] nvarchar(200) NOT NULL,
        [CustomerId] nvarchar(200) NULL,
        [UserName] nvarchar(256) NULL,
        [NormalizedUserName] nvarchar(256) NULL,
        [Email] nvarchar(256) NULL,
        [NormalizedEmail] nvarchar(256) NULL,
        [EmailConfirmed] bit NOT NULL,
        [PasswordHash] nvarchar(200) NULL,
        [SecurityStamp] nvarchar(200) NULL,
        [ConcurrencyStamp] nvarchar(200) NULL,
        [PhoneNumber] nvarchar(200) NULL,
        [PhoneNumberConfirmed] bit NOT NULL,
        [TwoFactorEnabled] bit NOT NULL,
        [LockoutEnd] datetimeoffset NULL,
        [LockoutEnabled] bit NOT NULL,
        [AccessFailedCount] int NOT NULL,
        CONSTRAINT [PK_AspNetUsers] PRIMARY KEY ([Id])
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE TABLE [BankSettings] (
        [Id] int NOT NULL,
        [BusinessDate] date NOT NULL,
        [NextDepositNumber] int NOT NULL,
        [RateCardVersion] int NOT NULL,
        [LastAccrualDate] date NOT NULL,
        [InitSource] nvarchar(200) NOT NULL,
        [InitialisedUtc] datetime2 NOT NULL,
        CONSTRAINT [PK_BankSettings] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_BankSettings_SingleRow] CHECK ([Id] = 1)
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE TABLE [Customers] (
        [Id] nvarchar(40) NOT NULL,
        [Name] nvarchar(200) NOT NULL,
        [Profile] nvarchar(200) NOT NULL,
        [DemoNote] nvarchar(400) NOT NULL,
        [SavingsBalance] decimal(18,2) NOT NULL,
        CONSTRAINT [PK_Customers] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_Customers_NonNegative] CHECK ([SavingsBalance] >= 0)
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE TABLE [JobRuns] (
        [Id] bigint NOT NULL IDENTITY,
        [Trigger] nvarchar(20) NOT NULL,
        [StartedUtc] datetime2 NOT NULL,
        [BusinessDate] date NOT NULL,
        [MaturitiesPaid] int NOT NULL,
        [AccrualRows] int NOT NULL,
        [InterestCredits] int NOT NULL,
        [InterestCredited] decimal(18,2) NOT NULL,
        CONSTRAINT [PK_JobRuns] PRIMARY KEY ([Id])
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE TABLE [RateCards] (
        [Version] int NOT NULL,
        [EffectiveFrom] date NOT NULL,
        [PublishedBy] nvarchar(200) NOT NULL,
        [SavingsRate] decimal(9,6) NOT NULL,
        [MaxDepositsPerPlan] int NOT NULL,
        [PrematurePenaltyRate] decimal(9,6) NOT NULL,
        CONSTRAINT [PK_RateCards] PRIMARY KEY ([Version])
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE TABLE [AspNetRoleClaims] (
        [Id] int NOT NULL IDENTITY,
        [RoleId] nvarchar(200) NOT NULL,
        [ClaimType] nvarchar(200) NULL,
        [ClaimValue] nvarchar(200) NULL,
        CONSTRAINT [PK_AspNetRoleClaims] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_AspNetRoleClaims_AspNetRoles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES [AspNetRoles] ([Id]) ON DELETE CASCADE
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE TABLE [AspNetUserClaims] (
        [Id] int NOT NULL IDENTITY,
        [UserId] nvarchar(200) NOT NULL,
        [ClaimType] nvarchar(200) NULL,
        [ClaimValue] nvarchar(200) NULL,
        CONSTRAINT [PK_AspNetUserClaims] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_AspNetUserClaims_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE TABLE [AspNetUserLogins] (
        [LoginProvider] nvarchar(200) NOT NULL,
        [ProviderKey] nvarchar(200) NOT NULL,
        [ProviderDisplayName] nvarchar(200) NULL,
        [UserId] nvarchar(200) NOT NULL,
        CONSTRAINT [PK_AspNetUserLogins] PRIMARY KEY ([LoginProvider], [ProviderKey]),
        CONSTRAINT [FK_AspNetUserLogins_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE TABLE [AspNetUserRoles] (
        [UserId] nvarchar(200) NOT NULL,
        [RoleId] nvarchar(200) NOT NULL,
        CONSTRAINT [PK_AspNetUserRoles] PRIMARY KEY ([UserId], [RoleId]),
        CONSTRAINT [FK_AspNetUserRoles_AspNetRoles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES [AspNetRoles] ([Id]) ON DELETE CASCADE,
        CONSTRAINT [FK_AspNetUserRoles_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE TABLE [AspNetUserTokens] (
        [UserId] nvarchar(200) NOT NULL,
        [LoginProvider] nvarchar(200) NOT NULL,
        [Name] nvarchar(200) NOT NULL,
        [Value] nvarchar(200) NULL,
        CONSTRAINT [PK_AspNetUserTokens] PRIMARY KEY ([UserId], [LoginProvider], [Name]),
        CONSTRAINT [FK_AspNetUserTokens_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE TABLE [Deposits] (
        [Id] nvarchar(20) NOT NULL,
        [CustomerId] nvarchar(40) NOT NULL,
        [ProductCode] nvarchar(200) NOT NULL,
        [TenorMonths] int NOT NULL,
        [AnnualRate] decimal(9,6) NOT NULL,
        [Principal] decimal(18,2) NOT NULL,
        [StartDate] date NOT NULL,
        [MaturityDate] date NOT NULL,
        [Interest] decimal(18,2) NOT NULL,
        [MaturityAmount] decimal(18,2) NOT NULL,
        [Status] nvarchar(12) NOT NULL,
        [PaidOutOn] date NULL,
        [PaidAmount] decimal(18,2) NULL,
        [QuoteId] nvarchar(40) NOT NULL,
        [QuoteLeg] int NOT NULL,
        [RateCardVersion] int NOT NULL,
        CONSTRAINT [PK_Deposits] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_Deposits_Customers_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [Customers] ([Id]) ON DELETE NO ACTION
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE TABLE [Quotes] (
        [Id] nvarchar(20) NOT NULL,
        [CustomerId] nvarchar(40) NOT NULL,
        [StartDate] date NOT NULL,
        [ExpiresUtc] datetime2 NOT NULL,
        [RateCardVersion] int NOT NULL,
        [Status] nvarchar(12) NOT NULL,
        [CreatedUtc] datetime2 NOT NULL,
        CONSTRAINT [PK_Quotes] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_Quotes_Status] CHECK ([Status] IN ('open','booked','invalidated')),
        CONSTRAINT [FK_Quotes_Customers_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [Customers] ([Id]) ON DELETE NO ACTION
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE TABLE [SavingsAccruals] (
        [CustomerId] nvarchar(40) NOT NULL,
        [AccrualDate] date NOT NULL,
        [ClosingBalance] decimal(18,2) NOT NULL,
        [AnnualRate] decimal(9,6) NOT NULL,
        [Amount] decimal(18,6) NOT NULL,
        CONSTRAINT [PK_SavingsAccruals] PRIMARY KEY ([CustomerId], [AccrualDate]),
        CONSTRAINT [FK_SavingsAccruals_Customers_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [Customers] ([Id]) ON DELETE NO ACTION
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE TABLE [RateProducts] (
        [Version] int NOT NULL,
        [Code] nvarchar(20) NOT NULL,
        [Name] nvarchar(200) NOT NULL,
        [TenorMonths] int NOT NULL,
        [AnnualRate] decimal(9,6) NOT NULL,
        [MinAmount] decimal(18,2) NOT NULL,
        [MaxAmount] decimal(18,2) NOT NULL,
        CONSTRAINT [PK_RateProducts] PRIMARY KEY ([Version], [Code]),
        CONSTRAINT [FK_RateProducts_RateCards_Version] FOREIGN KEY ([Version]) REFERENCES [RateCards] ([Version]) ON DELETE NO ACTION
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE TABLE [LedgerEntries] (
        [Id] bigint NOT NULL IDENTITY,
        [CustomerId] nvarchar(40) NOT NULL,
        [Date] date NOT NULL,
        [Amount] decimal(18,2) NOT NULL,
        [Description] nvarchar(200) NOT NULL,
        [Category] nvarchar(200) NOT NULL,
        [EntryType] nvarchar(20) NOT NULL,
        [DepositId] nvarchar(20) NULL,
        CONSTRAINT [PK_LedgerEntries] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_LedgerEntries_Type] CHECK ([EntryType] IN ('activity','cash_deposit','cash_withdrawal','fd_booking','fd_maturity','fd_premature','savings_interest')),
        CONSTRAINT [FK_LedgerEntries_Customers_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [Customers] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_LedgerEntries_Deposits_DepositId] FOREIGN KEY ([DepositId]) REFERENCES [Deposits] ([Id]) ON DELETE NO ACTION
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE TABLE [QuoteLegs] (
        [QuoteId] nvarchar(20) NOT NULL,
        [Leg] int NOT NULL,
        [ProductCode] nvarchar(20) NOT NULL,
        [ProductName] nvarchar(200) NOT NULL,
        [TenorMonths] int NOT NULL,
        [AnnualRate] decimal(9,6) NOT NULL,
        [Amount] decimal(18,2) NOT NULL,
        [Interest] decimal(18,2) NOT NULL,
        [MaturityDate] date NOT NULL,
        CONSTRAINT [PK_QuoteLegs] PRIMARY KEY ([QuoteId], [Leg]),
        CONSTRAINT [FK_QuoteLegs_Quotes_QuoteId] FOREIGN KEY ([QuoteId]) REFERENCES [Quotes] ([Id]) ON DELETE NO ACTION
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE TABLE [InterestCredits] (
        [CustomerId] nvarchar(40) NOT NULL,
        [PeriodStart] date NOT NULL,
        [CreditedOn] date NOT NULL,
        [Amount] decimal(18,2) NOT NULL,
        [LedgerEntryId] bigint NOT NULL,
        CONSTRAINT [PK_InterestCredits] PRIMARY KEY ([CustomerId], [PeriodStart]),
        CONSTRAINT [FK_InterestCredits_Customers_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [Customers] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_InterestCredits_LedgerEntries_LedgerEntryId] FOREIGN KEY ([LedgerEntryId]) REFERENCES [LedgerEntries] ([Id]) ON DELETE NO ACTION
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_AspNetRoleClaims_RoleId] ON [AspNetRoleClaims] ([RoleId]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [RoleNameIndex] ON [AspNetRoles] ([NormalizedName]) WHERE [NormalizedName] IS NOT NULL');
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_AspNetUserClaims_UserId] ON [AspNetUserClaims] ([UserId]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_AspNetUserLogins_UserId] ON [AspNetUserLogins] ([UserId]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_AspNetUserRoles_RoleId] ON [AspNetUserRoles] ([RoleId]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE INDEX [EmailIndex] ON [AspNetUsers] ([NormalizedEmail]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [UserNameIndex] ON [AspNetUsers] ([NormalizedUserName]) WHERE [NormalizedUserName] IS NOT NULL');
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_Deposits_CustomerId] ON [Deposits] ([CustomerId]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE UNIQUE INDEX [IX_Deposits_QuoteId_QuoteLeg] ON [Deposits] ([QuoteId], [QuoteLeg]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_Deposits_Status_MaturityDate] ON [Deposits] ([Status], [MaturityDate]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_InterestCredits_LedgerEntryId] ON [InterestCredits] ([LedgerEntryId]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_LedgerEntries_CustomerId_Date] ON [LedgerEntries] ([CustomerId], [Date]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [UX_LedgerEntries_OnePayout] ON [LedgerEntries] ([DepositId]) WHERE [EntryType] IN (''fd_maturity'',''fd_premature'')');
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_Quotes_CustomerId] ON [Quotes] ([CustomerId]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216165401_InitialCreate'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261216165401_InitialCreate', N'8.0.34');
END;
GO

COMMIT;
GO

BEGIN TRANSACTION;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216172616_CashRequestId'
)
BEGIN
    ALTER TABLE [LedgerEntries] ADD [RequestId] nvarchar(64) NULL;
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216172616_CashRequestId'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [UX_LedgerEntries_RequestId] ON [LedgerEntries] ([CustomerId], [RequestId]) WHERE [RequestId] IS NOT NULL');
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216172616_CashRequestId'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261216172616_CashRequestId', N'8.0.34');
END;
GO

COMMIT;
GO

BEGIN TRANSACTION;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216174354_LiveBanking'
)
BEGIN
    ALTER TABLE [LedgerEntries] DROP CONSTRAINT [CK_LedgerEntries_Type];
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216174354_LiveBanking'
)
BEGIN
    ALTER TABLE [Deposits] ADD [TdsDeducted] decimal(18,2) NOT NULL DEFAULT 0.0;
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216174354_LiveBanking'
)
BEGIN
    ALTER TABLE [Customers] ADD [DateOfBirth] date NULL;
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216174354_LiveBanking'
)
BEGIN
    ALTER TABLE [Customers] ADD [OpenedOn] date NULL;
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216174354_LiveBanking'
)
BEGIN
    ALTER TABLE [Customers] ADD [Pan] nvarchar(10) NULL;
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216174354_LiveBanking'
)
BEGIN
    ALTER TABLE [Customers] ADD [TdsDeclarationFy] int NULL;
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216174354_LiveBanking'
)
BEGIN
    ALTER TABLE [BankSettings] ADD [NextCustomerNumber] int NOT NULL DEFAULT 0;
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216174354_LiveBanking'
)
BEGIN
    CREATE TABLE [TdsRecords] (
        [Id] bigint NOT NULL IDENTITY,
        [CustomerId] nvarchar(40) NOT NULL,
        [FinancialYear] int NOT NULL,
        [DepositId] nvarchar(20) NOT NULL,
        [Date] date NOT NULL,
        [Interest] decimal(18,2) NOT NULL,
        [Rate] decimal(9,6) NOT NULL,
        [Tds] decimal(18,2) NOT NULL,
        [Basis] nvarchar(200) NOT NULL,
        CONSTRAINT [PK_TdsRecords] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_TdsRecords_Customers_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [Customers] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_TdsRecords_Deposits_DepositId] FOREIGN KEY ([DepositId]) REFERENCES [Deposits] ([Id]) ON DELETE NO ACTION
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216174354_LiveBanking'
)
BEGIN
    EXEC(N'ALTER TABLE [LedgerEntries] ADD CONSTRAINT [CK_LedgerEntries_Type] CHECK ([EntryType] IN (''activity'',''cash_deposit'',''cash_withdrawal'',''fd_booking'',''fd_maturity'',''fd_premature'',''savings_interest'',''tds''))');
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216174354_LiveBanking'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_Customers_Pan] ON [Customers] ([Pan]) WHERE [Pan] IS NOT NULL');
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216174354_LiveBanking'
)
BEGIN
    CREATE INDEX [IX_TdsRecords_CustomerId_FinancialYear] ON [TdsRecords] ([CustomerId], [FinancialYear]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216174354_LiveBanking'
)
BEGIN
    CREATE UNIQUE INDEX [IX_TdsRecords_DepositId] ON [TdsRecords] ([DepositId]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216174354_LiveBanking'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261216174354_LiveBanking', N'8.0.34');
END;
GO

COMMIT;
GO

BEGIN TRANSACTION;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216175958_AuditLog'
)
BEGIN
    CREATE TABLE [AuditEvents] (
        [Id] bigint NOT NULL IDENTITY,
        [Utc] datetime2 NOT NULL,
        [Actor] nvarchar(64) NOT NULL,
        [Ip] nvarchar(45) NULL,
        [Action] nvarchar(80) NOT NULL,
        [Target] nvarchar(80) NULL,
        [Success] bit NOT NULL,
        [Detail] nvarchar(500) NULL,
        CONSTRAINT [PK_AuditEvents] PRIMARY KEY ([Id])
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216175958_AuditLog'
)
BEGIN
    CREATE INDEX [IX_AuditEvents_Actor_Utc] ON [AuditEvents] ([Actor], [Utc]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216175958_AuditLog'
)
BEGIN
    CREATE INDEX [IX_AuditEvents_Utc] ON [AuditEvents] ([Utc]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216175958_AuditLog'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261216175958_AuditLog', N'8.0.34');
END;
GO

COMMIT;
GO

BEGIN TRANSACTION;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216182713_AlertsNomineeRenewal'
)
BEGIN
    ALTER TABLE [Deposits] ADD [MaturityInstruction] nvarchar(20) NOT NULL DEFAULT N'payout';
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216182713_AlertsNomineeRenewal'
)
BEGIN
    ALTER TABLE [Deposits] ADD [RenewedFrom] nvarchar(20) NULL;
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216182713_AlertsNomineeRenewal'
)
BEGIN
    ALTER TABLE [Deposits] ADD [RenewedTo] nvarchar(20) NULL;
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216182713_AlertsNomineeRenewal'
)
BEGIN
    ALTER TABLE [Customers] ADD [NomineeDateOfBirth] date NULL;
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216182713_AlertsNomineeRenewal'
)
BEGIN
    ALTER TABLE [Customers] ADD [NomineeGuardian] nvarchar(100) NULL;
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216182713_AlertsNomineeRenewal'
)
BEGIN
    ALTER TABLE [Customers] ADD [NomineeName] nvarchar(100) NULL;
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216182713_AlertsNomineeRenewal'
)
BEGIN
    ALTER TABLE [Customers] ADD [NomineeRelation] nvarchar(40) NULL;
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216182713_AlertsNomineeRenewal'
)
BEGIN
    CREATE TABLE [Notifications] (
        [Id] bigint NOT NULL IDENTITY,
        [CustomerId] nvarchar(40) NOT NULL,
        [CreatedUtc] datetime2 NOT NULL,
        [Kind] nvarchar(30) NOT NULL,
        [Subject] nvarchar(200) NOT NULL,
        [Body] nvarchar(4000) NOT NULL,
        [Status] nvarchar(12) NOT NULL,
        [Attempts] int NOT NULL,
        [SentUtc] datetime2 NULL,
        [LastError] nvarchar(500) NULL,
        CONSTRAINT [PK_Notifications] PRIMARY KEY ([Id])
    );
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216182713_AlertsNomineeRenewal'
)
BEGIN
    CREATE INDEX [IX_Notifications_CustomerId] ON [Notifications] ([CustomerId]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216182713_AlertsNomineeRenewal'
)
BEGIN
    CREATE INDEX [IX_Notifications_Status_Id] ON [Notifications] ([Status], [Id]);
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216182713_AlertsNomineeRenewal'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261216182713_AlertsNomineeRenewal', N'8.0.34');
END;
GO

COMMIT;
GO

BEGIN TRANSACTION;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216192734_AccountClosure'
)
BEGIN
    ALTER TABLE [Customers] ADD [ClosedOn] date NULL;
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261216192734_AccountClosure'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261216192734_AccountClosure', N'8.0.34');
END;
GO

COMMIT;
GO

