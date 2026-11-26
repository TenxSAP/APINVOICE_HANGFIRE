-- ============================================================================
-- SAFE BACKFILL SCRIPT FOR SAP HANA & MS SQL SERVER
-- Table: "@TNX_INV_HDR" (TNX_INV_UDO Header Table)
-- Target Field: "U_TYPE" (Alias: TYPE, Type: Alpha 15)
-- Goal: Set U_TYPE where NULL or empty, derived from U_InstId document code
--       (<receiver>_<CODE>_<number>, e.g. 1000654010_ARINV_170766 -> ARINV)
--       with fallback to U_DocType ("Invoice"/"CreditNote")
-- ============================================================================

--------------------------------------------------------------------------------
-- PART 1: SAP HANA SCRIPT (Run inside tenant schema)
--------------------------------------------------------------------------------

-- Step 1.1: Pre-check before update
SELECT 
    COUNT(*) AS TOTAL_ROWS,
    SUM(CASE WHEN "U_TYPE" IS NULL OR TRIM("U_TYPE") = '' THEN 1 ELSE 0 END) AS UNPOPULATED_TYPE_ROWS,
    SUM(CASE WHEN ("U_TYPE" IS NULL OR TRIM("U_TYPE") = '') AND "U_InstId" LIKE '%_%_%' THEN 1 ELSE 0 END) AS PARSEABLE_FROM_INSTID,
    SUM(CASE WHEN ("U_TYPE" IS NULL OR TRIM("U_TYPE") = '') AND ("U_InstId" NOT LIKE '%_%_%' OR "U_InstId" IS NULL) THEN 1 ELSE 0 END) AS FALLBACK_TO_DOCTYPE
FROM "@TNX_INV_HDR";

-- Step 1.2: Preview extraction on unpopulated rows
SELECT 
    "DocEntry",
    "U_InstId",
    "U_DocType",
    "U_TYPE" AS CURRENT_U_TYPE,
    CASE 
        WHEN "U_InstId" LIKE '%_%_%' THEN SUBSTRING_REGEXPR('^[A-Za-z0-9]+_([A-Za-z0-9]+)_[A-Za-z0-9]+' IN "U_InstId" GROUP 1)
        WHEN "U_DocType" IS NOT NULL AND TRIM("U_DocType") <> '' THEN TRIM("U_DocType")
        ELSE 'Invoice'
    END AS PREVIEW_NEW_U_TYPE
FROM "@TNX_INV_HDR"
WHERE "U_TYPE" IS NULL OR TRIM("U_TYPE") = ''
LIMIT 50;

-- Step 1.3: Transactional Update (Derive from 3-part InstanceIdentifier)
UPDATE "@TNX_INV_HDR"
SET "U_TYPE" = SUBSTRING_REGEXPR('^[A-Za-z0-9]+_([A-Za-z0-9]+)_[A-Za-z0-9]+' IN "U_InstId" GROUP 1)
WHERE ("U_TYPE" IS NULL OR TRIM("U_TYPE") = '')
  AND "U_InstId" LIKE '%_%_%';

-- Step 1.4: Fallback update for rows where InstanceIdentifier was missing or not 3-part
UPDATE "@TNX_INV_HDR"
SET "U_TYPE" = CASE 
    WHEN "U_DocType" IS NOT NULL AND TRIM("U_DocType") <> '' THEN TRIM("U_DocType")
    ELSE 'Invoice'
END
WHERE ("U_TYPE" IS NULL OR TRIM("U_TYPE") = '');

-- Step 1.5: Verification after update (Must return 0 unpopulated rows)
SELECT 
    COUNT(*) AS REMAINING_UNPOPULATED_ROWS
FROM "@TNX_INV_HDR"
WHERE "U_TYPE" IS NULL OR TRIM("U_TYPE") = '';

-- Step 1.6: Distribution of U_TYPE values
SELECT 
    "U_TYPE", 
    COUNT(*) AS ROW_COUNT 
