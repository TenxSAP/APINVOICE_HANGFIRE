# 05 - Database Schema, Relational Architecture & DDL

## 1. Multi-Engine Database Architecture Overview

The system spans two relational database management systems:
1. **Microsoft SQL Server (Hangfire & System Metadata Database)**
2. **SAP HANA 2.0 (SAP Business One Company Databases)**

```
+-------------------------------------------------------------+   +-------------------------------------------------------------+
|               MICROSOFT SQL SERVER DATABASE                 |   |                   SAP HANA 2.0 DATABASE                     |
|                                                             |   |                                                             |
|  +-------------------------------------------------------+  |   |  +-------------------------------------------------------+  |
|  | Hangfire Storage Schema: [Hangfire]                   |  |   |  | SAP B1 Marketing Documents                            |  |
|  | - Job, State, JobParameter, JobQueue, Set, Hash...    |  |   |  | - OINV (A/R Invoices), ORIN (A/R Credit Notes)         |  |
|  | - Server, Counter, AggregatedCounter, List, Schema    |  |   |  | - INV1 (Invoice Lines), RIN1 (Credit Note Lines)       |  |
|  +-------------------------------------------------------+  |   |  +-------------------------------------------------------+  |
|                             |                               |   |                             |                               |
|  +-------------------------------------------------------+  |   |  +-------------------------------------------------------+  |
|  | System Control Table: [Hangfire].[TNX_SyncControl]    |  |   |  | E-Invoicing UDO Tables (TNX_INV_UDO)                  |  |
|  +-------------------------------------------------------+  |   |  | - @TNX_INV_HDR (Header, U_TYPE='AP'|'AR')              |  |
|                             |                               |   |  | - @TNX_INV_DTL (Line Items, DocEntry FK)              |  |
|  +-------------------------------------------------------+  |   |  +-------------------------------------------------------+  |
|  | Application Template Tables (Unused Sample)           |  |   |                             |                               |
|  | - Customers, Orders                                   |  |   |  +-------------------------------------------------------+  |
|  +-------------------------------------------------------+  |   |  | SAP B1 System Metadata Tables                         |  |
|                                                             |   |  | - CUFD (User-Defined Fields), OUDO (UDO Definitions)   |  |
|                                                             |   |  +-------------------------------------------------------+  |
+-------------------------------------------------------------+   +-------------------------------------------------------------+
```

---

## 2. Microsoft SQL Server Tables & Schema

### 2.1 System Synchronization Control Table (`[Hangfire].[TNX_SyncControl]`)
- **Schema**: `[Hangfire]`
- **Creation Mode**: **Automatically Created** by `SyncControlService.EnsureSchema()` at application startup.
- **Purpose**: Global master pause/resume control switch accessible via `/Home/SyncControl`.

```sql
CREATE TABLE [Hangfire].[TNX_SyncControl] (
    [Id]           INT            NOT NULL PRIMARY KEY,
    [IsPaused]     BIT            NOT NULL CONSTRAINT [DF_TNX_SyncControl_IsPaused] DEFAULT (0),
    [ChangedBy]    NVARCHAR(100)  NULL,
    [ChangedAtUtc] DATETIME2(7)   NOT NULL CONSTRAINT [DF_TNX_SyncControl_ChangedAtUtc] DEFAULT (SYSUTCDATETIME()),
    [Note]         NVARCHAR(254)  NULL
);
```

### 2.2 Hangfire Storage Tables (`[Hangfire].[*]`)
- **Schema**: `[Hangfire]`
- **Creation Mode**: **Automatically Created** by `Hangfire.SqlServer.SqlServerObjectsInstaller` on initial connection.

| Table Name | Primary Key | Purpose |
| :--- | :--- | :--- |
| `[Hangfire].[Job]` | `Id` (BIGINT IDENTITY) | Stores background job state, serialized method invocations, and arguments. |
| `[Hangfire].[State]` | `(JobId, Id)` | State history timeline for each job (Enqueued, Processing, Succeeded, Failed). |
| `[Hangfire].[JobParameter]` | `(JobId, Name)` | Key-value properties associated with a job (e.g. `RecurringJobId`, `RetryCount`). |
| `[Hangfire].[JobQueue]` | `(Queue, Id)` | FIFO execution queue for worker thread pickup. |
| `[Hangfire].[Server]` | `Id` (NVARCHAR(100)) | Active Hangfire server heartbeats (`{Machine}:{DatabaseTag}:{PID}`). |
| `[Hangfire].[Set]` | `(Key, Value)` | Key-value sets for recurring job schedules (`recurring-jobs`). |
| `[Hangfire].[Hash]` | `(Key, Field)` | Hash maps containing job configurations and cron schedule details. |
| `[Hangfire].[Counter]` | N/A | Distributed counters tracking job execution metrics. |
| `[Hangfire].[AggregatedCounter]`| `Key` | Consolidated statistical counters. |
| `[Hangfire].[List]` | `(Key, Id)` | Ordered lists for log entries and event history. |
| `[Hangfire].[Schema]` | `Version` | Internal migration schema version tracking. |

