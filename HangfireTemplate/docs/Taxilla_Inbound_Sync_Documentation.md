# Taxilla Inbound Sync — Technical Documentation

Related documents:
- [Web.config Reference](./Taxilla_WebConfig_Reference.md)
- [Taxilla Debugging Flowcharts & Monitoring](./Taxilla_Debugging_Flowcharts.md)

---

## 1. End-to-End Posting Workflow

Every 5 minutes, Hangfire triggers `APInvoiceSyncJob.SyncAllIncomingDocuments()` (`Services/APInvoiceSyncJob.cs:31`), which calls `TaxillaSyncManager.SyncAllIncomingDocuments()` (`Services/APINVOICE_SYNC.cs:418`).

| Step | What happens | `Class.Method` | `file:line` | Log step name | What is logged | What can fail |
|---|---|---|---|---|---|---|
| 1 | Hangfire schedules `"sync-all-incoming-ap-documents"` on `"*/5 * * * *"`. `[DisableConcurrentExecution(1800)]` prevents Hangfire overlap; `_syncSemaphore.Wait(0)` skips in-process overlap. | `Startup.Configuration` / `TaxillaSyncManager.SyncAllIncomingDocuments` | `Startup.cs:41-47`, `Services/APINVOICE_SYNC.cs:418,436-444` | `STARTUP`, `JOB_START`, `RUN_LOCK_BUSY`, `RUN_LOCK_ACQUIRED` | Worker/queue info, job ID, semaphore lock/skip | SQL Server unreachable; concurrent run skipped |
| 2 | Generates 8-char `RunId`, loads config once via `ITaxillaConfigProvider.LoadConfig()` (`@TNX_INVF` then `Web.config`), logs non-secret sources, and fetches OAuth2 bearer token. | `DefaultTaxillaConfigProvider.LoadConfig` / `TaxillaSyncManager.GetTaxillaAuthToken` | `Services/APINVOICE_SYNC.cs:62,450-476,2380-2454` | `HANA_CONFIG_QUERY`, `CONFIG_LOAD`, `RUN_START`, `TAXILLA_AUTH_START`, `TAXILLA_AUTH_OK`, `TAXILLA_AUTH_FAIL` | Query timing, config sources (no secrets), HTTP status, elapsed ms | Missing config setting, HANA error, Taxilla 401/5xx |
| 3 | Pages `instance-identifiers` (`fetchSize=100`, `status=SUCCESS`). For each document, fetches `transactions/INBOUND/{id}` for `FlowTransactionId` and `artifacts/transaction-stream` for UBL XML. | `TaxillaSyncManager.SyncAllIncomingDocuments`, `GetDocumentStatus`, `GetDocumentXmlStream`, `CallGetApi` | `Services/APINVOICE_SYNC.cs:496-530,715-805` | `LIST_PAGE`, `DOC_BEGIN`, `TAXILLA_HTTP_GET`, `DOC_STATUS_FETCH`, `DOC_XML_FETCH`, `PAGE_END` | Page number, URL, item count, `FlowTransactionId`, XML length, HTTP status, elapsed ms | Empty page, missing `FlowTransactionId`, empty XML, HTTP timeout |
| 4 | Checks `@TNX_INV_HDR` (`U_InstId` / `U_TransID`) for duplicates (first on `instanceIdentifier`, then on `FlowTransactionId`). Checks `App_Data\TaxillaRetryState.json` for backoff/exhaustion. | `TaxillaSyncManager.IsDocumentDuplicateInternal`, `CheckRetryEligibility` | `Services/APINVOICE_SYNC.cs:538-606,815-875,2120-2170` | `DOC_DUPLICATE_CHECK`, `DOC_RETRY_CHECK` | `isDuplicate`, `matchedKey`, `attempt`, `inBackoff`, `permanentlyFailed`, `nextRetryUtc` | HANA failure triggers failsafe `true` (skips doc); backoff defers doc |
| 5 | Parses XML via `XDocument.Parse` and detects `DocumentKind` (`Invoice` vs `CreditNote`) using `DetectDocumentKind`. | `TaxillaSyncManager.BuildUdoPayloadFromXml`, `DetectDocumentKind` | `Services/APINVOICE_SYNC.cs:1272-1356` | `DOC_KIND_DETECTED` | `kind` (`Invoice`/`CreditNote`), `detectedBy` | Malformed XML (`XmlException`) |
| 6 | Dispatches to `BuildInvoicePayload` or `BuildCreditNotePayload` -> `BuildCommonDocumentPayload`. Formats dates (`yyyy-MM-dd`, omitted if empty/invalid), numbers (`CultureInfo.InvariantCulture`), clamps only `NVARCHAR` fields, keeps `NCLOB` unlimited, sets `U_TYPE`, `U_DocType`, and optional `U_PROCSTS`. | `TaxillaSyncManager.BuildInvoicePayload`, `BuildCreditNotePayload`, `BuildCommonDocumentPayload` | `Services/APINVOICE_SYNC.cs:939-977,1358-1908` | `DOC_MAP` | `U_TYPE`, `U_DocType`, `U_InvType`, `U_PROCSTS`, line count, clamped fields, payload size | Invalid `TaxillaDocTypeCode` (warns & falls back to `AP`); 0 lines warning |
| 7 | Normalizes Service Layer URL, `POST /Login` (captures `B1SESSION` & `ROUTEID`, HTTP/1.1), rechecks duplicate, `POST /TNX_INV_UDO`, and `POST /Logout` in `finally`. | `TaxillaSyncManager.PostMappedUdoLiveAsync`, `CaptureServiceLayerCookies`, `TryLogoutServiceLayer` | `Services/APINVOICE_SYNC.cs:995-1143,2050-2105` | `SL_LOGIN_START`, `SL_LOGIN_OK`, `SL_LOGIN_FAIL`, `SL_DUPLICATE_RECHECK`, `SL_POST_START`, `SL_POST_OK`, `SL_POST_FAIL`, `SL_LOGOUT` | HTTP status, cookie presence (`yes/no`), `DocEntry`/`Code`, full `SL_POST_FAIL` evidence | Login 401/502, `POST` HTTP 400 `-1116` (unknown cause until live `ResponseBody` captured) |
| 8 | On success: clears retry state, increments `Processed`. On failure: records retry backoff in `TaxillaRetryState.json`, increments `Failed`, logs `DOC_RESULT`. Computes `ERROR`/`WARNING`/`SUCCESS` level and returns real summary to `APINVOICE.cs`. | `TaxillaSyncManager.SyncAllIncomingDocuments`, `FormatSyncSummary`, `APINVOICES.SyncAllIncomingDocuments` | `Services/APINVOICE_SYNC.cs:625-685,2271-2282`, `Services/APINVOICE.cs:29-54` | `DOC_RETRY_RECORDED`, `DOC_RESULT`, `RUN_END`, `APINVOICES_ENTRY`, `APINVOICES_EXIT` | Attempt/max, next retry UTC, final counts, elapsed ms | Retry file write error (suppressed safely) |