FROM "@TNX_INV_HDR" 
GROUP BY "U_TYPE" 
ORDER BY ROW_COUNT DESC;


--------------------------------------------------------------------------------
-- PART 2: MICROSOFT SQL SERVER SCRIPT
--------------------------------------------------------------------------------

-- Step 2.1: Pre-check before update
SELECT 
    COUNT(*) AS TOTAL_ROWS,
    SUM(CASE WHEN U_TYPE IS NULL OR LTRIM(RTRIM(U_TYPE)) = '' THEN 1 ELSE 0 END) AS UNPOPULATED_TYPE_ROWS,
    SUM(CASE WHEN (U_TYPE IS NULL OR LTRIM(RTRIM(U_TYPE)) = '') AND U_InstId LIKE '%[_]%[_]%' THEN 1 ELSE 0 END) AS PARSEABLE_FROM_INSTID,
    SUM(CASE WHEN (U_TYPE IS NULL OR LTRIM(RTRIM(U_TYPE)) = '') AND (U_InstId NOT LIKE '%[_]%[_]%' OR U_InstId IS NULL) THEN 1 ELSE 0 END) AS FALLBACK_TO_DOCTYPE
FROM [@TNX_INV_HDR];

-- Step 2.2: Preview extraction on unpopulated rows
SELECT 
    DocEntry,
    U_InstId,
    U_DocType,
    U_TYPE AS CURRENT_U_TYPE,
    CASE 
        WHEN U_InstId LIKE '%[_]%[_]%' THEN PARSENAME(REPLACE(U_InstId, '_', '.'), 2)
        WHEN U_DocType IS NOT NULL AND LTRIM(RTRIM(U_DocType)) <> '' THEN LTRIM(RTRIM(U_DocType))
        ELSE 'Invoice'
    END AS PREVIEW_NEW_U_TYPE
FROM [@TNX_INV_HDR]
WHERE U_TYPE IS NULL OR LTRIM(RTRIM(U_TYPE)) = '';

-- Step 2.3: Transactional Update with Rollback Protection
BEGIN TRANSACTION;

BEGIN TRY
    -- 2.3.1: Derive from 3-part InstanceIdentifier (<receiver>_<CODE>_<number>)
    UPDATE [@TNX_INV_HDR]
    SET U_TYPE = PARSENAME(REPLACE(U_InstId, '_', '.'), 2)
    WHERE (U_TYPE IS NULL OR LTRIM(RTRIM(U_TYPE)) = '')
      AND U_InstId LIKE '%[_]%[_]%'
      AND PARSENAME(REPLACE(U_InstId, '_', '.'), 2) IS NOT NULL;

    -- 2.3.2: Fallback for rows where InstanceIdentifier was missing or not 3-part
    UPDATE [@TNX_INV_HDR]
    SET U_TYPE = CASE 
        WHEN U_DocType IS NOT NULL AND LTRIM(RTRIM(U_DocType)) <> '' THEN LTRIM(RTRIM(U_DocType))
        ELSE 'Invoice'
    END
    WHERE (U_TYPE IS NULL OR LTRIM(RTRIM(U_TYPE)) = '');

    COMMIT TRANSACTION;
    PRINT 'Backfill completed successfully.';
END TRY
BEGIN CATCH
    ROLLBACK TRANSACTION;
    PRINT 'Error occurred during backfill; rolled back. Error: ' + ERROR_MESSAGE();
END CATCH;

-- Step 2.4: Verification after update
SELECT 
    COUNT(*) AS REMAINING_UNPOPULATED_ROWS
FROM [@TNX_INV_HDR]
WHERE U_TYPE IS NULL OR LTRIM(RTRIM(U_TYPE)) = '';

-- Step 2.5: Distribution of U_TYPE values
SELECT 
    U_TYPE, 
    COUNT(*) AS ROW_COUNT 
FROM [@TNX_INV_HDR] 
GROUP BY U_TYPE 
ORDER BY ROW_COUNT DESC;
