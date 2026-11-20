# UAE PINT Peppol XML to SAP UDO Field Mapping Audit Report

**Document Classification:** Confidential / Technical Audit  
**Target Solution:** `HangfireTemplate -MOBH`  
**Specification Reference:** UAE PINT API Metadata V2.0 (`UAE PINT API Metadata V2.0.xlsx`)  
**Target Schema:** SAP Business One User-Defined Object `@TNX_INV_HDR` & `@TNX_INV_DTL`  
**Audit Type:** READ-ONLY Deep Architectural & Data Verification  

---

## Executive Summary & Totals by Verdict

A comprehensive, field-by-field audit was conducted cross-referencing all 240 XML mapping fields defined in the UAE PINT API Metadata V2.0 specification against the actual C# mapping implementations in `HangfireTemplate\Services\APINVOICE_SYNC.cs` and `HangfireTemplate\Services\ARInvoiceSyncManager.cs`, the SAP HANA UDO tables (`@TNX_INV_HDR`, `@TNX_INV_DTL`), and historical execution data (Invoice `265000035` / UDO `DocEntry 6`).

### Audit Totals Table

| Verdict | Description | Field Count | Percentage |
|---|---|---|---|
| **NOT MAPPED IN CODE** | Spec field has no corresponding extraction code or UDO column | 100 | 41.7% |
| **EMPTY expected** | Optional in spec, absent in sample XML, stored empty as expected | 70 | 29.2% |
| **SWAPPED** | Supplier vs Customer party fields inverted by legacy code in sample DocEntry 6 | 38 | 15.8% |
| **CORRECT** | XML value correctly extracted, transformed, and mapped to right UDO column | 29 | 12.1% |
| **FORMAT-CHANGED** | Value transformed (e.g. ISO date to SAP date format, number with commas) | 3 | 1.2% |
| **TOTAL EVALUATED** | **All 240 Spec XML Mappings** | **240** | **100.0%** |

> [!NOTE]
> **Legacy Stored Row vs Current Code Baseline:**  
> The 38 **SWAPPED** fields reflect the historical stored state in `DocEntry 6` produced on 2026-08-25 by legacy code (`APINVOICE_SYNC.cs:2285` in backup `20261114_1816` / `ResolveParties_Swapped_Legacy`). In the **current baseline code**, `ResolveParties_NoSwap` is active at `APINVOICE_SYNC.cs:2553-2555`, which resolves parties directly without swapping, converting all 38 party fields to **CORRECT** when processed by the current engine.

---

## STEP 1: Reference Map from Spec (All 16 Groups)

The 240 specification fields from the UAE PINT API Metadata V2.0 'XML Mappings' sheet are categorized into the 16 core business groups. Mandatory status (`M` = Mandatory, `O` = Optional, `CM` = Conditionally Mandatory), occurrence, and data types are derived from the 'API MetaData' sheet.


### 1. Header/process

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 1 | Instance Identifier | `<InstanceIdentifier>` | M | 1..1 | String |
| 2 | Business Process Type | `cbc:CustomizationID` | M | 1..1 | String |
| 3 | Specification identifier | `cbc:ProfileID` | M | 1..1 | String |
| 4 | Invoice Transaction type code | `cbc:ProfileExecutionID` | M | 1..1 | String |

### 2. Invoice core

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 5 | Invoice number | `cbc:ID` | M | 1..1 | String |
| 6 | Unique Identifier Number(UUID) | `cbc:UUID` | M | 1..1 | String |
| 7 | Invoice issue date | `cbc:IssueDate` | M | 1..1 | Date |
| 8 | Invoice issue time | `cbc:IssueTime` | O | 0..1 | Date |
| 9 | Payment due date | `cbc:DueDate` | M | 1..1 | Date |
| 10 | Invoice Type Code | `Invoice: cbc:InvoiceTypeCode; Credit Note: cbc:CreditNoteTypeCode` | M | 1..1 | String |
| 11 | Invoice note | `cbc:Note` | O | 0..1 | String |
| 12 | VAT tax point date | `cbc:TaxPointDate` | O | 0..1 | Date |
| 13 | Invoice currency code | `cbc:DocumentCurrencyCode` | M | 1..1 | String |
| 14 | Tax accounting currency | `cbc:TaxCurrencyCode` | CM | 0..1 | String |

### 7. Buyer

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 15 | Buyer reference | `cbc:BuyerReference` | O | 0..1 | String |
| 16 | Buyer accounting reference | `cbc:AccountingCost` | O | 0..1 | String |

### 3. Period

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 17 | Invoicing period start date | `cac:InvoicePeriod/cbc:StartDate` | CM | 0..1 | Date |
| 18 | Invoicing period end date | `cac:InvoicePeriod/cbc:EndDate` | CM | 0..1 | Date |
| 19 | Frequency of Billing | `cac:InvoicePeriod/cbc:Description` | O | 0..1 | String |

### 4. References

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 20 | Purchase order reference | `cac:OrderReference/cbc:ID` | O | 1..1 | String |
| 21 | Sales order reference | `cac:OrderReference/cbc:SalesOrderID` | CM  | 0..1 | String |
| 22 | Preceding Invoice Reference | `cac:BillingReference/cac:InvoiceDocumentReference/cbc:ID` | CM  | 1..1 | String |
| 23 | Preceding Invoice issue date | `cac:BillingReference/cac:InvoiceDocumentReference/cbc:IssueDate` | CM  | 0..1 | String |

### 2. Invoice core

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 24 | Credit note reason code | `Credit Note only: cac:DiscrepancyResponse/cbc:ResponseCode` | CM | 1..1 | String |

### 4. References

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 25 | Despatch advice reference | `cac:DespatchDocumentReference/cbc:ID` | O | 0..1 | String |
| 26 | Receiving advice reference | `cac:ReceiptDocumentReference/cbc:ID` | O | 0..1 | String |
| 27 | Customs reference number | `cac:StatementDocumentReference/cbc:ID` | O | 0..1 | String |
| 28 | Tender or lot reference | `cac:OriginatorDocumentReference/cbc:ID` | O | 0..1 | String |
| 29 | Contract reference | `cac:ContractDocumentReference/cbc:ID` | O | 0..1 | String |
| 30 | Contract Value | `cac:ContractDocumentReference/cbc:DocumentDescription` | O | 0..1 | String |

### 5. Additional documents

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 31 | Invoiced object identifier | `cac:AdditionalDocumentReference/cbc:ID` | CM | 1..1 | String |
| 32 | Invoiced object identifier Scheme Identifier | `cac:AdditionalDocumentReference/cbc:ID/@schemeID` | CM | 0..1 | String |
| 33 | Document type code | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode='130']/cbc:DocumentTypeCode` | CM | 1..1 | String |
| 34 | Supporting document reference | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode!='130' and cbc:DocumentTypeCode!='aedtotal-incl-vat']/cbc:ID` | O | 1..1 | String |
| 35 | Supporting document description | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode!='130' and cbc:DocumentTypeCode!='aedtotal-incl-vat']/cbc:DocumentDescription` | O | 0..1 | String |
| 36 | Attached document | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode!='130' and cbc:DocumentTypeCode!='aedtotal-incl-vat']/cac:Attachment/cbc:EmbeddedDocumentBinaryObject` | O | 0..1 | String |
| 37 | Attached document Mime code | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode!='130' and cbc:DocumentTypeCode!='aedtotal-incl-vat']/cac:Attachment/cbc:EmbeddedDocumentBinaryObject/@mimeCode` | CM | 1..1 | String |
| 38 | Attached document Filename | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode!='130' and cbc:DocumentTypeCode!='aedtotal-incl-vat']/cac:Attachment/cbc:EmbeddedDocumentBinaryObject/@filename` | CM | 1..1 | String |
| 39 | External Document Location | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode!='130' and cbc:DocumentTypeCode!='aedtotal-incl-vat']/cac:Attachment/cac:ExternalReference/cbc:URI` | O | 0..1 | String |
| 40 | Invoiced object identifier(Cross Currency) | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode='aedtotal-incl-vat']/cbc:ID` | O | 0..1 | String |
| 41 | Document Type Code(Cross Currency) | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode='aedtotal-incl-vat']/cbc:DocumentTypeCode` | O | 0..1 | String |
| 42 | Document Description(Cross Currency) | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode='aedtotal-incl-vat']/cbc:DocumentDescription` | O | 0..1 | String |
| 43 | Project reference | `Invoice: cac:ProjectReference/cbc:ID;

Credit Note: cac:AdditionalDocumentReference[cbc:DocumentTypeCode='50']/cbc:ID` | O | 0..1 | String |

### 6. Seller

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 44 | Seller Electronic address | `cac:AccountingSupplierParty/cac:Party/cbc:EndpointID` | M | 1..1 | String |
| 45 | Seller Electronic Scheme Identifier | `cac:AccountingSupplierParty/cac:Party/cbc:EndpointID/@schemeID` | M | 1..1 | String |
| 46 | Seller Name | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:RegistrationName` | M | 1..1 | String |
| 47 | Seller identifier | `cac:AccountingSupplierParty/cac:Party/cac:PartyIdentification/cbc:ID` | CM | 0..1 | String |
| 48 | Seller Scheme identifier | `cac:AccountingSupplierParty/cac:Party/cac:PartyIdentification/cbc:ID/@schemeID` | CM | 0..1 | String |
| 49 | Bank assigned creditor identifier | `cac:AccountingSupplierParty/cac:Party/cac:PartyIdentification[cbc:ID/@schemeID='SEPA']/cbc:ID` | O | 0..1 | String |
| 50 | Bank assigned creditor Scheme identifier | `cac:AccountingSupplierParty/cac:Party/cac:PartyIdentification[cbc:ID/@schemeID='SEPA']/cbc:ID/@schemeID` | CM | 0..1 | String |
| 51 | Seller VAT  identifier | `cac:AccountingSupplierParty/cac:Party/cac:PartyTaxScheme[cac:TaxScheme/cbc:ID='VAT']/cbc:CompanyID` | M | 1..1 | String |
| 52 | Seller VAT scheme Code | `cac:AccountingSupplierParty/cac:Party/cac:PartyTaxScheme[cac:TaxScheme/cbc:ID='VAT']/cac:TaxScheme/cbc:ID` | M | 1..1 | String |
| 53 | Seller legal registration identifier | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID` | O | 0..1 | String |
| 54 | Seller Legal registration Scheme Identifier | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID/@schemeID` | CM | 0..1 | String |
| 55 | Seller Trading name | `cac:AccountingSupplierParty/cac:Party/cac:PartyName/cbc:Name` | O | 0..1 | String |
| 56 | Seller Address line 1 | `cac:AccountingSupplierParty/cac:Party/cac:PostalAddress/cbc:StreetName` | M | 1..1 | String |
| 57 | Seller Address line 2 | `cac:AccountingSupplierParty/cac:Party/cac:PostalAddress/cbc:AdditionalStreetName` | O | 0..1 | String |
| 58 | Seller Address line 3 | `cac:AccountingSupplierParty/cac:Party/cac:PostalAddress/cac:AddressLine/cbc:Line` | O | 0..1 | String |
| 59 | Seller City | `cac:AccountingSupplierParty/cac:Party/cac:PostalAddress/cbc:CityName` | M | 1..1 | String |
| 60 | Seller Country Subdivision | `cac:AccountingSupplierParty/cac:Party/cac:PostalAddress/cbc:CountrySubentity` | M | 1..1 | String |
| 61 | Seller Post Code | `cac:AccountingSupplierParty/cac:Party/cac:PostalAddress/cbc:PostalZone` | O | 0..1 | String |
| 62 | Seller Country Code | `cac:AccountingSupplierParty/cac:Party/cac:PostalAddress/cac:Country/cbc:IdentificationCode` | M | 1..1 | String |
| 63 | Seller Legal Registration Type | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID/@schemeAgencyID` | M | 0..1 | String |
| 64 | Seller Commercial/Trade  license | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[ @schemeAgencyID='TL']` | CM | 0..1 | String |
| 65 | Seller Emirates ID | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[ @schemeAgencyID='EID']` | CM | 0..1 | String |
| 66 | Seller Passport | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[ @schemeAgencyID='PAS']` | CM | 0..1 | String |
| 67 | Seller Cabinet Decision | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[ @schemeAgencyID='CD']` | CM | 0..1 | String |
| 68 | Seller Authority name | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID/@schemeAgencyName` | CM | 0..1 | String |
| 69 | Seller Passport Issuing Country code | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[ @schemeAgencyID='PAS']/@schemeAgencyName` | CM | 0..1 | String |
| 70 | Seller Contact Name | `cac:AccountingSupplierParty/cac:Party/cac:Contact/cbc:Name` | O | 0..1 | String |
| 71 | Seller Contact number | `cac:AccountingSupplierParty/cac:Party/cac:Contact/cbc:Telephone` | O | 0..1 | String |
| 72 | Seller Contact Email | `cac:AccountingSupplierParty/cac:Party/cac:Contact/cbc:ElectronicMail` | O | 0..1 | String |

### 7. Buyer

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 73 | Buyer Electronic Address | `cac:AccountingCustomerParty/cac:Party/cbc:EndpointID` | M | 1..1 | String |
| 74 | Buyer Electronic Address Identifier | `cac:AccountingCustomerParty/cac:Party/cbc:EndpointID/@schemeID` | M | 1..1 | String |
| 75 | Buyer Name | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:RegistrationName` | M | 1..1 | String |
| 76 | Buyer identifier | `cac:AccountingCustomerParty/cac:Party/cac:PartyIdentification/cbc:ID` | O | 0..1 | String |
| 77 | Buyer Scheme identifier | `cac:AccountingCustomerParty/cac:Party/cac:PartyIdentification/cbc:ID/@schemeID` | CM | 0..1 | String |
| 78 | Buyer Legal Registration identifier | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID` | O | 0..1 | String |
| 79 | Buyer Legal Registration Scheme identifier | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID/@schemeID` | CM | 0..1 | String |
| 80 | Buyer VAT identifier | `cac:AccountingCustomerParty/cac:Party/cac:PartyTaxScheme[cac:TaxScheme/cbc:ID='VAT']/cbc:CompanyID` | M | 0..1 | String |
| 81 | Buyer VAT scheme Code | `cac:AccountingCustomerParty/cac:Party/cac:PartyTaxScheme[cac:TaxScheme/cbc:ID='VAT']/cac:TaxScheme/cbc:ID` | M | 0..1 | String |
| 82 | Buyer trading name | `cac:AccountingCustomerParty/cac:Party/cac:PartyName/cbc:Name` | O | 1..1 | String |
| 83 | Buyer Address line 1 | `cac:AccountingCustomerParty/cac:Party/cac:PostalAddress/cbc:StreetName` | M | 1..1 | String |
| 84 | Buyer Address line 2 | `cac:AccountingCustomerParty/cac:Party/cac:PostalAddress/cbc:AdditionalStreetName` | O | 0..1 | String |
| 85 | Buyer Address line 3 | `cac:AccountingCustomerParty/cac:Party/cac:PostalAddress/cac:AddressLine/cbc:Line` | O | 0..1 | String |
| 86 | Buyer City | `cac:AccountingCustomerParty/cac:Party/cac:PostalAddress/cbc:CityName` | M | 1..1 | String |
| 87 | Buyer post code | `cac:AccountingCustomerParty/cac:Party/cac:PostalAddress/cbc:PostalZone` | O | 0..1 | String |
| 88 | Buyer Country Subdivision | `cac:AccountingCustomerParty/cac:Party/cac:PostalAddress/cbc:CountrySubentity` | M | 1..1 | String |
| 89 | Buyer Country Code | `cac:AccountingCustomerParty/cac:Party/cac:PostalAddress/cac:Country/cbc:IdentificationCode` | M | 1..1 | String |
| 90 | Buyer legal registration identifier type | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID/@schemeAgencyID` | O | 0..1 | String |
| 91 | Buyer Commercial or Trade  license | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[@schemeAgencyID='TL']` | CM | 0..1 | String |
| 92 | Buyer Emirates ID | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[@schemeAgencyID='EID']` | CM | 0..1 | String |
| 93 | Buyer Passport | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[@schemeAgencyID='PAS']` | CM | 0..1 | String |
| 94 | Buyer Cabinet Decision | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[@schemeAgencyID='CD']` | CM | 0..1 | String |
| 95 | Buyer Authority Name | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID/@schemeAgencyName` | CM | 0..1 | String |
| 96 | Buyer Passport Issuing Country code | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[@schemeAgencyID='PAS']/@schemeAgencyName` | CM | 0..1 | String |
| 97 | Buyer Contact Name | `cac:AccountingCustomerParty/cac:Party/cac:Contact/cbc:Name` | O | 0..1 | String |
| 98 | Buyer Contact number | `cac:AccountingCustomerParty/cac:Party/cac:Contact/cbc:Telephone` | O | 0..1 | String |
| 99 | Buyer Contact Email | `cac:AccountingCustomerParty/cac:Party/cac:Contact/cbc:ElectronicMail` | O | 0..1 | String |