---

## 2. HTTP Call Sequence (No Secrets)

| Order | Target | Method | URL Pattern | Auth / Headers / Cookies |
|---|---|---|---|---|
| 1 | Taxilla OAuth2 | `POST` | `<TokenUrl>` (exact `@TNX_INVF.U_UTA` or `TaxillaTokenUrl`) | `Authorization: Basic <base64(clientId:secret)>`, `Content-Type: application/x-www-form-urlencoded`, body `grant_type=client_credentials` |
| 2 | Taxilla List | `GET` | `<BaseUrl>/accesspoint/v1/instance-identifiers?startDate=...&endDate=...&fetchSize=100&pagingState=1&status=SUCCESS` | `Authorization: Bearer <token>`, `Accept: application/json` |
| 3 | Taxilla Status | `GET` | `<BaseUrl>/accesspoint/v1/transactions/INBOUND/<instanceId>` | `Authorization: Bearer <token>` |
| 4 | Taxilla XML | `GET` | `<BaseUrl>/accesspoint/v1/artifacts/transaction-stream?transactionId=<flowTxId>` | `Authorization: Bearer <token>` |
| 5 | Service Layer Login | `POST` | `<ServiceLayerUrl>Login` | JSON body `{CompanyDB, UserName, Password}`; captures `B1SESSION` & `ROUTEID` into `CookieContainer` |
| 6 | Service Layer UDO | `POST` | `<ServiceLayerUrl><UdoEndpoint>` (default `TNX_INV_UDO`) | `CookieContainer` (`B1SESSION`, `ROUTEID`), JSON payload with `TNX_INV_DTLCollection` |
| 7 | Service Layer Logout | `POST` | `<ServiceLayerUrl>Logout` | `CookieContainer` (`B1SESSION`, `ROUTEID`), `Content-Length: 0` (always in `finally`) |

