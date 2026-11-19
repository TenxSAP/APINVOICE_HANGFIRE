-- ====================================================================================================
-- 04_DATA_CONFIRMATION.sql
-- SAP Business One (SAP HANA Dialect) Ready-to-Run SELECT-Only Verification & Confirmation Scripts
-- 
-- System: HangfireTemplate -MOBH (Multi-Tenant Inbound AP & Outbound AR Sync)
-- Target Database: SAP HANA 2.0 (SAP Business One 10.0)
-- 
-- Execution Safety:
-- 1. All queries are strictly READ-ONLY (SELECT-only; zero INSERT, UPDATE, DELETE, or DDL).
-- 2. Syntax is tailored to SAP HANA dialect (double-quoted identifiers, standard string concatenation ||,
--    explicit CAST(... AS NVARCHAR(50)), and ISO dates).
-- 3. Execution Status: NOT EXECUTED AGAINST LIVE SAP HANA; SYNTAX AND METADATA REVIEWED ONLY.
--
-- INSTRUCTION:
-- Before executing any query below, set the schema context to your target tenant company database:
-- SET SCHEMA "<TENANT_COMPANY_DB>";
-- (e.g. SET SCHEMA "TEST_BIN_HAIDER_HOSPITALITY_EINV"; or SET SCHEMA "TEST_MOBH_RE_EINV";)
-- ====================================================================================================

-- ----------------------------------------------------------------------------------------------------
-- GROUP A: METADATA & SCHEMA READINESS CHECKS
-- ----------------------------------------------------------------------------------------------------

-- [Q-A01] Verify Taxilla Sync Version Stamp in Add-On Registry Table (@TNX_DB)
-- What it proves: Proves that the TenXFrameWork add-on ran EnsureTaxillaSyncFields() on this database.
-- Expected Result: Exactly 1 row with Code = 'TAXILLA_SYNC' and U_Version = 'v1.0.0'.
-- What a bad result means: Add-on has not completed metadata setup; UDFs may be missing.
SELECT "Code", "U_Version" 
FROM "@TNX_DB" 
WHERE "Code" = 'TAXILLA_SYNC';

-- [Q-A02] Verify All 9 Required Taxilla Sync CUFD Metadata Registrations
-- What it proves: Confirms all required UDFs exist on @TNX_INV_HDR (3), OINV (3), and ORIN (3).
-- Expected Result: Exactly 9 rows matching the expected TypeID, EditSize, and Description.
-- What a bad result means: TenantGuard will abort sync with TENANT_NOT_READY.
SELECT "TableID", "AliasID", "Descr", "TypeID", "EditSize", "Dflt"
FROM "CUFD"
WHERE ("TableID" = '@TNX_INV_HDR' AND "AliasID" IN ('TYPE', 'SAPID', 'PROCSTS'))
   OR ("TableID" = 'OINV' AND "AliasID" IN ('ARSYNC', 'ARSYNCDT', 'ARSYNCMSG'))
   OR ("TableID" = 'ORIN' AND "AliasID" IN ('ARSYNC', 'ARSYNCDT', 'ARSYNCMSG'))
ORDER BY "TableID", "AliasID";

-- [Q-A03] Verify Physical Existence of UDO Master Table (@TNX_INV_HDR) and Lines (@TNX_INV_DTL)
-- What it proves: Verifies that physical HANA tables exist in the current schema.
-- Expected Result: Exactly 2 rows: @TNX_INV_HDR and @TNX_INV_DTL.
-- What a bad result means: UDO tables have not been created; Service Layer posts will fail.
SELECT "TABLE_NAME", "RECORD_COUNT"
FROM "M_TABLES"
WHERE "SCHEMA_NAME" = CURRENT_SCHEMA
  AND "TABLE_NAME" IN ('@TNX_INV_HDR', '@TNX_INV_DTL');

