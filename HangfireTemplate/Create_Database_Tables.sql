-- ============================================================================
-- SQL Script: Create Customers and Orders Tables for Hangfire Template
-- Database: HangfireTest
-- Target Server: Microsoft SQL Server
-- ============================================================================

USE [HangfireTest];
GO

-- 1. Create Customers Table
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'Customers')
BEGIN
    CREATE TABLE [dbo].[Customers] (
        [CustomerId] INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        [Name]       NVARCHAR(100) NOT NULL,
        [Email]      NVARCHAR(150) NOT NULL,
        [CreatedAt]  DATETIME NOT NULL DEFAULT (GETDATE())
    );
    PRINT 'Table [dbo].[Customers] created successfully.';
END
ELSE
BEGIN
    PRINT 'Table [dbo].[Customers] already exists.';
END
GO

-- 2. Create Orders Table
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'Orders')
BEGIN
    CREATE TABLE [dbo].[Orders] (
        [OrderId]    INT IDENTITY(1001,1) NOT NULL PRIMARY KEY,
        [CustomerId] INT NOT NULL,
        [Product]    NVARCHAR(150) NOT NULL,
        [Amount]     DECIMAL(18,2) NOT NULL,
        [OrderDate]  DATETIME NOT NULL DEFAULT (GETDATE()),
        [IsLogged]   BIT NOT NULL DEFAULT (0),
        [LoggedAt]   DATETIME NULL,
        CONSTRAINT [FK_dbo.Orders_dbo.Customers_CustomerId] FOREIGN KEY ([CustomerId]) 
            REFERENCES [dbo].[Customers] ([CustomerId]) ON DELETE CASCADE
    );
    PRINT 'Table [dbo].[Orders] created successfully.';
END
ELSE
BEGIN
    PRINT 'Table [dbo].[Orders] already exists.';
END
GO

-- ============================================================================
-- Verification Query
-- ============================================================================
SELECT 
    t.name AS TableName,
    c.name AS ColumnName,
    ty.name AS DataType,
    c.max_length AS MaxLength,
    c.is_nullable AS IsNullable
FROM sys.tables t
INNER JOIN sys.columns c ON t.object_id = c.object_id
INNER JOIN sys.types ty ON c.user_type_id = ty.user_type_id
WHERE t.name IN ('Customers', 'Orders')
ORDER BY t.name, c.column_id;
GO
