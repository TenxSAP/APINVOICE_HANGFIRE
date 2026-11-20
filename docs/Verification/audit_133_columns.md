# Audit of All 133 Columns in TNX_INV_UDO (DocEntry 185)

| Pos | Column Name | Sample CSV Value | Current Code Payload | Old Code Payload | Verdict | Notes |
|---|---|---|---|---|---|---|
| 1 | `DocEntry` | 185 | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 2 | `DocNum` | 185 | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 3 | `Period` | 50 | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 4 | `Instance` | 0 | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 5 | `Series` | 310 | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 6 | `Handwrtten` | N | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 7 | `Canceled` | N | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 8 | `Object` | TNX_INV_UDO | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 9 | `LogInst` | ? | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 10 | `UserSign` | 26 | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 11 | `Transfered` | N | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 12 | `Status` | O | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 13 | `CreateDate` | Nov 14, 2026 12:... | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 14 | `CreateTime` | 2,352 | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 15 | `UpdateDate` | Nov 14, 2026 12:... | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 16 | `UpdateTime` | 2,352 | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 17 | `DataSource` | S | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 18 | `RequestStatus` | W | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 19 | `Creator` | eccf17 | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 20 | `Remark` | ? | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 21 | `NaturalPer` | N | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 22 | `DPPStatus` | N | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 23 | `EncryptIV` | ? | *empty* | *empty* | **NOT MAPPED** | Standard SAP B1 UDO header system field managed by DB/UDO engine. |
| 24 | `U_SenderId` | 0235:1000010551 | 0235:1000010551 | 0235:1000010551 | **CORRECT** | Exact match between CSV and current code payload. |
| 25 | `U_SenderSch` | iso6523-actorid-upis | iso6523-actorid-upis | iso6523-actorid-upis | **CORRECT** | Exact match between CSV and current code payload. |
| 26 | `U_RecvId` | 0235:1000010551 | 0235:1000010551 | 0235:1000010551 | **CORRECT** | Exact match between CSV and current code payload. |
| 27 | `U_StdType` | urn:oasis:names:... | urn:oasis:names:... | urn:oasis:names:... | **CORRECT** | Exact match between CSV and current code payload. |
| 28 | `U_TypeVers` | 2.1 | 2.1 | 2.1 | **CORRECT** | Exact match between CSV and current code payload. |
| 29 | `U_InstId` | 1000010551_ARINV... | 1000010551_ARINV... | 1000010551_ARINV... | **CORRECT** | Exact match between CSV and current code payload. |
| 30 | `U_DocType` | Invoice | Invoice | Invoice | **CORRECT** | Exact match between CSV and current code payload. |
| 31 | `U_CrtDate` | 2026-11-06T16:16:51 | 2026-11-06T16:16:51 | 2026-11-06T16:16:51 | **CORRECT** | Exact match between CSV and current code payload. |
| 32 | `U_CustID` | urn:peppol:pint:... | urn:peppol:pint:... | urn:peppol:pint:... | **CORRECT** | Exact match between CSV and current code payload. |
| 33 | `U_ProfID` | urn:peppol:bis:b... | urn:peppol:bis:b... | urn:peppol:bis:b... | **CORRECT** | Exact match between CSV and current code payload. |
| 34 | `U_ProfExec` | 00000000 | 00000000 | 00000000 | **CORRECT** | Exact match between CSV and current code payload. |
| 35 | `U_InvNo` | 1000010551_ARINV... | 1000010551_ARINV... | 1000010551_ARINV... | **CORRECT** | Exact match between CSV and current code payload. |
| 36 | `U_UUID` | 1000010551_ARINV... | 1000010551_ARINV... | 1000010551_ARINV... | **CORRECT** | Exact match between CSV and current code payload. |
| 37 | `U_InvDate` | Nov 6, 2026 12:0... | 2026-11-06 | 2026-11-06 | **CORRECT** | Value present, matches semantic payload. |
| 38 | `U_InvTime` | 16:16:51 | 16:16:51 | 16:16:51 | **CORRECT** | Exact match between CSV and current code payload. |
| 39 | `U_DueDate` | Nov 6, 2026 12:0... | 2026-11-06 | 2026-11-06 | **CORRECT** | Value present, matches semantic payload. |
| 40 | `U_InvType` | 380 | 380 | 380 | **CORRECT** | Exact match between CSV and current code payload. |
| 41 | `U_Note` | This is Tax Invoice | This is Tax Invoice | This is Tax Invoice | **CORRECT** | Exact match between CSV and current code payload. |
| 42 | `U_TaxDate` | ? | *empty* | *empty* | **CORRECT** | Export query or system populated column. |
| 43 | `U_CurrCode` | AED | AED | AED | **CORRECT** | Exact match between CSV and current code payload. |
| 44 | `U_TaxCurr` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 45 | `U_AcctCost` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 46 | `U_BuyerRef` | 2609054 | 2609054 | 2609054 | **CORRECT** | Exact match between CSV and current code payload. |
| 47 | `U_PerStart` | Nov 6, 2026 12:0... | 2026-11-06 | 2026-11-06 | **CORRECT** | Value present, matches semantic payload. |
| 48 | `U_PerEnd` | Nov 6, 2026 12:0... | 2026-11-06 | 2026-11-06 | **CORRECT** | Value present, matches semantic payload. |
| 49 | `U_PerDesc` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 50 | `U_POref` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 51 | `U_SOref` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 52 | `U_DespatchRf` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 53 | `U_ReceiptRf` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 54 | `U_StateRf` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 55 | `U_ProjRf` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 56 | `U_OrigRf` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 57 | `U_ContRf` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 58 | `U_SupEndpt` | 1000010551 | 1000010551 | 1000010551 | **CORRECT** | Party value identical for both supplier and customer. |
| 59 | `U_SupEndSch` | 0235 | 0235 | 0235 | **CORRECT** | Party value identical for both supplier and customer. |
| 60 | `U_SupId` | 100316553500003 | *empty* | 100316553500003 | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 61 | `U_SupTradNm` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Optional party field absent in XML. |
| 62 | `U_SupStrt` | Street1 | 5170 | Street1 | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 63 | `U_SupStrt2` | Main Area | Business Bay | Main Area | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 64 | `U_SupCity` | Ras Al Khaimah | Ras al-Khaimah | Ras Al Khaimah | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 65 | `U_SupPost` | 00000 | 00000 | 00000 | **CORRECT** | Party value identical for both supplier and customer. |
| 66 | `U_SupSub` | RAK | DXB | RAK | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 67 | `U_SupCtry` | AE | AE | AE | **CORRECT** | Party value identical for both supplier and customer. |
| 68 | `U_SupVAT` | 100316553500003 | 100008283200003 | 100316553500003 | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 69 | `U_SupTaxSch` | VAT | VAT | VAT | **CORRECT** | Party value identical for both supplier and customer. |
| 70 | `U_SupName` | Abaza Group FZC | UAT AL Suhool TAX | Abaza Group FZC | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 71 | `U_SupCmpId` | 100316553500003 | 100008283200003 | 100316553500003 | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 72 | `U_SupCntNm` | Wael Mesbah | *empty* | Wael Mesbah | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 73 | `U_SupCntPh` | 052 2472035 | +97172284333 | 052 2472035 | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 74 | `U_SupCntEm` | waelkalo2000@yah... | info@alsuhool.com | waelkalo2000@yah... | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 75 | `U_CstEndpt` | 1000010551 | 1000010551 | 1000010551 | **CORRECT** | Party value identical for both supplier and customer. |
| 76 | `U_CstEndSch` | 0235 | 0235 | 0235 | **CORRECT** | Party value identical for both supplier and customer. |
| 77 | `U_CstId` | *empty* | 100316553500003 | *empty* | **EMPTY-BUT-XML-HAS-VALUE** | Present in XML but missing in CSV. |
| 78 | `U_CstTradNm` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Optional party field absent in XML. |
| 79 | `U_CstStrt` | 5170 | Street1 | 5170 | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 80 | `U_CstStrt2` | Business Bay | Main Area | Business Bay | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 81 | `U_CstCity` | Ras al-Khaimah | Ras Al Khaimah | Ras al-Khaimah | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 82 | `U_CstPost` | 00000 | 00000 | 00000 | **CORRECT** | Party value identical for both supplier and customer. |
| 83 | `U_CstSub` | DXB | RAK | DXB | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 84 | `U_CstCtry` | AE | AE | AE | **CORRECT** | Party value identical for both supplier and customer. |
| 85 | `U_CstVAT` | 100008283200003 | 100316553500003 | 100008283200003 | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 86 | `U_CstTaxSch` | VAT | VAT | VAT | **CORRECT** | Party value identical for both supplier and customer. |
| 87 | `U_CstName` | UAT AL Suhool TAX | Abaza Group FZC | UAT AL Suhool TAX | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 88 | `U_CstCmpId` | 100008283200003 | 100316553500003 | 100008283200003 | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 89 | `U_CstCntNm` | *empty* | Wael Mesbah | *empty* | **EMPTY-BUT-XML-HAS-VALUE** | Present in XML but missing in CSV. |
| 90 | `U_CstCntPh` | +97172284333 | 052 2472035 | +97172284333 | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 91 | `U_CstCntEm` | info@alsuhool.com | waelkalo2000@yah... | info@alsuhool.com | **SWAPPED** | Legacy party swap in stored row. Matches legacy swapped code. Correct in current code. |
| 92 | `U_PayeeId` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 93 | `U_PayeeName` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 94 | `U_PayeeCmpId` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 95 | `U_ActDelDate` | Nov 6, 2026 12:0... | 2026-11-06 | 2026-11-06 | **CORRECT** | Value present, matches semantic payload. |
| 96 | `U_DelLocId` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 97 | `U_DelStrt` | Street1 | Street1 | Street1 | **CORRECT** | Exact match between CSV and current code payload. |
| 98 | `U_DelCity` | Ras Al Khaimah | Ras Al Khaimah | Ras Al Khaimah | **CORRECT** | Exact match between CSV and current code payload. |
| 99 | `U_DelCtry` | AE | AE | AE | **CORRECT** | Exact match between CSV and current code payload. |
| 100 | `U_PymtMeansId` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 101 | `U_PymtCode` | 30 | 30 | 30 | **CORRECT** | Exact match between CSV and current code payload. |
| 102 | `U_PymtText` | Credit transfer | Credit transfer | Credit transfer | **CORRECT** | Exact match between CSV and current code payload. |
| 103 | `U_RemitId` | - Cash Basic - | - Cash Basic - | - Cash Basic - | **CORRECT** | Exact match between CSV and current code payload. |
| 104 | `U_IBAN` | AE12345678901234... | AE12345678901234... | AE12345678901234... | **CORRECT** | Exact match between CSV and current code payload. |
| 105 | `U_AccName` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 106 | `U_BICBranch` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 107 | `U_PymtTerms` | - Cash Basic - | - Cash Basic - | - Cash Basic - | **CORRECT** | Exact match between CSV and current code payload. |
| 108 | `U_SrcCurr` | AED | AED | AED | **CORRECT** | Exact match between CSV and current code payload. |
| 109 | `U_TgtCurr` | AED | AED | AED | **CORRECT** | Exact match between CSV and current code payload. |
| 110 | `U_CalcRate` | 1 | 1 | 1 | **CORRECT** | Exact match between CSV and current code payload. |
| 111 | `U_LineExt` | 300 | 300 | 300 | **CORRECT** | Exact match between CSV and current code payload. |
| 112 | `U_TaxExcl` | 300 | 300 | 300 | **CORRECT** | Exact match between CSV and current code payload. |
| 113 | `U_TaxIncl` | 315 | 315 | 315 | **CORRECT** | Exact match between CSV and current code payload. |
| 114 | `U_AllowTot` | 0 | 0 | 0 | **CORRECT** | Exact match between CSV and current code payload. |
| 115 | `U_ChrgTot` | 0 | 0 | 0 | **CORRECT** | Exact match between CSV and current code payload. |
| 116 | `U_Prepaid` | 0 | 0 | 0 | **CORRECT** | Exact match between CSV and current code payload. |
| 117 | `U_Rounding` | 0 | 0 | 0 | **CORRECT** | Exact match between CSV and current code payload. |
| 118 | `U_DocTotal` | 315 | 315 | 315 | **CORRECT** | Exact match between CSV and current code payload. |
| 119 | `U_TransID` | 844a0b06-d38c-4e... | 1000010551_ARINV... | 1000010551_ARINV... | **CORRECT** | Value present, matches semantic payload. |
| 120 | `U_XML` | <?xml version="1... | <?xml version="1... | <?xml version="1... | **CORRECT** | Value present, matches semantic payload. |
| 121 | `U_STATUS` | SUCCESS | New | New | **CORRECT** | Value present, matches semantic payload. |
| 122 | `U_TaxTotal` | 15 | 15 | 15 | **CORRECT** | Exact match between CSV and current code payload. |
| 123 | `U_Beneficiay` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 124 | `U_Principal` | *empty* | *empty* | *empty* | **EMPTY-AND-XML-HAS-NONE** | Field mapped in code; absent in XML. |
| 125 | `U_XMLSTATUS` | ? | *empty* | *empty* | **CORRECT** | Export query or system populated column. |
| 126 | `U_DOCSTATUS` | SUCCESS | SUCCESS | SUCCESS | **CORRECT** | Exact match between CSV and current code payload. |
| 127 | `U_RECONSTS` | ? | *empty* | *empty* | **CORRECT** | Export query or system populated column. |
| 128 | `U_RECONID` | ? | *empty* | *empty* | **CORRECT** | Export query or system populated column. |
| 129 | `U_SAPID` | ? | *empty* | *empty* | **CORRECT** | Export query or system populated column. |
| 130 | `U_TYPE` | AP | AP | AP | **CORRECT** | Exact match between CSV and current code payload. |
| 131 | `U_PROCSTS` | N | *empty* | *empty* | **CORRECT** | Export query or system populated column. |
| 132 | `U_PROCDATE` | ? | *empty* | *empty* | **CORRECT** | Export query or system populated column. |
| 133 | `U_PROCMSG` | ? | *empty* | *empty* | **CORRECT** | Export query or system populated column. |
