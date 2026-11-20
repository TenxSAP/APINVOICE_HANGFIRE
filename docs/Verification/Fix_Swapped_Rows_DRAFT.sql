-- =========================================================================================
-- DRAFT - NOT APPROVED - DO NOT RUN
-- =========================================================================================
-- SCRIPT: Fix_Swapped_Rows_DRAFT.sql
-- PURPOSE: Data remediation template to invert swapped party columns for pre-cutover AP rows.
-- STATUS: DRAFT ONLY - PENDING ARCHITECTURAL & BUSINESS APPROVAL.
-- SAFETY MECHANISM: DEFAULT TRANSACTION ACTION IS ROLLBACK. MUST NEVER BE RUN IN PRODUCTION
--                   WITHOUT EXPLICIT SIGN-OFF AND VERIFICATION ON A RESTORED TEST ENVIRONMENT.
-- =========================================================================================
--
-- RISKS AND IMPACT ANALYSIS:
-- 1. Risk of Double Swapping: If any row was already corrected manually or re-synced, running
--    this script will corrupt that row by re-inverting the parties.
-- 2. Audit Trail & Trigger Impact: Direct SQL updates on SAP B1 UDO user tables (@TNX_INV_HDR)
--    bypass SAP Business One DI API / Service Layer logging and may fire triggers or invalidate
--    cache in running client sessions.
-- 3. Concurrent Synchronization: If Hangfire or the Taxilla Sync service is running concurrently,
--    it may attempt to update or reference the same rows, leading to deadlocks or inconsistent states.
-- 4. Scope Boundary: This script targets ONLY rows created before the cutover date 2026-11-19
--    with U_TYPE = 'AP'. It must NOT touch Outbound AR rows or post-cutover rows.
--
-- =========================================================================================

-- STEP 1: Create Backup Table for Safety (Preserve Exact Historical State)
CREATE TABLE "@TNX_INV_HDR_SWAP_BACKUP_20261119" AS 
SELECT * FROM "@TNX_INV_HDR"
WHERE "CreateDate" < '2026-11-19'
  AND ("U_TYPE" = 'AP' OR "U_TYPE" IS NULL);

-- STEP 2: Execute Swap within Safe Transaction Block (DEFAULTS TO ROLLBACK)
DO
BEGIN
    -- Declare cutover date
    DECLARE c_cutover_date NVARCHAR(10) := '2026-11-19';

    -- Execute Inversion Update on the 17 Party Column Pairs
    UPDATE T0
    SET
        -- 1. Endpoint ID
        T0."U_SupEndpt"   = T0."U_CstEndpt",
        T0."U_CstEndpt"   = T0."U_SupEndpt",

        -- 2. Endpoint Scheme
        T0."U_SupEndSch"  = T0."U_CstEndSch",
        T0."U_CstEndSch"  = T0."U_SupEndSch",

        -- 3. Party Identification ID
        T0."U_SupId"      = T0."U_CstId",
        T0."U_CstId"      = T0."U_SupId",

        -- 4. Trading / Party Name
        T0."U_SupTradNm"  = T0."U_CstTradNm",
        T0."U_CstTradNm"  = T0."U_SupTradNm",

        -- 5. Street Name
        T0."U_SupStrt"    = T0."U_CstStrt",
        T0."U_CstStrt"    = T0."U_SupStrt",

        -- 6. Additional Street Name
        T0."U_SupStrt2"   = T0."U_CstStrt2",
        T0."U_CstStrt2"   = T0."U_SupStrt2",

        -- 7. City Name
        T0."U_SupCity"    = T0."U_CstCity",
        T0."U_CstCity"    = T0."U_SupCity",

        -- 8. Postal Zone
        T0."U_SupPost"    = T0."U_CstPost",
        T0."U_CstPost"    = T0."U_SupPost",

        -- 9. Country Subentity (State/Province)
        T0."U_SupSub"     = T0."U_CstSub",
        T0."U_CstSub"     = T0."U_SupSub",

        -- 10. Country Identification Code
        T0."U_SupCtry"    = T0."U_CstCtry",
        T0."U_CstCtry"    = T0."U_SupCtry",

        -- 11. VAT / Tax Identification Number
        T0."U_SupVAT"     = T0."U_CstVAT",
        T0."U_CstVAT"     = T0."U_SupVAT",

        -- 12. Tax Scheme
        T0."U_SupTaxSch"  = T0."U_CstTaxSch",
        T0."U_CstTaxSch"  = T0."U_SupTaxSch",

        -- 13. Registration / Company Name
        T0."U_SupName"    = T0."U_CstName",
        T0."U_CstName"    = T0."U_SupName",

        -- 14. Legal Entity Company ID
        T0."U_SupCmpId"   = T0."U_CstCmpId",
        T0."U_CstCmpId"   = T0."U_SupCmpId",

        -- 15. Contact Person Name
        T0."U_SupCntNm"   = T0."U_CstCntNm",
        T0."U_CstCntNm"   = T0."U_SupCntNm",

        -- 16. Contact Telephone
        T0."U_SupCntPh"   = T0."U_CstCntPh",
        T0."U_CstCntPh"   = T0."U_SupCntPh",

        -- 17. Contact Electronic Mail
        T0."U_SupCntEm"   = T0."U_CstCntEm",
        T0."U_CstCntEm"   = T0."U_SupCntEm"
    FROM "@TNX_INV_HDR" T0
    WHERE T0."CreateDate" < :c_cutover_date
      AND (T0."U_TYPE" = 'AP' OR T0."U_TYPE" IS NULL);

    -- SAFETY CHECK: Always default to ROLLBACK.
    -- Change to COMMIT WORK ONLY AFTER manual review and testing in staging environment.
    ROLLBACK WORK;
END;
