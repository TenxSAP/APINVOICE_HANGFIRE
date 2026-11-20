# AP Party Inversion Fix & Deployment Runbook

**Document Classification:** Technical Engineering Report & Operator Runbook  
**Target Solution:** `HangfireTemplate -MOBH`  
**Root Cause Category:** Stale Running Binaries in Production IIS + Missing Pre-POST Party Assertions  
**Cutover Date:** 2026-11-19  

---

## 1. Root Cause Analysis

### The Problem
Even after updating the repository source code to use `ResolveParties_NoSwap`, newly ingested Inbound AP documents continued to be stored in `@TNX_INV_HDR` with Supplier and Customer inverted:
- Inbound AP XML: `<AccountingSupplierParty>` = Company A (e.g. Hospitality), `<AccountingCustomerParty>` = Company B (e.g. Real Estate).
- Stored `@TNX_INV_HDR` row: `U_SupName` = Company B (Real Estate) and `U_CstName` = Company A (Hospitality). Address, telephone, email, and party identifiers were similarly inverted.
- The A/P Invoice Reconciliation screen in SAP Business One displayed the Buyer as the Seller because it reads `T0."U_SupName"` (`RECONC.vb:469`, `RECONSELECTION.vb:61`).

### The Double Root Cause

#### 1. Stale Running Binaries in IIS (Empirically Proven)
The running IIS application pool for `HANGFIREMULTIPLE` was executing a stale, pre-compiled binary:
- **Deployed IIS DLL:** `C:\inetpub\wwwroot\HANGFIREMULTIPLE\bin\HangfireTemplate.dll`  
  - File Size: **313,344 bytes**  
  - SHA256: `2f5490eb3668feb9df80eedaf47ab56bf985e3d788e8cbdc08172626f4dfc231`  
  - Contains `AP_PARTY_MODE`: **False**
- **Legacy Fallback IIS DLL:** `C:\inetpub\wwwroot\APINVOICEHANGFIRE\bin\HangfireTemplate.dll`  
  - File Size: **111,104 bytes** (Dated 2026-08-25)  
  - Contains `ResolveParties_NoSwap`: **False** (Active Legacy Swapping)
- **Active Workspace DLL:** `C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\HangfireTemplate\bin\HangfireTemplate.dll`  
  - File Size: **330,240 bytes**  
  - Contains `ResolveParties_NoSwap`: **True**  
  - Contains `AP_PARTY_MODE`: **True**

**Conclusion:** The previous fix was built only in the development workspace. Because deployment to IIS was strictly forbidden without manual intervention, IIS continued running the stale binary from `C:\inetpub\wwwroot\HANGFIREMULTIPLE`. When operators deleted rows and triggered sync, the running IIS service re-executed the old code.

#### 2. Absence of Fail-Safe Pre-POST Guard
The C# mapping pipeline lacked a pre-POST assertion guard before sending the UDO payload to SAP Service Layer. If a misconfiguration or stale binary was active, inverted party payloads were posted without detection.

---

## 2. Implemented Code Fixes

### 1. `APPartyMode` Setting & Constant (`APINVOICE_SYNC.cs:587-588`)
Added an explicit configuration constant and property:
```csharp
public const string DefaultAPPartyMode = "NoSwap";
public static string APPartyMode => GetConfigString("APPartyMode", DefaultAPPartyMode);
```

### 2. Strict Party Mapping & Boundary Warnings (`APINVOICE_SYNC.cs:2553-2565`)
Enforced that `AccountingSupplierParty` always maps to `U_Sup*` and `AccountingCustomerParty` always maps to `U_Cst*`:
- SBDH Sender/Receiver (`U_SenderId`/`U_RecvId`), TRNs, tenant identity, and partner lookups **never** alter party assignment.
- If customer party is missing in XML, logs warning `PARTY_CUSTOMER_MISSING` and leaves `U_Cst*` empty without crashing.
- If supplier party is missing in XML, logs warning `PARTY_SUPPLIER_MISSING` and leaves `U_Sup*` empty without crashing.

### 3. Identical TRN Guard (`APINVOICE_SYNC.cs:2620-2628`)
When both supplier and customer share the same TRN (as in intercompany transactions), the engine logs a structured warning once per document and maintains strict XML node sides:
```csharp
if (!string.IsNullOrWhiteSpace(supVAT) && !string.IsNullOrWhiteSpace(cstVAT) &&
    string.Equals(supVAT.Trim(), cstVAT.Trim(), StringComparison.OrdinalIgnoreCase))
{
    TenXLogger.Warn("TaxillaSync", sbdh?.InstId ?? "-", "-", "-", "PARTY_SAME_TRN",
        $"Supplier TRN and Customer TRN are identical ({supVAT.Trim()}). Maintaining strict XML node sides without reassigning.");
}
```