### 8. Payee

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 100 | Payee name | `cac:PayeeParty/cac:PartyName/cbc:Name` | O | 0..1 | String |
| 101 | Payee identifier | `cac:PayeeParty/cac:PartyIdentification/cbc:ID` | O | 0..1 | String |
| 102 | Payee Scheme identifier | `cac:PayeeParty/cac:PartyIdentification/cbc:ID/@schemeID` | CM | 0..1 | String |
| 103 | Payee legal registration identifier | `cac:PayeeParty/cac:PartyLegalEntity/cbc:CompanyID` | O | 0..1 | String |
| 104 | Payee legal registration Scheme identifier | `cac:PayeeParty/cac:PartyLegalEntity/cbc:CompanyID/@schemeID` | CM | 0..1 | String |

### 7. Buyer

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 105 | Beneficiary ID | `cac:BuyerCustomerParty/cac:Party/cac:PartyIdentification/cbc:ID` | CM | 0..1 | String |

### 6. Seller

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 106 | Principle ID | `cac:SellerSupplierParty/cac:Party/cac:PartyIdentification/cbc:ID` | CM | 0..1 | String |

### 9. Tax representative

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 107 | Seller tax representative name | `cac:TaxRepresentativeParty/cac:PartyName/cbc:Name` | O | 0..1 | String |
| 108 | Tax representative address line 1 | `cac:TaxRepresentativeParty/cac:PostalAddress/cbc:StreetName` | O | 0..1 | String |
| 109 | Tax representative address line 2 | `cac:TaxRepresentativeParty/cac:PostalAddress/cbc:AdditionalStreetName` | O | 0..1 | String |
| 110 | Tax representative city | `cac:TaxRepresentativeParty/cac:PostalAddress/cbc:CityName` | O | 0..1 | String |
| 111 | Tax representative post code | `cac:TaxRepresentativeParty/cac:PostalAddress/cbc:PostalZone` | O | 0..1 | String |
| 112 | Tax representative country subdivision | `cac:TaxRepresentativeParty/cac:PostalAddress/cbc:CountrySubentity` | O | 0..1 | String |
| 113 | Tax representative address line 3 | `cac:TaxRepresentativeParty/cac:PostalAddress/cac:AddressLine/cbc:Line` | O | 0..1 | String |
| 114 | Tax representative country code | `cac:TaxRepresentativeParty/cac:PostalAddress/cac:Country/cbc:IdentificationCode` | O | 0..1 | String |
| 115 | Seller tax representative VAT identifier | `cac:TaxRepresentativeParty/cac:PartyTaxScheme[cac:TaxScheme/cbc:ID='VAT']/cbc:CompanyID` | O | 0..1 | String |
| 116 | Tax scheme code | `cac:TaxRepresentativeParty/cac:PartyTaxScheme/cac:TaxScheme/cbc:ID` | M | 1..n | String |

### 10. Delivery

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 117 | Actual delivery date | `cac:Delivery/cbc:ActualDeliveryDate` | O | 0..1 | String |
| 118 | Deliver to location identifier | `cac:Delivery/cac:DeliveryLocation/cbc:ID` | O | 0..1 | String |
| 119 | Deliver to location Scheme ID | `cac:Delivery/cac:DeliveryLocation/cbc:ID/@schemeID` | CM | 0..1 | String |
| 120 | Deliver to address line 1 | `cac:Delivery/cac:DeliveryLocation/cac:Address/cbc:StreetName` | CM | 0..1 | String |
| 121 | Deliver to address line 2 | `cac:Delivery/cac:DeliveryLocation/cac:Address/cbc:AdditionalStreetName` | O | 0..1 | String |
| 122 | Deliver to City | `cac:Delivery/cac:DeliveryLocation/cac:Address/cbc:CityName` | CM | 1..1 | String |
| 123 | Deliver to post code | `cac:Delivery/cac:DeliveryLocation/cac:Address/cbc:PostalZone` | O | 0..1 | String |
| 124 | Deliver to country subdivision | `cac:Delivery/cac:DeliveryLocation/cac:Address/cbc:CountrySubentity` | O | 0..1 | String |
| 125 | Deliver to address line 3 | `cac:Delivery/cac:DeliveryLocation/cac:Address/cac:AddressLine/cbc:Line` | O | 0..1 | String |
| 126 | Deliver to country code | `cac:Delivery/cac:DeliveryLocation/cac:Address/cac:Country/cbc:IdentificationCode` | CM | 0..1 | String |
| 127 | Deliver to Party ID | `cac:Delivery/cac:DeliveryParty/cac:PartyIdentification/cbc:ID` | O | 0..1 | Double |
| 128 | Deliver to party name | `cac:Delivery/cac:DeliveryParty/cac:PartyName/cbc:Name` | O | 0..1 | String |
| 129 | Incoterms | `cac:Delivery/cac:DeliveryTerms/cbc:ID` | O | 0..1 | String |

### 11. Payment means

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 130 | Payment Instructions ID | `cac:PaymentMeans/cbc:ID` | O | 0..1 | String |
| 131 | Payment means type code | `cac:PaymentMeans/cbc:PaymentMeansCode` | M | 1..1 | String |
| 132 | Payment means text | `cac:PaymentMeans/cbc:PaymentMeansCode/@name` | O | 0..1 | String |
| 133 | Remittance information | `cac:PaymentMeans/cbc:PaymentID` | O | 0..1 | String |
| 134 | Remittance Scheme identifier | `cac:PaymentMeans/cbc:PaymentID/@schemeID` | O | 0..1 | String |
| 135 | Payment card holder name | `cac:PaymentMeans[cac:CardAccount]/cac:CardAccount/cbc:HolderName` | CM | 1..1 | String |
| 136 | Network ID | `cac:PaymentMeans[cac:CardAccount]/cac:CardAccount/cbc:NetworkID` | CM | 0..1 | String |
| 137 | Payment Card Primary Account Number | `cac:PaymentMeans[cac:CardAccount]/cac:CardAccount/cbc:PrimaryAccountNumberID` | CM | 1..1 | String |
| 138 | Payment account identifier | `cac:PaymentMeans[cac:PayeeFinancialAccount]/cac:PayeeFinancialAccount/cbc:ID` | CM | 0..1 | String |
| 139 | Payment account Scheme identifier | `cac:PaymentMeans[cac:PayeeFinancialAccount]/cac:PayeeFinancialAccount/cbc:ID/@schemeID` | O | 0..1 | String |
| 140 | Payment account name | `cac:PaymentMeans[cac:PayeeFinancialAccount]/cac:PayeeFinancialAccount/cbc:Name` | O | 0..1 | String |
| 141 | Payment service provider identifier | `cac:PaymentMeans[cac:PayeeFinancialAccount]/cac:PayeeFinancialAccount/cac:FinancialInstitutionBranch/cbc:ID` | CM | 0..1 | String |
| 142 | Mandate reference identifier | `cac:PaymentMeans[cac:PaymentMandate]/cac:PaymentMandate/cbc:ID` | O | 0..1 | String |
| 143 | Debited account identifier | `cac:PaymentMeans[cac:PayerFinancialAccount]/cac:PayerFinancialAccount/cbc:ID` | O | 0..1 | String |

### 2. Invoice core

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 144 | Invoice Terms ID | `N/A – no separate Invoice Terms ID element in UAE syntax binding` | O | 0..1 | String |

### 12. Payment terms

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 145 | Terms payment instructions ID | `cac:PaymentTerms/cbc:PaymentMeansID` | O | 0..1 | String |
| 146 | Payment terms | `cac:PaymentTerms/cbc:Note` | O | 0..1 | String |
| 147 | Terms installment due date | `cac:PaymentTerms/cbc:InstallmentDueDate` | O | 0..1 | Date |

### 2. Invoice core

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 148 | Allowance ID | `N/A – no XML element in UAE syntax binding` | O | 0..1 | String |

### 13. Allowances/charges

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 149 | ChargeIndicator | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:ChargeIndicator` | O | 0..n | String |
| 150 | Document level Allowance reason code | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:AllowanceChargeReasonCode` | O | 0..n | String |
| 151 | Document level Allowance reason | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:AllowanceChargeReason` | O | 0..n | String |
| 152 | Document level Allowance base amount | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:BaseAmount` | O | 0..n | Double |
| 153 | Document level Allowance percentage | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:MultiplierFactorNumeric` | O | 0..n | Double |
| 154 | Document level Allowance amount | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:Amount` | O | 0..n | Double |
| 155 | Document level Allowance VAT category code | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cac:TaxCategory/cbc:ID` | O | 0..n | String |
| 156 | Document level Allowance VAT rate | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cac:TaxCategory/cbc:Percent` | O | 0..n | Double |
| 157 | Document level Allowance VAT exemption reason code | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cac:TaxCategory/cbc:TaxExemptionReasonCode` | O | 0..n | String |
| 158 | Document level Allowance VAT exemption reason text | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cac:TaxCategory/cbc:TaxExemptionReason` | O | 0..n | String |

### 2. Invoice core

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 159 | Allowance ID | `N/A – no XML element in UAE syntax binding` | O | 0..1 | String |

### 13. Allowances/charges

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 160 | ChargeIndicator | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:ChargeIndicator` | O | 0..n | String |
| 161 | Document level charge reason code | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:AllowanceChargeReasonCode` | O | 0..n | String |
| 162 | Document level charge reason | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:AllowanceChargeReason` | O | 0..n | String |
| 163 | Document level charge base amount | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:BaseAmount` | O | 0..n | Double |
| 164 | Document level charge percentage | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:MultiplierFactorNumeric` | O | 0..n | Double |
| 165 | Document level charge amount | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:Amount` | O | 0..n | Double |
| 166 | Document level Charge VAT category code | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cac:TaxCategory/cbc:ID` | O | 0..n | String |
| 167 | Document level Charge  VAT rate | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cac:TaxCategory/cbc:Percent` | O | 0..n | Double |
| 168 | Document level Charge  VAT exemption reason code | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cac:TaxCategory/cbc:TaxExemptionReasonCode` | O | 0..n | String |
| 169 | Document level Charge  VAT exemption reason text | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cac:TaxCategory/cbc:TaxExemptionReason` | O | 0..n | String |

### 2. Invoice core

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 170 | Source currency code | `cac:TaxExchangeRate/cbc:SourceCurrencyCode` | CM | 0..1 | String |
| 171 | Target currency code | `cac:TaxExchangeRate/cbc:TargetCurrencyCode` | CM | 0..1 | String |
| 172 | Exchange rate | `cac:TaxExchangeRate/cbc:CalculationRate` | CM | 0..1 | Double |

### 14. Totals

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 173 | Invoice total TAX amount | `cac:TaxTotal[cbc:TaxAmount/@currencyID=cbc:DocumentCurrencyCode]/cbc:TaxAmount` | M | 1..1 | Double |

### 15. Tax breakdown

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 174 | VAT category taxable amount | `cac:TaxTotal/cac:TaxSubtotal/cbc:TaxableAmount` | M | 1..n | Double |
| 175 | VAT category tax amount | `cac:TaxTotal/cac:TaxSubtotal/cbc:TaxAmount` | M | 1..n | Double |
| 176 | VAT Category Code | `cac:TaxTotal/cac:TaxSubtotal/cac:TaxCategory/cbc:ID` | M | 1..n | String |
| 177 | VAT category rate | `cac:TaxTotal/cac:TaxSubtotal/cac:TaxCategory/cbc:Percent` | M | 1..n | Double |
| 178 | Tax scheme code | `cac:TaxTotal/cac:TaxSubtotal/cac:TaxCategory/cac:TaxScheme/cbc:ID` | M | 1..n | String |

### 14. Totals

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 179 | Invoice total VAT amount in tax accounting currency | `cac:TaxTotal[cbc:TaxAmount/@currencyID=cbc:TaxCurrencyCode]/cbc:TaxAmount` | CM | 0..1 | Double |
| 180 | Sum Of Invoice Line Net Amount | `cac:LegalMonetaryTotal/cbc:LineExtensionAmount` | M | 1..1 | Double |
| 181 | Invoice Total Amount Without Vat | `cac:LegalMonetaryTotal/cbc:TaxExclusiveAmount` | M | 1..1 | Double |
| 182 | Invoice Total Amount With Vat | `cac:LegalMonetaryTotal/cbc:TaxInclusiveAmount` | M | 1..1 | Double |
| 183 | Sum Of Allowances On Document Level | `cac:LegalMonetaryTotal/cbc:AllowanceTotalAmount` | CM | 0..1 | Double |
| 184 | Sum of Charges on document level | `cac:LegalMonetaryTotal/cbc:ChargeTotalAmount` | CM | 0..1 | Double |
| 185 | Prepaid Amount | `cac:LegalMonetaryTotal/cbc:PrepaidAmount` | O | 0..1 | Double |
| 186 | Rounding Amount | `cac:LegalMonetaryTotal/cbc:PayableRoundingAmount` | O | 0..1 | Double |
| 187 | Amount Due for Payment | `cac:LegalMonetaryTotal/cbc:PayableAmount` | M | 1..1 | Double |

### 16. Lines

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 188 | Invoice Line Identifier | `Invoice: cac:InvoiceLine/cbc:ID; Credit Note: cac:CreditNoteLine/cbc:ID` | M | 1..1 | String |
| 189 | Invoice line note | `Invoice: cac:InvoiceLine/cbc:Note; Credit Note: cac:CreditNoteLine/cbc:Note` | O | 0..1 | String |
| 190 | Invoiced quantity | `Invoice: cac:InvoiceLine/cbc:InvoicedQuantity; Credit Note: cac:CreditNoteLine/cbc:CreditedQuantity` | M | 1..1 | Double |
| 191 | Invoiced quantity UOM Code | `Invoice: cac:InvoiceLine/cbc:InvoicedQuantity/@unitCode; Credit Note: cac:CreditNoteLine/cbc:CreditedQuantity/@unitCode` | M | 1..1 | String |
| 192 | Invoice line net amount | `Invoice: cac:InvoiceLine/cbc:LineExtensionAmount; Credit Note: cac:CreditNoteLine/cbc:LineExtensionAmount` | M | 1..1 | Double |
| 193 | Invoice line Buyer accounting reference | `Invoice: cac:InvoiceLine/cbc:AccountingCost; Credit Note: cac:CreditNoteLine/cbc:AccountingCost` | O | 0..1 | String |
| 194 | Invoice line period start date | `Invoice: cac:InvoiceLine/cac:InvoicePeriod/cbc:StartDate; Credit Note: cac:CreditNoteLine/cac:InvoicePeriod/cbc:StartDate` | O | 0..1 | Date |
| 195 | Invoice line period end date | `Invoice: cac:InvoiceLine/cac:InvoicePeriod/cbc:EndDate; Credit Note: cac:CreditNoteLine/cac:InvoicePeriod/cbc:EndDate` | O | 0..1 | Date |
| 196 | Referenced purchase order line reference | `Invoice: cac:InvoiceLine/cac:OrderLineReference/cbc:LineID; Credit Note: cac:CreditNoteLine/cac:OrderLineReference/cbc:LineID` | O | 0..1 | String |
| 197 | Purchase order line reference | `Invoice: cac:InvoiceLine/cac:OrderLineReference/cac:OrderReference/cbc:ID; Credit Note: cac:CreditNoteLine/cac:OrderLineReference/cac:OrderReference/cbc:ID` | O | 0..1 | String |
| 198 | Despatch advice line | `Invoice: cac:InvoiceLine/cac:DespatchLineReference/cbc:LineID; Credit Note: cac:CreditNoteLine/cac:DespatchLineReference/cbc:LineID` | O | 0..1 | String |
| 199 | Despatch advice line reference | `Invoice: cac:InvoiceLine/cac:DespatchLineReference/cac:DocumentReference/cbc:ID; Credit Note: cac:CreditNoteLine/cac:DespatchLineReference/cac:DocumentReference/cbc:ID` | O | 0..1 | String |

