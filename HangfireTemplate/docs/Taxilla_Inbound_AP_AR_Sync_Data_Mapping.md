# Taxilla Inbound AP/AR Document Sync — Data Mapping & Payloads

## 1. Document Type Detection & Routing

`TaxillaSyncManager.BuildUdoPayloadFromXml` calls `DetectDocumentKind` (`Services\APINVOICE_SYNC.cs`) to classify the UBL XML as `DocumentKind.Invoice` or `DocumentKind.CreditNote` using:
1. Root / child element local names (`CreditNote` vs. `Invoice`).
2. UBL 2.1 namespaces (`urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2` vs. `urn:oasis:names:specification:ubl:schema:xsd:Invoice-2`).
3. SBDH `DocumentIdentification/Type` or `DocumentIdentification/Standard` (`Services\APINVOICE_SYNC.cs:1351-1376`).

Both branches delegate to `BuildCommonDocumentPayload` (`Services\APINVOICE_SYNC.cs:1507-1909`).

---

## 2. Complete Field Mapping Table

### 2.1 SBDH & Header Fields (`@TNX_INV_HDR`)

| Source XML Element / Source | XML Namespace | Source Value | Target UDO Field | Transformation | Required / Optional |
|---|---|---|---|---|---|
| Config `TaxillaDocTypeCode` | N/A (Config) | `AP` or `AR` | `U_TYPE` | Uppercase, fallback `AP`, clamped to 15 chars | Required (default `AP`) |
| `DetectDocumentKind()` | N/A (Logic) | `Invoice` / `CreditNote` | `U_DocType` | `"CreditNote"` if `CreditNote`, else `"Invoice"` | Required |
| `Sender/Identifier` | `sbdhNs` | Sender participant ID | `U_SenderId` | Clamped via `HeaderFieldMaxLengths` | Optional |
| `Sender/Identifier/@Authority` | `sbdhNs` | Scheme authority | `U_SenderSch` | Clamped via `HeaderFieldMaxLengths` | Optional |
| `Receiver/Identifier` | `sbdhNs` | Receiver participant ID | `U_RecvId` | Clamped via `HeaderFieldMaxLengths` | Optional |
| `DocumentIdentification/Standard` | `sbdhNs` | UBL standard | `U_StdType` | Clamped via `HeaderFieldMaxLengths` | Optional |
| `DocumentIdentification/TypeVersion` | `sbdhNs` | Version (e.g. `2.1`) | `U_TypeVers` | Clamped via `HeaderFieldMaxLengths` | Optional |
| `DocumentIdentification/InstanceIdentifier` | `sbdhNs` | Instance ID | `U_InstId` | Clamped; used for duplicate check | Optional |
| `DocumentIdentification/CreationDateAndTime` | `sbdhNs` | Timestamp string | `U_CrtDate` | Clamped string | Optional |
| `cbc:CustomizationID` | `cbcNs` | Customization ID | `U_CustID` | Clamped string | Optional |
| `cbc:ProfileID` | `cbcNs` | Profile ID | `U_ProfID` | Clamped string | Optional |
| `cbc:ProfileExecutionID` | `cbcNs` | Profile execution ID | `U_ProfExec` | Clamped string | Optional |
| `cbc:ID` | `cbcNs` | Invoice / CreditNote number | `U_InvNo` | Clamped string; used in `DocumentReference` | Optional |
| `cbc:UUID` | `cbcNs` | Document UUID | `U_UUID` | Clamped string | Optional |
| `cbc:IssueDate`, `cbc:IssueTime`, `cbc:DueDate` | `cbcNs` | Dates & issue time | `U_InvDate`, `U_InvTime`, `U_DueDate` | `TrySetDateField` for dates; clamped string for `U_InvTime` | Optional |
| `cbc:InvoiceTypeCode` / `cbc:CreditNoteTypeCode` | `cbcNs` | Type code (e.g. `380`, `381`) | `U_InvType` | Clamped string | Optional |
| `cbc:Note`, `cbc:TaxPointDate` | `cbcNs` | Note & tax point date | `U_Note`, `U_TaxDate` | Clamped string / `TrySetDateField` | Optional |
| `cbc:DocumentCurrencyCode`, `cbc:TaxCurrencyCode` | `cbcNs` | Currency codes | `U_CurrCode`, `U_TaxCurr` | Clamped string | Optional |
| `cbc:AccountingCost`, `cbc:BuyerReference` | `cbcNs` | Cost center & buyer ref | `U_AcctCost`, `U_BuyerRef` | Clamped string | Optional |
| `cac:InvoicePeriod` (`StartDate`, `EndDate`, `Description`) | `cacNs` / `cbcNs` | Billing period | `U_PerStart`, `U_PerEnd`, `U_PerDesc` | `TrySetDateField` / clamped string | Optional |
| `cac:OrderReference` (`ID`, `SalesOrderID`) | `cacNs` / `cbcNs` | PO & SO references | `U_POref`, `U_SOref` | Clamped string | Optional |
| `cac:DespatchDocumentReference`, `ReceiptDocumentReference`, `StatementDocumentReference`, `ProjectReference`, `OriginatorDocumentReference`, `ContractDocumentReference` (`cbc:ID`) | `cacNs` / `cbcNs` | Reference IDs | `U_DespatchRf`, `U_ReceiptRf`, `U_StateRf`, `U_ProjRf`, `U_OrigRf`, `U_ContRf` | Clamped string | Optional |
| `cac:AccountingCustomerParty/cac:Party/*` | `cacNs` / `cbcNs` | Endpoint, ID, Name, PostalAddress, PartyTaxScheme (`CompanyID`, `TaxScheme/ID`), PartyLegalEntity, Contact | `U_SupEndpt`, `U_SupEndSch`, `U_SupId`, `U_SupTradNm`, `U_SupStrt`, `U_SupStrt2`, `U_SupCity`, `U_SupPost`, `U_SupSub`, `U_SupCtry`, `U_SupVAT`, `U_SupTaxSch`, `U_SupName`, `U_SupCmpId`, `U_SupCntNm`, `U_SupCntPh`, `U_SupCntEm` | Extracted from `xmlCustomerPartyNode` (`APINVOICE_SYNC.cs:1585-1605`) | Optional |
| `cac:AccountingSupplierParty/cac:Party/*` | `cacNs` / `cbcNs` | Endpoint, ID, Name, PostalAddress, PartyTaxScheme (`CompanyID`, `TaxScheme/ID`), PartyLegalEntity, Contact | `U_CstEndpt`, `U_CstEndSch`, `U_CstId`, `U_CstTradNm`, `U_CstStrt`, `U_CstStrt2`, `U_CstCity`, `U_CstPost`, `U_CstSub`, `U_CstCtry`, `U_CstVAT`, `U_CstTaxSch`, `U_CstName`, `U_CstCmpId`, `U_CstCntNm`, `U_CstCntPh`, `U_CstCntEm` | Extracted from `xmlSupplierPartyNode` (`APINVOICE_SYNC.cs:1607-1627`) | Optional |
| `cac:PayeeParty/*` | `cacNs` / `cbcNs` | Payee ID, Name, Legal CompanyID | `U_PayeeId`, `U_PayeeName`, `U_PayeeCmpId` | Clamped string | Optional |
| `cac:Delivery/*` | `cacNs` / `cbcNs` | `ActualDeliveryDate`, `DeliveryLocation/ID`, `Address/*` | `U_ActDelDate`, `U_DelLocId`, `U_DelStrt`, `U_DelCity`, `U_DelCtry` | `TrySetDateField` / clamped string | Optional |
| `cac:PaymentMeans/*`, `cac:PaymentTerms/cbc:Note` | `cacNs` / `cbcNs` | Payment means, IBAN, BIC, terms | `U_PymtMeansId`, `U_PymtCode`, `U_PymtText`, `U_RemitId`, `U_IBAN`, `U_AccName`, `U_BICBranch`, `U_PymtTerms` | Clamped string | Optional |
| `cac:TaxExchangeRate/*` | `cacNs` / `cbcNs` | Source/Target currency & rate | `U_SrcCurr`, `U_TgtCurr`, `U_CalcRate` | Defaults `AED`/`AED`; `calcRate=1.0` if equal & 0 | Optional |
| `cac:TaxTotal/cbc:TaxAmount` | `cacNs` / `cbcNs` | Total tax amount | `U_TaxTotal` | `ParseInvariantDouble` | Optional |
| `cac:LegalMonetaryTotal/*` | `cacNs` / `cbcNs` | `LineExtensionAmount`, `TaxExclusiveAmount`, `TaxInclusiveAmount`, `AllowanceTotalAmount`, `ChargeTotalAmount`, `PrepaidAmount`, `PayableRoundingAmount`, `PayableAmount` | `U_LineExt`, `U_TaxExcl`, `U_TaxIncl`, `U_AllowTot`, `U_ChrgTot`, `U_Prepaid`, `U_Rounding`, `U_DocTotal` | `ParseInvariantDouble` | Optional |
| `FlowTransactionId`, `docStatus`, literal `"SUCCESS"`, raw `xmlContent` | Runtime / Taxilla | Tx ID, Taxilla status, XML | `U_TransID`, `U_STATUS`, `U_DOCSTATUS`, `U_XML` | `U_XML` clamped only if `TaxillaMaxXmlLength > 0` | Required / Runtime |
| `cac:BuyerCustomerParty/.../cbc:ID`, `cac:AccountingSupplierParty/.../cbc:ID` | `cacNs` / `cbcNs` | Beneficiary & Principal IDs | `U_Beneficiay`, `U_Principal` | Clamped string | Optional |
| Config `TaxillaSetProcStatus` | N/A (Config) | `true` / `false` | `U_PROCSTS` | Set to `"N"` only when `true`; omitted otherwise | Optional |

