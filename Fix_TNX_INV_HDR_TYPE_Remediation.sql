-- ============================================================================
-- SQL DATA REMEDIATION SCRIPT: Fix @TNX_INV_HDR.U_TYPE AP/AR Classification
-- ----------------------------------------------------------------------------
-- PURPOSE:
--   Remediates records where U_TYPE was incorrectly populated with 'ARINV'
--   or 'ARCRN' (from SBDH InstanceIdentifier) instead of the valid SAP B1
--   classification 'AP' for inbound vendor documents.
--
-- TARGET TABLES:
--   @TNX_INV_HDR
-- ============================================================================

--------------------------------------------------------------------------------
-- OPTION A: SAP HANA (Execute within the Tenant Company Schema)
--------------------------------------------------------------------------------

-- 1. Pre-Check: Count affected records
SELECT 
    COUNT(*) AS TOTAL_AFFECTED_ROWS,
    SUM(CASE WHEN "U_TYPE" = 'ARINV' THEN 1 ELSE 0 END) AS ARINV_COUNT,
    SUM(CASE WHEN "U_TYPE" = 'ARCRN' THEN 1 ELSE 0 END) AS ARCRN_COUNT,
    SUM(CASE WHEN "U_TYPE" = 'AP' THEN 1 ELSE 0 END) AS CURRENT_AP_COUNT,
    SUM(CASE WHEN "U_TYPE" = 'AR' THEN 1 ELSE 0 END) AS CURRENT_AR_COUNT
FROM "@TNX_INV_HDR";

-- 2. Preview: Sample affected records before update
SELECT TOP 20 
    "DocEntry", 
    "U_InstId", 
    "U_DocType", 
    "U_InvType", 
    "U_TYPE" AS OLD_TYPE, 
    'AP' AS NEW_TYPE,
    "U_SupName", 
    "U_CstName"
FROM "@TNX_INV_HDR"
WHERE "U_TYPE" IN ('ARINV', 'ARCRN');

-- 3. Update: Restore U_TYPE to 'AP' for inbound vendor documents
UPDATE "@TNX_INV_HDR"
SET "U_TYPE" = 'AP'
WHERE "U_TYPE" IN ('ARINV', 'ARCRN');

-- 4. Post-Check: Verify 0 affected rows remain
SELECT 
    "U_TYPE", 
    COUNT(*) AS COUNT 
FROM "@TNX_INV_HDR" 
GROUP BY "U_TYPE" 
ORDER BY COUNT DESC;


--------------------------------------------------------------------------------
-- OPTION B: MICROSOFT SQL SERVER (Execute in Tenant Database)
--------------------------------------------------------------------------------

BEGIN TRANSACTION;

BEGIN TRY
    -- 1. Pre-Check
    SELECT 
        COUNT(*) AS TOTAL_AFFECTED_ROWS,
        SUM(CASE WHEN U_TYPE = 'ARINV' THEN 1 ELSE 0 END) AS ARINV_COUNT,
        SUM(CASE WHEN U_TYPE = 'ARCRN' THEN 1 ELSE 0 END) AS ARCRN_COUNT,
        SUM(CASE WHEN U_TYPE = 'AP' THEN 1 ELSE 0 END) AS CURRENT_AP_COUNT,
        SUM(CASE WHEN U_TYPE = 'AR' THEN 1 ELSE 0 END) AS CURRENT_AR_COUNT
    FROM [@TNX_INV_HDR];

    -- 2. Update
    UPDATE [@TNX_INV_HDR]
    SET U_TYPE = 'AP'
    WHERE U_TYPE IN ('ARINV', 'ARCRN');

    -- 3. Post-Check
    SELECT 
        U_TYPE, 
        COUNT(*) AS COUNT 
    FROM [@TNX_INV_HDR] 
    GROUP BY U_TYPE 
    ORDER BY COUNT DESC;

    COMMIT TRANSACTION;
    PRINT 'SUCCESS: @TNX_INV_HDR.U_TYPE successfully updated to AP.';
END TRY
BEGIN CATCH
    ROLLBACK TRANSACTION;
    PRINT 'ERROR: ' + ERROR_MESSAGE();
END CATCH;
