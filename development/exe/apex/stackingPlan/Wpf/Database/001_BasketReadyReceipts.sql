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