### 2.2 Child Line Fields (`TNX_INV_DTLCollection` / `@TNX_INV_DTL`)

| Source XML Element | XML Namespace | Source Value | Target UDO Field | Transformation | Required / Optional |
|---|---|---|---|---|---|
| `cac:InvoiceLine` or `cac:CreditNoteLine` | `cacNs` | Line container | `TNX_INV_DTLCollection` | Invoice prefers `InvoiceLine` (fallback `CreditNoteLine`); CreditNote prefers `CreditNoteLine` (fallback `InvoiceLine`) | Optional |
| `cbc:ID`, `cbc:Note` | `cbcNs` | Line ID & note | `U_LineID`, `U_LineNote` | Clamped via `DetailFieldMaxLengths` | Optional |
| `cbc:InvoicedQuantity` / `cbc:CreditedQuantity` & `@unitCode` | `cbcNs` | Quantity & UoM | `U_Quantity`, `U_UnitCode` | `ParseInvariantDouble`; attribute `unitCode` clamped | Optional |
| `cbc:LineExtensionAmount`, `cbc:AccountingCost` | `cbcNs` | Line total & cost code | `U_LineTotal`, `U_LineAcct` | `ParseInvariantDouble` / clamped string | Optional |
| `cac:ItemPriceExtension/cac:TaxTotal/cbc:TaxAmount` | `cacNs` / `cbcNs` | Line tax amount | `U_LineTax` | `ParseInvariantDecimal` (`new JValue(decimal)`) | Optional |
| `cac:InvoicePeriod` (`StartDate`, `EndDate`) | `cacNs` / `cbcNs` | Line period | `U_LinePerSt`, `U_LinePerEn` | `TrySetDateField` | Optional |
| `cac:Item/*` | `cacNs` / `cbcNs` | Description, Name, Buyer/Seller/Standard/Additional IDs, OriginCountry, CommodityClassification | `U_ItemDesc`, `U_ItemName`, `U_BuyItemC`, `U_ItemCode`, `U_StdItemC`, `U_SrvAcctC`, `U_OriginCt`, `U_NatCode`, `U_ItemClass` | Clamped via `DetailFieldMaxLengths` | Optional |
| `cac:Item/cac:ClassifiedTaxCategory/*` | `cacNs` / `cbcNs` | Tax code, %, exemption code/reason | `U_TaxCode`, `U_TaxPct`, `U_ExemptCd`, `U_ExemptTxt` | Clamped string / `ParseInvariantDouble` | Optional |
| `cac:Price/*` (`PriceAmount`, `BaseQuantity`, `AllowanceCharge/Amount`, `BaseAmount`) | `cacNs` / `cbcNs` | Unit price, base qty, discount, gross price | `U_Price`, `U_BaseQty`, `U_DiscAmt`, `U_GrossPr` | `ParseInvariantDouble` | Optional |