---

## 3. Sample UDO JSON Payload (Fake Data)

Endpoint: `POST <ServiceLayerUrl>TNX_INV_UDO`

```json
{
  "U_TYPE": "AP",
  "U_SenderId": "0235:1000684728",
  "U_SenderSch": "iso6523-actorid-upis",
  "U_RecvId": "0235:1002131702",
  "U_StdType": "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2",
  "U_TypeVers": "2.1",
  "U_InstId": "1002131702_ARINV_10007059",
  "U_DocType": "Invoice",
  "U_CrtDate": "2026-11-11T14:16:21",
  "U_CustID": "urn:peppol:pint:billing-1@ae-1",
  "U_ProfID": "urn:peppol:bis:billing",
  "U_ProfExec": "00000000",
  "U_InvNo": "1002131702_ARINV_10007059",
  "U_UUID": "1002131702_ARINV_10007059",
  "U_InvDate": "2026-11-11",
  "U_InvTime": "14:16:21",
  "U_DueDate": "2026-11-11",
  "U_InvType": "380",
  "U_Note": "This is Tax Invoice",
  "U_CurrCode": "AED",
  "U_BuyerRef": "1002131702_ARINV_10007059",
  "U_PerStart": "2026-11-11",
  "U_PerEnd": "2026-11-11",
  "U_SupEndpt": "1002131702",
  "U_SupEndSch": "0235",
  "U_SupName": "Sample Hospitality LLC",
  "U_CstEndpt": "100244835300003",
  "U_CstName": "Sample Supplier LLC",
  "U_ActDelDate": "2026-11-11",
  "U_DelStrt": "Al Garhoud",
  "U_DelCity": "Dubai",
  "U_DelCtry": "AE",
  "U_PymtCode": "10",
  "U_PymtText": "Credit transfer",
  "U_RemitId": "- Cash Basis -",
  "U_IBAN": "AE123456789012345678901",
  "U_PymtTerms": "- Cash Basis -",
  "U_SrcCurr": "AED",
  "U_TgtCurr": "AED",
  "U_CalcRate": 1.0,
  "U_TaxTotal": 6.0,
  "U_LineExt": 120.0,
  "U_TaxExcl": 120.0,
  "U_TaxIncl": 126.0,
  "U_AllowTot": 0.0,
  "U_ChrgTot": 0.0,
  "U_Prepaid": 0.0,
  "U_Rounding": 0.0,
  "U_DocTotal": 126.0,
  "U_TransID": "c9584272-e20a-48c7-9f60-50c465901338",
  "U_STATUS": "SUCCESS",
  "U_DOCSTATUS": "SUCCESS",
  "U_XML": "<StandardBusinessDocument>...</StandardBusinessDocument>",
  "TNX_INV_DTLCollection": [
    {
      "U_LineID": "1",
      "U_LineNote": "",
      "U_Quantity": 1.0,
      "U_UnitCode": "EA",
      "U_LineTotal": 120.0,
      "U_LineTax": 6.0,
      "U_LineAcct": "",
      "U_ItemDesc": "RENT FOR OFFICE 403",
      "U_ItemName": "RENT FOR OFFICE 403",
      "U_TaxCode": "S",
      "U_TaxPct": 5.0,
      "U_Price": 120.0,
      "U_BaseQty": 1.0,
      "U_DiscAmt": 0.0,
      "U_GrossPr": 120.0
    }
  ]
}
```
*(Note: When `TaxillaSetProcStatus` is `true`, `"U_PROCSTS": "N"` is also included on the header.)*

---

## 4. Field Mapping Table (`@TNX_INV_HDR` & `@TNX_INV_DTL`)

> **IMPORTANT — Party Mapping Direction:** The existing code intentionally maps XML `cac:AccountingCustomerParty` to `U_Sup*` UDFs and XML `cac:AccountingSupplierParty` to `U_Cst*` UDFs (`Services/APINVOICE_SYNC.cs:1563-1608`). **Confirm this inversion is intended** before changing it.