### 2.3 Template Sample Tables (`[dbo].[Customers]`, `[dbo].[Orders]`)
- **Schema**: `[dbo]`
- **Creation Mode**: Auto-created if EF6 `AppDbContext` is initialized, or manually via `Create_Database_Tables.sql`.
- **Purpose**: **Sample template remnant** from original project scaffolding. Not part of core e-invoicing synchronization.

```sql
CREATE TABLE [dbo].[Customers] (
    [CustomerId] INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Name]       NVARCHAR(100) NOT NULL,
    [Email]      NVARCHAR(150) NOT NULL,
    [CreatedAt]  DATETIME NOT NULL DEFAULT (GETDATE())
);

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
```

---

## 3. SAP HANA Database Schema & User-Defined Objects

All SAP HANA tables reside in tenant-specific database schemas (e.g. `MOBH_PROD`, `MOBH_RE`).

### 3.1 E-Invoicing Header Table (`@TNX_INV_HDR`)
- **Creation Mode**: **Add-On Managed** (Created by TenXFrameWork add-on in SAP Business One).
- **Physical Table**: Master table for User-Defined Object `TNX_INV_UDO`.

| Column Name | HANA Data Type | Nullable | Description & Integrity Rules |
| :--- | :--- | :---: | :--- |
| **`DocEntry`** | `INTEGER` | No | Primary Key (Auto-assigned by SAP B1 UDO engine). |
| **`DocNum`** | `INTEGER` | Yes | UDO Document Number. |
| **`Period`** | `INTEGER` | Yes | Financial period identifier. |
| **`Instance`** | `SMALLINT` | Yes | Document revision instance counter. |
| **`LogInst`** | `INTEGER` | Yes | Audit log instance counter. |
| **`UserSign`** | `SMALLINT` | Yes | User ID of creator in SAP B1. |
| **`CreateDate`** | `DATE` | Yes | System creation date. |
| **`CreateTime`** | `SMALLINT` | Yes | System creation time. |
| **`U_TYPE`** | `NVARCHAR(15)` | Yes | **Stream Discriminator**: `'AP'` (Inbound from Taxilla) or `'AR'` (Outbound from SAP B1). |
| **`U_SAPID`** | `NVARCHAR(200)`| Yes | **Source Document Key**: `{ObjType}:{DocEntry}` (e.g. `'13:10452'` for Invoice, `'14:5012'` for Credit Memo). |
| **`U_TransID`** | `NVARCHAR(200)`| Yes | Transaction ID (Taxilla Envelope ID for AP; fallback `{ObjType}:{DocEntry}` for AR). |
| **`U_InstId`** | `NVARCHAR(200)`| Yes | Instruction ID from UBL XML. |
| **`U_CardCode`** | `NVARCHAR(50)` | Yes | Trading Partner Business Partner Code (`OCRD.CardCode`). |
| **`U_CardName`** | `NVARCHAR(200)`| Yes | Business Partner Name. |
| **`U_DocDate`** | `DATE` | Yes | Document Date from XML invoice. |
| **`U_DocTotal`** | `DECIMAL(19,6)`| Yes | Invoice total payable amount. |
| **`U_VatSum`** | `DECIMAL(19,6)`| Yes | Tax / VAT total amount. |
| **`U_XML`** | `NCLOB` | Yes | Full UBL 2.1 XML document payload. |
| **`U_PROCSTS`** | `CHAR(1)` | Yes | Processing status flag (`'P'` = Pending, `'Y'` = Integrated). |

### 3.2 E-Invoicing Lines Table (`@TNX_INV_DTL`)
- **Creation Mode**: **Add-On Managed** (Child lines table for `TNX_INV_UDO`).
- **Relational Integrity**: Foreign key to `@TNX_INV_HDR` via `DocEntry`.

| Column Name | HANA Data Type | Nullable | Description & Integrity Rules |
| :--- | :--- | :---: | :--- |
| **`DocEntry`** | `INTEGER` | No | Foreign Key referencing `@TNX_INV_HDR."DocEntry"`. |
| **`LineId`** | `INTEGER` | No | Composite Primary Key `(DocEntry, LineId)`. |
| **`U_ItemCode`** | `NVARCHAR(50)` | Yes | Item Master Code (`OITM.ItemCode`). |
| **`U_ItemName`** | `NVARCHAR(200)`| Yes | Item description or line narrative. |
| **`U_Quantity`** | `DECIMAL(19,6)`| Yes | Quantity invoiced. |
| **`U_Price`** | `DECIMAL(19,6)`| Yes | Unit price before taxes/discounts. |
| **`U_LineTotal`** | `DECIMAL(19,6)`| Yes | Net line amount. |
| **`U_VatGroup`** | `NVARCHAR(20)` | Yes | SAP B1 Tax Group code (`OVTG.Code`). |
| **`U_VatSum`** | `DECIMAL(19,6)`| Yes | Tax amount for the line item. |

