-- =========================================================================================
-- SCRIPT: Detect_Swapped_Rows.sql
-- PURPOSE: READ-ONLY query to identify legacy swapped rows in SAP B1 UDO table [@TNX_INV_HDR]
-- CUTOVER DATE: 2026-11-19 (Date when ResolveParties_NoSwap fix was deployed)
-- NOTE: READ-ONLY SCRIPT. DOES NOT MODIFY ANY DATA OR SCHEMA.
-- =========================================================================================

-- 1. Summary of Documents Ingested Prior to Cutover Date Grouped by U_TYPE
SELECT 
    T0."U_TYPE" AS "Document_Type",
    COUNT(*) AS "Total_Count",
    MIN(T0."CreateDate") AS "Earliest_CreateDate",
    MAX(T0."CreateDate") AS "Latest_CreateDate"
FROM "@TNX_INV_HDR" T0
WHERE T0."CreateDate" < '2026-11-19'
GROUP BY T0."U_TYPE"
ORDER BY T0."U_TYPE";

-- 2. Detail List of Potential Swapped Inbound AP Invoices
-- In legacy code, Inbound AP documents had Supplier and Customer inverted:
-- U_Sup* received Customer data, and U_Cst* received Supplier data.
SELECT 
    T0."DocEntry",
    T0."DocNum",
    T0."CreateDate",
    T0."U_TYPE",
    T0."U_InvNo",
    T0."U_InstId",
    -- Displaying masked TRNs (last 4 characters only)
    CASE 
        WHEN LENGTH(T0."U_SupVAT") > 4 THEN '***' || RIGHT(T0."U_SupVAT", 4)
        ELSE T0."U_SupVAT"
    END AS "Stored_U_SupVAT_Masked",
    T0."U_SupName" AS "Stored_U_SupName",
    CASE 
        WHEN LENGTH(T0."U_CstVAT") > 4 THEN '***' || RIGHT(T0."U_CstVAT", 4)
        ELSE T0."U_CstVAT"
    END AS "Stored_U_CstVAT_Masked",
    T0."U_CstName" AS "Stored_U_CstName",
    T0."U_DocTotal"
FROM "@TNX_INV_HDR" T0
WHERE T0."CreateDate" < '2026-11-19'
  AND (T0."U_TYPE" = 'AP' OR T0."U_TYPE" IS NULL)
ORDER BY T0."DocEntry" DESC;

-- 3. Verification against Tenant Company VAT / Partner Master Data
-- If the tenant's own TRN matches U_SupVAT on an Inbound AP invoice, it confirms the row is inverted!
-- (On an Inbound AP invoice, the tenant is the Customer, so tenant TRN should be in U_CstVAT, not U_SupVAT).
SELECT 
    T0."DocEntry",
    T0."U_InvNo",
    T0."CreateDate",
    'CONFIRMED_SWAPPED_INBOUND_AP' AS "Detection_Reason",
    T0."U_SupName" AS "Current_SupName_NeedsSwapToCst",
    T0."U_CstName" AS "Current_CstName_NeedsSwapToSup"
FROM "@TNX_INV_HDR" T0
CROSS JOIN "OADM" T1  -- SAP B1 Company Info table
WHERE T0."CreateDate" < '2026-11-19'
  AND T0."U_TYPE" = 'AP'
  AND T0."U_SupVAT" = T1."TaxIdNum" -- Tenant's own VAT is in Supplier VAT!
ORDER BY T0."DocEntry" DESC;
