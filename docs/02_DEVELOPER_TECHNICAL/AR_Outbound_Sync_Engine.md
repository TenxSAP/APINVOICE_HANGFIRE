# Developer Technical Reference: Outbound AR E-Invoice Synchronization Engine

## 1. Engine Mission & Architecture
The Outbound AR engine (`ARInvoiceSyncJob` in `Services\ARInvoiceSyncJob.cs` and `ARInvoiceSyncManager` in `Services\ARInvoiceSyncManager.cs`) automates the extraction of finalized sales invoices and credit notes from SAP Business One and dispatches them to Taxilla for tax clearance.

```
+---------------------------------------------------------------------------------------------------+
|                                  AR OUTBOUND DATA FLOW PIPELINE                                   |
+---------------------------------------------------------------------------------------------------+
|  1. Filter Tenants with ArSyncEnabled == true (ARInvoiceSyncJob.cs:71)                           |
|  2. Apply Fairness Rotation & Acquire Cycle Lock ('ar-invoice-sync:dbTag')                        |
|  3. Validate TenantGuard (CURRENT_SCHEMA == tenant.CompanyDb)                                     |
|  4. Preflight CUFD Check (OINV / ORIN required columns: U_STATUS1, U_UUID, etc.)                  |
|  5. Query Un-Synced Invoices (OINV/INV1) & Credit Memos (ORIN/RIN1) within LookbackDays           |
|  6. Perform In-Memory & Database Duplicate Check (U_SAPID == 'DocType:DocEntry')                  |
|  7. Map Header & Lines into Standard XML / Taxilla Outbound JSON Payload                         |
|  8. POST Document to Taxilla Cloud API (/outbound/documents)                                     |
|  9. Process Response -> Record Clearance Status, IRN, QR Code, and Digital Signature             |
| 10. Update SAP Business One Document (OINV / ORIN) with Status and Taxilla Identifiers            |
+---------------------------------------------------------------------------------------------------+
```

---

## 2. Document Selection Queries (SAP HANA)
The engine queries SAP HANA marketing tables using a lookback window (`TaxillaSyncLookbackDays`, default 30 days):

### Invoices Query (`OINV`):
```sql
SELECT TOP {batchSize}
    T0."DocEntry",
    T0."DocNum",
    T0."DocDate",
    T0."CardCode",
    T0."CardName",
    T0."DocTotal",
    IFNULL(T0."U_STATUS1", '') AS "U_STATUS1"
FROM OINV T0
WHERE T0."DocDate" >= ADD_DAYS(CURRENT_DATE, -{lookbackDays})
  AND (IFNULL(T0."U_STATUS1", '') = '' OR T0."U_STATUS1" = 'Pending' OR T0."U_STATUS1" = 'Failed')
  AND IFNULL(T0."CANCELED", 'N') = 'N'
ORDER BY T0."DocEntry" ASC;
```

### Credit Memos Query (`ORIN`):
```sql
SELECT TOP {batchSize}
    T0."DocEntry",
    T0."DocNum",
    T0."DocDate",
    T0."CardCode",
    T0."CardName",
    T0."DocTotal",
    IFNULL(T0."U_STATUS1", '') AS "U_STATUS1"
FROM ORIN T0
WHERE T0."DocDate" >= ADD_DAYS(CURRENT_DATE, -{lookbackDays})
  AND (IFNULL(T0."U_STATUS1", '') = '' OR T0."U_STATUS1" = 'Pending' OR T0."U_STATUS1" = 'Failed')
  AND IFNULL(T0."CANCELED", 'N') = 'N'
ORDER BY T0."DocEntry" ASC;
```

---

## 3. Duplicate Prevention via `U_SAPID`
* **Compound Key Format:** `"{DocType}:{DocEntry}"` (e.g., `13:1054` for an A/R Invoice, `14:208` for an A/R Credit Memo).
* **Database Check:** Queries `@TNX_INV_HDR` to confirm whether a record with `U_SAPID = ?` has already been recorded.
* **Separation from Inbound AP:** A/R documents are tagged with `U_TYPE = 'AR'`. The duplicate check query specifically respects document type boundaries, ensuring that an A/R Invoice DocEntry 17 and an A/R Credit Memo DocEntry 17 do not collide.

---

## 4. Document Status Update
Once Taxilla processes the outbound document:
1. **Successful Clearance:**
   - `OINV.U_STATUS1` is updated to `'Success'`.
   - Taxilla transaction ID and clearance details are saved to user fields.
2. **Rejection / Validation Failure:**
   - `OINV.U_STATUS1` is updated to `'Failed'`.
   - `OINV.U_LASTERR` is populated with the Taxilla error message.
   - The document will be retried on the next cycle up to the configured retry threshold.
