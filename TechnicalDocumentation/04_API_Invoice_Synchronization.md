# 04 - API Invoice Synchronization Engine

## 1. Executive Summary & Workflow Comparison

The synchronization engine operates two distinct directional workflows that converge on a common SAP Business One User-Defined Object (`TNX_INV_UDO`) mapped to header table `@TNX_INV_HDR` and child lines table `@TNX_INV_DTL`:

| Operational Dimension | AP Inbound Synchronization | AR Outbound Synchronization |
| :--- | :--- | :--- |
| **Primary Code File** | `Services\APINVOICE_SYNC.cs` (`TaxillaSyncManager`) | `Services\ARInvoiceSyncManager.cs` (`ARInvoiceSyncManager`) |
| **Data Ingestion Source** | Taxilla Cloud REST Stream (`GET /invoices/stream`) | SAP HANA Relational Tables (`OINV` / `ORIN` with `U_XML`) |
| **Payload Extraction** | Encrypted/Encoded UBL 2.1 XML in Taxilla payload | Raw UBL 2.1 XML from column `U_XML` |
| **Party Mapping Logic** | **Party Swap Applied**: Taxilla Supplier &rarr; SAP Creditor (`U_CardCode`); Taxilla Customer &rarr; SAP Company | **NO Party Swap**: SAP Company &rarr; Supplier; SAP Debtor (`CardCode`) &rarr; Customer |
| **UDO Record Type** | `U_TYPE = 'AP'` | `U_TYPE = 'AR'` |
| **Document Unique Key** | `U_TransID = <TaxillaTransactionId>` | `U_SAPID = '{ObjType}:{DocEntry}'` (e.g. `'13:10452'`) |
| **Duplicate Check Scope**| `@TNX_INV_HDR WHERE U_TransID = ?` (Legacy AP) | `@TNX_INV_HDR WHERE U_TYPE='AR' AND (U_SAPID=? OR U_InstId=? OR U_TransID=?)` |
| **State Update Target** | Taxilla Ack API (or local retry state file) | SAP HANA direct SQL `UPDATE "OINV"/"ORIN"` (`U_ARSYNC`) |
| **Retry Key Format** | `{TaxillaId}` (Stored in `RetryState\<TenantId>\`) | `AR:{ObjType}:{DocEntry}` (e.g. `AR:13:10452`) |

---

## 2. AP Inbound Synchronization Workflow

Managed by `TaxillaSyncManager` (`Services\APINVOICE_SYNC.cs:559-2900`).

```mermaid
sequenceDiagram
    autonumber
    participant Job as APInvoiceSyncJob
    participant Mgr as TaxillaSyncManager
    participant Taxilla as Taxilla Cloud API
    participant Guard as TenantGuard
    participant Hana as SAP HANA DB
    participant SL as SAP Service Layer
    participant Retry as RetryStateStore

    Job->>Mgr: SyncAllIncomingDocuments(cancellationToken)
    Mgr->>Guard: ValidateHanaConnection(tenant, hanaConn)
    Mgr->>Guard: CheckTenantReadiness(tenant, hanaConn, checkAr: false)
    alt Tenant Not Ready
        Guard-->>Mgr: Return false (Missing CUFD fields)
        Mgr-->>Job: Exit Tenant (Status: NOT_READY)
    end

    Mgr->>Taxilla: Authenticate (OAuth Client Credentials)
    Taxilla-->>Mgr: Bearer Access Token
    Mgr->>Taxilla: GET /invoices/stream (LookbackDays, BatchSize)
    Taxilla-->>Mgr: Array of Inbound Document Payloads

    loop For Each Document in Stream
        Mgr->>Retry: CheckRetryEligibility(docId)
        alt Document in Backoff Delay
            Retry-->>Mgr: Backoff Active (Skip document)
        else Eligible for Processing
            Mgr->>Mgr: Extract & Parse UBL 2.1 XML
            Mgr->>Mgr: Apply AP Party Swapping (Supplier -> Creditor CardCode)
            Mgr->>Hana: IsDocumentDuplicateInternal(transactionId)
            alt Duplicate Found in @TNX_INV_HDR
                Hana-->>Mgr: Duplicate Confirmed
                Mgr->>Retry: ClearRetryState(docId)
                Mgr->>Taxilla: Acknowledge Duplicate
            else Document is New
                Mgr->>SL: POST /b1s/v1/TNX_INV_UDO (Payload with U_TYPE='AP')
                alt SL Post Success (HTTP 201 Created)
                    SL-->>Mgr: DocEntry Created
                    Mgr->>Retry: ClearRetryState(docId)
                    Mgr->>Taxilla: POST /invoices/ack (Success)
                else SL Post Failed (HTTP 4xx/5xx)
                    SL-->>Mgr: Error Response
                    Mgr->>Retry: RecordRetryFailure(docId, error)
                end
            end
        end
    end
    Mgr-->>Job: Return Execution Summary
```

### 2.1 Detailed AP Implementation Steps
1. **Connection Validation (`APINVOICE_SYNC.cs:840`)**:
   Calls `TenantGuard.ValidateHanaConnection()` to ensure the connection's `CURRENT_SCHEMA` matches `tenant.CompanyDb`.
2. **Readiness Check (`APINVOICE_SYNC.cs:842`)**:
   Calls `TenantGuard.CheckTenantReadiness()` to ensure `@TNX_INV_HDR` has `TYPE` and `SAPID` fields registered in `CUFD`.
3. **Taxilla Authentication & Retrieval (`APINVOICE_SYNC.cs:890-930`)**:
   Acquires OAuth Bearer token from Taxilla identity provider and streams document envelopes within the lookback window.
4. **Party Swapping Transformation (`APINVOICE_SYNC.cs:1150-1280`)**:
   - Inverts trading roles: The external vendor issuing the invoice becomes `U_CardCode` (SAP Creditor).
   - Inbound Taxilla document ID is set to `U_TransID`.
   - `U_TYPE` is explicitly stamped as `'AP'`.
5. **Legacy Duplicate Check (`APINVOICE_SYNC.cs:750`)**:
   Executes `SELECT COUNT(*) FROM "@TNX_INV_HDR" WHERE "U_TransID" = ?`.
6. **Service Layer Posting (`APINVOICE_SYNC.cs:1350-1420`)**:
   Posts JSON entity to `/b1s/v1/TNX_INV_UDO`. On success, records are committed into `@TNX_INV_HDR` and `@TNX_INV_DTL`.

---

## 3. AR Outbound Synchronization Workflow

Managed by `ARInvoiceSyncManager` (`Services\ARInvoiceSyncManager.cs:21-750`).

```mermaid
sequenceDiagram
    autonumber
    participant Job as ARInvoiceSyncJob
    participant Mgr as ARInvoiceSyncManager
    participant Guard as TenantGuard
    participant Hana as SAP HANA DB
    participant SL as SAP Service Layer
    participant Retry as JsonFileRetryStateStore

    Job->>Mgr: SyncAllArDocuments(cancellationToken)
    Mgr->>Guard: ValidateHanaConnection(tenant, hanaConn)
    Mgr->>Guard: CheckTenantReadiness(tenant, hanaConn, checkAr: true)
    alt Tenant Not Ready
        Guard-->>Mgr: Return false (Missing CUFD AR fields)
        Mgr-->>Job: Exit Tenant (Status: NOT_READY)
    end

    Mgr->>Hana: Query Pending Invoices (OINV) & Credit Memos (ORIN)
    Hana-->>Mgr: List<ArPendingDoc> (U_ARSYNC IN ('P', 'E', NULL))

    loop For Each Candidate Document
        Mgr->>Retry: CheckRetryEligibility("AR:{ObjType}:{DocEntry}")
        alt In Retry Backoff Delay
            Retry-->>Mgr: In Backoff (Skip item)
        else Eligible for Processing
            Mgr->>Mgr: Extract UBL XML from U_XML Column
            Mgr->>Mgr: TaxillaSyncManager.BuildArUdoPayloadFromXml(xml, isOutbound: true)
            Note over Mgr: No Party Swapping! Sets U_TYPE='AR', U_SAPID='{ObjType}:{DocEntry}'
            
            Mgr->>Hana: IsArDocumentDuplicate(sapId, instId, transId)
            alt Duplicate Found (matchedKey != "error-failsafe")
                Mgr->>Hana: Direct SQL UPDATE: U_ARSYNC='D', U_ARSYNCMSG='Duplicate document'
                Mgr->>Retry: ClearRetryState("AR:{ObjType}:{DocEntry}")
            else Duplicate Check Error (matchedKey == "error-failsafe")
                Note over Mgr: Failsafe Active: NEVER set 'D' or clear retry!
                Mgr->>Retry: RecordRetryFailure("duplicate check unavailable")
            else Document is New
                Mgr->>SL: POST /b1s/v1/TNX_INV_UDO (Payload)
                alt SL Success (HTTP 201 Created)
                    SL-->>Mgr: DocEntry
                    Mgr->>Hana: Direct SQL UPDATE: U_ARSYNC='Y', U_ARSYNCMSG='Sync Success'
                    Mgr->>Retry: ClearRetryState("AR:{ObjType}:{DocEntry}")
                else SL Failed (HTTP 4xx/5xx)
                    SL-->>Mgr: Error Response
                    Mgr->>Retry: RecordRetryFailure("AR:{ObjType}:{DocEntry}", error)
                    alt Retry Attempts Exceeded (>= 3)
                        Mgr->>Hana: Direct SQL UPDATE: U_ARSYNC='E', U_ARSYNCMSG=LastError
                    else Retry Attempts Remaining (< 3)
                        Mgr->>Hana: Leave U_ARSYNC='P' (Subject to Backoff Delay)
                    end
                end
            end
        end
    end
    Mgr-->>Job: Return Execution Summary
```

### 3.1 Detailed AR Implementation Steps

#### Step 1: Candidate Document Selection (`ARInvoiceSyncManager.cs:180-240`)
Polls `OINV` (Invoices, `ObjType = 13`) and `ORIN` (Credit Memos, `ObjType = 14`):
```sql
SELECT TOP ? T0."DocEntry", T0."DocNum", T0."DocDate", T0."CardCode", T0."CardName", 
       T0."DocTotal", T0."U_XML", T0."U_ARSYNC", 13 AS "ObjType"
FROM "OINV" T0
WHERE (T0."U_ARSYNC" IS NULL OR T0."U_ARSYNC" IN ('P', 'E'))
  AND IFNULL(T0."EDocExportFormat", 0) > 0
  AND T0."DocDate" >= ?
ORDER BY T0."DocEntry" ASC;
```
Clamped to `tenant.BatchSize` (default 50) and `tenant.LookbackDays` (default 30).

#### Step 2: Payload Construction Without Party Swapping (`APINVOICE_SYNC.cs:1833-2230`)
- Invokes `TaxillaSyncManager.BuildArUdoPayloadFromXml(xml, isOutbound: true)`.
- **Primary Source Key**: Sets `U_SAPID` strictly to `"{ObjType}:{DocEntry}"` (`"13:DocEntry"` or `"14:DocEntry"`).
- **Document Type**: Stamped strictly as `U_TYPE = 'AR'`.
- **Trading Parties**: Company remains Seller/Creditor; customer from `OINV`/`ORIN` remains Buyer/Debtor.

#### Step 3: Scoped Duplicate Detection (`APINVOICE_SYNC.cs:555-585`)
Calls `IsArDocumentDuplicate(sapKey, instId, transId)` executing:
```sql
SELECT COUNT(*) 
FROM "@TNX_INV_HDR" 
WHERE "U_TYPE" = 'AR' 
  AND ("U_SAPID" = ? OR "U_InstId" = ? OR "U_TransID" = ?);
```
- Fully parameterized.
- Scoped strictly to `U_TYPE = 'AR'` (ignores AP records entirely).
- Differentiates invoice `DocEntry 17` (`13:17`) from credit memo `DocEntry 17` (`14:17`).

#### Step 4: Robust Failsafe Protection (`ARInvoiceSyncManager.cs:280-310`)
If a database error occurs during the duplicate check query, `IsArDocumentDuplicate` catches the exception and returns `(isDuplicate: true, matchedKey: "error-failsafe")`.
- `ARInvoiceSyncManager` handles this case with zero data mutation:
  - **NEVER** sets `U_ARSYNC = 'D'`.
  - **NEVER** calls `ClearRetryState`.
  - Leaves `U_ARSYNC` unchanged, records a retry failure with message `"duplicate check unavailable"`, and continues.

#### Step 5: Direct SAP HANA Status Update (`ARInvoiceSyncManager.cs:708-745`)
To avoid Service Layer schema locking on closed documents:
```sql
UPDATE "OINV" 
SET "U_ARSYNC" = ?, 
    "U_ARSYNCDT" = CURRENT_TIMESTAMP, 
    "U_ARSYNCMSG" = ?
WHERE "DocEntry" = ?;
```
- Parameters:
  - `? = 'Y'` (Success), `'D'` (Duplicate), or `'E'` (Exhausted / Error).
  - `? = Sanitized message string` (truncated to 254 characters).
  - `? = doc.DocEntry`.

---

## 4. Retry State Machine & Exponential Backoff

Managed by `RetryStateEntry` (`Services\APINVOICE_SYNC.cs:2821-2920`) persisted in JSON files:
- **Location**: `<App_Data>\RetryState\<TenantId>\AR_{ObjType}_{DocEntry}.json`.
- **Backoff Delay Progression**:
  - Attempt 1: 5 minutes delay.
  - Attempt 2: 10 minutes delay.
  - Attempt 3: 20 minutes delay.
  - Attempt &ge; 4: **`EXHAUSTED`** (Sync abandoned; `U_ARSYNC` marked `'E'`).
- **Resolution**: Successful post or confirmed duplicate deletes the JSON file immediately.

---

## 5. Method Inventory & Call Graph

| Calling Method | Target Method | Target Class & Source Line | Purpose |
| :--- | :--- | :--- | :--- |
| `Startup.Configuration` | `AddOrUpdate<APInvoiceSyncJob>` | `Startup.cs:94` | Registers recurring AP inbound sync job. |
| `Startup.Configuration` | `AddOrUpdate<ARInvoiceSyncJob>` | `Startup.cs:157`| Registers recurring AR outbound sync job. |
| `APInvoiceSyncJob.SyncAllIncomingDocuments` | `SyncAllIncomingDocuments` | `APINVOICE_SYNC.cs:773` | Executes AP tenant sync loop. |
| `TaxillaSyncManager.SyncAllIncomingDocuments` | `ValidateHanaConnection` | `TenantGuard.cs:28` | Enforces `CURRENT_SCHEMA == CompanyDb`. |
| `TaxillaSyncManager.SyncAllIncomingDocuments` | `CheckTenantReadiness` | `TenantGuard.cs:74` | Confirms CUFD metadata existence. |
| `TaxillaSyncManager.SyncAllIncomingDocuments` | `IsDocumentDuplicateInternal`| `APINVOICE_SYNC.cs:750` | Checks duplicate AP transaction IDs. |
| `ARInvoiceSyncJob.SyncAllArDocuments` | `SyncAllArDocuments` | `ARInvoiceSyncManager.cs:115`| Executes AR tenant sync loop. |
| `ARInvoiceSyncManager.SyncAllArDocuments` | `ValidateHanaConnection` | `TenantGuard.cs:28` | Enforces `CURRENT_SCHEMA == CompanyDb`. |
| `ARInvoiceSyncManager.SyncAllArDocuments` | `CheckTenantReadiness` | `TenantGuard.cs:74` | Confirms CUFD AR metadata existence. |
| `ARInvoiceSyncManager.SyncAllArDocuments` | `BuildArUdoPayloadFromXml`| `APINVOICE_SYNC.cs:1833` | Builds UDO payload without party swapping. |
| `ARInvoiceSyncManager.SyncAllArDocuments` | `IsArDocumentDuplicate` | `APINVOICE_SYNC.cs:555` | Checks duplicate AR records in `@TNX_INV_HDR`. |
| `ARInvoiceSyncManager.SyncAllArDocuments` | `DirectHanaUpdateSyncFlag`| `ARInvoiceSyncManager.cs:708`| Updates `OINV`/`ORIN` flag directly in HANA. |
| `HomeController.ToggleSyncState` | `SetState` | `SyncControlService.cs:95` | Toggles pause state in SQL Server. |