### 4. Pre-POST Fail-Safe Assertion (`APINVOICE_SYNC.cs:1683-1715`)
Immediately before sending the UDO payload via HTTP POST to SAP Service Layer, the engine parses the raw XML and validates that `U_SupName` equals the XML supplier name and `U_CstName` equals the XML customer name. If inverted:
- Logs `ERROR PARTY_ASSERT_FAILED`.
- Aborts posting for that document to prevent database corruption.

### 5. Startup & Dashboard BUILD_INFO Tracking
- **`Startup.cs:474-477`**: Emits `BUILD_INFO version=<version> built=<timestamp> apPartyMode=NoSwap` and `AP_PARTY_MODE apPartyMode=NoSwap` upon application startup.
- **`Views\Shared\_Layout.cshtml:164-166`**: Displays a prominent `BUILD_INFO` badge in the dashboard footer showing the running assembly version, compilation timestamp, and active `apPartyMode`.

---

## 3. Before vs. After Mapping Table (Fake Sample Document)

### Sample Document Details
- **SBDH Sender:** `0235:000000000000001` (Supplier Endpoint)
- **SBDH Receiver:** `0235:000000000000002` (Customer Endpoint)
- **AccountingSupplierParty:** `Company A Supplier LLC`, TRN `000000000000001`, Address `Supplier Street 1, Dubai`, Contact `John Supplier (+97140000001)`
- **AccountingCustomerParty:** `Company B Customer FZ-LLC`, TRN `000000000000001` (Same TRN!), Address `Customer Avenue 2, Abu Dhabi`, Contact `Jane Customer (+97120000002)`

| Column Name | Stored by Legacy Bug / Stale DLL | Stored by Fixed Engine (`NoSwap`) | XML Node Source | Status |
|---|---|---|---|:---:|
| `U_TYPE` | `AP` | `AP` | Config docTypeCode | CORRECT |
| `U_SenderId` | `0235:000000000000001` | `0235:000000000000001` | SBDH Sender | CORRECT |
| `U_RecvId` | `0235:000000000000002` | `0235:000000000000002` | SBDH Receiver | CORRECT |
| `U_SupName` | `Company B Customer FZ-LLC` *(Wrong)* | `Company A Supplier LLC` | `AccountingSupplierParty` | **FIXED** |
| `U_SupVAT` | `000000000000001` | `000000000000001` | `AccountingSupplierParty` | **FIXED** |
| `U_SupEndpt` | `CST-ENDPT-002` *(Wrong)* | `SUP-ENDPT-001` | `AccountingSupplierParty` | **FIXED** |
| `U_SupStrt` | `Customer Avenue 2` *(Wrong)* | `Supplier Street 1` | `AccountingSupplierParty` | **FIXED** |
| `U_SupCity` | `Abu Dhabi` *(Wrong)* | `Dubai` | `AccountingSupplierParty` | **FIXED** |
| `U_SupCntNm` | `Jane Customer` *(Wrong)* | `John Supplier` | `AccountingSupplierParty` | **FIXED** |
| `U_SupCntPh` | `+97120000002` *(Wrong)* | `+97140000001` | `AccountingSupplierParty` | **FIXED** |
| `U_SupCntEm` | `customer@example.invalid` *(Wrong)* | `supplier@example.invalid` | `AccountingSupplierParty` | **FIXED** |
| `U_CstName` | `Company A Supplier LLC` *(Wrong)* | `Company B Customer FZ-LLC` | `AccountingCustomerParty` | **FIXED** |
| `U_CstVAT` | `000000000000001` | `000000000000001` | `AccountingCustomerParty` | **FIXED** |
| `U_CstEndpt` | `SUP-ENDPT-001` *(Wrong)* | `CST-ENDPT-002` | `AccountingCustomerParty` | **FIXED** |
| `U_CstStrt` | `Supplier Street 1` *(Wrong)* | `Customer Avenue 2` | `AccountingCustomerParty` | **FIXED** |
| `U_CstCity` | `Dubai` *(Wrong)* | `Abu Dhabi` | `AccountingCustomerParty` | **FIXED** |
| `U_CstCntNm` | `John Supplier` *(Wrong)* | `Jane Customer` | `AccountingCustomerParty` | **FIXED** |
| `U_CstCntPh` | `+97140000001` *(Wrong)* | `+97120000002` | `AccountingCustomerParty` | **FIXED** |
| `U_CstCntEm` | `supplier@example.invalid` *(Wrong)* | `customer@example.invalid` | `AccountingCustomerParty` | **FIXED** |