---

### 3.3 SAP Business One Marketing Document Tables

The AR Outbound synchronization process polls and updates these standard SAP B1 core tables:

```
+------------------------------------+        +------------------------------------+
|                OINV                |        |                ORIN                |
|           (A/R Invoices)           |        |         (A/R Credit Memos)         |
+------------------------------------+        +------------------------------------+
| DocEntry (PK)                      |        | DocEntry (PK)                      |
| DocNum                             |        | DocNum                             |
| DocDate                            |        | DocDate                            |
| CardCode                           |        | CardCode                           |
| EDocExportFormat (Filter > 0)      |        | EDocExportFormat (Filter > 0)      |
| U_XML (UBL 2.1 Content)            |        | U_XML (UBL 2.1 Content)            |
| U_ARSYNC ('P','Y','D','E')         |        | U_ARSYNC ('P','Y','D','E')         |
| U_ARSYNCDT (Timestamp)             |        | U_ARSYNCDT (Timestamp)             |
| U_ARSYNCMSG (Status/Error Message) |        | U_ARSYNCMSG (Status/Error Message) |
+------------------------------------+        +------------------------------------+
```

---

## 4. Entity-Relationship & Relational Flow Diagram

```mermaid
erDiagram
    OINV ||--o{ INV1 : "DocEntry"
    ORIN ||--o{ RIN1 : "DocEntry"

    OINV }o--|| TNX_INV_HDR : "U_SAPID = '13:' || DocEntry"
    ORIN }o--|| TNX_INV_HDR : "U_SAPID = '14:' || DocEntry"

    TNX_INV_HDR ||--|{ TNX_INV_DTL : "DocEntry"

    OINV {
        int DocEntry PK
        int DocNum
        date DocDate
        string CardCode
        int EDocExportFormat
        nclob U_XML
        char U_ARSYNC
        timestamp U_ARSYNCDT
        string U_ARSYNCMSG
    }

    ORIN {
        int DocEntry PK
        int DocNum
        date DocDate
        string CardCode
        int EDocExportFormat
        nclob U_XML
        char U_ARSYNC
        timestamp U_ARSYNCDT
        string U_ARSYNCMSG
    }

    TNX_INV_HDR {
        int DocEntry PK
        string U_TYPE "AP or AR"
        string U_SAPID "{ObjType}:{DocEntry}"
        string U_TransID "Transaction ID"
        string U_InstId "Instruction ID"
        string U_CardCode
        string U_CardName
        decimal U_DocTotal
        nclob U_XML
        char U_PROCSTS
    }

    TNX_INV_DTL {
        int DocEntry FK
        int LineId PK
        string U_ItemCode
        decimal U_Quantity
        decimal U_Price
        decimal U_LineTotal
        decimal U_VatSum
    }
```

---

## 5. Provisioning & Setup Responsibility Matrix

| Database Object | Engine | Creation Mode | Mechanism / Command | Setup Responsibility |
| :--- | :--- | :--- | :--- | :--- |
| **`[Hangfire].[*]` Tables** | SQL Server | **Automatic** | `Hangfire.SqlServer.SqlServerObjectsInstaller` | Self-provisioned at startup. |
| **`[Hangfire].[TNX_SyncControl]`** | SQL Server | **Automatic** | `SyncControlService.EnsureSchema()` | Self-provisioned at startup. |
| **`[dbo].[Customers]`, `[Orders]`** | SQL Server | **Automatic / Optional**| `CreateDatabaseIfNotExists<AppDbContext>` | Sample code only. |
| **`@TNX_INV_HDR` Table** | SAP HANA | **Manual / Add-On** | TenXFrameWork Add-on `DatabaseCreation.vb` | SAP B1 Add-on startup. |
| **`@TNX_INV_DTL` Table** | SAP HANA | **Manual / Add-On** | TenXFrameWork Add-on `DatabaseCreation.vb` | SAP B1 Add-on startup. |
| **`TNX_INV_UDO` Registration** | SAP HANA | **Manual / Add-On** | TenXFrameWork Add-on UDO Registration | Registered in `OUDO` via DI API. |
| **`U_TYPE`, `U_SAPID` on `@TNX_INV_HDR`** | SAP HANA | **Manual / Add-On** | `EnsureTaxillaSyncFields()` in Add-on | Registered in `CUFD`. |
| **`U_ARSYNC*` on `OINV`/`ORIN`** | SAP HANA | **Manual / Add-On** | `EnsureTaxillaSyncFields()` in Add-on | Registered in `CUFD`. |
| **Performance Indexes** | SAP HANA | **Manual Recommendation**| `05_TROUBLESHOOTING_AND_RUNBOOK.md` Section 5 | Database Administrator. |
