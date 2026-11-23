# 01. Hangfire Multi-Tenant Architecture & Sync Engine

> **Document Status**: Production-Verified  
> **Source Solution**: `HangfireTemplate -MOBH\HangfireTemplate.slnx` (`HangfireTemplate\`, `HangfireTemplate.Diagnostics\`, `HangfireTemplate.Tests\`)  
> **Target Runtime**: .NET Framework 4.7.2 | SAP Business One 10.0 on SAP HANA 2.0 | SAP Service Layer | Taxilla Cloud e-Invoicing  
> **Truth Verification**: Every class, method, configuration key, database object, and logging tag cited in this document has been verified against the physical codebase (file:line).

---

## 1. System Purpose & Operational Scope

The **HangfireTemplate -MOBH** solution is an enterprise background sync engine designed to orchestrate electronic invoice synchronization across **multiple SAP Business One company databases on SAP HANA** from a single Hangfire server instance.

```
+----------------------------------------------------------------------------------------------------+
|                                    HANGFIRE MULTI-TENANT ENGINE                                    |
|                                                                                                    |
|    +----------------------------------+            +------------------------------------------+    |
|    |      AP INBOUND SYNC LOOP        |            |           AR OUTBOUND SYNC LOOP          |    |
|    |   (Taxilla -> @TNX_INV_HDR/DTL)  |            |     (OINV/ORIN -> @TNX_INV_HDR/DTL)      |    |
|    |   Schedule: */5 * * * *          |            |     Schedule: */5 * * * *                |    |
|    |   RecurringJobId:                |            |     ArRecurringJobId:                    |    |
|    |   "sync-all-incoming-ap-documents"|           |     "sync-all-ar-documents"              |    |
|    +-----------------+----------------+            +--------------------+---------------------+    |
|                      |                                                  |                          |
|                      +------------------------+-------------------------+                          |
|                                               |                                                    |
|                                               v                                                    |
|                                +------------------------------+                                    |
|                                |   TENANT REGISTRY & LOOP     |                                    |
|                                |   (tenants.config / TenantCtx) |                                  |
|                                +--------------+---------------+                                    |
|                                               |                                                    |
|                        +----------------------+----------------------+                             |
|                        |                                             |                             |
|                        v                                             v                             |
|             +--------------------+                        +--------------------+                   |
|             |  TENANT 1 (DB_A)   |                        |  TENANT 2 (DB_B)   |                   |
|             |  - TenantGuard     |                        |  - TenantGuard     |                   |
|             |  - HANA Isolation  |                        |  - HANA Isolation  |                   |
|             |  - SL Session DB_A |                        |  - SL Session DB_B |                   |
|             |  - Retry State A   |                        |  - Retry State B   |                   |
|             |  - Logger Scope A  |                        |  - Logger Scope B  |                   |
|             +--------------------+                        +--------------------+                   |
+----------------------------------------------------------------------------------------------------+
```

### Core Responsibilities
1. **Inbound A/P Invoice Sync (`TaxillaSyncManager`)**:
   - Queries Taxilla Cloud API for processed e-invoices within lookback period (`APINVOICE_SYNC.cs:605`).
   - Parses StandardBusinessDocument XML, swaps supplier and customer parties for inward AP accounting (`APINVOICE_SYNC.cs:1183`).
   - Executes duplicate detection against SAP HANA table `@TNX_INV_HDR` scoped to `U_TYPE = 'AP'` (`APINVOICE_SYNC.cs:2623`).
   - Posts header and line payloads to SAP B1 Service Layer UDO `TNX_INV_UDO` (`APINVOICE_SYNC.cs:2470`).
2. **Outbound A/R Document Sync (`ARInvoiceSyncManager`)**:
   - Queries SAP HANA tables `OINV` (A/R Invoices) and `ORIN` (A/R Credit Memos) where `U_XML` is populated and `U_ARSYNC IN ('N', 'F')` (`ARInvoiceSyncManager.cs:433`).
   - Parses the stored e-invoice XML without party swapping (`isOutbound = true`) (`APINVOICE_SYNC.cs:1448`).
   - Checks duplicate presence in `@TNX_INV_HDR` scoped to `U_TYPE = 'AR'` using primary key `U_SAPID = "{ObjType}:{DocEntry}"` (`APINVOICE_SYNC.cs:2673`).
   - Posts to Service Layer UDO `TNX_INV_UDO` using a shared session container (`ARInvoiceSyncManager.cs:300`).
   - Flags source document `OINV`/`ORIN` via Service Layer `PATCH` (`U_ARSYNC = 'Y'`, `'D'`, `'F'`), falling back to direct parameterized HANA `UPDATE` (`ARInvoiceSyncManager.cs:622`).
3. **Multi-Tenant Isolation & Safety (`TenantGuard`, `TenantCycleLock`, `TenantContext`)**:
   - Loops enabled tenants from `tenants.config` sequentially (`TenantRegistry.cs:11`).
   - Enforces schema matching between HANA `CURRENT_SCHEMA` and Service Layer `CompanyDB` before any write (`TenantGuard.cs:28`).
   - Prevents job cycle overlaps using dynamic cycle lock timeouts derived from tenant counts (`TenantCycleLock.cs:32`).
   - Provides cooperative cancellation between documents (`CancellationToken`) so that in-flight documents finish before tenant shutdown (`APInvoiceSyncJob.cs:131`, `ARInvoiceSyncJob.cs:121`).

---

## 2. Sequence Diagrams & Lifecycle Workflows

### 2.1 Multi-Tenant Execution Cycle (AP & AR)

```mermaid
sequenceDiagram
    autonumber
    participant HF as Hangfire Scheduler
    participant Job as APInvoiceSyncJob / ARInvoiceSyncJob
    participant Lock as TenantCycleLock
    participant Reg as TenantRegistry
    participant Guard as TenantGuard
    participant Mgr as SyncManager (AP / AR)

    HF->>Job: Trigger Recurring Job (*/5 * * * *)
    Job->>Reg: LoadTenants()
    Reg-->>Job: List<TenantContext> (enabled tenants)
    Job->>Lock: CalculateTimeoutSeconds(tenants)
    Job->>Lock: TryAcquire()
    alt Lock Acquisition Failed (Previous cycle still running)
        Job->>Job: TenXLogger.Warn("CYCLE_LOCK_BUSY") -> Return
    else Lock Acquired
        loop For Each Tenant in Tenants
            Job->>Job: Check CancellationToken
            alt Timeout or Cancellation Requested
                Job->>Job: Log TENANT_CANCELED -> Break to next tenant
            end
            Job->>Guard: ValidateHanaConnection(tenant, conn)
            alt Mismatched CURRENT_SCHEMA != tenant.CompanyDb
                Guard-->>Job: Throw TenantGuardException
                Job->>Job: Log TENANT_GUARD_FAIL -> Skip tenant
            end
            Job->>Guard: CheckTenantReadiness(tenant, conn, checkAr)
            alt Missing Required CUFD UDFs
                Guard-->>Job: Return false (notReadyDetails)
                Job->>Job: Log TENANT_NOT_READY -> Skip tenant
            end
            Job->>Mgr: SyncAllArDocuments(CancellationToken) / SyncAllIncomingDocuments(CancellationToken)
            Mgr-->>Job: Return Execution Summary
        end
        Job->>Lock: Dispose() (Release Semaphore)
    end
```

---

### 2.2 AP Inbound Document Flow

```mermaid
sequenceDiagram
    autonumber
    participant Loop as APInvoiceSyncJob
    participant Mgr as TaxillaSyncManager
    participant Tx as Taxilla Cloud API
    participant HANA as SAP HANA (@TNX_INV_HDR)
    participant SL as SAP Service Layer
    participant State as RetryState JSON

    Loop->>Mgr: SyncInboundInvoicesAsync(fromDate, batchSize, token)
    Mgr->>Tx: GetAuthToken(config)
    Tx-->>Mgr: Bearer Token
    Mgr->>Tx: GetTransactionList(fromDate, page)
    Tx-->>Mgr: List of Transaction IDs
    loop For Each Transaction ID
        Mgr->>Mgr: Check CancellationToken
        Mgr->>Mgr: IsDocumentDuplicateInternal(txId)
        Mgr->>HANA: SELECT COUNT(*) FROM @TNX_INV_HDR WHERE U_TYPE='AP' AND (U_InstId=? OR U_TransID=?)
        alt Exists in @TNX_INV_HDR
            Mgr->>State: ClearRetryState(txId)
            Mgr->>Mgr: totalSkipped++ (outcome=SKIPPED_DUPLICATE)
        else DB Error (matchedKey == "error-failsafe")
            Mgr->>Mgr: Keep retry state, totalSkipped++ (failsafe)
        else Not Duplicate
            Mgr->>State: CheckRetryEligibility(txId)
            alt In Exponential Backoff or Exhausted
                Mgr->>Mgr: Skip doc (outcome=DEFERRED / EXHAUSTED)
            else Eligible
                Mgr->>Tx: GetDocumentXmlStream(txId)
                Tx-->>Mgr: UBL 2.1 XML Content
                Mgr->>Mgr: BuildUdoPayloadFromXml (Party Swap: Sup <-> Cst)
                Mgr->>SL: POST /b1s/v1/TNX_INV_UDO (Payload)
                alt SL Returns 201 Created
                    SL-->>Mgr: { "DocEntry": 1234 }
                    Mgr->>State: ClearRetryState(txId)
                    Mgr->>Mgr: totalProcessed++ (outcome=PROCESSED)
                else SL Returns Error (400/500/SAP Error)
                    SL-->>Mgr: HTTP Error Body
                    Mgr->>State: RecordRetryFailure(txId, error)
                    Mgr->>Mgr: totalFailed++ (outcome=FAILED)
                end
            end
        end
    end
```

---

### 2.3 AR Outbound Document Flow

```mermaid
sequenceDiagram
    autonumber
    participant Loop as ARInvoiceSyncJob
    participant Mgr as ARInvoiceSyncManager
    participant HANA as SAP HANA (OINV/ORIN)
    participant UDO as @TNX_INV_HDR / @TNX_INV_DTL
    participant SL as SAP Service Layer
    participant State as RetryState JSON

    Loop->>Mgr: ProcessArDocumentsAsync(fromDate, batchSize, token)
    Mgr->>Mgr: ValidateSchemaConsistency()
    Mgr->>Mgr: TenantGuard Validation
    Mgr->>HANA: ReadPendingArDocuments (SELECT OINV/ORIN WHERE U_ARSYNC IN ('N','F') AND U_STATUS='SUCCESS' LIMIT ?)
    HANA-->>Mgr: List<ArPendingDoc>
    Mgr->>SL: LoginServiceLayer(config) -> CookieContainer
    loop For Each ArPendingDoc
        Mgr->>Mgr: Key derivation: sapKey = "{ObjType}:{DocEntry}", retryKey = "AR:{ObjType}:{DocEntry}"
        Mgr->>State: CheckRetryEligibility(retryKey)
        alt In Backoff or Max Retries Exceeded
            Mgr->>Mgr: Skip doc (outcome=DEFERRED / EXHAUSTED)
        else Eligible
            Mgr->>Mgr: BuildArUdoPayloadFromXml (No Party Swap, isOutbound=true, U_SAPID=sapKey)
            Mgr->>Mgr: IsArDocumentDuplicateInternal(sapKey, instId, transId)
            Mgr->>UDO: SELECT COUNT(*) FROM @TNX_INV_HDR WHERE U_TYPE='AR' AND (U_SAPID=? OR U_InstId=? OR U_TransID=?)
            alt Confirmed Duplicate in @TNX_INV_HDR
                Mgr->>Mgr: outcome=SKIPPED_DUPLICATE
                Mgr->>SL: PATCH Invoices(DocEntry) or CreditNotes(DocEntry) { U_ARSYNC: 'D' }
                alt SL PATCH Fails
                    Mgr->>HANA: Direct UPDATE OINV/ORIN SET U_ARSYNC='D' WHERE DocEntry=?
                end
                Mgr->>State: ClearRetryState(retryKey)
            else Failsafe on DB Error (matchedKey == "error-failsafe")
                Mgr->>State: RecordRetryFailure(retryKey, "duplicate check unavailable")
                Mgr->>Mgr: Leave U_ARSYNC unchanged, continue
            else Not Duplicate
                Mgr->>SL: POST /b1s/v1/TNX_INV_UDO (Mapped Payload)
                alt SL POST Success (201 Created)
                    Mgr->>SL: PATCH Invoices/CreditNotes(DocEntry) { U_ARSYNC: 'Y', U_ARSYNCDT: today }
                    alt SL PATCH Fails
                        Mgr->>HANA: Direct UPDATE OINV/ORIN SET U_ARSYNC='Y'
                    end
                    Mgr->>State: ClearRetryState(retryKey)
                    Mgr->>Mgr: totalProcessed++ (outcome=PROCESSED)
                else SL POST Fails
                    Mgr->>State: RecordRetryFailure(retryKey, ex.Message)
                    Mgr->>SL: PATCH Invoices/CreditNotes(DocEntry) { U_ARSYNC: 'F', U_ARSYNCMSG: err }
                    alt SL PATCH Fails
                        Mgr->>HANA: Direct UPDATE OINV/ORIN SET U_ARSYNC='F'
                    end
                    Mgr->>Mgr: totalFailed++ (outcome=FAILED)
                end
            end
        end
    end
    Mgr->>SL: TryLogoutServiceLayer(CookieContainer)
```

---

### 2.4 Retry & Backoff State Machine

The sync engine uses an **exponential backoff retry state machine** stored in a tenant-isolated JSON file (`ResolveRetryStateFilePath()`, `APINVOICE_SYNC.cs:2843-2945`):

```mermaid
stateDiagram-v2
    [*] --> NewDocument: Document Received

    NewDocument --> Eligible: CheckRetryEligibility (No previous failure)
    Eligible --> Processing: Execute Sync

    Processing --> Succeeded: Service Layer 201 Created
    Succeeded --> Cleared: ClearRetryState -> Remove Entry
    Cleared --> [*]

    Processing --> ConfirmedDuplicate: Duplicate Detected in @TNX_INV_HDR
    ConfirmedDuplicate --> Cleared: ClearRetryState & Flag 'D'

    Processing --> Failed: Exception / SL Error / Failsafe
    Failed --> InBackoff: RecordRetryFailure (Attempt < 5)
    InBackoff --> Eligible: utcNow >= NextRetryUtc (Delay = base * 2^(attempt-1))
    InBackoff --> InBackoff: utcNow < NextRetryUtc (DEFERRED)

    Failed --> PermanentlyFailed: RecordRetryFailure (Attempt >= 5)
    PermanentlyFailed --> Exhausted: PermanentlyFailed = true, NextRetryUtc = MaxValue (EXHAUSTED)
    Exhausted --> [*]: Requires manual reset / investigation
```

- **Default Parameters**: `maxRetryAttempts = 5`, `baseBackoffMinutes = 5`, `maxBackoffMinutes = 60`.
- **Backoff schedule**:
  - Attempt 1 failure: `5 * 2^0 = 5` minutes backoff.
  - Attempt 2 failure: `5 * 2^1 = 10` minutes backoff.
  - Attempt 3 failure: `5 * 2^2 = 20` minutes backoff.
  - Attempt 4 failure: `5 * 2^3 = 40` minutes backoff.
  - Attempt 5 failure: `PermanentlyFailed = true`, `NextRetryUtc = DateTime.MaxValue`.

---

## 3. Comprehensive Data Model

### 3.1 Primary UDO & Physical Tables

| Object Name | Physical Table | SAP B1 Table Type | Description | Link Column |
|---|---|---|---|---|
| **TNX_INV_UDO** | `@TNX_INV_HDR` | `bott_Document` | Electronic Invoice Header UDO table | Primary Key: `"DocEntry"` |
| **TNX_INV_DTLCollection** | `@TNX_INV_DTL` | `bott_DocumentLines` | Electronic Invoice Child Lines collection | Foreign Key: `"DocEntry"`, `"LineId"` |
| **OINV** | `OINV` | System Table (`ObjType = '13'`) | A/R Invoices master table | Source of AR invoice XML (`U_XML`) |
| **ORIN** | `ORIN` | System Table (`ObjType = '14'`) | A/R Credit Memos master table | Source of AR credit memo XML (`U_XML`) |
| **CUFD** | `CUFD` | System Metadata Table | User-Defined Fields metadata registry | Primary Key: `"TableID"`, `"FieldID"` |

---

### 3.2 Header Fields (`@TNX_INV_HDR`) Mapping & Specifications

All fields below are verified against `DatabaseCreation.vb:1307-1420`, `DatabaseCreation.vb:4028-4030`, and `APINVOICE_SYNC.cs:1083-1560`.

| UDF Alias | Column Name | Type | Size / EditSize | Valid Values / Semantics | AP Flow | AR Flow |
|---|---|---|---|---|---|---|
| `TYPE` | `U_TYPE` | Alpha | 15 | `'AP'` (Inbound), `'AR'` (Outbound) | Set from `config.DocTypeCode` (default `'AP'`) | **Hardcoded `'AR'`** |
| `SAPID` | `U_SAPID` | Alpha | 200 | AR source key `"{ObjType}:{DocEntry}"` | Omitted / `null` | **Mandatory** (`"{ObjType}:{DocEntry}"`) |
| `PROCSTS` | `U_PROCSTS` | Alpha | 1 | `'N'` (New), `'P'` (Processed), `'E'` (Error) | Written only if `SetProcStatus=true` | Written only if `SetProcStatus=true` |
| `PROCDATE` | `U_PROCDATE` | Date | 10 | Date processing occurred | Written only if `SetProcStatus=true` | Written only if `SetProcStatus=true` |
| `PROCMSG` | `U_PROCMSG` | Alpha | 254 | Processing message / error note | Written only if `SetProcStatus=true` | Written only if `SetProcStatus=true` |
| `SenderId` | `U_SenderId` | Alpha | 100 | SBDH Sender Identifier | Mapped from SBDH `Sender/Identifier` | Mapped from SBDH `Sender/Identifier` |
| `SenderSch` | `U_SenderSch` | Alpha | 50 | SBDH Sender Authority Scheme | Mapped from SBDH `Sender/@Authority` | Mapped from SBDH `Sender/@Authority` |
| `RecvId` | `U_RecvId` | Alpha | 100 | SBDH Receiver Identifier | Mapped from SBDH `Receiver/Identifier` | Mapped from SBDH `Receiver/Identifier` |
| `StdType` | `U_StdType` | Alpha | 100 | SBDH Document Standard | Mapped from SBDH `Standard` | Mapped from SBDH `Standard` |
| `TypeVers` | `U_TypeVers` | Alpha | 20 | SBDH Type Version | Mapped from SBDH `TypeVersion` | Mapped from SBDH `TypeVersion` |
| `InstId` | `U_InstId` | Alpha | 100 | Unique Instance Identifier | SBDH `InstanceIdentifier` (e.g. `1002131702_ARINV_10007059`) | Same |
| `DocType` | `U_DocType` | Alpha | 50 | Document Type | `'Invoice'` or `'CreditNote'` | Same |
| `CrtDate` | `U_CrtDate` | Date | 10 | SBDH Creation Date | Mapped from `CreationDateAndTime` | Same |
| `CustID` | `U_CustID` | Alpha | 100 | UBL Customization ID | Mapped from `cbc:CustomizationID` | Same |
| `ProfID` | `U_ProfID` | Alpha | 50 | UBL Profile ID | Mapped from `cbc:ProfileID` | Same |
| `ProfExec` | `U_ProfExec` | Alpha | 50 | UBL Profile Execution ID | Mapped from `cbc:ProfileExecutionID` | Same |
| `InvNo` | `U_InvNo` | Alpha | 100 | Document Number | Mapped from `cbc:ID` | Same |
| `UUID` | `U_UUID` | Alpha | 100 | Invoice UUID | Mapped from `cbc:UUID` | Same |
| `InvDate` | `U_InvDate` | Date | 10 | Issue Date (`yyyy-MM-dd`) | Mapped from `cbc:IssueDate` | Same |
| `InvTime` | `U_InvTime` | Alpha | 20 | Issue Time (`HH:mm:ss`) | Mapped from `cbc:IssueTime` | Same |
| `DueDate` | `U_DueDate` | Date | 10 | Payment Due Date | Mapped from `cbc:DueDate` | Same |
| `InvType` | `U_InvType` | Alpha | 20 | Invoice Type Code (e.g. `380`, `381`) | Mapped from `cbc:InvoiceTypeCode` | Same |
| `Note` | `U_Note` | Memo | 2048+ | Free text note | Mapped from `cbc:Note` | Same |
| `TaxDate` | `U_TaxDate` | Date | 10 | Tax Point Date | Mapped from `cbc:TaxPointDate` | Same |
| `CurrCode` | `U_CurrCode` | Alpha | 10 | Currency Code (e.g. `AED`) | Mapped from `cbc:DocumentCurrencyCode` | Same |
| `TaxCurr` | `U_TaxCurr` | Alpha | 10 | Tax Accounting Currency Code | Mapped from `cbc:TaxCurrencyCode` | Same |
| `AcctCost` | `U_AcctCost` | Alpha | 100 | Buyer Accounting Cost Reference | Mapped from `cbc:AccountingCost` | Same |
| `BuyerRef` | `U_BuyerRef` | Alpha | 100 | Buyer Reference Code | Mapped from `cbc:BuyerReference` | Same |
| `PerStart` | `U_PerStart` | Date | 10 | Invoicing Period Start Date | Mapped from `cac:InvoicePeriod/cbc:StartDate` | Same |
| `PerEnd` | `U_PerEnd` | Date | 10 | Invoicing Period End Date | Mapped from `cac:InvoicePeriod/cbc:EndDate` | Same |
| `PerDesc` | `U_PerDesc` | Alpha | 100 | Period Description | Mapped from `cac:InvoicePeriod/cbc:Description` | Same |
| `POref` | `U_POref` | Alpha | 100 | Purchase Order Reference | Mapped from `cac:OrderReference/cbc:ID` | Same |
| `SOref` | `U_SOref` | Alpha | 100 | Sales Order Reference | Mapped from `cac:OrderReference/cbc:SalesOrderID` | Same |
| `DespatchRf` | `U_DespatchRf` | Alpha | 100 | Despatch Document Reference | Mapped from `cac:DespatchDocumentReference/cbc:ID` | Same |
| `ReceiptRf` | `U_ReceiptRf` | Alpha | 100 | Receipt Document Reference | Mapped from `cac:ReceiptDocumentReference/cbc:ID` | Same |
| `StateRf` | `U_StateRf` | Alpha | 100 | Statement Reference | Mapped from `cac:StatementDocumentReference/cbc:ID` | Same |
| `ProjRf` | `U_ProjRf` | Alpha | 100 | Project Reference | Mapped from `cac:ProjectReference/cbc:ID` | Same |
| `OrigRf` | `U_OrigRf` | Alpha | 100 | Originator Document Reference | Mapped from `cac:OriginatorDocumentReference/cbc:ID` | Same |
| `ContRf` | `U_ContRf` | Alpha | 100 | Contract Document Reference | Mapped from `cac:ContractDocumentReference/cbc:ID` | Same |
| `SupEndpt` | `U_SupEndpt` | Alpha | 100 | Supplier Endpoint ID | **SWAPPED** (maps Customer endpoint) | **NORMAL** (maps Supplier endpoint) |
| `SupName` | `U_SupName` | Alpha | 200 | Supplier Legal Name | **SWAPPED** (maps Customer name) | **NORMAL** (maps Supplier name) |
| `SupVAT` | `U_SupVAT` | Alpha | 50 | Supplier Tax/VAT Registration | **SWAPPED** (maps Customer VAT) | **NORMAL** (maps Supplier VAT) |
| `CstEndpt` | `U_CstEndpt` | Alpha | 100 | Customer Endpoint ID | **SWAPPED** (maps Supplier endpoint) | **NORMAL** (maps Customer endpoint) |
| `CstName` | `U_CstName` | Alpha | 200 | Customer Legal Name | **SWAPPED** (maps Supplier name) | **NORMAL** (maps Customer name) |
| `CstVAT` | `U_CstVAT` | Alpha | 50 | Customer Tax/VAT Registration | **SWAPPED** (maps Supplier VAT) | **NORMAL** (maps Customer VAT) |
| `LineExt` | `U_LineExt` | Numeric | 19,6 | Total Line Extension Amount | Mapped from `LegalMonetaryTotal` | Same |
| `TaxExcl` | `U_TaxExcl` | Numeric | 19,6 | Tax Exclusive Total | Mapped from `LegalMonetaryTotal` | Same |
| `TaxIncl` | `U_TaxIncl` | Numeric | 19,6 | Tax Inclusive Total | Mapped from `LegalMonetaryTotal` | Same |
| `TaxTotal` | `U_TaxTotal` | Numeric | 19,6 | Document Total Tax Amount | Mapped from `cac:TaxTotal/cbc:TaxAmount` | Same |
| `DocTotal` | `U_DocTotal` | Numeric | 19,6 | Document Payable Total | Mapped from `LegalMonetaryTotal/cbc:PayableAmount` | Same |
| `TransID` | `U_TransID` | Alpha | 100 | External Taxilla Transaction ID | Inbound Flow Transaction ID | Populated with `U_SAPID` fallback |
| `STATUS` | `U_STATUS` | Alpha | 50 | Sync processing status | `'SUCCESS'` | `'SUCCESS'` |
| `DOCSTATUS` | `U_DOCSTATUS` | Alpha | 50 | Taxilla document status | From Taxilla API status | `'SUCCESS'` |
| `XML` | `U_XML` | Memo | 2048+ | Complete raw e-invoice XML | Full XML stream from Taxilla | Source XML from `OINV.U_XML` |

---

### 3.3 Line Detail Fields (`@TNX_INV_DTL` / `TNX_INV_DTLCollection`)

| UDF Alias | Column Name | Type | Size | Description |
|---|---|---|---|---|
| `LineID` | `U_LineID` | Alpha | 50 | Line Item Identifier (from `cbc:ID`) |
| `ItemName` | `U_ItemName` | Alpha | 200 | Item / Product Name |
| `ItemDesc` | `U_ItemDesc` | Memo | 2048+ | Item Detailed Description |
| `ItemCode` | `U_ItemCode` | Alpha | 50 | Sellers Item Identification Code |
| `Quantity` | `U_Quantity` | Numeric | 19,6 | Invoiced / Credited Quantity |
| `UnitCode` | `U_UnitCode` | Alpha | 10 | Unit of Measure (e.g. `EA`, `KGM`) |
| `Price` | `U_Price` | Numeric | 19,6 | Unit Net Price |
| `LineTotal` | `U_LineTotal` | Numeric | 19,6 | Line Net Extension Amount |
| `TaxCode` | `U_TaxCode` | Alpha | 20 | VAT Category Code (e.g. `S`, `Z`, `E`) |
| `TaxPct` | `U_TaxPct` | Numeric | 19,6 | Tax Percentage Rate (e.g. `5.00`) |
| `LineTax` | `U_LineTax` | Numeric | 19,6 | Line Calculated Tax Amount |

---

### 3.4 Party Swapping Invariant: AP vs AR

- **Inbound AP (`isOutbound = false`)**: The e-invoice was generated by an external supplier and issued to the tenant company. In SAP B1 accounting, the invoice recipient is the tenant (Customer Party in XML), and the document issuer is the vendor (Supplier Party in XML). To record the vendor in `@TNX_INV_HDR.U_SupName` and `@TNX_INV_HDR.U_SupVAT`, the payload builder **swaps** parties (`APINVOICE_SYNC.cs:1183-1185`):
  ```csharp
  // AP Inbound Mapping:
  payload["U_SupName"] = xmlCustomerPartyName;
  payload["U_CstName"] = xmlSupplierPartyName;
  ```
- **Outbound AR (`isOutbound = true`)**: The invoice was created by the tenant company for its customer. The Supplier Party in the XML is already the tenant, and the Customer Party is the client. **No swapping occurs** (`APINVOICE_SYNC.cs:1545-1547`):
  ```csharp
  // AR Outbound Mapping:
  payload["U_SupName"] = xmlSupplierPartyName;
  payload["U_CstName"] = xmlCustomerPartyName;
  ```

---

## 4. Configuration Reference & Precedence

Configuration settings resolve in three strictly ordered layers:
1. **Tenant-Specific Attributes** (from `tenants.config`).
2. **Tenant HANA `@TNX_INVF` Table** (dynamic tenant database parameters).
3. **Global Fallbacks** (from `Web.config` `<appSettings>`).

### 4.1 `tenants.config` Attributes Reference

| Attribute | Type | Default | Read Location | Description & Operational Impact |
|---|---|---|---|---|
| `id` | string | *Required* | `TenantRegistry.cs:72` | Unique tenant identifier (e.g. `SAMPLE1`, `MOBH_RE`). Case-insensitive. |
| `enabled` | bool | `true` | `TenantRegistry.cs:100` | Master switch for tenant. When `false`, completely skipped by both AP and AR loops. |
| `companyDb` | string | *Required* | `TenantRegistry.cs:103` | Physical SAP HANA database name (e.g. `TEST_BIN_HAIDER_HOSPITALITY_EINV`). |
| `hanaConnection` | string | *Required* | `TenantRegistry.cs:122` | Native HANA connection string (`Server=host:30015;UserName=...;Password=...;CurrentSchema=...;`). |
| `serviceLayerUrl`| string | *Required* | `TenantRegistry.cs:134` | Service Layer URL (e.g. `https://saphana:50000/b1s/v1/`). Trimming & normalization enforced. |
| `sapUser` | string | *Required* | `TenantRegistry.cs:141` | Service Layer login user (e.g. `manager`). |
| `sapPassword` | string | *Required* | `TenantRegistry.cs:144` | Service Layer login password. Encrypt or protect. |
| `docTypeCode` | string | `"AP"` | `TenantRegistry.cs:147` | Document classification for INBOUND rows in `@TNX_INV_HDR.U_TYPE`. Must be `"AP"` or `"AR"`. |
| `arSyncEnabled` | bool | `false` | `TenantRegistry.cs:161` | Switch for outbound AR sync (`OINV`/`ORIN` -> `@TNX_INV_HDR`). When `true`, runs AR job. |
| `lookbackDays` | int | `30` | `TenantRegistry.cs:166` | Sync window lookback in days. Filters `DocDate >= CURRENT_DATE - lookbackDays`. |
| `batchSize` | int | `50` | `TenantRegistry.cs:175` | Maximum documents processed per cycle. Clamped between 1 and 1000. |
| `timeoutMinutes` | int | `4` | `TenantRegistry.cs:184` | Max processing time for this tenant before cooperative cancellation triggers. |
| `udoEndpoint` | string | `"TNX_INV_UDO"`| `TenantRegistry.cs:192` | Target Service Layer UDO endpoint name. |
| `childCollection`| string | `"TNX_INV_DTLCollection"` | `TenantRegistry.cs:196` | Child collection property name in Service Layer payload. |
| `setProcStatus` | bool | `false` | `TenantRegistry.cs:200` | Whether to write `U_PROCSTS='N'`. Set `true` only if UDF exists in CUFD. |

---

### 4.2 `Web.config` AppSettings Reference

| Key Name | Default | Read Location | Description & Fallback Role |
|---|---|---|---|
| `TenantLoopEnabled` | `true` | `TenantRegistry.cs:19` | When `false`, disables multi-tenant loop and forces legacy single-tenant mode. |
| `TenantDefaultTimeoutMin` | `4` | `TenantRegistry.cs:56` | Default tenant timeout when omitted from `tenants.config`. |
| `TenantStopOnFirstError` | `false` | `TenantRegistry.cs:48` | When `true`, any tenant exception halts the entire cycle loop. |
| `TaxillaArSyncEnabled` | `false` | `Web.config:38` | Global fallback for AR sync when running in legacy single-tenant mode. |
| `TaxillaArSyncLookbackDays` | `30` | `Web.config:39` | Global fallback for AR lookback days. |
| `TaxillaArSyncBatchSize` | `50` | `Web.config:40` | Global fallback for AR batch size limit. |
| `TenXLogRoot` | `C:\10XLogs` | `TenXLogger.cs:16` | Absolute root directory for all physical log files. |
| `TenXLogMaxFileMB` | `20` | `TenXLogger.cs:17` | Maximum file size in MB before rolling to numbered suffix (`_1.log`). |
| `TenXLogRetentionDays` | `30` | `TenXLogger.cs:18` | Number of days before historical log files are automatically purged. |
| `TaxillaAllowAnyServerCertificate`| `true` | `APINVOICE_SYNC.cs:2820` | Bypasses SSL certificate validation for self-signed Service Layer certs. |
| `TaxillaHttpTimeoutSeconds` | `100` | `APINVOICE_SYNC.cs:2807` | HTTP request timeout for Service Layer and Taxilla requests. |
| `TaxillaHttpReadWriteTimeoutSeconds`| `300`| `APINVOICE_SYNC.cs:2809` | HTTP read/write timeout for uploading large XML payloads. |

---

## 5. State Storage & File Layout

All runtime state is strictly isolated by database and tenant scope:

```
C:\
+-- 10XLogs\                                     <-- Master Logging Directory (TenXLogRoot)
|   +-- TaxillaSync\
|   |   +-- TEST_BIN_HAIDER_HOSPITALITY_EINV_TaxillaSync_20261114.log
|   |   +-- TEST_MOBH_RE_EINV_TaxillaSync_20261114.log
|   +-- Hangfire\
|   |   +-- TEST_BIN_HAIDER_HOSPITALITY_EINV_Hangfire_20261114.log
|   +-- Errors\
|       +-- TEST_BIN_HAIDER_HOSPITALITY_EINV_Errors_20261114.log
|
+-- MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\
    +-- HangfireTemplate\
        +-- App_Data\
            +-- TaxillaSync_RetryState.json      <-- Legacy Single-Tenant Retry State
            +-- TaxillaArSync_RetryState.json    <-- Legacy Non-Tenant AR Fallback State
            +-- SAMPLE1\
            |   +-- TaxillaSync_RetryState.json  <-- Tenant SAMPLE1 Retry & Backoff State
            +-- SAMPLE2\
                +-- TaxillaSync_RetryState.json  <-- Tenant SAMPLE2 Retry & Backoff State
```

1. **Retry State Files (`TaxillaSync_RetryState.json`)**:
   - Resolved by `TenantContext.ResolveRetryStateFilePath()` (`TenantContext.cs:110`).
   - Format: JSON dictionary keyed by document transaction ID or `AR:{ObjType}:{DocEntry}`.
   - Example entry:
     ```json
     {
       "AR:13:10007059": {
         "DocumentId": "AR:13:10007059",
         "AttemptCount": 1,
         "FirstAttemptUtc": "2026-11-14T10:00:00Z",
         "LastAttemptUtc": "2026-11-14T10:00:00Z",
         "NextRetryUtc": "2026-11-14T10:05:00Z",
         "PermanentlyFailed": false,
         "LastError": "Service Layer UDO POST Failed (HTTP 400, SAP -1000: Property invalid)"
       }
     }
     ```
2. **Central Structured Logs (`C:\10XLogs\`)**:
   - Format: `yyyy-MM-dd HH:mm:ss.fff | LEVEL | Area | RunId | DocRef | TxId | Step | Message`
   - Governed by `TenXLogger.cs:110-145` with thread-safe file mutex and database scoping.
3. **Hangfire Job Storage (`SQL Server DBEntities`)**:
   - Connection string: `ConfigurationManager.ConnectionStrings["DBEntities"]` (`Startup.cs:34`).
   - Stores job schedules, history, state changes, and retry attempts for `sync-all-incoming-ap-documents` and `sync-all-ar-documents`.

---

## 8. Modular 20-Tenant Technical Documentation Suite

For deeper technical analyses, evolution history, operator onboarding procedures, and interactive offline browsing, refer to the expanded 20-tenant documentation suite:

- **Executive & Evolution**:
  - [00_OVERVIEW/Architecture_Evolution.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/00_OVERVIEW/Architecture_Evolution.md): Complete chronological comparison (Single DB &rarr; 5 DBs &rarr; 20 Tenants).
  - [00_OVERVIEW/Executive_Overview.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/00_OVERVIEW/Executive_Overview.md): Executive summary, business value, and architectural pillars.
  - [00_OVERVIEW/System_Capabilities_Matrix.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/00_OVERVIEW/System_Capabilities_Matrix.md): Verified limits, hardcoded constraints, and capability scorecard.
- **Operator Runbooks**:
  - [01_OPERATOR_GUIDE/Configuration_Guide.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/01_OPERATOR_GUIDE/Configuration_Guide.md): Exhaustive `Web.config` and `tenants.config` attribute dictionary.
  - [01_OPERATOR_GUIDE/Tenant_Management_Guide.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/01_OPERATOR_GUIDE/Tenant_Management_Guide.md): SOP for onboarding tenants 6 through 20.
  - [01_OPERATOR_GUIDE/Dashboard_and_SyncControl.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/01_OPERATOR_GUIDE/Dashboard_and_SyncControl.md): Operations manual for `SyncControl.cshtml` and `service_state.json`.
- **Developer Technical Modules**:
  - [02_DEVELOPER_TECHNICAL/Startup_and_Resilience_Flow.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/02_DEVELOPER_TECHNICAL/Startup_and_Resilience_Flow.md): OWIN boot and storage resilience retry loop.
  - [02_DEVELOPER_TECHNICAL/Hangfire_Architecture.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/02_DEVELOPER_TECHNICAL/Hangfire_Architecture.md): Hangfire internals, queue orchestration, and `TenantCycleLock`.
  - [02_DEVELOPER_TECHNICAL/AP_Inbound_Sync_Engine.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/02_DEVELOPER_TECHNICAL/AP_Inbound_Sync_Engine.md): SBDH XML parsing, party preservation, UUID check, and Service Layer UDO integration.
  - [02_DEVELOPER_TECHNICAL/AR_Outbound_Sync_Engine.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/02_DEVELOPER_TECHNICAL/AR_Outbound_Sync_Engine.md): HANA extraction, `U_SAPID` idempotency, and Taxilla dispatch.
  - [02_DEVELOPER_TECHNICAL/Database_and_Tenant_Isolation.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/02_DEVELOPER_TECHNICAL/Database_and_Tenant_Isolation.md): `TenantGuard`, `HanaConnectionFactory` 32/64-bit auto-matching, and CUFD preflights.
  - [02_DEVELOPER_TECHNICAL/Logging_and_Audit_Catalogue.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/02_DEVELOPER_TECHNICAL/Logging_and_Audit_Catalogue.md): 8-field structured log format, step catalogue, and PowerShell scripts.
- **Mermaid Visualizations**:
  - [03_DIAGRAMS/](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/03_DIAGRAMS/): Dedicated diagrams for Startup, Tenant Loop, Inbound Sequence, 20-Tenant Architecture, and Error State Machine.
- **Offline HTML Documentation Portal**:
  - [HTML_PORTAL/index.html](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/HTML_PORTAL/index.html): Responsive, zero-dependency offline web portal for field technicians and support teams.