| UBL XML Path | JSON Property | SAP UDF Type / Size | Scope |
|---|---|---|---|
| Config `TaxillaDocTypeCode` (default `AP`) | `U_TYPE` | Alpha (`NVARCHAR(15)`) | Shared |
| `DocumentKind` (`Invoice` / `CreditNote`) | `U_DocType` | Alpha (`NVARCHAR(50)`) | Shared |
| `SBDH/Sender/Identifier` & `@Authority` | `U_SenderId`, `U_SenderSch` | Alpha (`100`, `50`) | Shared |
| `SBDH/Receiver/Identifier` | `U_RecvId` | Alpha (`100`) | Shared |
| `SBDH/DocumentIdentification/Standard`, `TypeVersion`, `InstanceIdentifier`, `CreationDateAndTime` | `U_StdType`, `U_TypeVers`, `U_InstId`, `U_CrtDate` | Alpha (`100`, `20`, `100`, `50`) | Shared |
| `cbc:CustomizationID`, `cbc:ProfileID`, `cbc:ProfileExecutionID` | `U_CustID`, `U_ProfID`, `U_ProfExec` | Alpha (`150`, `100`, `50`) | Shared |
| `cbc:ID`, `cbc:UUID` | `U_InvNo`, `U_UUID` | Alpha (`100`, `50`) | Shared |
| `cbc:IssueDate`, `cbc:IssueTime`, `cbc:DueDate`, `cbc:TaxPointDate` | `U_InvDate`, `U_InvTime`, `U_DueDate`, `U_TaxDate` | Date (`D`), Alpha (`20`), Date (`D`), Date (`D`) | Shared |
| `cbc:InvoiceTypeCode` | `U_InvType` | Alpha (`20`) | **Invoice-only** |
| `cbc:CreditNoteTypeCode` | `U_InvType` | Alpha (`20`) | **CreditNote-only** |
| `cbc:Note` | `U_Note` | Memo (`NCLOB`, unlimited) | Shared |
| `cbc:DocumentCurrencyCode`, `cbc:TaxCurrencyCode`, `cbc:AccountingCost`, `cbc:BuyerReference` | `U_CurrCode`, `U_TaxCurr`, `U_AcctCost`, `U_BuyerRef` | Alpha (`10`, `10`, `100`, `100`) | Shared |
| `cac:InvoicePeriod` (`StartDate`, `EndDate`, `Description`) | `U_PerStart`, `U_PerEnd`, `U_PerDesc` | Date (`D`), Date (`D`), Alpha (`100`) | Shared |
| `cac:OrderReference` (`ID`, `SalesOrderID`), `Despatch/Receipt/Statement/Project/Originator/ContractDocumentReference/cbc:ID` | `U_POref`, `U_SOref`, `U_DespatchRf`, `U_ReceiptRf`, `U_StateRf`, `U_ProjRf`, `U_OrigRf`, `U_ContRf` | Alpha (`100` each) | Shared |
| `cac:AccountingCustomerParty/cac:Party/...` | `U_SupEndpt`, `U_SupEndSch`, `U_SupId`, `U_SupTradNm`, `U_SupStrt`, `U_SupStrt2`, `U_SupCity`, `U_SupPost`, `U_SupSub`, `U_SupCtry`, `U_SupVAT`, `U_SupTaxSch`, `U_SupName`, `U_SupCmpId`, `U_SupCntNm`, `U_SupCntPh`, `U_SupCntEm` | Alpha (`10..254`) | Shared |
| `cac:AccountingSupplierParty/cac:Party/...` | `U_CstEndpt`, `U_CstEndSch`, `U_CstId`, `U_CstTradNm`, `U_CstStrt`, `U_CstStrt2`, `U_CstCity`, `U_CstPost`, `U_CstSub`, `U_CstCtry`, `U_CstVAT`, `U_CstTaxSch`, `U_CstName`, `U_CstCmpId`, `U_CstCntNm`, `U_CstCntPh`, `U_CstCntEm` | Alpha (`10..254`) | Shared |
| `cac:PayeeParty/...` | `U_PayeeId`, `U_PayeeName`, `U_PayeeCmpId` | Alpha (`100`, `254`, `50`) | Shared |
| `cac:Delivery/cbc:ActualDeliveryDate`, `cac:Delivery/cac:DeliveryLocation/...` | `U_ActDelDate`, `U_DelLocId`, `U_DelStrt`, `U_DelCity`, `U_DelCtry` | Date (`D`), Alpha (`100`, `150`, `100`, `10`) | Shared |
| `cac:PaymentMeans/...`, `cac:PayeeFinancialAccount/...`, `cac:FinancialInstitutionBranch/cbc:ID` | `U_PymtMeansId`, `U_PymtCode`, `U_PymtText`, `U_RemitId`, `U_IBAN`, `U_AccName`, `U_BICBranch` | Alpha (`20..254`) | Shared |
| `cac:PaymentTerms/cbc:Note` | `U_PymtTerms` | Memo (`NCLOB`, unlimited) | Shared |
| `cac:TaxExchangeRate/...`, `cac:TaxTotal/cbc:TaxAmount`, `cac:LegalMonetaryTotal/...` | `U_SrcCurr`, `U_TgtCurr`, `U_CalcRate`, `U_TaxTotal`, `U_LineExt`, `U_TaxExcl`, `U_TaxIncl`, `U_AllowTot`, `U_ChrgTot`, `U_Prepaid`, `U_Rounding`, `U_DocTotal` | Alpha (`10`), Float (`DECIMAL(21)`) | Shared |
| `FlowTransactionId`, `Status`, `"SUCCESS"`, raw XML | `U_TransID`, `U_STATUS`, `U_DOCSTATUS`, `U_XML` | Alpha (`100`), Memo (`NCLOB` x3) | Shared |
| `BuyerCustomerParty/.../ID`, `AccountingSupplierParty/.../ID`, optional `TaxillaSetProcStatus` | `U_Beneficiay`, `U_Principal`, `U_PROCSTS` | Alpha (`50`, `50`, `N` if enabled) | Shared |
| `cac:InvoiceLine` / `cac:CreditNoteLine` | `TNX_INV_DTLCollection` | Child UDO Collection | `InvoiceLine` / `CreditNoteLine` |
| `cbc:ID`, `cbc:Note`, `cbc:LineExtensionAmount`, `cbc:AccountingCost`, `ItemPriceExtension/TaxTotal/TaxAmount`, `InvoicePeriod` | `U_LineID`, `U_LineNote`, `U_LineTotal`, `U_LineTax`, `U_LineAcct`, `U_LinePerSt`, `U_LinePerEn` | Alpha (`50`, `254`), Float, Float, Alpha (`100`), Date (`D` x2) | Shared on line |
| `cbc:InvoicedQuantity` (`@unitCode`) | `U_Quantity`, `U_UnitCode` | Float (`DECIMAL(21)`), Alpha (`20`) | **Invoice-only** |
| `cbc:CreditedQuantity` (`@unitCode`) | `U_Quantity`, `U_UnitCode` | Float (`DECIMAL(21)`), Alpha (`20`) | **CreditNote-only** |
| `cac:Item/...`, `cac:ClassifiedTaxCategory/...`, `cac:Price/...` | `U_ItemDesc`, `U_ItemName`, `U_BuyItemC`, `U_ItemCode`, `U_StdItemC`, `U_SrvAcctC`, `U_OriginCt`, `U_NatCode`, `U_ItemClass`, `U_TaxCode`, `U_TaxPct`, `U_ExemptCd`, `U_ExemptTxt`, `U_Price`, `U_BaseQty`, `U_DiscAmt`, `U_GrossPr` | Alpha (`10..254`), `U_ExemptTxt` (`NCLOB`), Float (`DECIMAL(21)`) | Shared on line |