---

## 4. Operator Deployment Runbook

### Step 1: Deploy New Build to IIS
1. Stop the IIS Application Pool:
   ```cmd
   %windir%\system32\inetsrv\appcmd.exe stop apppool /apppool.name:"HANGFIREMULTIPLE"
   ```
2. Copy compiled binaries from the release build:
   - Source: `C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\HangfireTemplate\bin\*`
   - Destination: `C:\inetpub\wwwroot\HANGFIREMULTIPLE\bin\`
3. Start the IIS Application Pool:
   ```cmd
   %windir%\system32\inetsrv\appcmd.exe start apppool /apppool.name:"HANGFIREMULTIPLE"
   ```
4. Verification:
   - Navigate to the dashboard at `http://localhost/` and check the footer badge:  
     `BUILD_INFO version=1.0.0.0 built=2026-11-19 ... apPartyMode=NoSwap`
   - Inspect log: `AP_PARTY_MODE apPartyMode=NoSwap` must be present.

### Step 2: Remediate or Delete Corrupt AP Rows for Re-ingestion

#### READ-ONLY SELECT to list affected documents:
```sql
-- READ-ONLY: Identify corrupted AP documents in @TNX_INV_HDR
SELECT 
    T0."DocEntry",
    T0."U_InvNo",
    T0."U_InstId",
    T0."CreateDate",
    T0."U_SupName" AS "Current_U_SupName_Wrong",
    T0."U_CstName" AS "Current_U_CstName_Wrong",
    T0."U_SupVAT",
    T0."U_CstVAT",
    T0."U_DocTotal"
FROM "@TNX_INV_HDR" T0
WHERE T0."U_TYPE" = 'AP'
  AND T0."CreateDate" < '2026-11-20'
ORDER BY T0."DocEntry" DESC;
```

#### Safe DELETE Template for Re-ingestion (Requires Manual Confirmation):
```sql
-- =========================================================================
-- TEMPLATE: Delete corrupted AP records to allow clean re-ingestion
-- NOTE: Replace CHANGE_ME with target tenant's specific DocEntry / InstId
-- =========================================================================
DO
BEGIN
    -- 1. Create safety backup
    CREATE TABLE "@TNX_INV_HDR_DEL_BAK_20261119" AS 
    SELECT * FROM "@TNX_INV_HDR" 
    WHERE "U_TYPE" = 'AP' AND "DocEntry" IN (CHANGE_ME_DOCENTRY_LIST);

    CREATE TABLE "@TNX_INV_DTL_DEL_BAK_20261119" AS 
    SELECT * FROM "@TNX_INV_DTL" 
    WHERE "DocEntry" IN (CHANGE_ME_DOCENTRY_LIST);

    -- 2. Delete child lines first
    DELETE FROM "@TNX_INV_DTL" 
    WHERE "DocEntry" IN (CHANGE_ME_DOCENTRY_LIST);

    -- 3. Delete header records
    DELETE FROM "@TNX_INV_HDR" 
    WHERE "DocEntry" IN (CHANGE_ME_DOCENTRY_LIST);

    -- SAFETY: Change ROLLBACK to COMMIT WORK only after verifying row counts!
    ROLLBACK WORK;
END;
```

### Step 3: Post-Ingestion Verification SELECT
After re-ingesting the documents with the new service, run the following verification query:
```sql
SELECT 
    T0."DocEntry",
    T0."U_InvNo",
    T0."U_SupName" AS "Seller_Name",
    T0."U_CstName" AS "Buyer_Name",
    RIGHT(T0."U_SupVAT", 4) AS "SupVAT_Last4",
    RIGHT(T0."U_CstVAT", 4) AS "CstVAT_Last4",
    T0."U_SenderId",
    T0."U_RecvId"
FROM "@TNX_INV_HDR" T0
WHERE T0."U_TYPE" = 'AP'
ORDER BY T0."DocEntry" DESC;
```

**Expected Result:**
- `Seller_Name` holds the Supplier (`Company A Supplier LLC`).
- `Buyer_Name` holds the Customer (`Company B Customer FZ-LLC`).
- In the SAP Business One **A/P Invoice Reconciliation** screen, the `Seller Name` column displays `Company A Supplier LLC` matching the XML.