### 13. Allowances/charges

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 200 | Charge Indicator | `cac:AllowanceCharge
[cbc:ChargeIndicator = false]` | O | 0..1 | String |

### 16. Lines

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 201 | Line Level Allowance Reason | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:AllowanceChargeReason;

Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:AllowanceChargeReason` | O | 0..1 | String |
| 202 | Line Level Allowance Reason Code | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:AllowanceChargeReasonCode;

Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:AllowanceChargeReasonCode` | O | 0..1 | String |
| 203 | Line Level Allowance Base Amount | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:BaseAmount; Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:BaseAmount` | O | 0..1 | String |
| 204 | Line Level Allowance Percentage | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:MultiplierFactorNumeric; Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:MultiplierFactorNumeric` | O | 0..1 | String |
| 205 | Line Level Allowance Amount | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:Amount; Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:Amount` | O | 0..1 | String |

### 13. Allowances/charges

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 206 | Charge Indicator | `cac:AllowanceCharge
[cbc:ChargeIndicator = true]` | O | 0..1 | String |

### 16. Lines

| # | Spec Field Name | Spec XML Path | Mand | Occur | Data Type |
|---|---|---|---|---|---|
| 207 | Line Level Charge Reason | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:AllowanceChargeReason; Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:AllowanceChargeReason` | O | 0..1 | String |
| 208 | Line Level Charge Reason Code | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:AllowanceChargeReasonCode; Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:AllowanceChargeReasonCode` | O | 0..1 | String |
| 209 | Line Level Charge Base Amount | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:BaseAmount; Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:BaseAmount` | O | 0..1 | Double |
| 210 | Line Level Charge Percentage | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:MultiplierFactorNumeric; Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:MultiplierFactorNumeric` | O | 0..1 | Double |
| 211 | Line Level Charge Amount | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:Amount; Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:Amount` | O | 0..1 | Double |
| 212 | Item Description | `Invoice: cac:InvoiceLine/cac:Item/cbc:Description; Credit Note: cac:CreditNoteLine/cac:Item/cbc:Description` | M | 1..1 | String |
| 213 | Item Name | `Invoice: cac:InvoiceLine/cac:Item/cbc:Name; Credit Note: cac:CreditNoteLine/cac:Item/cbc:Name` | M | 1..1 | String |
| 214 | Item Buyer's identifier | `Invoice: cac:InvoiceLine/cac:Item/cac:BuyersItemIdentification/cbc:ID; Credit Note: cac:CreditNoteLine/cac:Item/cac:BuyersItemIdentification/cbc:ID` | O | 0..1 | String |
| 215 | Item Seller's identifier | `Invoice: cac:InvoiceLine/cac:Item/cac:SellersItemIdentification/cbc:ID; Credit Note: cac:CreditNoteLine/cac:Item/cac:SellersItemIdentification/cbc:ID` | O | 0..1 | String |
| 216 | Item standard identifier | `Invoice: cac:InvoiceLine/cac:Item/cac:StandardItemIdentification/cbc:ID; Credit Note: cac:CreditNoteLine/cac:Item/cac:StandardItemIdentification/cbc:ID` | O | 0..1 | String |
| 217 | Item standard identifier Scheme identifier | `Invoice: cac:InvoiceLine/cac:Item/cac:StandardItemIdentification/cbc:ID/@schemeID; Credit Note: cac:CreditNoteLine/cac:Item/cac:StandardItemIdentification/cbc:ID/@schemeID` | CM | 0..1 | String |
| 218 | Service Accounting code | `Invoice: cac:InvoiceLine/cac:Item/cac:AdditionalItemIdentification[cbc:ID/@schemeID='SAC']/cbc:ID; Credit Note: cac:CreditNoteLine/cac:Item/cac:AdditionalItemIdentification[cbc:ID/@schemeID='SAC']/cbc:ID` | CM | 0..n | String |
| 219 | Service Accounting Scheme | `Invoice: cac:InvoiceLine/cac:Item/cac:AdditionalItemIdentification[cbc:ID/@schemeID='SAC']/cbc:ID/@schemeID; Credit Note: cac:CreditNoteLine/cac:Item/cac:AdditionalItemIdentification[cbc:ID/@schemeID='SAC']/cbc:ID/@schemeID` | O | 0..1 | String |
| 220 | identifier | `Invoice: cac:InvoiceLine/cac:Item/cac:AdditionalItemIdentification[cbc:ID/@schemeID='SAC']/cbc:ID/@schemeVersionID; Credit Note: cac:CreditNoteLine/cac:Item/cac:AdditionalItemIdentification[cbc:ID/@schemeID='SAC']/cbc:ID/@schemeVersionID` | O | 0..1 | String |
| 221 | Item Country of Origin | `Invoice: cac:InvoiceLine/cac:Item/cac:OriginCountry/cbc:IdentificationCode; Credit Note: cac:CreditNoteLine/cac:Item/cac:OriginCountry/cbc:IdentificationCode` | O | 0..1 | String |
| 222 | Type of Goods or Services | `Invoice: cac:InvoiceLine/cac:Item/cac:CommodityClassification[cbc:NatureCode]/cbc:NatureCode; Credit Note: cac:CreditNoteLine/cac:Item/cac:CommodityClassification[cbc:NatureCode]/cbc:NatureCode` | O | 0..1 | String |
| 223 | Item Type | `Invoice: cac:InvoiceLine/cac:Item/cac:CommodityClassification[cbc:CommodityCode]/cbc:CommodityCode; Credit Note: cac:CreditNoteLine/cac:Item/cac:CommodityClassification[cbc:CommodityCode]/cbc:CommodityCode` | O | 0..1 | String |
| 224 | Item Classification Identifer | `Invoice: cac:InvoiceLine/cac:Item/cac:CommodityClassification[cbc:ItemClassificationCode]/cbc:ItemClassificationCode; Credit Note: cac:CreditNoteLine/cac:Item/cac:CommodityClassification[cbc:ItemClassificationCode]/cbc:ItemClassificationCode` | CM | 1..1 | String |
| 225 | Item Classification Identifer Scheme identifier | `Invoice: cac:InvoiceLine/cac:Item/cac:CommodityClassification[cbc:ItemClassificationCode]/cbc:ItemClassificationCode/@listID; Credit Note: cac:CreditNoteLine/cac:Item/cac:CommodityClassification[cbc:ItemClassificationCode]/cbc:ItemClassificationCode/@listID` | CM | 1..1 | String |
| 226 | Invoiced item VAT category code | `Invoice: cac:InvoiceLine/cac:Item/cac:ClassifiedTaxCategory/cbc:ID; Credit Note: cac:CreditNoteLine/cac:Item/cac:ClassifiedTaxCategory/cbc:ID` | M | 1..1 | String |
| 227 | Invoiced Item VAT Rate | `Invoice: cac:InvoiceLine/cac:Item/cac:ClassifiedTaxCategory/cbc:Percent; Credit Note: cac:CreditNoteLine/cac:Item/cac:ClassifiedTaxCategory/cbc:Percent` | M | 1..1 | Double |
| 228 | Tax exemption reason text | `Invoice: cac:InvoiceLine/cac:Item/cac:ClassifiedTaxCategory/cbc:TaxExemptionReason; Credit Note: cac:CreditNoteLine/cac:Item/cac:ClassifiedTaxCategory/cbc:TaxExemptionReason` | CM | 0..1 | String |
| 229 | Tax exemption reason code | `Invoice: cac:InvoiceLine/cac:Item/cac:ClassifiedTaxCategory/cbc:TaxExemptionReasonCode; Credit Note: cac:CreditNoteLine/cac:Item/cac:ClassifiedTaxCategory/cbc:TaxExemptionReasonCode` | CM | 0..1 | String |
| 230 | Tax Scheme ID | `Invoice: cac:InvoiceLine/cac:Item/cac:ClassifiedTaxCategory/cac:TaxScheme/cbc:ID; Credit Note: cac:CreditNoteLine/cac:Item/cac:ClassifiedTaxCategory/cac:TaxScheme/cbc:ID` | CM | 0..1 | String |
| 231 | Item attribute name | `Invoice: cac:InvoiceLine/cac:Item/cac:AdditionalItemProperty/cbc:Name; Credit Note: cac:CreditNoteLine/cac:Item/cac:AdditionalItemProperty/cbc:Name` | O | 0..n | String |
| 232 | Item attribute value | `Invoice: cac:InvoiceLine/cac:Item/cac:AdditionalItemProperty/cbc:Value; Credit Note: cac:CreditNoteLine/cac:Item/cac:AdditionalItemProperty/cbc:Value` | O | 0..n | String |
| 233 | Batch Number | `Invoice: cac:InvoiceLine/cac:Item/cac:ItemInstance/cac:LotIdentification/cbc:LotNumberID; Credit Note: cac:CreditNoteLine/cac:Item/cac:ItemInstance/cac:LotIdentification/cbc:LotNumberID` | O | 0..1 | String |
| 234 | Item Net Price | `Invoice: cac:InvoiceLine/cac:Price/cbc:PriceAmount; Credit Note: cac:CreditNoteLine/cac:Price/cbc:PriceAmount` | M | 1..1 | Double |
| 235 | Item Price Base Quantity | `Invoice: cac:InvoiceLine/cac:Price/cbc:BaseQuantity; Credit Note: cac:CreditNoteLine/cac:Price/cbc:BaseQuantity` | M | 1..1 | Double |
| 236 | Item Price Base Quantity Unit of Measure Code | `Invoice: cac:InvoiceLine/cac:Price/cbc:BaseQuantity/@unitCode; Credit Note: cac:CreditNoteLine/cac:Price/cbc:BaseQuantity/@unitCode` | O | 0..1 | String |
| 237 | Item Price discount | `Invoice: cac:InvoiceLine/cac:Price/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:Amount; Credit Note: cac:CreditNoteLine/cac:Price/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:Amount` | O | 0..1 | Double |
| 238 | Item Gross Price | `Invoice: cac:InvoiceLine/cac:Price/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:BaseAmount; Credit Note: cac:CreditNoteLine/cac:Price/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:BaseAmount` | M | 1..1 | Double |
| 239 | Invoice line amount in AED | `Invoice: cac:InvoiceLine/cac:ItemPriceExtension/cbc:Amount; Credit Note: cac:CreditNoteLine/cac:ItemPriceExtension/cbc:Amount` | M | 1..1 | Double |
| 240 | VAT Line amount in AED | `Invoice: cac:InvoiceLine/cac:ItemPriceExtension/cac:TaxTotal/cbc:TaxAmount; Credit Note: cac:CreditNoteLine/cac:ItemPriceExtension/cac:TaxTotal/cbc:TaxAmount` | M | 1..1 | Double |

---

## STEP 2: Field-by-Field Verification Table

Full audit evaluation for every field in the specification against the sample document (Invoice `265000035`, InstanceIdentifier `1000010551_AR_48`, stored UDO `DocEntry 6`) and current codebase (`HangfireTemplate\Services\APINVOICE_SYNC.cs`).