---

## 5. How Invoice and Credit Note Are Separated

1. **`DetectDocumentKind(XDocument)`** (`Services/APINVOICE_SYNC.cs:1296-1356`) checks in exact order:
   1. Root or direct child element local name (`CreditNote` vs `Invoice`).
   2. UBL namespace (`urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2` vs `Invoice-2`).
   3. SBDH `DocumentIdentification/Type` or `Standard` containing `CreditNote` or `Invoice`.
2. **`BuildUdoPayloadFromXml`** dispatches to `BuildInvoicePayload` (`Services/APINVOICE_SYNC.cs:1358`) or `BuildCreditNotePayload` (`Services/APINVOICE_SYNC.cs:1408`), both sharing `ParseSbdhMetadata` and `BuildCommonDocumentPayload`.
3. **HANA Querying:**
   ```sql
   -- List A/P Invoices from Taxilla inbound
   SELECT * FROM "@TNX_INV_HDR" WHERE "U_TYPE" = 'AP' AND "U_DocType" = 'Invoice';

   -- List A/P Credit Memos from Taxilla inbound
   SELECT * FROM "@TNX_INV_HDR" WHERE "U_TYPE" = 'AP' AND "U_DocType" = 'CreditNote';
   ```
   - **Legacy data note:** 120 older `@TNX_INV_HDR` rows have blank `U_TYPE` (110 Invoice, 10 CreditNote) and no `U_PROCSTS`, so add-on queries should use `IFNULL("U_TYPE", '')` / `IFNULL("U_PROCSTS", 'N')`.
   - **SAP display label note:** In SAP `UFD1`, the display descriptions for `AR` and `AP` are swapped (`AR` displays `"A/P Invoice"`, `AP` displays `"A/R Invoice"`). The stored code (`"AP"`) is what matters.
   - **Test data note:** No Credit Note XML sample exists in the repo for `1002131702_ARCRN_17`; the Credit Note test XML in `HangfireTemplate.Tests\Program.cs` is modeled on the two invoice samples (`1002131702_ARINV_10007059` and `1002131702_ARINV_10001580`).

