# Developer Technical Reference: Inbound AP E-Invoice Synchronization Engine

## 1. Engine Mission & Workflow
The AP Inbound engine (`TaxillaSyncManager` in `HangfireTemplate\Services\APINVOICE_SYNC.cs`) connects to the Taxilla Cloud API, retrieves pending supplier invoices, validates electronic document structures, and posts records into SAP Business One User-Defined Objects (`@TNX_INV_HDR` and `@TNX_INV_DTL`).

```
+---------------------------------------------------------------------------------------------------+
|                                  AP INBOUND DATA FLOW PIPELINE                                    |
+---------------------------------------------------------------------------------------------------+
|  1. Authenticate with Taxilla API (/oauth/token) -> In-Memory Token Cache                        |
|  2. Query Inbound Documents (/inbound/documents) -> Batch of UBL 2.1 XML Documents                |
|  3. Parse StandardBusinessDocumentHeader (SBDH) -> Sender, Receiver, InstanceIdentifier           |
|  4. Validate cbc:UUID format (RFC 4122 Regex) -> Emit warning if DocNum or missing; keep raw XML|
|  5. Check Duplicate in @TNX_INV_HDR (U_InstId, U_TransID) -> Skip in 0ms if already present       |
|  6. Direct Party Mapping (ResolveParties_NoSwap) -> Supplier -> U_Sup*, Customer -> U_Cst*       |
|  7. Construct UDO JSON Payload (Header @TNX_INV_HDR + Lines TNX_INV_DTLCollection)                |
|  8. Authenticate with SAP Service Layer (/b1s/v1/Login) -> Validate Session CompanyDB            |
|  9. POST UDO to Service Layer (/b1s/v1/TNX_INV_UDO) -> Retain DocEntry upon HTTP 201 Created      |
| 10. Acknowledge Receipt with Taxilla (/inbound/acknowledge) -> Document marked complete           |
+---------------------------------------------------------------------------------------------------+
```

---

## 2. Authentication & Token Caching
* **Endpoint:** `POST {TaxillaBaseUrl}/oauth/token`
* **Credentials:** Read from `TaxillaClientId` and `TaxillaClientSecret`.
* **Caching:** The token is cached in-memory with a safety expiry buffer (5 minutes before actual token expiry). If a call returns HTTP 401 Unauthorized, the cache is invalidated and a fresh token is requested automatically.

---

## 3. Party Mapping Architecture: Direct No-Swap Invariant

### Historical Defect vs. Current Implementation
* **The Legacy Defect:** Earlier versions of the service assumed that because the document was an "inbound AP" document, the XML supplier party should be swapped into customer fields and customer into supplier fields. This resulted in the tenant company appearing as the seller in the SAP A/P Invoice Reconciliation screen.
* **Current Implementation (`APINVOICE_SYNC.cs:2640-2645`):**
  Party resolution is governed strictly by `ResolveParties_NoSwap`:
  ```csharp
  ResolveParties_NoSwap(xmlSupplierPartyNode, xmlCustomerPartyNode, isOutbound, out var supPartyNode, out var cstPartyNode);
  ```
* **The Invariant:**
  - `AccountingSupplierParty` $\rightarrow$ Always maps to `U_Sup*` columns (`U_SupName`, `U_SupVAT`, `U_SupStrt`, `U_SupCity`, `U_SupCntEm`, etc.).
  - `AccountingCustomerParty` $\rightarrow$ Always maps to `U_Cst*` columns (`U_CstName`, `U_CstVAT`, `U_CstStrt`, `U_CstCity`, `U_CstCntEm`, etc.).
  - SBDH `Sender` / `Receiver`, TRNs, tenant company identity, and party names **NEVER alter or reverse the party sides**.

---

## 4. UUID Validation & Non-Destructive Logging
* **Location:** `APINVOICE_SYNC.cs:2593-2605`
* **Format Requirement:** UAE PINT requires an RFC 4122 v4 UUID (36 characters, 8-4-4-4-12 hex).
* **Regex Engine:**
  ```csharp
  private static readonly Regex Rfc4122UuidRegex = new Regex(
      @"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$",
      RegexOptions.Compiled);
  ```
* **Validation Behavior:**
  1. If `<cbc:UUID>` is missing or empty: emits `WARN UUID_MISSING docRef=<InstanceId>`.
  2. If `<cbc:UUID>` is present but is not an RFC 4122 UUID (e.g. holds the invoice number `1000684728_ARINV_10001596`): emits `WARN UUID_INVALID_FORMAT docRef=<InstanceId> value=<val>`.
  3. **Data Preservation:** The document is **never rejected or skipped**. The raw value is persisted into `@TNX_INV_HDR.U_UUID` exactly as received from XML.

---

## 5. Duplicate Prevention Mechanics
To ensure idempotent re-runs, the engine checks for existing records before posting to SAP Service Layer:
* **Query:**
  ```sql
  SELECT "U_InstId", "U_TransID" 
  FROM "@TNX_INV_HDR" 
  WHERE UPPER(TRIM("U_InstId")) IN ('...')
  ```
* **Matching Fields:** Matches against SBDH `InstanceIdentifier` (`U_InstId`) and Taxilla transaction ID (`U_TransID`).
* **Handling:** If a match is found, the engine logs `DOC_SKIP_DUPLICATE` and skips posting, preventing duplicate liability in SAP B1.

---

## 6. Service Layer Posting & Retry Machine
* **Endpoint:** `POST {ServiceLayerUrl}/b1s/v1/TNX_INV_UDO`
* **Retry Machine:** If posting fails due to a network glitch or Service Layer lock:
  - Error details and attempt count are recorded in `App_Data/{TenantId}/TaxillaRetryState.json`.
  - Exponential backoff is calculated (base: 5 minutes, max: 60 minutes).
  - Documents are re-evaluated on subsequent cycles until maximum retry attempts (5) are exhausted.