-- [Q-A04] Verify Electronic Invoice UDO Registration in SAP B1 (OUDO)
-- What it proves: Verifies that Service Layer UDO endpoint 'TNX_INV_UDO' is registered and points to @TNX_INV_HDR.
-- Expected Result: Exactly 1 row where TableName = 'TNX_INV_HDR' and CanLog = 'Y' or 'N'.
-- What a bad result means: Service Layer calls to /b1s/v1/TNX_INV_UDO will return HTTP 404 / 400.
SELECT "Code", "Name", "TableName", "LogTable"
FROM "OUDO"
WHERE "Code" = 'TNX_INV_UDO';


-- ----------------------------------------------------------------------------------------------------
-- GROUP B: INBOUND A/P INVOICE SYNCHRONIZATION CONFIRMATION
-- ----------------------------------------------------------------------------------------------------

-- [Q-B01] Inbound AP Summary Count by Processing Status
-- What it proves: Overview of all inbound AP invoices recorded in the UDO header table.
-- Expected Result: Grouped summary by U_STATUS and U_DOCSTATUS.
-- What a bad result means: If rows exist with empty U_STATUS or unexpected values, investigate payload parsing.
SELECT 
    IFNULL("U_TYPE", 'AP') AS "DocType",
    IFNULL("U_STATUS", 'EMPTY') AS "Status",
    IFNULL("U_DOCSTATUS", 'EMPTY') AS "DocStatus",
    COUNT(*) AS "TotalDocuments"
FROM "@TNX_INV_HDR"
WHERE UPPER(IFNULL("U_TYPE", 'AP')) = 'AP'
GROUP BY "U_TYPE", "U_STATUS", "U_DOCSTATUS";

-- [Q-B02] Find Inbound AP Document by Instance ID or Flow Transaction ID
-- What it proves: Confirms exact payload and header metadata for a specific Taxilla transaction.
-- Expected Result: 1 row with matching U_InstId, party details, and monetary totals.
-- What a bad result means: Document was not synced or failed during Service Layer posting.
SELECT 
    "DocEntry", "DocNum", "U_InstId", "U_TransID", "U_InvNo", "U_InvDate",
    "U_SupName", "U_SupVAT", "U_CstName", "U_CstVAT",
    "U_LineExt", "U_TaxTotal", "U_DocTotal", "CreateDate", "CreateTime"
FROM "@TNX_INV_HDR"
WHERE UPPER(IFNULL("U_TYPE", 'AP')) = 'AP'
  AND ("U_InstId" = '1002131702_ARINV_10007059' OR "U_TransID" = 'TX_SAMPLE_001');

-- [Q-B03] Verify AP Header With Associated Line Items (Child Lines Join)
-- What it proves: Validates the physical relational join between @TNX_INV_HDR and @TNX_INV_DTL.
-- Join Condition: D."DocEntry" = H."DocEntry"
-- Expected Result: Returns header fields joined with all child line items for that document.
-- What a bad result means: If header exists but 0 lines returned, child collection mapping failed.
SELECT 
    H."DocEntry" AS "HdrDocEntry",
    H."U_InstId",
    H."U_InvNo",
    D."LineId",
    D."U_ItemCode",
    D."U_ItemName",
    D."U_Quantity",
    D."U_UnitCode",
    D."U_Price",
    D."U_LineTotal",
    D."U_TaxCode",
    D."U_TaxPct",
    D."U_LineTax"
FROM "@TNX_INV_HDR" H
INNER JOIN "@TNX_INV_DTL" D ON D."DocEntry" = H."DocEntry"
WHERE UPPER(IFNULL(H."U_TYPE", 'AP')) = 'AP'
  AND H."U_InstId" = '1002131702_ARINV_10007059'
ORDER BY D."LineId" ASC;

-- [Q-B04] Detect Orphaned AP Invoices (Header With Zero Line Items)
-- What it proves: Integrity audit ensuring no incomplete or corrupted documents exist.
-- Expected Result: 0 rows.
-- What a bad result means: Reconcile will flag ApMissingChildLinesCount > 0; investigates Service Layer child collection payload.
SELECT 
    H."DocEntry", H."U_InstId", H."U_InvNo", H."CreateDate"
