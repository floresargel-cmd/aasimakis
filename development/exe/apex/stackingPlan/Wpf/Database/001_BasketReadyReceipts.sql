-- Run in the configured StackPlan main database. This only adds WPF's
-- completion journal; it does not modify existing production or equipment rows.
IF OBJECT_ID('dbo.WpfBasketReadyReceipts','U') IS NULL
BEGIN
    CREATE TABLE dbo.WpfBasketReadyReceipts (
        PressNumber int NOT NULL,
        BasketId int NOT NULL,
        BasketNumber int NOT NULL,
        FillGeneration int NOT NULL,
        OperationId uniqueidentifier NOT NULL,
        PayloadHash char(64) NOT NULL,
        Payload nvarchar(max) NOT NULL,
        OperatorLogin varchar(30) NOT NULL,
        CompletedAtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_WpfBasketReadyReceipts PRIMARY KEY (PressNumber, BasketId, FillGeneration)
    );
END;

-- Durable per-press destination-change publishing interlock.
IF OBJECT_ID('dbo.WpfDestinationChangeState','U') IS NULL
 CREATE TABLE dbo.WpfDestinationChangeState(
 PressNumber int NOT NULL PRIMARY KEY, BasketId int NOT NULL, BasketNumber int NOT NULL,
 FillGeneration int NOT NULL, ItemKey varchar(80) NOT NULL, Destination varchar(10) NOT NULL,
 Held bit NOT NULL, StartConfirmed bit NOT NULL DEFAULT(0), PlanBased bit NOT NULL DEFAULT(0), UpdatedAtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
IF COL_LENGTH('dbo.WpfDestinationChangeState','StartConfirmed') IS NULL
 ALTER TABLE dbo.WpfDestinationChangeState ADD StartConfirmed bit NOT NULL DEFAULT(0);

IF COL_LENGTH('dbo.WpfDestinationChangeState','PlanBased') IS NULL
 ALTER TABLE dbo.WpfDestinationChangeState ADD PlanBased bit NOT NULL DEFAULT(0);