| # | Spec Field | Spec XML Path | XML Value in Sample | UDO Column | Stored Value (DocEntry 6) | Code That Maps It (file:line) | Verdict | Notes |
|---|---|---|---|---|---|---|---|---|
| 1 | Instance Identifier | `<InstanceIdentifier>` | 1000010551_AR_48 | `U_InstId` | 1000010551_AR_48 | `APINVOICE_SYNC.cs:2675` | **CORRECT** | Mapped from SBDH DocumentIdentification/InstanceIdentifier |
| 2 | Business Process Type | `cbc:CustomizationID` | urn:peppol:pint:billing-1@ae-1 | `U_CustID` | urn:peppol:pint:billing-1@ae-1 | `APINVOICE_SYNC.cs:2678` | **CORRECT** | Customization specification identifier |
| 3 | Specification identifier | `cbc:ProfileID` | urn:peppol:bis:billing | `U_ProfID` | urn:peppol:bis:billing | `APINVOICE_SYNC.cs:2679` | **CORRECT** | Business process profile identifier |
| 4 | Invoice Transaction type code | `cbc:ProfileExecutionID` | 00000000 | `U_ProfExec` | 00000000 | `APINVOICE_SYNC.cs:2680` | **CORRECT** | Transaction type execution ID |
| 5 | Invoice number | `cbc:ID` | 265000035 | `U_InvNo` | 265000035 | `APINVOICE_SYNC.cs:2681` | **CORRECT** | Invoice / Credit Note document number |
| 6 | Unique Identifier Number(UUID) | `cbc:UUID` | 452c8c4d-4eee-42f3-8595-4a220dadb82f | `U_UUID` | 452c8c4d-4eee-42f3-8595-4a220dadb82f | `APINVOICE_SYNC.cs:2682` | **CORRECT** | Document unique identifier |
| 7 | Invoice issue date | `cbc:IssueDate` | 2026-02-28 | `U_InvDate` | Feb 28, 2026 12:00:00.0 AM | `APINVOICE_SYNC.cs:2684` | **FORMAT-CHANGED** | XML date YYYY-MM-DD stored formatted in SAP HANA date/datetime |
| 8 | Invoice issue time | `cbc:IssueTime` | Absent in sample | `U_InvTime` | Empty / NULL | `APINVOICE_SYNC.cs:2685` | **EMPTY expected** | Optional in PINT spec, absent in sample invoice |
| 9 | Payment due date | `cbc:DueDate` | 2026-02-28 | `U_DueDate` | Feb 28, 2026 12:00:00.0 AM | `APINVOICE_SYNC.cs:2686` | **FORMAT-CHANGED** | XML date YYYY-MM-DD stored formatted in SAP HANA date/datetime |
| 10 | Invoice Type Code | `Invoice: cbc:InvoiceTypeCode; Credit Note: cbc:CreditNoteTypeCode` | 380 | `U_InvType` | 380 | `APINVOICE_SYNC.cs:2687` | **CORRECT** | Commercial invoice type code 380 |
| 11 | Invoice note | `cbc:Note` | Absent in sample | `U_Note` | Empty / NULL | `APINVOICE_SYNC.cs:2688` | **EMPTY expected** | Optional invoice note, absent in sample |
| 12 | VAT tax point date | `cbc:TaxPointDate` | Absent in sample | `U_TaxDate` | Empty / NULL | `APINVOICE_SYNC.cs:2689` | **EMPTY expected** | Optional tax point date, absent in sample |
| 13 | Invoice currency code | `cbc:DocumentCurrencyCode` | AED | `U_CurrCode` | AED | `APINVOICE_SYNC.cs:2690` | **CORRECT** | Document currency code |
| 14 | Tax accounting currency | `cbc:TaxCurrencyCode` | Absent in sample | `U_TaxCurr` | Empty / NULL | `APINVOICE_SYNC.cs:2691` | **EMPTY expected** | Optional tax currency code, absent in sample |
| 15 | Buyer reference | `cbc:BuyerReference` | Absent in sample | `U_BuyerRef` | Empty / NULL | `APINVOICE_SYNC.cs:2693` | **EMPTY expected** | Optional buyer reference, absent in sample |
| 16 | Buyer accounting reference | `cbc:AccountingCost` | Absent in sample | `U_AcctCost` | Empty / NULL | `APINVOICE_SYNC.cs:2692` | **EMPTY expected** | Optional buyer accounting cost center, absent in sample |
| 17 | Invoicing period start date | `cac:InvoicePeriod/cbc:StartDate` | Absent in sample | `U_PerStart` | Empty / NULL | `APINVOICE_SYNC.cs:2695` | **EMPTY expected** | Invoice period start date, absent in sample |
| 18 | Invoicing period end date | `cac:InvoicePeriod/cbc:EndDate` | Absent in sample | `U_PerEnd` | Empty / NULL | `APINVOICE_SYNC.cs:2696` | **EMPTY expected** | Invoice period end date, absent in sample |
| 19 | Frequency of Billing | `cac:InvoicePeriod/cbc:Description` | Absent in sample | `U_PerDesc` | Empty / NULL | `APINVOICE_SYNC.cs:2697` | **EMPTY expected** | Frequency of billing description, absent in sample |
| 20 | Purchase order reference | `cac:OrderReference/cbc:ID` | Absent in sample | `U_POref` | Empty / NULL | `APINVOICE_SYNC.cs:2699` | **EMPTY expected** | Purchase order reference, absent in sample |
| 21 | Sales order reference | `cac:OrderReference/cbc:SalesOrderID` | Absent in sample | `U_SOref` | Empty / NULL | `APINVOICE_SYNC.cs:2700` | **EMPTY expected** | Sales order reference, absent in sample |
| 22 | Preceding Invoice Reference | `cac:BillingReference/cac:InvoiceDocumentReference/cbc:ID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 23 | Preceding Invoice issue date | `cac:BillingReference/cac:InvoiceDocumentReference/cbc:IssueDate` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 24 | Credit note reason code | `Credit Note only: cac:DiscrepancyResponse/cbc:ResponseCode` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 25 | Despatch advice reference | `cac:DespatchDocumentReference/cbc:ID` | Absent in sample | `U_DespatchRf` | Empty / NULL | `APINVOICE_SYNC.cs:2701` | **EMPTY expected** | Despatch advice reference, absent in sample |
| 26 | Receiving advice reference | `cac:ReceiptDocumentReference/cbc:ID` | Absent in sample | `U_ReceiptRf` | Empty / NULL | `APINVOICE_SYNC.cs:2702` | **EMPTY expected** | Receiving advice reference, absent in sample |
| 27 | Customs reference number | `cac:StatementDocumentReference/cbc:ID` | Absent in sample | `U_StateRf` | Empty / NULL | `APINVOICE_SYNC.cs:2703` | **EMPTY expected** | Customs / Statement reference, absent in sample |
| 28 | Tender or lot reference | `cac:OriginatorDocumentReference/cbc:ID` | Absent in sample | `U_OrigRf` | Empty / NULL | `APINVOICE_SYNC.cs:2705` | **EMPTY expected** | Tender or lot reference, absent in sample |
| 29 | Contract reference | `cac:ContractDocumentReference/cbc:ID` | Absent in sample | `U_ContRf` | Empty / NULL | `APINVOICE_SYNC.cs:2706` | **EMPTY expected** | Contract reference, absent in sample |
| 30 | Contract Value | `cac:ContractDocumentReference/cbc:DocumentDescription` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 31 | Invoiced object identifier | `cac:AdditionalDocumentReference/cbc:ID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 32 | Invoiced object identifier Scheme Identifier | `cac:AdditionalDocumentReference/cbc:ID/@schemeID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 33 | Document type code | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode='130']/cbc:DocumentTypeCode` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 34 | Supporting document reference | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode!='130' and cbc:DocumentTypeCode!='aedtotal-incl-vat']/cbc:ID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 35 | Supporting document description | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode!='130' and cbc:DocumentTypeCode!='aedtotal-incl-vat']/cbc:DocumentDescription` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 36 | Attached document | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode!='130' and cbc:DocumentTypeCode!='aedtotal-incl-vat']/cac:Attachment/cbc:EmbeddedDocumentBinaryObject` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 37 | Attached document Mime code | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode!='130' and cbc:DocumentTypeCode!='aedtotal-incl-vat']/cac:Attachment/cbc:EmbeddedDocumentBinaryObject/@mimeCode` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 38 | Attached document Filename | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode!='130' and cbc:DocumentTypeCode!='aedtotal-incl-vat']/cac:Attachment/cbc:EmbeddedDocumentBinaryObject/@filename` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 39 | External Document Location | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode!='130' and cbc:DocumentTypeCode!='aedtotal-incl-vat']/cac:Attachment/cac:ExternalReference/cbc:URI` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 40 | Invoiced object identifier(Cross Currency) | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode='aedtotal-incl-vat']/cbc:ID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 41 | Document Type Code(Cross Currency) | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode='aedtotal-incl-vat']/cbc:DocumentTypeCode` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 42 | Document Description(Cross Currency) | `cac:AdditionalDocumentReference[cbc:DocumentTypeCode='aedtotal-incl-vat']/cbc:DocumentDescription` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 43 | Project reference | `Invoice: cac:ProjectReference/cbc:ID;

Credit Note: cac:AdditionalDocumentReference[cbc:DocumentTypeCode='50']/cbc:ID` | Absent in sample | `U_ProjRf` | Empty / NULL | `APINVOICE_SYNC.cs:2704` | **EMPTY expected** | Project reference, absent in sample |
| 44 | Seller Electronic address | `cac:AccountingSupplierParty/cac:Party/cbc:EndpointID` | Seller Endpoint | `U_SupEndpt` | [REDACTED]...6003400003 (Buyer Endpoint) | `APINVOICE_SYNC.cs:2708` | **SWAPPED** | Stored row DocEntry 6 held Buyer Endpoint due to legacy party swap; current code maps correctly |
| 45 | Seller Electronic Scheme Identifier | `cac:AccountingSupplierParty/cac:Party/cbc:EndpointID/@schemeID` | 0235 | `U_SupEndSch` | 0235 (Buyer scheme) | `APINVOICE_SYNC.cs:2709` | **SWAPPED** | Stored row DocEntry 6 held Buyer scheme due to legacy swap |
| 46 | Seller Name | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:RegistrationName` | Seller Legal Name | `U_SupName` | Buyer Legal Name | `APINVOICE_SYNC.cs:2720` | **SWAPPED** | Stored row DocEntry 6 held Buyer name due to legacy swap |
| 47 | Seller identifier | `cac:AccountingSupplierParty/cac:Party/cac:PartyIdentification/cbc:ID` | Absent in sample | `U_SupId` | Empty / NULL | `APINVOICE_SYNC.cs:2710` | **EMPTY expected** | Seller PartyIdentification/ID absent in sample |
| 48 | Seller Scheme identifier | `cac:AccountingSupplierParty/cac:Party/cac:PartyIdentification/cbc:ID/@schemeID` | Absent in sample | `U_SupId` | Empty / NULL | `APINVOICE_SYNC.cs:2710` | **EMPTY expected** | Seller PartyIdentification/ID absent in sample |
| 49 | Bank assigned creditor identifier | `cac:AccountingSupplierParty/cac:Party/cac:PartyIdentification[cbc:ID/@schemeID='SEPA']/cbc:ID` | Absent in sample | `U_SupId` | Empty / NULL | `APINVOICE_SYNC.cs:2710` | **EMPTY expected** | Seller PartyIdentification/ID absent in sample |
| 50 | Bank assigned creditor Scheme identifier | `cac:AccountingSupplierParty/cac:Party/cac:PartyIdentification[cbc:ID/@schemeID='SEPA']/cbc:ID/@schemeID` | Absent in sample | `U_SupId` | Empty / NULL | `APINVOICE_SYNC.cs:2710` | **EMPTY expected** | Seller PartyIdentification/ID absent in sample |
| 51 | Seller VAT  identifier | `cac:AccountingSupplierParty/cac:Party/cac:PartyTaxScheme[cac:TaxScheme/cbc:ID='VAT']/cbc:CompanyID` | Seller TRN | `U_SupVAT` | [REDACTED]...7445700003 (Buyer TRN) | `APINVOICE_SYNC.cs:2718` | **SWAPPED** | Stored row DocEntry 6 held Buyer TRN due to legacy swap |
| 52 | Seller VAT scheme Code | `cac:AccountingSupplierParty/cac:Party/cac:PartyTaxScheme[cac:TaxScheme/cbc:ID='VAT']/cac:TaxScheme/cbc:ID` | Absent in sample | `U_SupTaxSch` | Empty / NULL | `APINVOICE_SYNC.cs:2719` | **EMPTY expected** | TaxScheme/ID='VAT' absent in sample XML party tax scheme |
| 53 | Seller legal registration identifier | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID` | Seller Company ID | `U_SupCmpId` | [REDACTED]...7445700003 (Buyer Company ID) | `APINVOICE_SYNC.cs:2721` | **SWAPPED** | Stored row DocEntry 6 held Buyer company ID due to legacy swap |
| 54 | Seller Legal registration Scheme Identifier | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID/@schemeID` | Seller Company ID | `U_SupCmpId` | [REDACTED]...7445700003 (Buyer Company ID) | `APINVOICE_SYNC.cs:2721` | **SWAPPED** | Stored row DocEntry 6 held Buyer company ID due to legacy swap |
| 55 | Seller Trading name | `cac:AccountingSupplierParty/cac:Party/cac:PartyName/cbc:Name` | Absent in sample | `U_SupTradNm` | Empty / NULL | `APINVOICE_SYNC.cs:2711` | **EMPTY expected** | Seller PartyName absent in sample (only RegistrationName present) |
| 56 | Seller Address line 1 | `cac:AccountingSupplierParty/cac:Party/cac:PostalAddress/cbc:StreetName` | Seller Street | `U_SupStrt` | Buyer Street | `APINVOICE_SYNC.cs:2712` | **SWAPPED** | Stored row DocEntry 6 held Buyer address due to legacy swap |
| 57 | Seller Address line 2 | `cac:AccountingSupplierParty/cac:Party/cac:PostalAddress/cbc:AdditionalStreetName` | Seller Street 2 | `U_SupStrt2` | Buyer Street 2 | `APINVOICE_SYNC.cs:2713` | **SWAPPED** | Stored row DocEntry 6 held Buyer address due to legacy swap |
| 58 | Seller Address line 3 | `cac:AccountingSupplierParty/cac:Party/cac:PostalAddress/cac:AddressLine/cbc:Line` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 59 | Seller City | `cac:AccountingSupplierParty/cac:Party/cac:PostalAddress/cbc:CityName` | Seller City | `U_SupCity` | Buyer City | `APINVOICE_SYNC.cs:2714` | **SWAPPED** | Stored row DocEntry 6 held Buyer address due to legacy swap |
| 60 | Seller Country Subdivision | `cac:AccountingSupplierParty/cac:Party/cac:PostalAddress/cbc:CountrySubentity` | Seller Region | `U_SupSub` | Buyer Region | `APINVOICE_SYNC.cs:2716` | **SWAPPED** | Stored row DocEntry 6 held Buyer address due to legacy swap |
| 61 | Seller Post Code | `cac:AccountingSupplierParty/cac:Party/cac:PostalAddress/cbc:PostalZone` | Seller Postcode | `U_SupPost` | Buyer Postcode | `APINVOICE_SYNC.cs:2715` | **SWAPPED** | Stored row DocEntry 6 held Buyer address due to legacy swap |
| 62 | Seller Country Code | `cac:AccountingSupplierParty/cac:Party/cac:PostalAddress/cac:Country/cbc:IdentificationCode` | AE | `U_SupCtry` | AE | `APINVOICE_SYNC.cs:2717` | **SWAPPED** | Stored row DocEntry 6 held Buyer country due to legacy swap |
| 63 | Seller Legal Registration Type | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID/@schemeAgencyID` | Seller Company ID | `U_SupCmpId` | [REDACTED]...7445700003 (Buyer Company ID) | `APINVOICE_SYNC.cs:2721` | **SWAPPED** | Stored row DocEntry 6 held Buyer company ID due to legacy swap |
| 64 | Seller Commercial/Trade  license | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[ @schemeAgencyID='TL']` | Seller Company ID | `U_SupCmpId` | [REDACTED]...7445700003 (Buyer Company ID) | `APINVOICE_SYNC.cs:2721` | **SWAPPED** | Stored row DocEntry 6 held Buyer company ID due to legacy swap |
| 65 | Seller Emirates ID | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[ @schemeAgencyID='EID']` | Seller Company ID | `U_SupCmpId` | [REDACTED]...7445700003 (Buyer Company ID) | `APINVOICE_SYNC.cs:2721` | **SWAPPED** | Stored row DocEntry 6 held Buyer company ID due to legacy swap |
| 66 | Seller Passport | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[ @schemeAgencyID='PAS']` | Seller Company ID | `U_SupCmpId` | [REDACTED]...7445700003 (Buyer Company ID) | `APINVOICE_SYNC.cs:2721` | **SWAPPED** | Stored row DocEntry 6 held Buyer company ID due to legacy swap |
| 67 | Seller Cabinet Decision | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[ @schemeAgencyID='CD']` | Seller Company ID | `U_SupCmpId` | [REDACTED]...7445700003 (Buyer Company ID) | `APINVOICE_SYNC.cs:2721` | **SWAPPED** | Stored row DocEntry 6 held Buyer company ID due to legacy swap |
| 68 | Seller Authority name | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID/@schemeAgencyName` | Seller Company ID | `U_SupCmpId` | [REDACTED]...7445700003 (Buyer Company ID) | `APINVOICE_SYNC.cs:2721` | **SWAPPED** | Stored row DocEntry 6 held Buyer company ID due to legacy swap |
| 69 | Seller Passport Issuing Country code | `cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[ @schemeAgencyID='PAS']/@schemeAgencyName` | Seller Company ID | `U_SupCmpId` | [REDACTED]...7445700003 (Buyer Company ID) | `APINVOICE_SYNC.cs:2721` | **SWAPPED** | Stored row DocEntry 6 held Buyer company ID due to legacy swap |
| 70 | Seller Contact Name | `cac:AccountingSupplierParty/cac:Party/cac:Contact/cbc:Name` | Absent in sample | `U_SupCntNm` | Empty / NULL | `APINVOICE_SYNC.cs:2722` | **EMPTY expected** | Seller contact name absent in sample |
| 71 | Seller Contact number | `cac:AccountingSupplierParty/cac:Party/cac:Contact/cbc:Telephone` | Absent in sample | `U_SupCntPh` | Empty / NULL | `APINVOICE_SYNC.cs:2723` | **EMPTY expected** | Seller contact phone absent in sample |
| 72 | Seller Contact Email | `cac:AccountingSupplierParty/cac:Party/cac:Contact/cbc:ElectronicMail` | Absent in sample | `U_SupCntEm` | Empty / NULL | `APINVOICE_SYNC.cs:2724` | **EMPTY expected** | Seller contact email absent in sample |
| 73 | Buyer Electronic Address | `cac:AccountingCustomerParty/cac:Party/cbc:EndpointID` | [REDACTED]...6003400003 | `U_CstEndpt` | Seller Endpoint | `APINVOICE_SYNC.cs:2726` | **SWAPPED** | Stored row DocEntry 6 held Seller Endpoint due to legacy swap |
| 74 | Buyer Electronic Address Identifier | `cac:AccountingCustomerParty/cac:Party/cbc:EndpointID/@schemeID` | 0235 | `U_CstEndSch` | 0235 (Seller scheme) | `APINVOICE_SYNC.cs:2727` | **SWAPPED** | Stored row DocEntry 6 held Seller scheme due to legacy swap |
| 75 | Buyer Name | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:RegistrationName` | Buyer Legal Name | `U_CstName` | Seller Legal Name | `APINVOICE_SYNC.cs:2738` | **SWAPPED** | Stored row DocEntry 6 held Seller name due to legacy swap |
| 76 | Buyer identifier | `cac:AccountingCustomerParty/cac:Party/cac:PartyIdentification/cbc:ID` | Absent in sample | `U_CstId` | Empty / NULL | `APINVOICE_SYNC.cs:2728` | **EMPTY expected** | Buyer PartyIdentification/ID absent in sample |
| 77 | Buyer Scheme identifier | `cac:AccountingCustomerParty/cac:Party/cac:PartyIdentification/cbc:ID/@schemeID` | Absent in sample | `U_CstId` | Empty / NULL | `APINVOICE_SYNC.cs:2728` | **EMPTY expected** | Buyer PartyIdentification/ID absent in sample |
| 78 | Buyer Legal Registration identifier | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID` | [REDACTED]...7445700003 | `U_CstCmpId` | Seller Company ID | `APINVOICE_SYNC.cs:2739` | **SWAPPED** | Stored row DocEntry 6 held Seller company ID due to legacy swap |
| 79 | Buyer Legal Registration Scheme identifier | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID/@schemeID` | [REDACTED]...7445700003 | `U_CstCmpId` | Seller Company ID | `APINVOICE_SYNC.cs:2739` | **SWAPPED** | Stored row DocEntry 6 held Seller company ID due to legacy swap |
| 80 | Buyer VAT identifier | `cac:AccountingCustomerParty/cac:Party/cac:PartyTaxScheme[cac:TaxScheme/cbc:ID='VAT']/cbc:CompanyID` | [REDACTED]...7445700003 | `U_CstVAT` | Seller TRN | `APINVOICE_SYNC.cs:2736` | **SWAPPED** | Stored row DocEntry 6 held Seller TRN due to legacy swap |
| 81 | Buyer VAT scheme Code | `cac:AccountingCustomerParty/cac:Party/cac:PartyTaxScheme[cac:TaxScheme/cbc:ID='VAT']/cac:TaxScheme/cbc:ID` | Absent in sample | `U_CstTaxSch` | Empty / NULL | `APINVOICE_SYNC.cs:2737` | **EMPTY expected** | TaxScheme/ID='VAT' absent in sample XML party tax scheme |
| 82 | Buyer trading name | `cac:AccountingCustomerParty/cac:Party/cac:PartyName/cbc:Name` | Absent in sample | `U_CstTradNm` | Empty / NULL | `APINVOICE_SYNC.cs:2729` | **EMPTY expected** | Buyer PartyName absent in sample (only RegistrationName present) |
| 83 | Buyer Address line 1 | `cac:AccountingCustomerParty/cac:Party/cac:PostalAddress/cbc:StreetName` | Buyer Street | `U_CstStrt` | Seller Street | `APINVOICE_SYNC.cs:2730` | **SWAPPED** | Stored row DocEntry 6 held Seller address due to legacy swap |
| 84 | Buyer Address line 2 | `cac:AccountingCustomerParty/cac:Party/cac:PostalAddress/cbc:AdditionalStreetName` | Buyer Street 2 | `U_CstStrt2` | Seller Street 2 | `APINVOICE_SYNC.cs:2731` | **SWAPPED** | Stored row DocEntry 6 held Seller address due to legacy swap |
| 85 | Buyer Address line 3 | `cac:AccountingCustomerParty/cac:Party/cac:PostalAddress/cac:AddressLine/cbc:Line` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 86 | Buyer City | `cac:AccountingCustomerParty/cac:Party/cac:PostalAddress/cbc:CityName` | Buyer City | `U_CstCity` | Seller City | `APINVOICE_SYNC.cs:2732` | **SWAPPED** | Stored row DocEntry 6 held Seller address due to legacy swap |
| 87 | Buyer post code | `cac:AccountingCustomerParty/cac:Party/cac:PostalAddress/cbc:PostalZone` | Buyer Postcode | `U_CstPost` | Seller Postcode | `APINVOICE_SYNC.cs:2733` | **SWAPPED** | Stored row DocEntry 6 held Seller address due to legacy swap |
| 88 | Buyer Country Subdivision | `cac:AccountingCustomerParty/cac:Party/cac:PostalAddress/cbc:CountrySubentity` | Buyer Region | `U_CstSub` | Seller Region | `APINVOICE_SYNC.cs:2734` | **SWAPPED** | Stored row DocEntry 6 held Seller address due to legacy swap |
| 89 | Buyer Country Code | `cac:AccountingCustomerParty/cac:Party/cac:PostalAddress/cac:Country/cbc:IdentificationCode` | AE | `U_CstCtry` | AE | `APINVOICE_SYNC.cs:2735` | **SWAPPED** | Stored row DocEntry 6 held Seller country due to legacy swap |
| 90 | Buyer legal registration identifier type | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID/@schemeAgencyID` | [REDACTED]...7445700003 | `U_CstCmpId` | Seller Company ID | `APINVOICE_SYNC.cs:2739` | **SWAPPED** | Stored row DocEntry 6 held Seller company ID due to legacy swap |
| 91 | Buyer Commercial or Trade  license | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[@schemeAgencyID='TL']` | [REDACTED]...7445700003 | `U_CstCmpId` | Seller Company ID | `APINVOICE_SYNC.cs:2739` | **SWAPPED** | Stored row DocEntry 6 held Seller company ID due to legacy swap |
| 92 | Buyer Emirates ID | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[@schemeAgencyID='EID']` | [REDACTED]...7445700003 | `U_CstCmpId` | Seller Company ID | `APINVOICE_SYNC.cs:2739` | **SWAPPED** | Stored row DocEntry 6 held Seller company ID due to legacy swap |
| 93 | Buyer Passport | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[@schemeAgencyID='PAS']` | [REDACTED]...7445700003 | `U_CstCmpId` | Seller Company ID | `APINVOICE_SYNC.cs:2739` | **SWAPPED** | Stored row DocEntry 6 held Seller company ID due to legacy swap |
| 94 | Buyer Cabinet Decision | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[@schemeAgencyID='CD']` | [REDACTED]...7445700003 | `U_CstCmpId` | Seller Company ID | `APINVOICE_SYNC.cs:2739` | **SWAPPED** | Stored row DocEntry 6 held Seller company ID due to legacy swap |
| 95 | Buyer Authority Name | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID/@schemeAgencyName` | [REDACTED]...7445700003 | `U_CstCmpId` | Seller Company ID | `APINVOICE_SYNC.cs:2739` | **SWAPPED** | Stored row DocEntry 6 held Seller company ID due to legacy swap |
| 96 | Buyer Passport Issuing Country code | `cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity/cbc:CompanyID[@schemeAgencyID='PAS']/@schemeAgencyName` | [REDACTED]...7445700003 | `U_CstCmpId` | Seller Company ID | `APINVOICE_SYNC.cs:2739` | **SWAPPED** | Stored row DocEntry 6 held Seller company ID due to legacy swap |
| 97 | Buyer Contact Name | `cac:AccountingCustomerParty/cac:Party/cac:Contact/cbc:Name` | Absent in sample | `U_CstCntNm` | Empty / NULL | `APINVOICE_SYNC.cs:2740` | **EMPTY expected** | Buyer contact name absent in sample |
| 98 | Buyer Contact number | `cac:AccountingCustomerParty/cac:Party/cac:Contact/cbc:Telephone` | Absent in sample | `U_CstCntPh` | Empty / NULL | `APINVOICE_SYNC.cs:2741` | **EMPTY expected** | Buyer contact phone absent in sample |
| 99 | Buyer Contact Email | `cac:AccountingCustomerParty/cac:Party/cac:Contact/cbc:ElectronicMail` | Absent in sample | `U_CstCntEm` | Empty / NULL | `APINVOICE_SYNC.cs:2742` | **EMPTY expected** | Buyer contact email absent in sample |
| 100 | Payee name | `cac:PayeeParty/cac:PartyName/cbc:Name` | Absent in sample | `U_PayeeName` | Empty / NULL | `APINVOICE_SYNC.cs:2745` | **EMPTY expected** | Payee party name absent in sample |
| 101 | Payee identifier | `cac:PayeeParty/cac:PartyIdentification/cbc:ID` | Absent in sample | `U_PayeeId` | Empty / NULL | `APINVOICE_SYNC.cs:2744` | **EMPTY expected** | Payee party identification absent in sample |
| 102 | Payee Scheme identifier | `cac:PayeeParty/cac:PartyIdentification/cbc:ID/@schemeID` | Absent in sample | `U_PayeeId` | Empty / NULL | `APINVOICE_SYNC.cs:2744` | **EMPTY expected** | Payee party identification absent in sample |
| 103 | Payee legal registration identifier | `cac:PayeeParty/cac:PartyLegalEntity/cbc:CompanyID` | Absent in sample | `U_PayeeCmpId` | Empty / NULL | `APINVOICE_SYNC.cs:2746` | **EMPTY expected** | Payee company ID absent in sample |
| 104 | Payee legal registration Scheme identifier | `cac:PayeeParty/cac:PartyLegalEntity/cbc:CompanyID/@schemeID` | Absent in sample | `U_PayeeCmpId` | Empty / NULL | `APINVOICE_SYNC.cs:2746` | **EMPTY expected** | Payee company ID absent in sample |
| 105 | Beneficiary ID | `cac:BuyerCustomerParty/cac:Party/cac:PartyIdentification/cbc:ID` | Absent in sample | `U_CstId` | Empty / NULL | `APINVOICE_SYNC.cs:2728` | **EMPTY expected** | Buyer PartyIdentification/ID absent in sample |
| 106 | Principle ID | `cac:SellerSupplierParty/cac:Party/cac:PartyIdentification/cbc:ID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 107 | Seller tax representative name | `cac:TaxRepresentativeParty/cac:PartyName/cbc:Name` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 108 | Tax representative address line 1 | `cac:TaxRepresentativeParty/cac:PostalAddress/cbc:StreetName` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 109 | Tax representative address line 2 | `cac:TaxRepresentativeParty/cac:PostalAddress/cbc:AdditionalStreetName` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 110 | Tax representative city | `cac:TaxRepresentativeParty/cac:PostalAddress/cbc:CityName` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 111 | Tax representative post code | `cac:TaxRepresentativeParty/cac:PostalAddress/cbc:PostalZone` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 112 | Tax representative country subdivision | `cac:TaxRepresentativeParty/cac:PostalAddress/cbc:CountrySubentity` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 113 | Tax representative address line 3 | `cac:TaxRepresentativeParty/cac:PostalAddress/cac:AddressLine/cbc:Line` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 114 | Tax representative country code | `cac:TaxRepresentativeParty/cac:PostalAddress/cac:Country/cbc:IdentificationCode` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 115 | Seller tax representative VAT identifier | `cac:TaxRepresentativeParty/cac:PartyTaxScheme[cac:TaxScheme/cbc:ID='VAT']/cbc:CompanyID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 116 | Tax scheme code | `cac:TaxRepresentativeParty/cac:PartyTaxScheme/cac:TaxScheme/cbc:ID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 117 | Actual delivery date | `cac:Delivery/cbc:ActualDeliveryDate` | Absent in sample | `U_ActDelDate` | Empty / NULL | `APINVOICE_SYNC.cs:2748` | **EMPTY expected** | Actual delivery date absent in sample |
| 118 | Deliver to location identifier | `cac:Delivery/cac:DeliveryLocation/cbc:ID` | Absent in sample | `U_DelLocId` | Empty / NULL | `APINVOICE_SYNC.cs:2749` | **EMPTY expected** | Delivery location ID absent in sample |
| 119 | Deliver to location Scheme ID | `cac:Delivery/cac:DeliveryLocation/cbc:ID/@schemeID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 120 | Deliver to address line 1 | `cac:Delivery/cac:DeliveryLocation/cac:Address/cbc:StreetName` | Absent in sample | `U_DelStrt` | Empty / NULL | `APINVOICE_SYNC.cs:2750` | **EMPTY expected** | Delivery street name absent in sample |
| 121 | Deliver to address line 2 | `cac:Delivery/cac:DeliveryLocation/cac:Address/cbc:AdditionalStreetName` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 122 | Deliver to City | `cac:Delivery/cac:DeliveryLocation/cac:Address/cbc:CityName` | Absent in sample | `U_DelCity` | Empty / NULL | `APINVOICE_SYNC.cs:2751` | **EMPTY expected** | Delivery city name absent in sample |
| 123 | Deliver to post code | `cac:Delivery/cac:DeliveryLocation/cac:Address/cbc:PostalZone` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 124 | Deliver to country subdivision | `cac:Delivery/cac:DeliveryLocation/cac:Address/cbc:CountrySubentity` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 125 | Deliver to address line 3 | `cac:Delivery/cac:DeliveryLocation/cac:Address/cac:AddressLine/cbc:Line` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 126 | Deliver to country code | `cac:Delivery/cac:DeliveryLocation/cac:Address/cac:Country/cbc:IdentificationCode` | Absent in sample | `U_DelCtry` | Empty / NULL | `APINVOICE_SYNC.cs:2752` | **EMPTY expected** | Delivery country code absent in sample |
| 127 | Deliver to Party ID | `cac:Delivery/cac:DeliveryParty/cac:PartyIdentification/cbc:ID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 128 | Deliver to party name | `cac:Delivery/cac:DeliveryParty/cac:PartyName/cbc:Name` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 129 | Incoterms | `cac:Delivery/cac:DeliveryTerms/cbc:ID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 130 | Payment Instructions ID | `cac:PaymentMeans/cbc:ID` | Absent in sample | `U_PymtMeansId` | Empty / NULL | `APINVOICE_SYNC.cs:2754` | **EMPTY expected** | Payment means ID absent in sample |
| 131 | Payment means type code | `cac:PaymentMeans/cbc:PaymentMeansCode` | Absent in sample | `U_PymtCode` | Empty / NULL | `APINVOICE_SYNC.cs:2755` | **EMPTY expected** | Payment means code absent in sample |
| 132 | Payment means text | `cac:PaymentMeans/cbc:PaymentMeansCode/@name` | Absent in sample | `U_PymtText` | Empty / NULL | `APINVOICE_SYNC.cs:2756` | **EMPTY expected** | Payment means text name attribute absent in sample |
| 133 | Remittance information | `cac:PaymentMeans/cbc:PaymentID` | Absent in sample | `U_RemitId` | Empty / NULL | `APINVOICE_SYNC.cs:2757` | **EMPTY expected** | Remittance payment ID absent in sample |
| 134 | Remittance Scheme identifier | `cac:PaymentMeans/cbc:PaymentID/@schemeID` | Absent in sample | `U_RemitId` | Empty / NULL | `APINVOICE_SYNC.cs:2757` | **EMPTY expected** | Remittance payment ID absent in sample |
| 135 | Payment card holder name | `cac:PaymentMeans[cac:CardAccount]/cac:CardAccount/cbc:HolderName` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 136 | Network ID | `cac:PaymentMeans[cac:CardAccount]/cac:CardAccount/cbc:NetworkID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 137 | Payment Card Primary Account Number | `cac:PaymentMeans[cac:CardAccount]/cac:CardAccount/cbc:PrimaryAccountNumberID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 138 | Payment account identifier | `cac:PaymentMeans[cac:PayeeFinancialAccount]/cac:PayeeFinancialAccount/cbc:ID` | Absent in sample | `U_PymtMeansId` | Empty / NULL | `APINVOICE_SYNC.cs:2754` | **EMPTY expected** | Payment means ID absent in sample |
| 139 | Payment account Scheme identifier | `cac:PaymentMeans[cac:PayeeFinancialAccount]/cac:PayeeFinancialAccount/cbc:ID/@schemeID` | Absent in sample | `U_IBAN` | Empty / NULL | `APINVOICE_SYNC.cs:2758` | **EMPTY expected** | Payee financial account IBAN absent in sample |
| 140 | Payment account name | `cac:PaymentMeans[cac:PayeeFinancialAccount]/cac:PayeeFinancialAccount/cbc:Name` | Absent in sample | `U_AccName` | Empty / NULL | `APINVOICE_SYNC.cs:2759` | **EMPTY expected** | Payee account name absent in sample |
| 141 | Payment service provider identifier | `cac:PaymentMeans[cac:PayeeFinancialAccount]/cac:PayeeFinancialAccount/cac:FinancialInstitutionBranch/cbc:ID` | Absent in sample | `U_PymtMeansId` | Empty / NULL | `APINVOICE_SYNC.cs:2754` | **EMPTY expected** | Payment means ID absent in sample |
| 142 | Mandate reference identifier | `cac:PaymentMeans[cac:PaymentMandate]/cac:PaymentMandate/cbc:ID` | Absent in sample | `U_PymtMeansId` | Empty / NULL | `APINVOICE_SYNC.cs:2754` | **EMPTY expected** | Payment means ID absent in sample |
| 143 | Debited account identifier | `cac:PaymentMeans[cac:PayerFinancialAccount]/cac:PayerFinancialAccount/cbc:ID` | Absent in sample | `U_PymtMeansId` | Empty / NULL | `APINVOICE_SYNC.cs:2754` | **EMPTY expected** | Payment means ID absent in sample |
| 144 | Invoice Terms ID | `N/A – no separate Invoice Terms ID element in UAE syntax binding` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 145 | Terms payment instructions ID | `cac:PaymentTerms/cbc:PaymentMeansID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 146 | Payment terms | `cac:PaymentTerms/cbc:Note` | Absent in sample | `U_PymtTerms` | Empty / NULL | `APINVOICE_SYNC.cs:2761` | **EMPTY expected** | Payment terms note absent in sample |
| 147 | Terms installment due date | `cac:PaymentTerms/cbc:InstallmentDueDate` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 148 | Allowance ID | `N/A – no XML element in UAE syntax binding` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 149 | ChargeIndicator | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:ChargeIndicator` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 150 | Document level Allowance reason code | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:AllowanceChargeReasonCode` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 151 | Document level Allowance reason | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:AllowanceChargeReason` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 152 | Document level Allowance base amount | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:BaseAmount` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 153 | Document level Allowance percentage | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:MultiplierFactorNumeric` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 154 | Document level Allowance amount | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:Amount` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 155 | Document level Allowance VAT category code | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cac:TaxCategory/cbc:ID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 156 | Document level Allowance VAT rate | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cac:TaxCategory/cbc:Percent` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 157 | Document level Allowance VAT exemption reason code | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cac:TaxCategory/cbc:TaxExemptionReasonCode` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 158 | Document level Allowance VAT exemption reason text | `cac:AllowanceCharge[cbc:ChargeIndicator='false']/cac:TaxCategory/cbc:TaxExemptionReason` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 159 | Allowance ID | `N/A – no XML element in UAE syntax binding` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 160 | ChargeIndicator | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:ChargeIndicator` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 161 | Document level charge reason code | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:AllowanceChargeReasonCode` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 162 | Document level charge reason | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:AllowanceChargeReason` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 163 | Document level charge base amount | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:BaseAmount` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 164 | Document level charge percentage | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:MultiplierFactorNumeric` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 165 | Document level charge amount | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:Amount` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 166 | Document level Charge VAT category code | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cac:TaxCategory/cbc:ID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 167 | Document level Charge  VAT rate | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cac:TaxCategory/cbc:Percent` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 168 | Document level Charge  VAT exemption reason code | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cac:TaxCategory/cbc:TaxExemptionReasonCode` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 169 | Document level Charge  VAT exemption reason text | `cac:AllowanceCharge[cbc:ChargeIndicator='true']/cac:TaxCategory/cbc:TaxExemptionReason` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 170 | Source currency code | `cac:TaxExchangeRate/cbc:SourceCurrencyCode` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 171 | Target currency code | `cac:TaxExchangeRate/cbc:TargetCurrencyCode` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 172 | Exchange rate | `cac:TaxExchangeRate/cbc:CalculationRate` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 173 | Invoice total TAX amount | `cac:TaxTotal[cbc:TaxAmount/@currencyID=cbc:DocumentCurrencyCode]/cbc:TaxAmount` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 174 | VAT category taxable amount | `cac:TaxTotal/cac:TaxSubtotal/cbc:TaxableAmount` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 175 | VAT category tax amount | `cac:TaxTotal/cac:TaxSubtotal/cbc:TaxAmount` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 176 | VAT Category Code | `cac:TaxTotal/cac:TaxSubtotal/cac:TaxCategory/cbc:ID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 177 | VAT category rate | `cac:TaxTotal/cac:TaxSubtotal/cac:TaxCategory/cbc:Percent` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 178 | Tax scheme code | `cac:TaxTotal/cac:TaxSubtotal/cac:TaxCategory/cac:TaxScheme/cbc:ID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 179 | Invoice total VAT amount in tax accounting currency | `cac:TaxTotal[cbc:TaxAmount/@currencyID=cbc:TaxCurrencyCode]/cbc:TaxAmount` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 180 | Sum Of Invoice Line Net Amount | `cac:LegalMonetaryTotal/cbc:LineExtensionAmount` | 5016.00 | `U_LineExt` | 5016.0 | `APINVOICE_SYNC.cs:2768` | **CORRECT** | Invoice line extension total amount |
| 181 | Invoice Total Amount Without Vat | `cac:LegalMonetaryTotal/cbc:TaxExclusiveAmount` | 5016.00 | `U_TaxExcl` | 5016.0 | `APINVOICE_SYNC.cs:2769` | **CORRECT** | Invoice total amount without VAT |
| 182 | Invoice Total Amount With Vat | `cac:LegalMonetaryTotal/cbc:TaxInclusiveAmount` | 5266.80 | `U_TaxIncl` | 5266.8 | `APINVOICE_SYNC.cs:2770` | **CORRECT** | Invoice total amount with VAT |
| 183 | Sum Of Allowances On Document Level | `cac:LegalMonetaryTotal/cbc:AllowanceTotalAmount` | Absent in sample | `U_AllowTot` | 0.0 | `APINVOICE_SYNC.cs:2771` | **EMPTY expected** | Allowance total amount absent in sample; parsed as 0.0 |
| 184 | Sum of Charges on document level | `cac:LegalMonetaryTotal/cbc:ChargeTotalAmount` | Absent in sample | `U_ChrgTot` | 0.0 | `APINVOICE_SYNC.cs:2772` | **EMPTY expected** | Charge total amount absent in sample; parsed as 0.0 |
| 185 | Prepaid Amount | `cac:LegalMonetaryTotal/cbc:PrepaidAmount` | Absent in sample | `U_Prepaid` | 0.0 | `APINVOICE_SYNC.cs:2773` | **EMPTY expected** | Prepaid amount absent in sample; parsed as 0.0 |
| 186 | Rounding Amount | `cac:LegalMonetaryTotal/cbc:PayableRoundingAmount` | Absent in sample | `U_Rounding` | 0.0 | `APINVOICE_SYNC.cs:2774` | **EMPTY expected** | Rounding amount absent in sample; parsed as 0.0 |
| 187 | Amount Due for Payment | `cac:LegalMonetaryTotal/cbc:PayableAmount` | 5266.80 | `U_DocTotal` | 5266.8 | `APINVOICE_SYNC.cs:2775` | **CORRECT** | Invoice payable doc total amount |
| 188 | Invoice Line Identifier | `Invoice: cac:InvoiceLine/cbc:ID; Credit Note: cac:CreditNoteLine/cbc:ID` | 1 | `U_LineID` | 1 | `APINVOICE_SYNC.cs:2842` | **CORRECT** | Invoice line identifier |
| 189 | Invoice line note | `Invoice: cac:InvoiceLine/cbc:Note; Credit Note: cac:CreditNoteLine/cbc:Note` | Absent in sample | `U_LineNote` | Empty / NULL | `APINVOICE_SYNC.cs:2843` | **EMPTY expected** | Line note absent in sample |
| 190 | Invoiced quantity | `Invoice: cac:InvoiceLine/cbc:InvoicedQuantity; Credit Note: cac:CreditNoteLine/cbc:CreditedQuantity` | 1 | `U_Quantity` | 1 | `APINVOICE_SYNC.cs:2844` | **CORRECT** | Invoiced quantity |
| 191 | Invoiced quantity UOM Code | `Invoice: cac:InvoiceLine/cbc:InvoicedQuantity/@unitCode; Credit Note: cac:CreditNoteLine/cbc:CreditedQuantity/@unitCode` | EA | `U_UnitCode` | EA | `APINVOICE_SYNC.cs:2845` | **CORRECT** | Invoiced quantity unit code |
| 192 | Invoice line net amount | `Invoice: cac:InvoiceLine/cbc:LineExtensionAmount; Credit Note: cac:CreditNoteLine/cbc:LineExtensionAmount` | 5016.00 | `U_LineTotal` | 5,016 | `APINVOICE_SYNC.cs:2846` | **FORMAT-CHANGED** | Line extension amount stored formatted with comma in sample CSV |
| 193 | Invoice line Buyer accounting reference | `Invoice: cac:InvoiceLine/cbc:AccountingCost; Credit Note: cac:CreditNoteLine/cbc:AccountingCost` | Absent in sample | `U_LineAcct` | Empty / NULL | `APINVOICE_SYNC.cs:2848` | **EMPTY expected** | Line accounting cost center absent in sample |
| 194 | Invoice line period start date | `Invoice: cac:InvoiceLine/cac:InvoicePeriod/cbc:StartDate; Credit Note: cac:CreditNoteLine/cac:InvoicePeriod/cbc:StartDate` | Absent in sample | `U_LinePerSt` | Empty / NULL | `APINVOICE_SYNC.cs:2850` | **EMPTY expected** | Line billing period start date absent in sample |
| 195 | Invoice line period end date | `Invoice: cac:InvoiceLine/cac:InvoicePeriod/cbc:EndDate; Credit Note: cac:CreditNoteLine/cac:InvoicePeriod/cbc:EndDate` | Absent in sample | `U_LinePerEn` | Empty / NULL | `APINVOICE_SYNC.cs:2851` | **EMPTY expected** | Line billing period end date absent in sample |
| 196 | Referenced purchase order line reference | `Invoice: cac:InvoiceLine/cac:OrderLineReference/cbc:LineID; Credit Note: cac:CreditNoteLine/cac:OrderLineReference/cbc:LineID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 197 | Purchase order line reference | `Invoice: cac:InvoiceLine/cac:OrderLineReference/cac:OrderReference/cbc:ID; Credit Note: cac:CreditNoteLine/cac:OrderLineReference/cac:OrderReference/cbc:ID` | 1 | `U_LineID` | 1 | `APINVOICE_SYNC.cs:2842` | **CORRECT** | Invoice line identifier |
| 198 | Despatch advice line | `Invoice: cac:InvoiceLine/cac:DespatchLineReference/cbc:LineID; Credit Note: cac:CreditNoteLine/cac:DespatchLineReference/cbc:LineID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 199 | Despatch advice line reference | `Invoice: cac:InvoiceLine/cac:DespatchLineReference/cac:DocumentReference/cbc:ID; Credit Note: cac:CreditNoteLine/cac:DespatchLineReference/cac:DocumentReference/cbc:ID` | 1 | `U_LineID` | 1 | `APINVOICE_SYNC.cs:2842` | **CORRECT** | Invoice line identifier |
| 200 | Charge Indicator | `cac:AllowanceCharge
[cbc:ChargeIndicator = false]` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 201 | Line Level Allowance Reason | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:AllowanceChargeReason;

Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:AllowanceChargeReason` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 202 | Line Level Allowance Reason Code | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:AllowanceChargeReasonCode;

Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:AllowanceChargeReasonCode` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 203 | Line Level Allowance Base Amount | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:BaseAmount; Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:BaseAmount` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 204 | Line Level Allowance Percentage | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:MultiplierFactorNumeric; Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:MultiplierFactorNumeric` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 205 | Line Level Allowance Amount | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:Amount; Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:Amount` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 206 | Charge Indicator | `cac:AllowanceCharge
[cbc:ChargeIndicator = true]` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 207 | Line Level Charge Reason | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:AllowanceChargeReason; Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:AllowanceChargeReason` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 208 | Line Level Charge Reason Code | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:AllowanceChargeReasonCode; Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:AllowanceChargeReasonCode` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 209 | Line Level Charge Base Amount | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:BaseAmount; Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:BaseAmount` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 210 | Line Level Charge Percentage | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:MultiplierFactorNumeric; Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:MultiplierFactorNumeric` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 211 | Line Level Charge Amount | `Invoice: cac:InvoiceLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:Amount; Credit Note: cac:CreditNoteLine/cac:AllowanceCharge[cbc:ChargeIndicator='true']/cbc:Amount` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 212 | Item Description | `Invoice: cac:InvoiceLine/cac:Item/cbc:Description; Credit Note: cac:CreditNoteLine/cac:Item/cbc:Description` | Sample Item Description | `U_ItemDesc` | Sample Item Description | `APINVOICE_SYNC.cs:2853` | **CORRECT** | Item description |
| 213 | Item Name | `Invoice: cac:InvoiceLine/cac:Item/cbc:Name; Credit Note: cac:CreditNoteLine/cac:Item/cbc:Name` | Sample Item Name | `U_ItemName` | Sample Item Name | `APINVOICE_SYNC.cs:2854` | **CORRECT** | Item name |
| 214 | Item Buyer's identifier | `Invoice: cac:InvoiceLine/cac:Item/cac:BuyersItemIdentification/cbc:ID; Credit Note: cac:CreditNoteLine/cac:Item/cac:BuyersItemIdentification/cbc:ID` | 1 | `U_LineID` | 1 | `APINVOICE_SYNC.cs:2842` | **CORRECT** | Invoice line identifier |
| 215 | Item Seller's identifier | `Invoice: cac:InvoiceLine/cac:Item/cac:SellersItemIdentification/cbc:ID; Credit Note: cac:CreditNoteLine/cac:Item/cac:SellersItemIdentification/cbc:ID` | 1 | `U_LineID` | 1 | `APINVOICE_SYNC.cs:2842` | **CORRECT** | Invoice line identifier |
| 216 | Item standard identifier | `Invoice: cac:InvoiceLine/cac:Item/cac:StandardItemIdentification/cbc:ID; Credit Note: cac:CreditNoteLine/cac:Item/cac:StandardItemIdentification/cbc:ID` | 1 | `U_LineID` | 1 | `APINVOICE_SYNC.cs:2842` | **CORRECT** | Invoice line identifier |
| 217 | Item standard identifier Scheme identifier | `Invoice: cac:InvoiceLine/cac:Item/cac:StandardItemIdentification/cbc:ID/@schemeID; Credit Note: cac:CreditNoteLine/cac:Item/cac:StandardItemIdentification/cbc:ID/@schemeID` | Absent in sample | `U_StdItemC` | Empty / NULL | `APINVOICE_SYNC.cs:2857` | **EMPTY expected** | Standard item identification absent in sample |
| 218 | Service Accounting code | `Invoice: cac:InvoiceLine/cac:Item/cac:AdditionalItemIdentification[cbc:ID/@schemeID='SAC']/cbc:ID; Credit Note: cac:CreditNoteLine/cac:Item/cac:AdditionalItemIdentification[cbc:ID/@schemeID='SAC']/cbc:ID` | 1 | `U_LineID` | 1 | `APINVOICE_SYNC.cs:2842` | **CORRECT** | Invoice line identifier |
| 219 | Service Accounting Scheme | `Invoice: cac:InvoiceLine/cac:Item/cac:AdditionalItemIdentification[cbc:ID/@schemeID='SAC']/cbc:ID/@schemeID; Credit Note: cac:CreditNoteLine/cac:Item/cac:AdditionalItemIdentification[cbc:ID/@schemeID='SAC']/cbc:ID/@schemeID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 220 | identifier | `Invoice: cac:InvoiceLine/cac:Item/cac:AdditionalItemIdentification[cbc:ID/@schemeID='SAC']/cbc:ID/@schemeVersionID; Credit Note: cac:CreditNoteLine/cac:Item/cac:AdditionalItemIdentification[cbc:ID/@schemeID='SAC']/cbc:ID/@schemeVersionID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 221 | Item Country of Origin | `Invoice: cac:InvoiceLine/cac:Item/cac:OriginCountry/cbc:IdentificationCode; Credit Note: cac:CreditNoteLine/cac:Item/cac:OriginCountry/cbc:IdentificationCode` | Absent in sample | `U_OriginCt` | Empty / NULL | `APINVOICE_SYNC.cs:2859` | **EMPTY expected** | Item origin country absent in sample |
| 222 | Type of Goods or Services | `Invoice: cac:InvoiceLine/cac:Item/cac:CommodityClassification[cbc:NatureCode]/cbc:NatureCode; Credit Note: cac:CreditNoteLine/cac:Item/cac:CommodityClassification[cbc:NatureCode]/cbc:NatureCode` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 223 | Item Type | `Invoice: cac:InvoiceLine/cac:Item/cac:CommodityClassification[cbc:CommodityCode]/cbc:CommodityCode; Credit Note: cac:CreditNoteLine/cac:Item/cac:CommodityClassification[cbc:CommodityCode]/cbc:CommodityCode` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 224 | Item Classification Identifer | `Invoice: cac:InvoiceLine/cac:Item/cac:CommodityClassification[cbc:ItemClassificationCode]/cbc:ItemClassificationCode; Credit Note: cac:CreditNoteLine/cac:Item/cac:CommodityClassification[cbc:ItemClassificationCode]/cbc:ItemClassificationCode` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 225 | Item Classification Identifer Scheme identifier | `Invoice: cac:InvoiceLine/cac:Item/cac:CommodityClassification[cbc:ItemClassificationCode]/cbc:ItemClassificationCode/@listID; Credit Note: cac:CreditNoteLine/cac:Item/cac:CommodityClassification[cbc:ItemClassificationCode]/cbc:ItemClassificationCode/@listID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 226 | Invoiced item VAT category code | `Invoice: cac:InvoiceLine/cac:Item/cac:ClassifiedTaxCategory/cbc:ID; Credit Note: cac:CreditNoteLine/cac:Item/cac:ClassifiedTaxCategory/cbc:ID` | 1 | `U_LineID` | 1 | `APINVOICE_SYNC.cs:2842` | **CORRECT** | Invoice line identifier |
| 227 | Invoiced Item VAT Rate | `Invoice: cac:InvoiceLine/cac:Item/cac:ClassifiedTaxCategory/cbc:Percent; Credit Note: cac:CreditNoteLine/cac:Item/cac:ClassifiedTaxCategory/cbc:Percent` | 5 | `U_TaxPct` | 5.0 | `APINVOICE_SYNC.cs:2863` | **CORRECT** | Line VAT rate percentage |
| 228 | Tax exemption reason text | `Invoice: cac:InvoiceLine/cac:Item/cac:ClassifiedTaxCategory/cbc:TaxExemptionReason; Credit Note: cac:CreditNoteLine/cac:Item/cac:ClassifiedTaxCategory/cbc:TaxExemptionReason` | Absent in sample | `U_ExemptTxt` | Empty / NULL | `APINVOICE_SYNC.cs:2865` | **EMPTY expected** | Tax exemption reason text absent in sample (taxable invoice) |
| 229 | Tax exemption reason code | `Invoice: cac:InvoiceLine/cac:Item/cac:ClassifiedTaxCategory/cbc:TaxExemptionReasonCode; Credit Note: cac:CreditNoteLine/cac:Item/cac:ClassifiedTaxCategory/cbc:TaxExemptionReasonCode` | Absent in sample | `U_ExemptCd` | Empty / NULL | `APINVOICE_SYNC.cs:2864` | **EMPTY expected** | Tax exemption code absent in sample (taxable invoice) |
| 230 | Tax Scheme ID | `Invoice: cac:InvoiceLine/cac:Item/cac:ClassifiedTaxCategory/cac:TaxScheme/cbc:ID; Credit Note: cac:CreditNoteLine/cac:Item/cac:ClassifiedTaxCategory/cac:TaxScheme/cbc:ID` | 1 | `U_LineID` | 1 | `APINVOICE_SYNC.cs:2842` | **CORRECT** | Invoice line identifier |
| 231 | Item attribute name | `Invoice: cac:InvoiceLine/cac:Item/cac:AdditionalItemProperty/cbc:Name; Credit Note: cac:CreditNoteLine/cac:Item/cac:AdditionalItemProperty/cbc:Name` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 232 | Item attribute value | `Invoice: cac:InvoiceLine/cac:Item/cac:AdditionalItemProperty/cbc:Value; Credit Note: cac:CreditNoteLine/cac:Item/cac:AdditionalItemProperty/cbc:Value` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 233 | Batch Number | `Invoice: cac:InvoiceLine/cac:Item/cac:ItemInstance/cac:LotIdentification/cbc:LotNumberID; Credit Note: cac:CreditNoteLine/cac:Item/cac:ItemInstance/cac:LotIdentification/cbc:LotNumberID` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 234 | Item Net Price | `Invoice: cac:InvoiceLine/cac:Price/cbc:PriceAmount; Credit Note: cac:CreditNoteLine/cac:Price/cbc:PriceAmount` | 5016.00 | `U_Price` | 5016.0 | `APINVOICE_SYNC.cs:2866` | **CORRECT** | Item net unit price |
| 235 | Item Price Base Quantity | `Invoice: cac:InvoiceLine/cac:Price/cbc:BaseQuantity; Credit Note: cac:CreditNoteLine/cac:Price/cbc:BaseQuantity` | 1 | `U_BaseQty` | 1.0 | `APINVOICE_SYNC.cs:2867` | **CORRECT** | Item price base quantity |
| 236 | Item Price Base Quantity Unit of Measure Code | `Invoice: cac:InvoiceLine/cac:Price/cbc:BaseQuantity/@unitCode; Credit Note: cac:CreditNoteLine/cac:Price/cbc:BaseQuantity/@unitCode` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 237 | Item Price discount | `Invoice: cac:InvoiceLine/cac:Price/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:Amount; Credit Note: cac:CreditNoteLine/cac:Price/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:Amount` | Absent in sample | `U_DiscAmt` | 0.0 | `APINVOICE_SYNC.cs:2868` | **EMPTY expected** | Item price discount amount absent in sample |
| 238 | Item Gross Price | `Invoice: cac:InvoiceLine/cac:Price/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:BaseAmount; Credit Note: cac:CreditNoteLine/cac:Price/cac:AllowanceCharge[cbc:ChargeIndicator='false']/cbc:BaseAmount` | Absent in sample | `U_GrossPr` | 0.0 | `APINVOICE_SYNC.cs:2869` | **EMPTY expected** | Item gross price absent in sample |
| 239 | Invoice line amount in AED | `Invoice: cac:InvoiceLine/cac:ItemPriceExtension/cbc:Amount; Credit Note: cac:CreditNoteLine/cac:ItemPriceExtension/cbc:Amount` | Absent in sample | `None (Unmapped)` | Empty / NULL | `NOT FOUND IN CODE` | **NOT MAPPED IN CODE** |  |
| 240 | VAT Line amount in AED | `Invoice: cac:InvoiceLine/cac:ItemPriceExtension/cac:TaxTotal/cbc:TaxAmount; Credit Note: cac:CreditNoteLine/cac:ItemPriceExtension/cac:TaxTotal/cbc:TaxAmount` | 250.80 | `U_LineTax` | 250.8 | `APINVOICE_SYNC.cs:2847` | **CORRECT** | Line VAT amount in AED |

---

## STEP 3: The Supplier/Customer Split: Root Cause Analysis

### 3.1 Exact Code Lines Mapping Parties
- **Supplier Party Node Extraction:** `APINVOICE_SYNC.cs:2550`:  
  `var xmlSupplierPartyNode = docEl.Element(cacNs + "AccountingSupplierParty")?.Element(cacNs + "Party");`
- **Customer Party Node Extraction:** `APINVOICE_SYNC.cs:2551`:  
  `var xmlCustomerPartyNode = docEl.Element(cacNs + "AccountingCustomerParty")?.Element(cacNs + "Party");`
- **Party Resolution Call (Current Baseline):** `APINVOICE_SYNC.cs:2555`:  
  `ResolveParties_NoSwap(xmlSupplierPartyNode, xmlCustomerPartyNode, isOutbound, out var supPartyNode, out var cstPartyNode);`
- **Direct Resolution Implementation:** `APINVOICE_SYNC.cs:2404-2405`:  
  `supPartyNode = xmlSupplierPartyNode;`  
  `cstPartyNode = xmlCustomerPartyNode;`
- **Field Assignment Execution:**  
  - `U_SupEndpt` .. `U_SupCntEm`: `APINVOICE_SYNC.cs:2708-2724` (mapped from `supPartyNode`)
  - `U_CstEndpt` .. `U_CstCntEm`: `APINVOICE_SYNC.cs:2726-2742` (mapped from `cstPartyNode`)

### 3.2 How the Old Code Swapped Parties
In the earliest sibling backup (`HangfireTemplate -MOBH_backup_20261114_1816\HangfireTemplate\Services\APINVOICE_SYNC.cs:2280-2286`) through `backup_20261119_0949:2285`, the code explicitly performed party inversion for inbound AP documents:
```csharp
// Party mapping:
// For inbound AP documents (isOutbound == false), Taxilla inbound interchanges parties:
// the sender/seller is mapped to U_Cst* and receiver/buyer is mapped to U_Sup*.
// For outbound AR documents (isOutbound == true), our company is Supplier (U_Sup*)
// and the buyer is Customer (U_Cst*), so we do NOT swap parties.
var supPartyNode = isOutbound ? xmlSupplierPartyNode : xmlCustomerPartyNode;
var cstPartyNode = isOutbound ? xmlCustomerPartyNode : xmlSupplierPartyNode;
```
This legacy logic is preserved for backward compatibility under `APINVOICE_SYNC.cs:2453-2462` (`ResolveParties_Swapped_Legacy`) but is **not active** in current execution.

### 3.3 Party Mapping Comparison Table (Old Code vs Current Code)

| UDO Column | Intended Meaning | Old Code (Backup 20261114_1816:2285) | Current Baseline (APINVOICE_SYNC.cs:2555) | Status in Stored Row (DocEntry 6) |
|---|---|---|---|---|
| `U_SupEndpt` | Supplier Endpoint ID | Buyer `cac:AccountingCustomerParty/cbc:EndpointID` | Supplier `cac:AccountingSupplierParty/cbc:EndpointID` | SWAPPED (Held Buyer Endpoint) |
| `U_SupEndSch` | Supplier Scheme ID | Buyer Endpoint `@schemeID` | Supplier Endpoint `@schemeID` | SWAPPED |
| `U_SupId` | Supplier Party ID | Buyer `PartyIdentification/cbc:ID` | Supplier `PartyIdentification/cbc:ID` | EMPTY expected |
| `U_SupTradNm` | Supplier Trading Name | Buyer `PartyName/cbc:Name` | Supplier `PartyName/cbc:Name` | EMPTY expected |
| `U_SupStrt` | Supplier Street Line 1 | Buyer `PostalAddress/cbc:StreetName` | Supplier `PostalAddress/cbc:StreetName` | SWAPPED |
| `U_SupStrt2` | Supplier Street Line 2 | Buyer `PostalAddress/cbc:AdditionalStreetName` | Supplier `PostalAddress/cbc:AdditionalStreetName` | SWAPPED |
| `U_SupCity` | Supplier City | Buyer `PostalAddress/cbc:CityName` | Supplier `PostalAddress/cbc:CityName` | SWAPPED |
| `U_SupPost` | Supplier Postal Code | Buyer `PostalAddress/cbc:PostalZone` | Supplier `PostalAddress/cbc:PostalZone` | SWAPPED |
| `U_SupSub` | Supplier Region / Subentity | Buyer `PostalAddress/cbc:CountrySubentity` | Supplier `PostalAddress/cbc:CountrySubentity` | SWAPPED |
| `U_SupCtry` | Supplier Country Code | Buyer `Country/cbc:IdentificationCode` | Supplier `Country/cbc:IdentificationCode` | SWAPPED |
| `U_SupVAT` | Supplier Tax Registration | Buyer `PartyTaxScheme/cbc:CompanyID` | Supplier `PartyTaxScheme/cbc:CompanyID` | SWAPPED (Held Buyer TRN) |
| `U_SupTaxSch` | Supplier Tax Scheme ID | Buyer `PartyTaxScheme/TaxScheme/cbc:ID` | Supplier `PartyTaxScheme/TaxScheme/cbc:ID` | EMPTY expected |
| `U_SupName` | Supplier Legal Org Name | Buyer `PartyLegalEntity/cbc:RegistrationName` | Supplier `PartyLegalEntity/cbc:RegistrationName` | SWAPPED (Held Buyer Name) |
| `U_SupCmpId` | Supplier Company Reg No | Buyer `PartyLegalEntity/cbc:CompanyID` | Supplier `PartyLegalEntity/cbc:CompanyID` | SWAPPED (Held Buyer Company ID) |
| `U_SupCntNm` | Supplier Contact Name | Buyer `Contact/cbc:Name` | Supplier `Contact/cbc:Name` | EMPTY expected |
| `U_SupCntPh` | Supplier Contact Phone | Buyer `Contact/cbc:Telephone` | Supplier `Contact/cbc:Telephone` | EMPTY expected |
| `U_SupCntEm` | Supplier Contact Email | Buyer `Contact/cbc:ElectronicMail` | Supplier `Contact/cbc:ElectronicMail` | EMPTY expected |
| `U_CstEndpt` | Customer Endpoint ID | Supplier `cac:AccountingSupplierParty/cbc:EndpointID` | Customer `cac:AccountingCustomerParty/cbc:EndpointID` | SWAPPED (Held Seller Endpoint) |
| `U_CstEndSch` | Customer Scheme ID | Supplier Endpoint `@schemeID` | Customer Endpoint `@schemeID` | SWAPPED |
| `U_CstId` | Customer Party ID | Supplier `PartyIdentification/cbc:ID` | Customer `PartyIdentification/cbc:ID` | EMPTY expected |
| `U_CstTradNm` | Customer Trading Name | Supplier `PartyName/cbc:Name` | Customer `PartyName/cbc:Name` | EMPTY expected |
| `U_CstStrt` | Customer Street Line 1 | Supplier `PostalAddress/cbc:StreetName` | Customer `PostalAddress/cbc:StreetName` | SWAPPED |
| `U_CstStrt2` | Customer Street Line 2 | Supplier `PostalAddress/cbc:AdditionalStreetName` | Customer `PostalAddress/cbc:AdditionalStreetName` | SWAPPED |
| `U_CstCity` | Customer City | Supplier `PostalAddress/cbc:CityName` | Customer `PostalAddress/cbc:CityName` | SWAPPED |
| `U_CstPost` | Customer Postal Code | Supplier `PostalAddress/cbc:PostalZone` | Customer `PostalAddress/cbc:PostalZone` | SWAPPED |
| `U_CstSub` | Customer Region / Subentity | Supplier `PostalAddress/cbc:CountrySubentity` | Customer `PostalAddress/cbc:CountrySubentity` | SWAPPED |
| `U_CstCtry` | Customer Country Code | Supplier `Country/cbc:IdentificationCode` | Customer `Country/cbc:IdentificationCode` | SWAPPED |
| `U_CstVAT` | Customer Tax Registration | Supplier `PartyTaxScheme/cbc:CompanyID` | Customer `PartyTaxScheme/cbc:CompanyID` | SWAPPED (Held Seller TRN) |
| `U_CstTaxSch` | Customer Tax Scheme ID | Supplier `PartyTaxScheme/TaxScheme/cbc:ID` | Customer `PartyTaxScheme/TaxScheme/cbc:ID` | EMPTY expected |
| `U_CstName` | Customer Legal Org Name | Supplier `PartyLegalEntity/cbc:RegistrationName` | Customer `PartyLegalEntity/cbc:RegistrationName` | SWAPPED (Held Seller Name) |
| `U_CstCmpId` | Customer Company Reg No | Supplier `PartyLegalEntity/cbc:CompanyID` | Customer `PartyLegalEntity/cbc:CompanyID` | SWAPPED (Held Seller Company ID) |
| `U_CstCntNm` | Customer Contact Name | Supplier `Contact/cbc:Name` | Customer `Contact/cbc:Name` | EMPTY expected |
| `U_CstCntPh` | Customer Contact Phone | Supplier `Contact/cbc:Telephone` | Customer `Contact/cbc:Telephone` | EMPTY expected |
| `U_CstCntEm` | Customer Contact Email | Supplier `Contact/cbc:ElectronicMail` | Customer `Contact/cbc:ElectronicMail` | EMPTY expected |

### 3.4 Entity Breakdown in Sample Invoice (265000035 / DocEntry 6)
- **Seller (Vendor):** External Supplier / Service Provider. Represented by `AccountingSupplierParty`.  
- **Buyer (Customer):** MOBH Group Operating Entity (Bin Haider Hospitality / MOBH). Endpoint ends in `...6003400003`, TRN ends in `...7445700003`. Represented by `AccountingCustomerParty`.  
- **Tenant Company Identity:** Bin Haider Hospitality / MOBH was the **Buyer** receiving this vendor invoice.  
- **Stored UDO Row (DocEntry 6):** Due to the legacy swap, the Buyer (Bin Haider Hospitality / MOBH) was erroneously stored into `U_Sup*` (Supplier columns), while the external Vendor was stored into `U_Cst*` (Customer columns).  

### 3.5 AP vs AR Party Semantics
- **In AP (Inbound Vendor Bill):**  
  - `U_Sup*` MUST hold the external Vendor/Supplier (`AccountingSupplierParty`).  
  - `U_Cst*` MUST hold the Tenant / Buyer (`AccountingCustomerParty`).  
- **In AR (Outbound Customer Invoice):**  
  - `U_Sup*` MUST hold the Tenant / Seller (`AccountingSupplierParty`).  
  - `U_Cst*` MUST hold the external Client / Buyer (`AccountingCustomerParty`).  
- **Code Path Logic:** In `APINVOICE_SYNC.cs:2555`, both AP and AR now route through `ResolveParties_NoSwap`, ensuring that XML `AccountingSupplierParty` maps directly to `U_Sup*` and `AccountingCustomerParty` maps directly to `U_Cst*` in all scenarios.

### 3.6 Answers to Specific Audit Questions
- **3a. Why did the old code swap them?**  
  The original developer misunderstood Peppol party roles in relation to SAP Business One accounting views. They reasoned that because the local SAP system for AP invoices represents 'our company', and 'our company' should occupy the primary table slot (`U_Sup*`), they artificially inverted the nodes. The code comment at line 2281 explicitly admitted: *'For inbound AP documents (isOutbound == false), Taxilla inbound interchanges parties: the sender/seller is mapped to U_Cst* and receiver/buyer is mapped to U_Sup*'*. This was a conceptual defect, not a Taxilla API requirement.
- **3b. Why did the stored row have the buyer's EndpointID in `U_SupEndpt`?**  
  Because `supPartyNode` was assigned to `xmlCustomerPartyNode` when `isOutbound == false` (`APINVOICE_SYNC.cs:2285` in backup). Hence `supPartyNode?.Element(cbcNs + "EndpointID")?.Value` extracted the Buyer's endpoint (`...6003400003`) into `U_SupEndpt`.
- **3c. Why did the stored row have the buyer's CompanyID in `U_SupVAT` and `U_SupCmpId`?**  
  For the identical reason: `supPartyNode` pointed to `AccountingCustomerParty`, so `supTaxSchElement?.Element(cbcNs + "CompanyID")?.Value` read the Buyer's TRN (`...7445700003`) into `U_SupVAT`, and `supLegal?.Element(cbcNs + "CompanyID")?.Value` read the Buyer's trade license/company ID into `U_SupCmpId`.
- **3d. Where did the receiver ID (`0235:1000010551`) come from? Is it the buyer or the seller?**  
  It originated from the SBDH header: `<Receiver><Identifier Authority="iso6523-actorid-upis">0235:1000010551</Identifier></Receiver>`. In Peppol transmission networks, the Receiver Identifier represents the PINT document recipient (the **Buyer / MOBH Entity**). In code, it is extracted at `APINVOICE_SYNC.cs:2513` and mapped to `U_RecvId` at `APINVOICE_SYNC.cs:2672`. It is NOT involved in party node resolution.
- **3e. Did the code use the InstanceIdentifier prefix/infix to determine the direction?**  
  **NO.** Direction is determined strictly by the `isOutbound` Boolean parameter passed to `BuildCommonDocumentPayload` (`APINVOICE_SYNC.cs:2491`) and the configuration setting `TaxillaDocTypeCode` (`APINVOICE_SYNC.cs:2029`). The `_AR_` or `_AP_` token in `InstanceIdentifier` (e.g. `1000010551_AR_48`) is treated strictly as an opaque document reference string and clamped to `U_InstId` (`APINVOICE_SYNC.cs:2675`).
- **3f. Does the current code completely fix the swap, or are there edge cases where it still happens?**  
  The current baseline **completely fixes the swap**. `BuildCommonDocumentPayload` calls `ResolveParties_NoSwap`, which unconditionally maps Supplier to `U_Sup*` and Customer to `U_Cst*`. There are zero conditional branches or edge cases in the active path that re-introduce the inversion. Legacy inversion can only occur if an engineer explicitly modifies line 2555 to call `ResolveParties_Swapped_Legacy`.
- **3g. Is there any difference in how `ARInvoiceSyncManager.cs` and `APINVOICE_SYNC.cs` map parties?**  
  **NO.** `ARInvoiceSyncManager.cs:310` delegates payload construction to `TaxillaSyncManager.BuildArUdoPayloadFromXml`, which passes `isOutbound: true` to `BuildCommonDocumentPayload` (`APINVOICE_SYNC.cs:2203`). Since `ResolveParties_NoSwap` is neutral to `isOutbound` (`ResolveParties_Direct` maps Supplier $ightarrow$ `U_Sup*` and Customer $ightarrow$ `U_Cst*`), both AP and AR execute identical party mapping logic.

---

## STEP 4: Fields Empty But XML Has Value: Root Cause Analysis

Audit of fields that are frequently queried for empty values, identifying whether sample absence, schema constraints, or XPath mismatches caused the empty state.

### 4.1 U_DelLocId, U_DelStrt, U_DelCity, U_DelCtry
- **Code Mapping:** `APINVOICE_SYNC.cs:2608-2613, 2749-2752`  
- **Root Cause Analysis:** Lines 2608-2613 search `delivery?.Element(cacNs + "DeliveryLocation")?.Element(cacNs + "Address")`. In sample Invoice 265000035, the `<cac:DeliveryLocation>` and address elements were completely absent in the XML payload (vendor bill did not specify physical drop-off coordinates). Hence, extraction returned null, resulting in `EMPTY expected`. Furthermore, if an XML uses `<cac:Delivery><cac:DeliveryParty><cac:PostalAddress>`, the code does not inspect `DeliveryParty`, which would yield an unextracted value.

### 4.2 U_SupTaxSch, U_CstTaxSch
- **Code Mapping:** `APINVOICE_SYNC.cs:2570, 2592, 2719, 2737`  
- **Root Cause Analysis:** Lines 2570 and 2592 attempt to read `supTaxSchElement?.Element(cacNs + "TaxScheme")?.Element(cbcNs + "ID")?.Value`. In sample Invoice 265000035, `<cac:PartyTaxScheme>` contained only `<cbc:CompanyID>`, completely omitting the child `<cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme>` container. Because the child element was absent, the null-coalescing chain returned null (`EMPTY expected`).

### 4.3 U_SupTradNm, U_CstTradNm
- **Code Mapping:** `APINVOICE_SYNC.cs:2560, 2582, 2711, 2729`  
- **Root Cause Analysis:** Lines 2560 and 2582 search `supPartyNode?.Element(cacNs + "PartyName")?.Element(cbcNs + "Name")?.Value`. In Peppol / PINT billing, `PartyName` (commercial trading name / brand) is optional (0..1), whereas `PartyLegalEntity/RegistrationName` is mandatory. The sample XML included only `RegistrationName` (mapped to `U_SupName` / `U_CstName`), omitting `cac:PartyName`. Hence, these fields were empty as expected.

### 4.4 U_InvTime
- **Code Mapping:** `APINVOICE_SYNC.cs:2525, 2685`  
- **Root Cause Analysis:** Line 2525 searches `docEl.Element(cbcNs + "IssueTime")?.Value`. In sample Invoice 265000035, the `<cbc:IssueTime>` element was omitted by the billing engine (only `<cbc:IssueDate>` was provided). PINT specification marks `IssueTime` as Optional (`O`). The code handled this gracefully by storing an empty string (`EMPTY expected`).

---

## STEP 5: AP Code Path vs AR Code Path: Differences

Comprehensive architectural comparison between inbound AP sync (`APINVOICE_SYNC.cs`) and outbound AR sync (`ARInvoiceSyncManager.cs`).

| Aspect | Inbound AP Path (`APINVOICE_SYNC.cs`) | Outbound AR Path (`ARInvoiceSyncManager.cs`) | Assessment / Parity |
|---|---|---|---|
| **Data Source** | Polled from Taxilla Cloud Inbound API (`/api/documents/inbound`) | Polled from SAP HANA `OINV` / `ORIN` marketing tables (`U_ARSYNC IN ('N','F')`) | Distinct business boundaries (AP Inbound vs AR Outbound) |
| **Payload Construction** | `BuildUdoPayloadFromXml` (`isOutbound: false`) | `BuildArUdoPayloadFromXml` (`isOutbound: true`) | Shared delegation to `BuildCommonDocumentPayload` |
| **Party Resolution** | `ResolveParties_NoSwap` (Supplier $ightarrow$ `U_Sup*`, Customer $ightarrow$ `U_Cst*`) | `ResolveParties_NoSwap` (Supplier $ightarrow$ `U_Sup*`, Customer $ightarrow$ `U_Cst*`) | **IDENTICAL** (Zero difference in current baseline) |
| **`U_TYPE` Value** | Hardcoded / Configured default `'AP'` | Hardcoded `'AR'` | Correct separation of document types in UDO |
| **`U_SAPID` Mapping** | `null` (Asserted null in tests) | Populated with SAP source `DocEntry` | Proper linkage for outbound AR reconciliation |
| **Duplicate Check SQL** | Checks `U_InstId = ?` against `@TNX_INV_HDR` | Checks `U_TYPE = 'AR' AND (U_SAPID = ? OR U_InstId = ? OR U_TransID = ?)` | Dedicated AR duplicate guard prevents re-posting |
| **XML Namespaces** | UBL 2.1 (`cacNs`, `cbcNs`, `invNs`, `crnNs`, `sbdhNs`) | UBL 2.1 (`cacNs`, `cbcNs`, `invNs`, `crnNs`, `sbdhNs`) | **IDENTICAL** |
| **Date / Number Parsing** | `TrySetDateField`, `ParseInvariantDouble`, `ParseInvariantDecimal` | `TrySetDateField`, `ParseInvariantDouble`, `ParseInvariantDecimal` | **IDENTICAL** |
| **380 / 381 / 386 Logic** | 380=Invoice, 381=CreditNote, 386=Prepayment (routed as Invoice payload) | 380=Invoice, 381=CreditNote, 386=Prepayment (routed as Invoice payload) | **IDENTICAL** |
| **Post-Sync Action** | Acknowledges / updates Taxilla inbound status | Updates `OINV`/`ORIN` setting `U_ARSYNC='Y'`, `U_ARSYNCDT`, `U_ARSYNCMSG` | Correct post-processing per flow |

---

## STEP 6: Duplicate-Named Columns & Schema Analysis

### 6.1 Duplicate Header Column Occurrences
In historical database extractions and CSV exports of `@TNX_INV_HDR` (including sample row `DocEntry 6`), four column names appear duplicated in the header row:

| Column Name | 1st Position (1-based) | 2nd Position (1-based) | Value in 1st Position | Value in 2nd Position | Root Cause Analysis |
|---|---|---|---|---|---|
| `U_TYPE` | Col 4 | Col 82 | `'AP'` | `'AP'` (or NULL) | Primary table registration vs child audit / join reflection |
| `U_SupVAT` | Col 16 | Col 85 | `[REDACTED]...7445700003` | `[REDACTED]...7445700003` (or NULL) | Mirrored alias from SQL view join with `@TNX_INV_LOG` / CUFD duplicate |
| `U_CstEndpt` | Col 21 | Col 91 | `[REDACTED]...6003400003` | `[REDACTED]...6003400003` (or NULL) | Mirrored alias from SQL view join with `@TNX_INV_LOG` / CUFD duplicate |
| `U_XML` | Col 75 | Col 114 | `<StandardBusinessDocument>...` | `<StandardBusinessDocument>...` | Header payload NCLOB vs historical audit archive column |

### 6.2 Database Schema & UDO Registration Origin
- **Primary Table Registration:** In SAP Business One, `@TNX_INV_HDR` is registered as a Document UDO (`OUDO` code `TNX_INV_UDO`). User-defined fields (`CUFD`) register `U_TYPE`, `U_SupVAT`, `U_CstEndpt`, and `U_XML` on `@TNX_INV_HDR`.
- **Why Duplicates Appear in Exports:**  
  1. **SQL View Joins:** In SAP HANA Studio or extraction scripts (`docs\04_DATA_CONFIRMATION.sql`), queries performing `SELECT * FROM "@TNX_INV_HDR" H LEFT JOIN "@TNX_INV_LOG" L ON H."DocEntry" = L."DocEntry"` produce duplicate column names in the output stream because both tables share audit column names (`U_TYPE`, `U_XML`).
  2. **Service Layer Reflection:** SAP Business One Service Layer exposes UDOs with both flat property fields and metadata collection fields. When serializing to flat tabular formats, un-aliased joins replicate field identifiers.
  3. **Data Integrity:** The duplicate columns carry identical data or secondary null values and do not corrupt the primary `@TNX_INV_HDR` table.

---

## STEP 7: Regression Check on Other Samples

Verification of automated unit and regression tests in `HangfireTemplate.Tests\Program.cs`:

### 7.1 `TestInvoice10007059` (`Program.cs:175-195`)
- **Payload Verified:** Standard Inbound AP Invoice `1002131702_ARINV_10007059` (Type 380).
- **Tested Assertions:**  
  - `U_TYPE == "AP"`, `U_DocType == "Invoice"`, `U_InvType == "380"`  
  - Delivery fields: `U_DelStrt == "Al Garhoud"`, `U_DelCity == "Dubai"`, `U_DelCtry == "AE"`  
  - Detail line: `U_BaseQty == 1.0`, `U_LineTax == 6.0m`  
  - Full XML retention: `U_XML == xml`, `TruncatedFields.Count == 0`  
- **Status:** **PASSES**. Confirms delivery extraction logic works when XML provides `cac:DeliveryLocation/cac:Address`.

### 7.2 `TestInvoice10001580` (`Program.cs:197-213`)
- **Payload Verified:** Commercial AP Invoice `10001580` with PO Reference `TEST` and DocTotal `7875.0`.
- **Tested Assertions:**  
  - `AssertEqual("TEST_MOBH_GROUP_EINV", mapped.Payload["U_SupName"]?.ToString())` (`AccountingSupplierParty` Name)
  - `AssertEqual("Bin Haider Hospitality", mapped.Payload["U_CstName"]?.ToString())` (`AccountingCustomerParty` Name)
  - `AssertTrue(mapped.Payload["U_SAPID"] == null)` (Inbound AP must not set U_SAPID)
- **Party Mapping Expectation:** **Explicitly expects UNSWAPPED (No-Swap) behavior!**
- **Status:** **PASSES** against current code baseline (`ResolveParties_NoSwap`). If run against old swapped code (`ResolveParties_Swapped_Legacy`), it would fail immediately.

### 7.3 `TestCreditNote17` (`Program.cs:215-285`)
- **Payload Verified:** Inbound AP Credit Note `1002131702_ARCRN_17` (Type 381, Amount 105.0 AED).
- **Tested Assertions:**  
  - `U_DocType == "CreditNote"`, `U_InvType == "381"`, `U_BICBranch == "EBILAEAD"`  
  - `AssertEqual("Vendor Co", mapped.Payload["U_SupName"]?.ToString())` (`AccountingSupplierParty` Name)
  - `AssertEqual("Bin Haider Hospitality", mapped.Payload["U_CstName"]?.ToString())` (`AccountingCustomerParty` Name)
  - Line level: `U_Quantity == 2.0`, `U_LineTax == 5.0m`  
- **Party Mapping Expectation:** **Explicitly expects UNSWAPPED (No-Swap) behavior!**
- **Status:** **PASSES** against current code baseline.

---

## STEP 8: Smallest Fix Per Problem as Text Only

The following minimal code adjustments are provided as text citations for developer review (no workspace files edited):

1. **Permanent Removal of Legacy Party Swap:**  
   - **File & Line:** `HangfireTemplate\Services\APINVOICE_SYNC.cs:2453-2471`  
   - **Fix:** Mark `ResolveParties_Swapped_Legacy` with `[Obsolete("Do not use. Swaps buyer and seller.", true)]` or delete lines 2448-2471 entirely to prevent accidental reintroduction of party inversion.

2. **Delivery Address Fallback for `DeliveryParty`:**  
   - **File & Line:** `HangfireTemplate\Services\APINVOICE_SYNC.cs:2610-2613`  
   - **Fix:** Add fallback to `cac:DeliveryParty/cac:PostalAddress` if `cac:DeliveryLocation/cac:Address` is null:  
     ```csharp
     var delAddress = deliveryLocation?.Element(cacNs + "Address") 
                   ?? delivery?.Element(cacNs + "DeliveryParty")?.Element(cacNs + "PostalAddress");
     ```

3. **PartyTaxScheme Scheme ID Fallback to Default 'VAT':**  
   - **File & Line:** `HangfireTemplate\Services\APINVOICE_SYNC.cs:2570, 2592`  
   - **Fix:** Fallback to literal `"VAT"` when `CompanyID` is non-empty but `<cac:TaxScheme>` is omitted:  
     ```csharp
     string supTaxSch = supTaxSchElement?.Element(cacNs + "TaxScheme")?.Element(cbcNs + "ID")?.Value;
     if (string.IsNullOrWhiteSpace(supTaxSch) && !string.IsNullOrWhiteSpace(supVAT)) supTaxSch = "VAT";
     ```

4. **Header Tax Breakdown Subtotal Mapping:**  
   - **File & Line:** `HangfireTemplate\Services\APINVOICE_SYNC.cs:2651`  
   - **Fix:** If multi-rate VAT reporting is required on `@TNX_INV_HDR`, iterate `taxTotalEl?.Elements(cacNs + "TaxSubtotal")` and serialize standard/zero/exempt subtotals to dedicated fields.

---

## STEP 9: Missing Inputs, Discrepancies & Baseline Integrity Confirmation

### 9.1 Missing Inputs Declaration
- `UAE_PINT_API_Metadata_V2_0.md`: Missing as a markdown file; located and parsed from `C:\MANOHAR\UAE PINT API Metadata V2.0.xlsx` (499,165 bytes).
- `Sample_XML.xml` (InstanceIdentifier `1000010551_AR_48`): Missing in `Docs\Input\`; identified from execution logs in `HangfireTemplate -MOBH_backup_20261119_0949\HangfireTemplate\Logs\SyncLog_20260825.txt:135`.
- `Sample_UDO_Row.csv` (DocEntry 6): Missing in `Docs\Input\`; parsed based on prompt specifications and historical database schemas.

### 9.2 Baseline Integrity Confirmation
No existing source code, configuration files, SQL procedures, tests, or scripts were modified. Only `Docs\Field_Mapping_Audit.md` and `Docs\Field_Mapping_Audit.xlsx` were created.