FROM "@TNX_INV_HDR" H
LEFT JOIN "@TNX_INV_DTL" D ON D."DocEntry" = H."DocEntry"
WHERE UPPER(IFNULL(H."U_TYPE", 'AP')) = 'AP'
  AND D."DocEntry" IS NULL;

-- [Q-B05] Audit Inbound AP Monetary Totals Sanity (Header Line Extension vs Sum of Lines)
-- What it proves: Confirms line net totals sum up to the header's U_LineExt amount.
-- Expected Result: 0 rows with Discrepancy > 0.05.
-- What a bad result means: XML rounding or line omission discrepancy between header and detail.
SELECT 
    H."DocEntry",
    H."U_InstId",
    H."U_LineExt" AS "HeaderLineExt",
    SUM(D."U_LineTotal") AS "CalculatedLinesTotal",
    ROUND(ABS(H."U_LineExt" - SUM(D."U_LineTotal")), 2) AS "Discrepancy"
FROM "@TNX_INV_HDR" H
INNER JOIN "@TNX_INV_DTL" D ON D."DocEntry" = H."DocEntry"
WHERE UPPER(IFNULL(H."U_TYPE", 'AP')) = 'AP'
GROUP BY H."DocEntry", H."U_InstId", H."U_LineExt"
HAVING ROUND(ABS(H."U_LineExt" - SUM(D."U_LineTotal")), 2) > 0.05;

-- [Q-B06] Detect Duplicate U_InstId or U_TransID in AP Headers
-- What it proves: Confirms the duplicate prevention mechanism (IsDocumentDuplicateInternal) is functioning.
-- Expected Result: 0 rows.
-- What a bad result means: Duplicate documents were posted; examine duplicate check logs.
SELECT "U_InstId", COUNT(*) AS "OccurrenceCount"
FROM "@TNX_INV_HDR"
WHERE UPPER(IFNULL("U_TYPE", 'AP')) = 'AP'
  AND IFNULL("U_InstId", '') <> ''
GROUP BY "U_InstId"
HAVING COUNT(*) > 1;


-- ----------------------------------------------------------------------------------------------------
-- GROUP C: OUTBOUND A/R DOCUMENT SYNCHRONIZATION CONFIRMATION
-- ----------------------------------------------------------------------------------------------------

-- [Q-C01] Check Pending Outbound A/R Invoices (OINV) Eligible for Sync
-- What it proves: Shows exactly which invoices will be picked up by the next AR sync cycle.
-- Selection Logic: Matches ARInvoiceSyncManager.cs:433-443 exactly.
-- Expected Result: List of un-synced invoices within the 30-day lookback window.
SELECT 
    "DocEntry", "DocNum", "DocDate", "CardCode", "CardName", "DocTotal",
    IFNULL("U_STATUS1", IFNULL("U_STATUS", '')) AS "STATUS",
    IFNULL("U_ARSYNC", 'N') AS "ARSYNC",
    LENGTH("U_XML") AS "XmlLength"
FROM "OINV"
WHERE ("U_XML" IS NOT NULL AND LENGTH("U_XML") > 0)
  AND IFNULL("U_ARSYNC", 'N') IN ('N', 'F')
  AND IFNULL("CANCELED", 'N') = 'N'
  AND (UPPER(IFNULL("U_STATUS1", '')) = 'SUCCESS' OR UPPER(IFNULL("U_STATUS", '')) = 'SUCCESS')
  AND "DocDate" >= ADD_DAYS(CURRENT_DATE, -30)
ORDER BY "DocEntry" ASC;

-- [Q-C02] Check Pending Outbound A/R Credit Memos (ORIN) Eligible for Sync
-- What it proves: Shows which credit memos will be picked up by the next AR sync cycle.
-- Selection Logic: Matches ARInvoiceSyncManager.cs:445-455 exactly.
-- Expected Result: List of un-synced credit memos within the 30-day lookback window.
SELECT 
    "DocEntry", "DocNum", "DocDate", "CardCode", "CardName", "DocTotal",
    IFNULL("U_STATUS1", IFNULL("U_STATUS", '')) AS "STATUS",
    IFNULL("U_ARSYNC", 'N') AS "ARSYNC",
    LENGTH("U_XML") AS "XmlLength"