### Worked Examples

| Field | `1002131702_ARINV_10007059` | `1002131702_ARINV_10001580` | `1002131702_ARCRN_17` (modeled) |
|---|---|---|---|
| `U_TYPE` | `"AP"` | `"AP"` | `"AP"` |
| `U_DocType` | `"Invoice"` | `"Invoice"` | `"CreditNote"` |
| `U_InvType` | `"380"` (`cbc:InvoiceTypeCode`) | `"380"` (`cbc:InvoiceTypeCode`) | `"381"` (`cbc:CreditNoteTypeCode`) |
| Line / Qty element | `cac:InvoiceLine` / `cbc:InvoicedQuantity` | `cac:InvoiceLine` / `cbc:InvoicedQuantity` | `cac:CreditNoteLine` / `cbc:CreditedQuantity` |
| `U_DocTotal` | `126.0` | `7875.0` | `105.0` |

---

## 6. Architecture & Flow Diagrams

### 6.1 End-to-End Flow

```mermaid
flowchart TD
    HF["Hangfire Cron */5 * * * *"] --> Lock{"Semaphore<br/>acquired?"}
    Lock -- "No" --> Busy["Log RUN_LOCK_BUSY & return WARNING"]
    Lock -- "Yes" --> Cfg["LoadConfig() once"]
    Cfg --> Auth["GetTaxillaAuthToken()"]
    Auth -- "Empty" --> AuthErr["Log TAXILLA_AUTH_FAIL & return ERROR"]
    Auth -- "OK" --> Page["GET instance-identifiers page"]
    Page --> DocLoop["For each instanceIdentifier"]
    DocLoop --> Dup{"IsDocumentDuplicate<br/>in @TNX_INV_HDR?"}
    Dup -- "Yes" --> Skip["Clear retry, Skipped++"]
    Dup -- "No" --> RetryChk{"CheckRetryEligibility"}
    RetryChk -- "Exhausted / InBackoff" --> Defer["Exhausted++ or Deferred++"]
    RetryChk -- "Eligible" --> StatusXml["GET status & XML stream"]
    StatusXml --> Kind["DetectDocumentKind()"]
    Kind -- "Invoice" --> InvBld["BuildInvoicePayload()"]
    Kind -- "CreditNote" --> CrnBld["BuildCreditNotePayload()"]
    InvBld --> SL["SL Login -> Recheck -> POST TNX_INV_UDO -> Logout"]
    CrnBld --> SL
    SL -- "OK" --> Ok["Clear retry, Processed++"]
    SL -- "Fail" --> Fail["RecordRetryFailure, Failed++, SL_POST_FAIL"]
    Skip --> Summary["FormatSyncSummary & RUN_END"]
    Defer --> Summary
    Ok --> Summary
    Fail --> Summary
```