---

## 3. Sanitized Sample Payloads

### 3.1 Sample Invoice UDO JSON (Illustrative Values)

```json
{
  "U_TYPE": "AP",
  "U_DocType": "Invoice",
  "U_InvType": "380",
  "U_SenderId": "0235:1003079504",
  "U_SenderSch": "iso6523-actorid-upis",
  "U_RecvId": "0235:1002131702",
  "U_StdType": "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2",
  "U_TypeVers": "2.1",
  "U_InstId": "1002131702_ARINV_10001580",
  "U_InvNo": "10001580",
  "U_InvDate": "2026-11-05",
  "U_CurrCode": "AED",
  "U_LineExt": 100.0,
  "U_TaxTotal": 5.0,
  "U_DocTotal": 105.0,
  "U_TransID": "6327d096-78da-4165-b3b7-399feacbf8b9",
  "U_STATUS": "SUCCESS",
  "U_DOCSTATUS": "SUCCESS",
  "U_XML": "<StandardBusinessDocument>...</StandardBusinessDocument>",
  "TNX_INV_DTLCollection": [
    {
      "U_LineID": "1",
      "U_Quantity": 1.0,
      "U_UnitCode": "EA",
      "U_LineTotal": 100.0,
      "U_LineTax": 5.0,
      "U_ItemName": "Sample Service",
      "U_TaxCode": "S",
      "U_TaxPct": 5.0,
      "U_Price": 100.0
    }
  ]
}
```