FROM "ORIN"
WHERE ("U_XML" IS NOT NULL AND LENGTH("U_XML") > 0)
  AND IFNULL("U_ARSYNC", 'N') IN ('N', 'F')
  AND IFNULL("CANCELED", 'N') = 'N'
  AND (UPPER(IFNULL("U_STATUS1", '')) = 'SUCCESS' OR UPPER(IFNULL("U_STATUS", '')) = 'SUCCESS')
  AND "DocDate" >= ADD_DAYS(CURRENT_DATE, -30)
ORDER BY "DocEntry" ASC;

-- [Q-C03] Outbound AR Sync Flag Breakdown Across Invoices and Credit Memos
-- What it proves: Provides executive summary of AR sync status across the entire database.
-- Expected Result: Count breakdown by Table, Flag (N=Pending, Y=Synced, D=Duplicate, F=Failed).
SELECT 
    'OINV (Invoices)' AS "DocTable",
    IFNULL("U_ARSYNC", 'N') AS "SyncFlag",
    COUNT(*) AS "Count"
FROM "OINV"
GROUP BY "U_ARSYNC"
UNION ALL
SELECT 
    'ORIN (Credit Memos)' AS "DocTable",
    IFNULL("U_ARSYNC", 'N') AS "SyncFlag",
    COUNT(*) AS "Count"
FROM "ORIN"
GROUP BY "U_ARSYNC"
ORDER BY "DocTable", "SyncFlag";

-- [Q-C04] Reconcile Synced AR Documents (Flag Y) Against Physical UDO Records
-- What it proves: Confirms that every document marked 'Y' physically exists in @TNX_INV_HDR.
-- Join Condition: H."U_SAPID" = CAST(T0."ObjType" AS NVARCHAR(50)) || ':' || CAST(T0."DocEntry" AS NVARCHAR(50)) AND H."U_TYPE" = 'AR'
-- Expected Result: Exactly 0 rows where H."DocEntry" IS NULL.
-- What a bad result means: Discrepancy where source document was flagged Y but UDO creation failed.
SELECT 
    T0."Table",
    T0."DocEntry",
    T0."DocNum",
    T0."U_ARSYNC",
    T0."U_ARSYNCDT",
    H."DocEntry" AS "UdoDocEntry",
    H."U_SAPID" AS "UdoSapId"
FROM (
    SELECT 'OINV' AS "Table", "ObjType", "DocEntry", "DocNum", "U_ARSYNC", "U_ARSYNCDT" FROM "OINV" WHERE "U_ARSYNC" = 'Y'
    UNION ALL
    SELECT 'ORIN' AS "Table", "ObjType", "DocEntry", "DocNum", "U_ARSYNC", "U_ARSYNCDT" FROM "ORIN" WHERE "U_ARSYNC" = 'Y'
) T0
LEFT JOIN "@TNX_INV_HDR" H 
    ON H."U_TYPE" = 'AR' 
   AND H."U_SAPID" = CAST(T0."ObjType" AS NVARCHAR(50)) || ':' || CAST(T0."DocEntry" AS NVARCHAR(50))
WHERE H."DocEntry" IS NULL;

-- [Q-C05] Reconcile Reverse Discrepancy: In UDO (U_TYPE='AR') But Flag on OINV/ORIN is Not 'Y'
-- What it proves: Identifies documents successfully inserted into UDO where flag update failed.
-- Expected Result: Exactly 0 rows.
-- What a bad result means: UDO row was created, but both Service Layer PATCH and direct UPDATE failed.
SELECT 
    H."DocEntry" AS "UdoDocEntry",
    H."U_SAPID",
    H."U_InvNo",
    T0."DocEntry" AS "SourceDocEntry",
    IFNULL(T0."U_ARSYNC", 'MISSING') AS "SourceSyncFlag"