**Legend:** Shows the single-run lifecycle inside `TaxillaSyncManager.SyncAllIncomingDocuments`, from Hangfire trigger through per-document duplicate/retry checks, split builders, Service Layer POST, and final summary.

### 6.2 Invoice vs. Credit Note Separation

```mermaid
flowchart TD
    Xml["Parsed XDocument"] --> ElCheck{"Root/body element<br/>name?"}
    ElCheck -- "CreditNote" --> Crn["DocumentKind.CreditNote"]
    ElCheck -- "Invoice" --> Inv["DocumentKind.Invoice"]
    ElCheck -- "Other" --> NsCheck{"UBL Namespace<br/>CreditNote-2 / Invoice-2?"}
    NsCheck -- "CreditNote-2" --> Crn
    NsCheck -- "Invoice-2" --> Inv
    NsCheck -- "Other" --> SbdhCheck{"SBDH Type/Standard<br/>contains CreditNote?"}
    SbdhCheck -- "Yes" --> Crn
    SbdhCheck -- "No" --> Inv

    Inv --> BInv["BuildInvoicePayload()<br/>InvoiceTypeCode, InvoiceLine, InvoicedQuantity"]
    Crn --> BCrn["BuildCreditNotePayload()<br/>CreditNoteTypeCode, CreditNoteLine, CreditedQuantity"]
    BInv --> Shared["BuildCommonDocumentPayload()<br/>U_TYPE='AP', U_DocType, shared header/lines"]
    BCrn --> Shared
```

**Legend:** Reflects `DetectDocumentKind(XDocument)` (`Services/APINVOICE_SYNC.cs:1296-1356`) and dispatching in `BuildUdoPayloadFromXml`.

### 6.3 Service Layer Posting Sequence

```mermaid
sequenceDiagram
    participant HF as Hangfire Job
    participant Sync as TaxillaSyncManager
    participant Tax as Taxilla API
    participant DB as SAP HANA
    participant SL as SAP Service Layer
    participant Log as TenXLogger

    HF->>Sync: SyncAllIncomingDocuments()
    Sync->>DB: SELECT @TNX_INVF (1st row)
    Sync->>Tax: POST TokenUrl (Basic Auth)
    Tax-->>Sync: access_token
    Sync->>Tax: GET instance-identifiers, status, XML
    Sync->>DB: Duplicate check (@TNX_INV_HDR)
    Sync->>SL: POST /Login (CompanyDB, User, Password)
    SL-->>Sync: B1SESSION + ROUTEID cookies
    Sync->>DB: Recheck duplicate before POST
    Sync->>SL: POST /TNX_INV_UDO (JSON + cookies)
    alt HTTP 200/201
        SL-->>Sync: DocEntry / Code
        Sync->>Log: SL_POST_OK
    else HTTP 400 (-1116) / 5xx
        SL-->>Sync: Error JSON body
        Sync->>Log: SL_POST_FAIL (sanitized payload + ResponseBody)
    end
    Sync->>SL: POST /Logout (finally)
```

**Legend:** Sequence of external calls for one sync run. `Logout` always executes in `finally` regardless of `POST` outcome.

### 6.4 Retry & Exponential Backoff State Diagram

```mermaid
stateDiagram-v2
    [*] --> Eligible
    Eligible --> Attempt_n: Picked up in sync run
    Attempt_n --> Cleared: SL_POST_OK or Duplicate found
    Attempt_n --> Failed: Exception / Missing FlowTx / Empty XML
    Failed --> InBackoff: AttemptCount < MaxRetryAttempts (5)<br/>Delay = min(60, 5 * 2^(n-1)) min (5, 10, 20, 40m)
    InBackoff --> Eligible: UtcNow >= NextRetryUtc
    Failed --> PermanentlyFailed: AttemptCount >= MaxRetryAttempts (5)
    PermanentlyFailed --> Cleared: Manual removal or doc appears in @TNX_INV_HDR
    Cleared --> [*]
```

**Legend:** Backoff state is persisted per `instanceIdentifier` in `App_Data\TaxillaRetryState.json` (`Services/APINVOICE_SYNC.cs:2120-2269`).

### 6.5 Configuration Precedence

See [Web.config Reference — Precedence Flowchart](./Taxilla_WebConfig_Reference.md#2-taxilla-configuration-precedence).