### 3.2 Sample CreditNote UDO JSON (Illustrative Values)

```json
{
  "U_TYPE": "AP",
  "U_DocType": "CreditNote",
  "U_InvType": "381",
  "U_SenderId": "0235:1003079504",
  "U_SenderSch": "iso6523-actorid-upis",
  "U_RecvId": "0235:1002131702",
  "U_StdType": "urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2",
  "U_TypeVers": "2.1",
  "U_InstId": "1002131702_ARCRN_17",
  "U_InvNo": "17",
  "U_InvDate": "2026-11-11",
  "U_CurrCode": "AED",
  "U_LineExt": 50.0,
  "U_TaxTotal": 2.5,
  "U_DocTotal": 52.5,
  "U_TransID": "53e3eb07-88e8-48db-becf-7341d0504802",
  "U_STATUS": "SUCCESS",
  "U_DOCSTATUS": "SUCCESS",
  "U_XML": "<StandardBusinessDocument>...</StandardBusinessDocument>",
  "TNX_INV_DTLCollection": [
    {
      "U_LineID": "1",
      "U_Quantity": 1.0,
      "U_UnitCode": "EA",
      "U_LineTotal": 50.0,
      "U_LineTax": 2.5,
      "U_ItemName": "Sample Credit Adjustment",
      "U_TaxCode": "S",
      "U_TaxPct": 5.0,
      "U_Price": 50.0
    }
  ]
}
```