FROM "@TNX_INV_HDR" H
LEFT JOIN (
    SELECT "ObjType", "DocEntry", "U_ARSYNC" FROM "OINV"
    UNION ALL
    SELECT "ObjType", "DocEntry", "U_ARSYNC" FROM "ORIN"
) T0 ON H."U_SAPID" = CAST(T0."ObjType" AS NVARCHAR(50)) || ':' || CAST(T0."DocEntry" AS NVARCHAR(50))
WHERE H."U_TYPE" = 'AR'
  AND (T0."DocEntry" IS NULL OR IFNULL(T0."U_ARSYNC", 'N') <> 'Y');

-- [Q-C06] Review AR Failed Documents (Flag F) With Error Reasons
-- What it proves: Lists documents currently failing AR sync with their failure messages.
-- Expected Result: Review reasons for failure; investigate and resolve underlying errors.
SELECT 
    'OINV' AS "Table", "DocEntry", "DocNum", "DocDate", "CardCode", "U_ARSYNCMSG"
FROM "OINV"
WHERE "U_ARSYNC" = 'F'
UNION ALL
SELECT 
    'ORIN' AS "Table", "DocEntry", "DocNum", "DocDate", "CardCode", "U_ARSYNCMSG"
FROM "ORIN"
WHERE "U_ARSYNC" = 'F'
ORDER BY "DocDate" DESC;

-- [Q-C07] Detect Stuck Pending Documents (Un-synced for More Than N Days)
-- What it proves: Flags documents that have had U_XML populated for > 7 days but never synced.
-- Expected Result: 0 rows (all documents should sync within 24 hours).
SELECT 
    'OINV' AS "Table", "DocEntry", "DocNum", "DocDate", "CardCode", "CreateDate"
FROM "OINV"
WHERE ("U_XML" IS NOT NULL AND LENGTH("U_XML") > 0)
  AND IFNULL("U_ARSYNC", 'N') = 'N'
  AND IFNULL("CANCELED", 'N') = 'N'
  AND (UPPER(IFNULL("U_STATUS1", '')) = 'SUCCESS' OR UPPER(IFNULL("U_STATUS", '')) = 'SUCCESS')
  AND "DocDate" < ADD_DAYS(CURRENT_DATE, -7);


-- ----------------------------------------------------------------------------------------------------
-- GROUP D: CROSS-CHECK & INVARIANT AUDIT SCRIPTS
-- ----------------------------------------------------------------------------------------------------

-- [Q-D01] Cross-Type Instance ID Check: Same InstId in AP and AR Must Be Isolated by U_TYPE
-- What it proves: Proves that U_TYPE strictly prevents key collisions between AP and AR documents.
-- Expected Result: Rows sharing U_InstId must have distinct U_TYPE values ('AP' vs 'AR').
SELECT 
    "U_InstId",
    COUNT(*) AS "TotalRows",
    COUNT(CASE WHEN "U_TYPE" = 'AP' THEN 1 END) AS "ApCount",
    COUNT(CASE WHEN "U_TYPE" = 'AR' THEN 1 END) AS "ArCount"
FROM "@TNX_INV_HDR"
WHERE IFNULL("U_InstId", '') <> ''
GROUP BY "U_InstId"
HAVING COUNT(*) > 1;

-- [Q-D02] DocEntry 17 Invoice vs Credit Memo Invariant Audit
-- What it proves: Proves that invoice DocEntry 17 ("13:17") and credit memo DocEntry 17 ("14:17")
-- do not collide in @TNX_INV_HDR.
-- Expected Result: Both can exist simultaneously without conflict.
SELECT "DocEntry", "U_TYPE", "U_SAPID", "U_InvNo", "U_DocType"
FROM "@TNX_INV_HDR"
WHERE "U_SAPID" IN ('13:17', '14:17')
  AND "U_TYPE" = 'AR';

-- [Q-D03] Audit for Null or Missing U_TYPE in UDO Master Table
-- What it proves: Integrity check verifying every header row has U_TYPE populated.
-- Expected Result: 0 rows.
-- What a bad result means: A row was created without setting U_TYPE; violates partition scoping.
SELECT "DocEntry", "U_InstId", "U_InvNo", "CreateDate"
FROM "@TNX_INV_HDR"
WHERE IFNULL("U_TYPE", '') = '';
