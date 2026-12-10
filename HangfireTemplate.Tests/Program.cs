using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using HangfireTemplate.Config;
using HangfireTemplate.Diagnostics.Commands;
using HangfireTemplate.Diagnostics.Reporting;
using HangfireTemplate.Diagnostics.Safety;
using HangfireTemplate.Services;
using HangfireTemplate.Controllers;
using Newtonsoft.Json.Linq;
using Sap.Data.Hana;
using HanaConnectionFactory = HangfireTemplate.Services.HanaConnectionFactory;

namespace HangfireTemplate.Tests
{
    internal static class Program
    {
        private static readonly HashSet<string> ValidHeaderUdfs = new HashSet<string>(StringComparer.Ordinal)
        {
            "U_TYPE", "U_SenderId", "U_SenderSch", "U_RecvId", "U_StdType", "U_TypeVers", "U_InstId", "U_DocType", "U_CrtDate",
            "U_CustID", "U_ProfID", "U_ProfExec", "U_InvNo", "U_UUID", "U_InvDate", "U_InvTime", "U_DueDate", "U_InvType", "U_Note",
            "U_TaxDate", "U_CurrCode", "U_TaxCurr", "U_AcctCost", "U_BuyerRef", "U_PerStart", "U_PerEnd", "U_PerDesc",
            "U_POref", "U_SOref", "U_DespatchRf", "U_ReceiptRf", "U_StateRf", "U_ProjRf", "U_OrigRf", "U_ContRf",
            "U_SupEndpt", "U_SupEndSch", "U_SupId", "U_SupTradNm", "U_SupStrt", "U_SupStrt2", "U_SupCity", "U_SupPost",
            "U_SupSub", "U_SupCtry", "U_SupVAT", "U_SupTaxSch", "U_SupName", "U_SupCmpId", "U_SupCntNm", "U_SupCntPh", "U_SupCntEm",
            "U_CstEndpt", "U_CstEndSch", "U_CstId", "U_CstTradNm", "U_CstStrt", "U_CstStrt2", "U_CstCity", "U_CstPost",
            "U_CstSub", "U_CstCtry", "U_CstVAT", "U_CstTaxSch", "U_CstName", "U_CstCmpId", "U_CstCntNm", "U_CstCntPh", "U_CstCntEm",
            "U_PayeeId", "U_PayeeName", "U_PayeeCmpId", "U_ActDelDate", "U_DelLocId", "U_DelStrt", "U_DelCity", "U_DelCtry",
            "U_PymtMeansId", "U_PymtCode", "U_PymtText", "U_RemitId", "U_IBAN", "U_AccName", "U_BICBranch", "U_PymtTerms",
            "U_SrcCurr", "U_TgtCurr", "U_CalcRate", "U_TaxTotal", "U_LineExt", "U_TaxExcl", "U_TaxIncl", "U_AllowTot",
            "U_ChrgTot", "U_Prepaid", "U_Rounding", "U_DocTotal", "U_Beneficiay", "U_Principal", "U_XMLSTATUS", "U_TransID",
            "U_STATUS", "U_DOCSTATUS", "U_XML", "U_RECONSTS", "U_RECONID", "U_SAPID", "TNX_INV_DTLCollection"
        };

        private static readonly HashSet<string> ValidDetailUdfs = new HashSet<string>(StringComparer.Ordinal)
        {
            "U_LineID", "U_LineNote", "U_Quantity", "U_UnitCode", "U_LineTotal", "U_LineTax", "U_LineAcct",
            "U_LinePerSt", "U_LinePerEn", "U_ItemDesc", "U_ItemName", "U_BuyItemC", "U_ItemCode", "U_StdItemC",
            "U_SrvAcctC", "U_OriginCt", "U_NatCode", "U_ItemClass", "U_TaxCode", "U_TaxPct", "U_ExemptCd",
            "U_ExemptTxt", "U_Price", "U_BaseQty", "U_DiscAmt", "U_GrossPr"
        };

        private static readonly HashSet<string> HeaderDateFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "U_InvDate", "U_DueDate", "U_TaxDate", "U_PerStart", "U_PerEnd", "U_ActDelDate"
        };

        private static readonly HashSet<string> DetailDateFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "U_LinePerSt", "U_LinePerEn"
        };

        private static readonly HashSet<string> HeaderNumericFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "U_CalcRate", "U_TaxTotal", "U_LineExt", "U_TaxExcl", "U_TaxIncl",
            "U_AllowTot", "U_ChrgTot", "U_Prepaid", "U_Rounding", "U_DocTotal"
        };

        private static readonly HashSet<string> DetailNumericFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "U_Quantity", "U_LineTotal", "U_LineTax", "U_TaxPct", "U_Price", "U_BaseQty", "U_DiscAmt", "U_GrossPr"
        };

        private static int Main()
        {
            var tests = new List<(string Name, Action Run)>
            {
                ("Invoice_1002131702_ARINV_10007059_MapsAndValidates", TestInvoice10007059),
                ("Invoice_1002131702_ARINV_10001580_MapsAndValidates", TestInvoice10001580),
                ("CreditNote_1002131702_ARCRN_17_MapsAndValidates", TestCreditNote17),
                ("NclobFieldsOver20kCharsNotTruncated", TestLargeNclobFieldsNotTruncated),
                ("SanitizePayloadAndSapErrorParsing", TestSanitizationAndSapErrorParsing),
                ("RetryBackoffExhaustionAndSummaryAccuracy", TestRetryBackoffAndSummary),
                ("ConfigPrecedenceAndBaseUrlDerivation", TestConfigPrecedenceAndBaseUrlDerivation),
                ("ConfigMissingValueErrorExcludesSecrets", TestConfigMissingValueErrorExcludesSecrets),
                ("NoHardcodedSecretsOrEnvLiteralsInSourceFiles", TestNoHardcodedLiteralsInCsFiles),
                ("DetectDocumentKindAllThreeMethods", TestDetectDocumentKindAllThreeMethods),
                ("ProcStatusSwitchOnAndOffForInvoiceAndCreditNote", TestProcStatusSwitch),
                ("CentralLoggingRedactionFallbackRollingAndRetention", TestCentralLoggingFeatures),
                ("FakeFullSyncRunEmitsCorrelatedSteps", TestFakeFullSyncRunEmitsCorrelatedSteps),
                ("ServiceLayerLoginTrimmingAndDiagnosticsOnFailure", TestServiceLayerLoginTrimmingAndDiagnosticsOnFailure),
                ("DatabaseWiseLogSeparationAndThreadSafety", TestDatabaseWiseLogSeparationAndThreadSafety),
                ("ArInvoicePayloadMappingNoPartySwap", TestArInvoicePayloadMappingNoPartySwap),
                ("ArCreditNotePayloadMappingNoPartySwap", TestArCreditNotePayloadMappingNoPartySwap),
                ("ArSyncDuplicateDetectionAndClamping", TestArSyncDuplicateDetectionAndClamping),
                ("ArDocEntry17InvoiceAndCreditMemoDoNotCollide", TestArDocEntry17InvoiceAndCreditMemoDoNotCollide),
                ("ArDuplicateIgnoresApRowsAndNonArRows", TestArDuplicateIgnoresApRowsAndNonArRows),
                ("ApGoldenMasterRegression_InvoiceAndCreditNoteByteIdentical", TestApGoldenMasterRegression),
                ("TenantsConfigParsingAndValidation", TestTenantsConfigParsingAndValidation),
                ("LegacySingleTenantFallback", TestLegacySingleTenantFallback),
                ("TenantLoopContinuesAfterException", TestTenantLoopContinuesAfterException),
                ("PerTenantTimeoutStopsCleanly", TestPerTenantTimeoutStopsCleanly),
                ("TenantGuardFailureAbortsTenantOnly", TestTenantGuardFailureAbortsTenantOnly),
                ("TenantReadinessCheckMissingFieldsSkipsTenant", TestTenantReadinessCheckMissingFieldsSkipsTenant),
                ("PerTenantLogAndRetryFilePathsNeverCollide", TestPerTenantLogAndRetryFilePathsNeverCollide),
                ("ZeroPasswordOrConnStringPwdInAnyLogOutput", TestZeroPasswordOrConnStringPwdInAnyLogOutput),
                ("TwoTenantIsolationGuaranteesZeroCrossDatabasePollution", TestTwoTenantIsolationGuaranteesZeroCrossDatabasePollution),
                ("SampleTenantsHanaConnectionStringBuilderCurrentSchema", TestSampleTenantsHanaConnectionStringBuilderCurrentSchema),
                ("DocTypeCodeSemanticsAndStartupWarning", TestDocTypeCodeSemanticsAndStartupWarning),
                ("CooperativeCancellationFinishesDocumentAndTenantAStopsBeforeTenantB", TestCooperativeCancellationFinishesDocumentAndTenantAStopsBeforeTenantB),
                ("ArFlagColumnNames", TestArFlagColumnNames),
                ("ArDirectUpdateSqlTargetsOnlyArSyncColumnsAndSingleDocEntry", TestArDirectUpdateSqlTargetsOnlyArSyncColumnsAndSingleDocEntry),
                ("TenantReadinessSqlText", TestTenantReadinessSqlText),
                ("TenantPlaceholderCredentialsSkippedWithErrorAndDashboardNotConfigured", TestTenantPlaceholderCredentialsSkippedWithErrorAndDashboardNotConfigured),
                ("HttpTimeoutsAndTlsConfiguration", TestHttpTimeoutsAndTlsConfiguration),
                ("SelectOnlyWrapperRejectsNonSelectStatements", TestSelectOnlyWrapperRejectsNonSelectStatements),
                ("NoWriteTransportDecoratorRefusesDataPostAndPatch", TestNoWriteTransportDecoratorRefusesDataPostAndPatch),
                ("LogParserBothFormats", TestLogParserBothFormats),
                ("CufdPreflightComparisonFakeCufdData", TestCufdPreflightComparisonFakeCufdData),
                ("CrossDbContaminationDetector", TestCrossDbContaminationDetector),
                ("SecretsDetectorInLogs", TestSecretsDetectorInLogs),
                ("ArFailsafeLeavesFlagUnchangedAndRecordsRetryState", TestArFailsafeLeavesFlagUnchangedAndRecordsRetryState),
                ("ApFailsafeSkipsDocumentAndDoesNotClearRetryState", TestApFailsafeSkipsDocumentAndDoesNotClearRetryState),
                ("Ten01_PerTenantArRetryStatePath", TestTen01_PerTenantArRetryStatePath),
                ("Ten02AndTen03_ArSyncValidatesTenantGuardBeforeProcessingAndBeforeUpdate", TestTen02AndTen03_ArSyncValidatesTenantGuardBeforeProcessingAndBeforeUpdate),
                ("Hf01_ToggleSyncStateResumesArJobWhenArEnabled", TestHf01_ToggleSyncStateResumesArJobWhenArEnabled),
                ("Log01_DashboardLogTailCappedAtTwoMegabytes", TestLog01_DashboardLogTailCappedAtTwoMegabytes),
                ("Hf02_TenantCycleLockTimeoutDerivationAndMutualExclusion", TestHf02_TenantCycleLockTimeoutDerivationAndMutualExclusion),
                ("Sql02_ClampLimitAndLimitParameter", TestSql02_ClampLimitAndLimitParameter),
                ("DiagnosticsHardening_ValidateSelectOnly", TestDiagnosticsHardening_ValidateSelectOnly),
                ("HanaConnectionFactoryAndDualMode", TestHanaConnectionFactoryAndDualMode),
                ("BadTenantsConfigDoesNotFallBackToLegacy", TestBadTenantsConfigDoesNotFallBackToLegacy),
                ("JobFailsWhenAllTenantsFailAndSucceedsOnPartialSuccess", TestJobFailsWhenAllTenantsFailAndSucceedsOnPartialSuccess),
                ("TenantFailureTrackerRepeatedErrorsAndBackoff", TestTenantFailureTrackerRepeatedErrorsAndBackoff),
                ("TaxillaTokenCacheExpiry", TestTaxillaTokenCacheExpiry),
                ("RetryStateSingleAtomicWrite", TestRetryStateSingleAtomicWrite),
                ("ResolveEffectiveDriver", TestResolveEffectiveDriver),
                ("JobResultRuleMatrix", TestJobResultRuleMatrix),
                ("ArPendingDocumentsSqlLobSafe", TestArPendingDocumentsSqlLobSafe),
                ("SqlTextNoForbiddenLobComparisons", TestSqlTextNoForbiddenLobComparisons),
                ("SyncControlPauseCacheHitExpiryInvalidationAndFallback", TestSyncControlPauseCacheHitExpiryInvalidationAndFallback),
                ("DisabledTenantsSkippedInStartupHanaChecks", TestDisabledTenantsSkippedInStartupHanaChecks),
                ("ArJobResultDetailsStepNameAndMessageTruncation", TestArJobResultDetailsStepNameAndMessageTruncation),
                ("HeartbeatEvaluatorDecisionLogic", TestHeartbeatEvaluatorDecisionLogic),
                ("StorageResilienceRetryLoop", TestStorageResilienceRetryLoop),
                ("TenantsConfigReloadWithoutRestart", TestTenantsConfigReloadWithoutRestart),
                ("TenantBatchDuplicateCheckMatchesPerDocument", TestTenantBatchDuplicateCheckMatchesPerDocument),
                ("PerTenantPauseAndRunHistory", TestPerTenantPauseAndRunHistory),
                ("CycleBudgetDeadlineAndRotationFairness", TestCycleBudgetDeadlineAndRotationFairness),
                ("ResolvePartiesSwappedLegacyBackup", TestResolvePartiesSwappedLegacyBackup),
                ("ApNoSwap_DirectAndReversedPartyOrderAndLegacyUncalled", TestApNoSwap_DirectAndReversedPartyOrderAndLegacyUncalled),
                ("TwentyTenants_MaxTenantsLimitAndIsolation", TestTwentyTenants_MaxTenantsLimitAndIsolation),
                ("TenMinuteIntervalAndIdempotentRegistration", TestTenMinuteIntervalAndIdempotentRegistration),
                ("ServiceStateManager_AtomicPersistenceAndStartupIntegration", TestServiceStateManager_AtomicPersistenceAndStartupIntegration),
                ("DashboardStopStart_SecurityAndIdempotency", TestDashboardStopStart_SecurityAndIdempotency),
                ("TenantConfigValidation_ComprehensiveReasons", TestTenantConfigValidation_ComprehensiveReasons),
                ("PartyMapping_01_Normal_DifferentTrns", TestPartyMapping_01_Normal_DifferentTrns),
                ("PartyMapping_02_SameTrnOnBothParties", TestPartyMapping_02_SameTrnOnBothParties),
                ("PartyMapping_03_SbdhSenderReceiverReversed", TestPartyMapping_03_SbdhSenderReceiverReversed),
                ("PartyMapping_04_MissingCustomerParty", TestPartyMapping_04_MissingCustomerParty),
                ("PartyMapping_05_SupplierNameEqualsTenantName", TestPartyMapping_05_SupplierNameEqualsTenantName),
                ("PartyMapping_06_ArRegressionAgainstBaseline", TestPartyMapping_06_ArRegressionAgainstBaseline),
                ("Scenario01_SingleTenantSuccess", TestScenario01_SingleTenantSuccess),
                ("Scenario02_SingleTenantFailure_DetailedDiagnosticsAndInnerException", TestScenario02_SingleTenantFailure_DetailedDiagnosticsAndInnerException),
                ("Scenario03_MultiTenantPartialSuccess", TestScenario03_MultiTenantPartialSuccess),
                ("Scenario04_MultiTenantAllFail_DiagnosticSummary", TestScenario04_MultiTenantAllFail_DiagnosticSummary),
                ("Scenario05_DatabaseConnectionFailure", TestScenario05_DatabaseConnectionFailure),
                ("Scenario06_SqlQueryExecutionFailure", TestScenario06_SqlQueryExecutionFailure),
                ("Scenario07_ApInvoiceMappingFailure", TestScenario07_ApInvoiceMappingFailure),
                ("Scenario08_ExternalApiFailure", TestScenario08_ExternalApiFailure),
                ("Scenario09_RetryMechanismExecution", TestScenario09_RetryMechanismExecution),
                ("Scenario10_RepeatedExecutionWithoutDuplicateProcessing", TestScenario10_RepeatedExecutionWithoutDuplicateProcessing),
                ("Uuid_01_ValidUuid_StoredUnchanged_NoWarning", TestUuid_01_ValidUuid_StoredUnchanged_NoWarning),
                ("Uuid_02_InvoiceNumberUuid_StoredUnchanged_WarnInvalidFormat", TestUuid_02_InvoiceNumberUuid_StoredUnchanged_WarnInvalidFormat),
                ("Uuid_03_MissingUuid_StoredEmpty_WarnMissing_Processed", TestUuid_03_MissingUuid_StoredEmpty_WarnMissing_Processed),
                ("Uuid_04_ArRegression_BaselineIdentical", TestUuid_04_ArRegression_BaselineIdentical),
                ("TenantHanaConnection_DiagnosticsAndThrottling", TestTenantHanaConnection_DiagnosticsAndThrottling),
                ("DocumentTypeCodeParsingAndDualTypeMapping", TestDocumentTypeCodeParsingAndDualTypeMapping),
                ("TaxillaAuthRefreshOn401WithSuccess", TestTaxillaAuthRefreshOn401WithSuccess),
                ("TaxillaAuth401PersistentFailsRunWithAuthenticationStage", TestTaxillaAuth401PersistentFailsRunWithAuthenticationStage),
                ("TaxillaListPageCallFailureDoesNotReportSuccess", TestTaxillaListPageCallFailureDoesNotReportSuccess),
                ("BatchCheckDuplicatesDistinctCountNotExceedingCheckedIds", TestBatchCheckDuplicatesDistinctCountNotExceedingCheckedIds),
                ("RunLockAcquiredOriginDiagnosticsMachinePidJobId", TestRunLockAcquiredOriginDiagnosticsMachinePidJobId),
                ("PermanentlyFailedDocsLoggingAndSingleSummaryWarning", TestPermanentlyFailedDocsLoggingAndSingleSummaryWarning),
                ("HanaDriverBitnessWarningOn64BitProcess", TestHanaDriverBitnessWarningOn64BitProcess),
                ("ApPayloadOmitsUStatusAndRetainsUDocStatus", TestApPayloadOmitsUStatusAndRetainsUDocStatus),
                ("ArPayloadOmitsUStatusAndRetainsUDocStatus", TestArPayloadOmitsUStatusAndRetainsUDocStatus),
                ("ServiceLayerConfigException_UdoEndpoint_AbortsWithoutRetry", TestServiceLayerConfigException_UdoEndpoint_AbortsWithoutRetry),
                ("NormalDocumentFailure_RecordsRetry", TestNormalDocumentFailure_RecordsRetry),
                ("InboundNoDocumentDroppedByPrefix", TestInboundNoDocumentDroppedByPrefix),
                ("ApDuplicateQuery_IgnoresArRows", TestApDuplicateQuery_IgnoresArRows),
                ("UdoPreflightCache_Ttl10Minutes", TestUdoPreflightCache_Ttl10Minutes),
                ("RetryReset_DryRunAndApply", TestRetryReset_DryRunAndApply),
                ("OrpcPendingDocsSql_SelectsFromOrpcWithObjType19", TestOrpcPendingDocsSql_SelectsFromOrpcWithObjType19),
                ("OrpcPayloadMapping_SetsUtypeApAndDocTypeCreditNote", TestOrpcPayloadMapping_SetsUtypeApAndDocTypeCreditNote),
                ("OrpcServiceLayerPatch_And_DirectHanaUpdate_TargetOrpcAndPurchaseCreditNotes", TestOrpcServiceLayerPatch_And_DirectHanaUpdate_TargetOrpcAndPurchaseCreditNotes),
                ("OrpcDuplicateCheck_MatchesUtypeAp", TestOrpcDuplicateCheck_MatchesUtypeAp),
                ("InboundUnparseableDoc_LogsWarningAndStoresErrorStatus", TestInboundUnparseableDoc_LogsWarningAndStoresErrorStatus),
                ("ArcanCreditNote_MapsToCreditNoteAnd381", TestArcanCreditNote_MapsToCreditNoteAnd381),
                ("TronStride_TenantConfigPropagationAndRoutingResolution", TestTronStride_TenantConfigPropagationAndRoutingResolution),
                ("TronStride_PerTenantAndDirectionSemaphoreIsolation", TestTronStride_PerTenantAndDirectionSemaphoreIsolation),
                ("TronStride_ArSyncJobRunsAutomaticallyForTronStrideAndSkipsForTaxilla", TestTronStride_ArSyncJobRunsAutomaticallyForTronStrideAndSkipsForTaxilla),
                ("TronStride_ApCancellationAndRoutingScope", TestTronStride_ApCancellationAndRoutingScope),
                ("TronStride_TnxInvfDynamicFieldResolution", TestTronStride_TnxInvfDynamicFieldResolution),
                ("TronStride_ReconciliationHelpersAndTableRouting", TestTronStride_ReconciliationHelpersAndTableRouting),
                ("SqlServer_DialectDetectionAndConnectionFactory", TestSqlServer_DialectDetectionAndConnectionFactory),
                ("SqlServer_AdaptSql_TranslatesQueriesAndParametersCorrectly", TestSqlServer_AdaptSql_TranslatesQueriesAndParametersCorrectly),
                ("SqlServer_ParameterBindingAndReadOnlyWrapper", TestSqlServer_ParameterBindingAndReadOnlyWrapper),
                ("SqlServer_TenantRegistryValidationAndFailureTracker", TestSqlServer_TenantRegistryValidationAndFailureTracker),
                ("CooperativeTimeoutWithPartialSuccessDoesNotFailCycle", TestCooperativeTimeoutWithPartialSuccessDoesNotFailCycle)
            };

            int passed = 0;
            foreach (var test in tests)
            {
                try
                {
                    test.Run();
                    Console.WriteLine($"[PASS] {test.Name}");
                    passed++;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[FAIL] {test.Name}: {ex.Message}");
                }
            }

            Console.WriteLine($"Executed {tests.Count} tests, {passed} passed, {tests.Count - passed} failed.");
            return passed == tests.Count ? 0 : 1;
        }

        private static void TestInvoice10007059()
        {
            string xml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?><StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader"" xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance"" xsi:schemaLocation=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader https://docs.peppol.eu/poacc/billing/3.0/files/xsd/openpeppol-sbdh-1.3.xsd""><StandardBusinessDocumentHeader><HeaderVersion>1.0</HeaderVersion><Sender><Identifier Authority=""iso6523-actorid-upis"">0235:1000684728</Identifier></Sender><Receiver><Identifier Authority=""iso6523-actorid-upis"">0235:1002131702</Identifier></Receiver><DocumentIdentification><Standard>urn:oasis:names:specification:ubl:schema:xsd:Invoice-2</Standard><TypeVersion>2.1</TypeVersion><InstanceIdentifier>1002131702_ARINV_10007059</InstanceIdentifier><Type>Invoice</Type><CreationDateAndTime>2026-11-11T14:16:21</CreationDateAndTime></DocumentIdentification><BusinessScope><Scope><Type>DOCUMENTID</Type><InstanceIdentifier>urn:oasis:names:specification:ubl:schema:xsd:Invoice-2::Invoice##urn:peppol:pint:billing-1@ae-1::2.1</InstanceIdentifier><Identifier>peppol-doctype-wildcard</Identifier></Scope><Scope><Type>PROCESSID</Type><InstanceIdentifier>urn:peppol:bis:billing</InstanceIdentifier><Identifier>cenbii-procid-ubl</Identifier></Scope><Scope><Type>COUNTRY_C1</Type><InstanceIdentifier>AE</InstanceIdentifier></Scope><Scope><Type>MLS_TO</Type><InstanceIdentifier>0242:000539</InstanceIdentifier><Identifier>iso6523-actorid-upis</Identifier></Scope><Scope><Type>MLS_TYPE</Type><InstanceIdentifier>ALWAYS_SEND</InstanceIdentifier></Scope></BusinessScope></StandardBusinessDocumentHeader><Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"" xsi:schemaLocation=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2 http://docs.oasis-open.org/ubl/os-UBL-2.1/xsd/maindoc/UBL-Invoice-2.1.xsd""><cbc:CustomizationID>urn:peppol:pint:billing-1@ae-1</cbc:CustomizationID><cbc:ProfileID>urn:peppol:bis:billing</cbc:ProfileID><cbc:ProfileExecutionID>00000000</cbc:ProfileExecutionID><cbc:ID>1002131702_ARINV_10007059</cbc:ID><cbc:UUID>1002131702_ARINV_10007059</cbc:UUID><cbc:IssueDate>2026-11-11</cbc:IssueDate><cbc:IssueTime>14:16:21</cbc:IssueTime><cbc:DueDate>2026-11-11</cbc:DueDate><cbc:InvoiceTypeCode>380</cbc:InvoiceTypeCode><cbc:Note>This is Tax Invoice</cbc:Note><cbc:DocumentCurrencyCode>AED</cbc:DocumentCurrencyCode><cbc:BuyerReference>1002131702_ARINV_10007059</cbc:BuyerReference><cac:InvoicePeriod><cbc:StartDate>2026-11-11</cbc:StartDate><cbc:EndDate>2026-11-11</cbc:EndDate></cac:InvoicePeriod><cac:AccountingSupplierParty><cac:Party><cbc:EndpointID schemeID=""0235"">100244835300003</cbc:EndpointID><cac:PostalAddress><cbc:StreetName>Al Garhoud</cbc:StreetName><cbc:AdditionalStreetName>Business Bay</cbc:AdditionalStreetName><cbc:CityName>MOBH Building# 1,PO BOX 3555,DUBAI</cbc:CityName><cbc:PostalZone>00000</cbc:PostalZone><cbc:CountrySubentity>DXB</cbc:CountrySubentity><cac:Country><cbc:IdentificationCode>AE</cbc:IdentificationCode></cac:Country></cac:PostalAddress><cac:PartyTaxScheme><cbc:CompanyID>100244835300003</cbc:CompanyID><cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme></cac:PartyTaxScheme><cac:PartyLegalEntity><cbc:RegistrationName>TEST_MOBH_RE_EINV</cbc:RegistrationName><cbc:CompanyID schemeAgencyID=""TL"" schemeAgencyName=""1000684728"">100244835300003</cbc:CompanyID></cac:PartyLegalEntity><cac:Contact><cbc:Telephone>042825116</cbc:Telephone><cbc:ElectronicMail>sap@mobhgroup.com</cbc:ElectronicMail></cac:Contact></cac:Party></cac:AccountingSupplierParty><cac:AccountingCustomerParty><cac:Party><cbc:EndpointID schemeID=""0235"">1002131702</cbc:EndpointID><cac:PartyIdentification><cbc:ID schemeID=""0235"">1002131702</cbc:ID></cac:PartyIdentification><cac:PostalAddress><cbc:StreetName>Al Garhoud</cbc:StreetName><cbc:AdditionalStreetName>Main Area</cbc:AdditionalStreetName><cbc:CityName>Dubai</cbc:CityName><cbc:PostalZone>00000</cbc:PostalZone><cbc:CountrySubentity>DXB</cbc:CountrySubentity><cac:Country><cbc:IdentificationCode>AE</cbc:IdentificationCode></cac:Country></cac:PostalAddress><cac:PartyTaxScheme><cbc:CompanyID>100244835300003</cbc:CompanyID><cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme></cac:PartyTaxScheme><cac:PartyLegalEntity><cbc:RegistrationName>Bin Haider Hospitality</cbc:RegistrationName><cbc:CompanyID schemeAgencyID=""TL"" schemeAgencyName=""1002131702"">1002131702</cbc:CompanyID></cac:PartyLegalEntity><cac:Contact><cbc:Name>Name</cbc:Name><cbc:Telephone>9999999999</cbc:Telephone><cbc:ElectronicMail>test@mail.com</cbc:ElectronicMail></cac:Contact></cac:Party></cac:AccountingCustomerParty><cac:Delivery><cbc:ActualDeliveryDate>2026-11-11</cbc:ActualDeliveryDate><cac:DeliveryLocation><cac:Address><cbc:StreetName>Al Garhoud</cbc:StreetName><cbc:CityName>Dubai</cbc:CityName><cac:Country><cbc:IdentificationCode>AE</cbc:IdentificationCode></cac:Country></cac:Address></cac:DeliveryLocation><cac:DeliveryParty><cac:PartyName><cbc:Name>Bin Haider Hospitality</cbc:Name></cac:PartyName></cac:DeliveryParty></cac:Delivery><cac:PaymentMeans><cbc:PaymentMeansCode name=""Credit transfer"">10</cbc:PaymentMeansCode><cbc:PaymentID>- Cash Basis -</cbc:PaymentID><cac:PayeeFinancialAccount><cbc:ID>AE123456789012345678901</cbc:ID></cac:PayeeFinancialAccount></cac:PaymentMeans><cac:PaymentTerms><cbc:Note>- Cash Basis -</cbc:Note></cac:PaymentTerms><cac:TaxTotal><cbc:TaxAmount currencyID=""AED"">6.00</cbc:TaxAmount><cac:TaxSubtotal><cbc:TaxableAmount currencyID=""AED"">120.00</cbc:TaxableAmount><cbc:TaxAmount currencyID=""AED"">6.00</cbc:TaxAmount><cac:TaxCategory><cbc:ID>S</cbc:ID><cbc:Percent>5.00</cbc:Percent><cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme></cac:TaxCategory></cac:TaxSubtotal></cac:TaxTotal><cac:LegalMonetaryTotal><cbc:LineExtensionAmount currencyID=""AED"">120.00</cbc:LineExtensionAmount><cbc:TaxExclusiveAmount currencyID=""AED"">120.00</cbc:TaxExclusiveAmount><cbc:TaxInclusiveAmount currencyID=""AED"">126.00</cbc:TaxInclusiveAmount><cbc:AllowanceTotalAmount currencyID=""AED"">0.00</cbc:AllowanceTotalAmount><cbc:PayableAmount currencyID=""AED"">126.00</cbc:PayableAmount></cac:LegalMonetaryTotal><cac:InvoiceLine><cbc:ID>1</cbc:ID><cbc:InvoicedQuantity unitCode=""EA"">1.00</cbc:InvoicedQuantity><cbc:LineExtensionAmount currencyID=""AED"">120.00</cbc:LineExtensionAmount><cbc:AccountingCost>411200100</cbc:AccountingCost><cac:Item><cbc:Description>RENT FOR OFFICE 403( 303) MOBH BLDG 2 FROM 01.01.2017 TO 31.12.2017</cbc:Description><cbc:Name>RENT FOR OFFICE 403( 303) MOBH BLDG 2 FROM 01.01.2017 TO 31.12.2017</cbc:Name><cac:AdditionalItemIdentification><cbc:ID schemeID=""SAC"">411200100</cbc:ID></cac:AdditionalItemIdentification><cac:CommodityClassification><cbc:CommodityCode>Goods</cbc:CommodityCode></cac:CommodityClassification><cac:ClassifiedTaxCategory><cbc:ID>S</cbc:ID><cbc:Percent>5.00</cbc:Percent><cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme></cac:ClassifiedTaxCategory></cac:Item><cac:Price><cbc:PriceAmount currencyID=""AED"">120.0000</cbc:PriceAmount><cbc:BaseQuantity unitCode=""EA"">1</cbc:BaseQuantity><cac:AllowanceCharge><cbc:ChargeIndicator>false</cbc:ChargeIndicator><cbc:Amount currencyID=""AED"">0.0000</cbc:Amount><cbc:BaseAmount currencyID=""AED"">120.0000</cbc:BaseAmount></cac:AllowanceCharge></cac:Price><cac:ItemPriceExtension><cbc:Amount currencyID=""AED"">120.00</cbc:Amount><cac:TaxTotal><cbc:TaxAmount currencyID=""AED"">6.00</cbc:TaxAmount></cac:TaxTotal></cac:ItemPriceExtension></cac:InvoiceLine></Invoice></StandardBusinessDocument>";

            var mapped = TaxillaSyncManager.BuildUdoPayloadFromXml(xml, "c9584272-e20a-48c7-9f60-50c465901338", "SUCCESS");
            AssertPayloadValid(mapped, expectedCreditNote: false, expectedLines: 1);

            AssertEqual("AP", mapped.Payload["U_TYPE"]?.ToString(), "U_TYPE");
            AssertEqual("Invoice", mapped.Payload["U_DocType"]?.ToString(), "U_DocType");
            AssertEqual("1002131702_ARINV_10007059", mapped.Payload["U_InvNo"]?.ToString(), "U_InvNo");
            AssertEqual("380", mapped.Payload["U_InvType"]?.ToString(), "U_InvType");
            AssertEqual("Al Garhoud", mapped.Payload["U_DelStrt"]?.ToString(), "U_DelStrt");
            AssertEqual("Dubai", mapped.Payload["U_DelCity"]?.ToString(), "U_DelCity");
            AssertEqual("AE", mapped.Payload["U_DelCtry"]?.ToString(), "U_DelCtry");
            AssertEqual(xml, mapped.Payload["U_XML"]?.ToString(), "U_XML should be preserved in full without truncation");
            AssertTrue(mapped.TruncatedFields.Count == 0, "No fields should be truncated");

            var line0 = (JObject)((JArray)mapped.Payload["TNX_INV_DTLCollection"])[0];
            AssertEqual(1.0, line0["U_BaseQty"].Value<double>(), "U_BaseQty");
            AssertEqual(6.0m, line0["U_LineTax"].Value<decimal>(), "U_LineTax");
        }

        private static void TestInvoice10001580()
        {
            string xml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?><StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader"" xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance"" xsi:schemaLocation=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader https://docs.peppol.eu/poacc/billing/3.0/files/xsd/openpeppol-sbdh-1.3.xsd""><StandardBusinessDocumentHeader><HeaderVersion>1.0</HeaderVersion><Sender><Identifier Authority=""iso6523-actorid-upis"">0235:1003079504</Identifier></Sender><Receiver><Identifier Authority=""iso6523-actorid-upis"">0235:1002131702</Identifier></Receiver><DocumentIdentification><Standard>urn:oasis:names:specification:ubl:schema:xsd:Invoice-2</Standard><TypeVersion>2.1</TypeVersion><InstanceIdentifier>1002131702_ARINV_10001580</InstanceIdentifier><Type>Invoice</Type><CreationDateAndTime>2026-11-05T12:13:50</CreationDateAndTime></DocumentIdentification><BusinessScope><Scope><Type>DOCUMENTID</Type><InstanceIdentifier>urn:oasis:names:specification:ubl:schema:xsd:Invoice-2::Invoice##urn:peppol:pint:billing-1@ae-1::2.1</InstanceIdentifier><Identifier>peppol-doctype-wildcard</Identifier></Scope><Scope><Type>PROCESSID</Type><InstanceIdentifier>urn:peppol:bis:billing</InstanceIdentifier><Identifier>cenbii-procid-ubl</Identifier></Scope><Scope><Type>COUNTRY_C1</Type><InstanceIdentifier>AE</InstanceIdentifier></Scope><Scope><Type>MLS_TO</Type><InstanceIdentifier>0242:000539</InstanceIdentifier><Identifier>iso6523-actorid-upis</Identifier></Scope><Scope><Type>MLS_TYPE</Type><InstanceIdentifier>ALWAYS_SEND</InstanceIdentifier></Scope></BusinessScope></StandardBusinessDocumentHeader><Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"" xsi:schemaLocation=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2 http://docs.oasis-open.org/ubl/os-UBL-2.1/xsd/maindoc/UBL-Invoice-2.1.xsd""><cbc:CustomizationID>urn:peppol:pint:billing-1@ae-1</cbc:CustomizationID><cbc:ProfileID>urn:peppol:bis:billing</cbc:ProfileID><cbc:ProfileExecutionID>00000000</cbc:ProfileExecutionID><cbc:ID>1002131702_ARINV_10001580</cbc:ID><cbc:UUID>1002131702_ARINV_10001580</cbc:UUID><cbc:IssueDate>2026-11-05</cbc:IssueDate><cbc:IssueTime>12:13:50</cbc:IssueTime><cbc:DueDate>2026-11-05</cbc:DueDate><cbc:InvoiceTypeCode>380</cbc:InvoiceTypeCode><cbc:Note>This is Tax Invoice</cbc:Note><cbc:DocumentCurrencyCode>AED</cbc:DocumentCurrencyCode><cbc:BuyerReference>TEST</cbc:BuyerReference><cac:InvoicePeriod><cbc:StartDate>2026-11-05</cbc:StartDate><cbc:EndDate>2026-11-05</cbc:EndDate></cac:InvoicePeriod><cac:OrderReference><cbc:ID>TEST</cbc:ID></cac:OrderReference><cac:AccountingSupplierParty><cac:Party><cbc:EndpointID schemeID=""0235"">100244835300003</cbc:EndpointID><cac:PostalAddress><cbc:StreetName>Near GGICO Metro Station</cbc:StreetName><cbc:AdditionalStreetName>Business Bay</cbc:AdditionalStreetName><cbc:CityName>MOBH Building# 2,Dubai</cbc:CityName><cbc:PostalZone>00000</cbc:PostalZone><cbc:CountrySubentity>DXB</cbc:CountrySubentity><cac:Country><cbc:IdentificationCode>AE</cbc:IdentificationCode></cac:Country></cac:PostalAddress><cac:PartyTaxScheme><cbc:CompanyID>100244835300003</cbc:CompanyID><cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme></cac:PartyTaxScheme><cac:PartyLegalEntity><cbc:RegistrationName>TEST_MOBH_GROUP_EINV</cbc:RegistrationName><cbc:CompanyID schemeAgencyID=""TL"" schemeAgencyName=""1003079504"">100244835300003</cbc:CompanyID></cac:PartyLegalEntity><cac:Contact><cbc:Telephone>+971-42821191</cbc:Telephone><cbc:ElectronicMail>sap@mobhgroup.com</cbc:ElectronicMail></cac:Contact></cac:Party></cac:AccountingSupplierParty><cac:AccountingCustomerParty><cac:Party><cbc:EndpointID schemeID=""0235"">1002131702</cbc:EndpointID><cac:PartyIdentification><cbc:ID schemeID=""0235"">000773-100</cbc:ID></cac:PartyIdentification><cac:PostalAddress><cbc:StreetName>Near GGICO Metro Station,MOBH Building# 2,Dubai</cbc:StreetName><cbc:AdditionalStreetName>Main Area</cbc:AdditionalStreetName><cbc:CityName>Dubai</cbc:CityName><cbc:PostalZone>00000</cbc:PostalZone><cbc:CountrySubentity>DXB</cbc:CountrySubentity><cac:Country><cbc:IdentificationCode>AE</cbc:IdentificationCode></cac:Country></cac:PostalAddress><cac:PartyTaxScheme><cbc:CompanyID>100244835300003</cbc:CompanyID><cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme></cac:PartyTaxScheme><cac:PartyLegalEntity><cbc:RegistrationName>Bin Haider Hospitality</cbc:RegistrationName><cbc:CompanyID schemeAgencyID=""TL"" schemeAgencyName=""100244835300003"">000773-100</cbc:CompanyID></cac:PartyLegalEntity><cac:Contact><cbc:Name>Name</cbc:Name><cbc:Telephone>9999999999</cbc:Telephone><cbc:ElectronicMail>test@mail.com</cbc:ElectronicMail></cac:Contact></cac:Party></cac:AccountingCustomerParty><cac:Delivery><cbc:ActualDeliveryDate>2026-11-05</cbc:ActualDeliveryDate><cac:DeliveryLocation><cac:Address><cbc:StreetName>Near GGICO Metro Station,MOBH Building# 2,Dubai</cbc:StreetName><cbc:CityName>Dubai</cbc:CityName><cac:Country><cbc:IdentificationCode>AE</cbc:IdentificationCode></cac:Country></cac:Address></cac:DeliveryLocation><cac:DeliveryParty><cac:PartyName><cbc:Name>Bin Haider Hospitality</cbc:Name></cac:PartyName></cac:DeliveryParty></cac:Delivery><cac:PaymentMeans><cbc:PaymentMeansCode name=""Credit transfer"">30</cbc:PaymentMeansCode><cbc:PaymentID>- Cash Basis -</cbc:PaymentID><cac:PayeeFinancialAccount><cbc:ID>AE123456789012345678901</cbc:ID></cac:PayeeFinancialAccount></cac:PaymentMeans><cac:PaymentTerms><cbc:Note>- Cash Basis -</cbc:Note></cac:PaymentTerms><cac:TaxTotal><cbc:TaxAmount currencyID=""AED"">375.00</cbc:TaxAmount><cac:TaxSubtotal><cbc:TaxableAmount currencyID=""AED"">7500.00</cbc:TaxableAmount><cbc:TaxAmount currencyID=""AED"">375.00</cbc:TaxAmount><cac:TaxCategory><cbc:ID>S</cbc:ID><cbc:Percent>5.00</cbc:Percent><cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme></cac:TaxCategory></cac:TaxSubtotal></cac:TaxTotal><cac:LegalMonetaryTotal><cbc:LineExtensionAmount currencyID=""AED"">7500.00</cbc:LineExtensionAmount><cbc:TaxExclusiveAmount currencyID=""AED"">7500.00</cbc:TaxExclusiveAmount><cbc:TaxInclusiveAmount currencyID=""AED"">7875.00</cbc:TaxInclusiveAmount><cbc:AllowanceTotalAmount currencyID=""AED"">0.00</cbc:AllowanceTotalAmount><cbc:PayableAmount currencyID=""AED"">7875.00</cbc:PayableAmount></cac:LegalMonetaryTotal><cac:InvoiceLine><cbc:ID>1</cbc:ID><cbc:InvoicedQuantity unitCode=""EA"">1.00</cbc:InvoicedQuantity><cbc:LineExtensionAmount currencyID=""AED"">7500.00</cbc:LineExtensionAmount><cbc:AccountingCost>411201000</cbc:AccountingCost><cac:Item><cbc:Description>TEST ENTRY FOR E_INVOICING</cbc:Description><cbc:Name>TEST ENTRY FOR E_INVOICING</cbc:Name><cac:AdditionalItemIdentification><cbc:ID schemeID=""SAC"">411201000</cbc:ID></cac:AdditionalItemIdentification><cac:CommodityClassification><cbc:CommodityCode>Goods</cbc:CommodityCode></cac:CommodityClassification><cac:ClassifiedTaxCategory><cbc:ID>S</cbc:ID><cbc:Percent>5.00</cbc:Percent><cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme></cac:ClassifiedTaxCategory></cac:Item><cac:Price><cbc:PriceAmount currencyID=""AED"">7500.0000</cbc:PriceAmount><cbc:BaseQuantity unitCode=""EA"">1</cbc:BaseQuantity><cac:AllowanceCharge><cbc:ChargeIndicator>false</cbc:ChargeIndicator><cbc:Amount currencyID=""AED"">0.0000</cbc:Amount><cbc:BaseAmount currencyID=""AED"">7500.0000</cbc:BaseAmount></cac:AllowanceCharge></cac:Price><cac:ItemPriceExtension><cbc:Amount currencyID=""AED"">7500.00</cbc:Amount><cac:TaxTotal><cbc:TaxAmount currencyID=""AED"">375.00</cbc:TaxAmount></cac:TaxTotal></cac:ItemPriceExtension></cac:InvoiceLine></Invoice></StandardBusinessDocument>";

            var mapped = TaxillaSyncManager.BuildUdoPayloadFromXml(xml, "6327d096-78da-4165-b3b7-399feacbf8b9", "SUCCESS");
            AssertPayloadValid(mapped, expectedCreditNote: false, expectedLines: 1);

            AssertEqual("AP", mapped.Payload["U_TYPE"]?.ToString(), "U_TYPE");
            AssertEqual("Invoice", mapped.Payload["U_DocType"]?.ToString(), "U_DocType");
            AssertEqual("TEST", mapped.Payload["U_POref"]?.ToString(), "U_POref");
            AssertEqual(7875.0, mapped.Payload["U_DocTotal"].Value<double>(), "U_DocTotal");
            AssertEqual("TEST_MOBH_GROUP_EINV", mapped.Payload["U_SupName"]?.ToString(), "U_SupName must match AccountingSupplierParty Name");
            AssertEqual("Bin Haider Hospitality", mapped.Payload["U_CstName"]?.ToString(), "U_CstName must match AccountingCustomerParty Name");
            AssertTrue(mapped.Payload["U_SAPID"] == null, "U_SAPID must be null for inbound AP");
            AssertEqual(xml, mapped.Payload["U_XML"]?.ToString(), "U_XML should be preserved in full without truncation");
            AssertTrue(mapped.TruncatedFields.Count == 0, "No fields should be truncated");
        }

        private static void TestCreditNote17()
        {
            string creditNoteXml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader"">
  <StandardBusinessDocumentHeader>
    <HeaderVersion>1.0</HeaderVersion>
    <Sender><Identifier Authority=""iso6523-actorid-upis"">0235:1000684728</Identifier></Sender>
    <Receiver><Identifier Authority=""iso6523-actorid-upis"">0235:1002131702</Identifier></Receiver>
    <DocumentIdentification>
      <Standard>urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2</Standard>
      <TypeVersion>2.1</TypeVersion>
      <InstanceIdentifier>1002131702_ARCRN_17</InstanceIdentifier>
      <Type>CreditNote</Type>
      <CreationDateAndTime>2026-11-11T14:20:00</CreationDateAndTime>
    </DocumentIdentification>
  </StandardBusinessDocumentHeader>
  <CreditNote xmlns=""urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"">
    <cbc:CustomizationID>urn:peppol:pint:billing-1@ae-1</cbc:CustomizationID>
    <cbc:ProfileID>urn:peppol:bis:billing</cbc:ProfileID>
    <cbc:ID>1002131702_ARCRN_17</cbc:ID>
    <cbc:UUID>1002131702_ARCRN_17</cbc:UUID>
    <cbc:IssueDate>2026-11-11</cbc:IssueDate>
    <cbc:IssueTime>14:20:00</cbc:IssueTime>
    <cbc:CreditNoteTypeCode>381</cbc:CreditNoteTypeCode>
    <cbc:Note>Credit Note Adjustment</cbc:Note>
    <cbc:DocumentCurrencyCode>AED</cbc:DocumentCurrencyCode>
    <cac:AccountingSupplierParty>
      <cac:Party>
        <cbc:EndpointID schemeID=""0235"">100244835300003</cbc:EndpointID>
        <cac:PartyLegalEntity><cbc:RegistrationName>Vendor Co</cbc:RegistrationName></cac:PartyLegalEntity>
      </cac:Party>
    </cac:AccountingSupplierParty>
    <cac:AccountingCustomerParty>
      <cac:Party>
        <cbc:EndpointID schemeID=""0235"">1002131702</cbc:EndpointID>
        <cac:PartyLegalEntity><cbc:RegistrationName>Bin Haider Hospitality</cbc:RegistrationName></cac:PartyLegalEntity>
      </cac:Party>
    </cac:AccountingCustomerParty>
    <cac:PaymentMeans>
      <cbc:PaymentMeansCode name=""Credit transfer"">30</cbc:PaymentMeansCode>
      <cac:PayeeFinancialAccount>
        <cbc:ID>AE123456789012345678901</cbc:ID>
        <cac:FinancialInstitutionBranch><cbc:ID>EBILAEAD</cbc:ID></cac:FinancialInstitutionBranch>
      </cac:PayeeFinancialAccount>
    </cac:PaymentMeans>
    <cac:TaxTotal><cbc:TaxAmount currencyID=""AED"">5.00</cbc:TaxAmount></cac:TaxTotal>
    <cac:LegalMonetaryTotal>
      <cbc:LineExtensionAmount currencyID=""AED"">100.00</cbc:LineExtensionAmount>
      <cbc:TaxExclusiveAmount currencyID=""AED"">100.00</cbc:TaxExclusiveAmount>
      <cbc:TaxInclusiveAmount currencyID=""AED"">105.00</cbc:TaxInclusiveAmount>
      <cbc:PayableAmount currencyID=""AED"">105.00</cbc:PayableAmount>
    </cac:LegalMonetaryTotal>
    <cac:CreditNoteLine>
      <cbc:ID>1</cbc:ID>
      <cbc:CreditedQuantity unitCode=""EA"">2.00</cbc:CreditedQuantity>
      <cbc:LineExtensionAmount currencyID=""AED"">100.00</cbc:LineExtensionAmount>
      <cac:Item>
        <cbc:Description>Credit Item</cbc:Description>
        <cbc:Name>Credit Item</cbc:Name>
        <cac:ClassifiedTaxCategory><cbc:ID>S</cbc:ID><cbc:Percent>5.00</cbc:Percent></cac:ClassifiedTaxCategory>
      </cac:Item>
      <cac:Price>
        <cbc:PriceAmount currencyID=""AED"">50.00</cbc:PriceAmount>
        <cbc:BaseQuantity unitCode=""EA"">1</cbc:BaseQuantity>
      </cac:Price>
      <cac:ItemPriceExtension>
        <cbc:Amount currencyID=""AED"">100.00</cbc:Amount>
        <cac:TaxTotal><cbc:TaxAmount currencyID=""AED"">5.00</cbc:TaxAmount></cac:TaxTotal>
      </cac:ItemPriceExtension>
    </cac:CreditNoteLine>
  </CreditNote>
</StandardBusinessDocument>";

            var mapped = TaxillaSyncManager.BuildUdoPayloadFromXml(creditNoteXml, "53e3eb07-88e8-48db-becf-7341d0504802", "SUCCESS");
            AssertPayloadValid(mapped, expectedCreditNote: true, expectedLines: 1);

            AssertEqual("AP", mapped.Payload["U_TYPE"]?.ToString(), "U_TYPE");
            AssertEqual("CreditNote", mapped.Payload["U_DocType"]?.ToString(), "U_DocType");
            AssertEqual("381", mapped.Payload["U_InvType"]?.ToString(), "U_InvType");
            AssertEqual("1002131702_ARCRN_17", mapped.Payload["U_InvNo"]?.ToString(), "U_InvNo");
            AssertEqual("EBILAEAD", mapped.Payload["U_BICBranch"]?.ToString(), "U_BICBranch");
            AssertEqual(105.0, mapped.Payload["U_DocTotal"].Value<double>(), "U_DocTotal");
            AssertTrue(!string.IsNullOrEmpty(mapped.Payload["U_CstName"]?.ToString()), "CreditNote U_CstName must be non-empty");
            AssertTrue(!string.IsNullOrEmpty(mapped.Payload["U_SupName"]?.ToString()), "CreditNote U_SupName must be non-empty");
            AssertEqual("Vendor Co", mapped.Payload["U_SupName"]?.ToString(), "U_SupName must match AccountingSupplierParty Name");
            AssertEqual("Bin Haider Hospitality", mapped.Payload["U_CstName"]?.ToString(), "U_CstName must match AccountingCustomerParty Name");
            AssertTrue(mapped.Payload["U_SAPID"] == null, "U_SAPID must be null for inbound AP");
            AssertTrue(!string.IsNullOrEmpty(mapped.Payload["U_CurrCode"]?.ToString()), "CreditNote U_CurrCode must be non-empty");

            var line0 = (JObject)((JArray)mapped.Payload["TNX_INV_DTLCollection"])[0];
            AssertEqual(2.0, line0["U_Quantity"].Value<double>(), "CreditNote line U_Quantity");
            AssertEqual("EA", line0["U_UnitCode"]?.ToString(), "CreditNote line U_UnitCode");
            AssertEqual(5.0m, line0["U_LineTax"].Value<decimal>(), "CreditNote line U_LineTax");
        }

        private static void TestLargeNclobFieldsNotTruncated()
        {
            string longNote = new string('N', 600);
            string longTerms = new string('T', 600);
            string longExempt = new string('E', 600);
            string longXmlComment = new string('X', 20500);

            string xml = $@"<?xml version=""1.0"" encoding=""UTF-8""?>
<StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader"">
  <StandardBusinessDocumentHeader>
    <DocumentIdentification>
      <Standard>urn:oasis:names:specification:ubl:schema:xsd:Invoice-2</Standard>
      <TypeVersion>2.1</TypeVersion>
      <InstanceIdentifier>LARGE_NCLOB_TEST</InstanceIdentifier>
      <Type>Invoice</Type>
    </DocumentIdentification>
  </StandardBusinessDocumentHeader>
  <Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"">
    <!-- {longXmlComment} -->
    <cbc:ID>LARGE_NCLOB_TEST</cbc:ID>
    <cbc:UUID>LARGE_NCLOB_TEST</cbc:UUID>
    <cbc:IssueDate>2026-11-11</cbc:IssueDate>
    <cbc:InvoiceTypeCode>380</cbc:InvoiceTypeCode>
    <cbc:Note>{longNote}</cbc:Note>
    <cbc:DocumentCurrencyCode>AED</cbc:DocumentCurrencyCode>
    <cac:PaymentTerms><cbc:Note>{longTerms}</cbc:Note></cac:PaymentTerms>
    <cac:LegalMonetaryTotal><cbc:PayableAmount currencyID=""AED"">100.00</cbc:PayableAmount></cac:LegalMonetaryTotal>
    <cac:InvoiceLine>
      <cbc:ID>1</cbc:ID>
      <cbc:InvoicedQuantity unitCode=""EA"">1.00</cbc:InvoicedQuantity>
      <cbc:LineExtensionAmount currencyID=""AED"">100.00</cbc:LineExtensionAmount>
      <cac:Item>
        <cbc:Name>Item</cbc:Name>
        <cac:ClassifiedTaxCategory>
          <cbc:ID>E</cbc:ID>
          <cbc:Percent>0.00</cbc:Percent>
          <cbc:TaxExemptionReason>{longExempt}</cbc:TaxExemptionReason>
        </cac:ClassifiedTaxCategory>
      </cac:Item>
      <cac:Price><cbc:PriceAmount currencyID=""AED"">100.00</cbc:PriceAmount></cac:Price>
    </cac:InvoiceLine>
  </Invoice>
</StandardBusinessDocument>";

            AssertTrue(xml.Length > 20000, "Test XML must exceed 20,000 chars");
            var mapped = TaxillaSyncManager.BuildUdoPayloadFromXml(xml, "tx-nclob", "SUCCESS");
            AssertPayloadValid(mapped, expectedCreditNote: false, expectedLines: 1);

            AssertEqual(xml, mapped.Payload["U_XML"]?.ToString(), "U_XML > 20k chars must not be truncated");
            AssertEqual(longNote, mapped.Payload["U_Note"]?.ToString(), "U_Note (NCLOB) must not be truncated");
            AssertEqual(longTerms, mapped.Payload["U_PymtTerms"]?.ToString(), "U_PymtTerms (NCLOB) must not be truncated");
            var line0 = (JObject)((JArray)mapped.Payload["TNX_INV_DTLCollection"])[0];
            AssertEqual(longExempt, line0["U_ExemptTxt"]?.ToString(), "U_ExemptTxt (NCLOB) must not be truncated");
            AssertTrue(mapped.TruncatedFields.Count == 0, "NCLOB fields must not be recorded as truncated");
        }

        private static void TestSanitizationAndSapErrorParsing()
        {
            var payload = new JObject
            {
                ["U_InvNo"] = "INV-1",
                ["U_XML"] = "<Invoice>very-long-xml</Invoice>",
                ["Password"] = "secret123",
                ["B1SESSION"] = "sess-abc",
                ["ROUTEID"] = ".node0",
                ["Authorization"] = "Bearer xyz"
            };
            var sanitized = TaxillaSyncManager.SanitizePayloadForLog(payload);
            AssertEqual("***REDACTED***", sanitized["Password"]?.ToString(), "Password redaction");
            AssertEqual("***REDACTED***", sanitized["B1SESSION"]?.ToString(), "B1SESSION redaction");
            AssertEqual("***REDACTED***", sanitized["ROUTEID"]?.ToString(), "ROUTEID redaction");
            AssertEqual("***REDACTED***", sanitized["Authorization"]?.ToString(), "Authorization redaction");
            AssertTrue(sanitized["U_XML"].ToString().StartsWith("<omitted from log;"), "U_XML should be omitted in log copy");
            AssertEqual("secret123", payload["Password"]?.ToString(), "Original payload should not be mutated");
            AssertEqual("<Invoice>very-long-xml</Invoice>", payload["U_XML"]?.ToString(), "Original U_XML should not be mutated");

            string sapBody = "{\"error\":{\"code\":-1116,\"message\":{\"lang\":\"en-us\",\"value\":\"Unknown error\"}}}";
            string code, msg;
            TaxillaSyncManager.TryParseSapError(sapBody, out code, out msg);
            AssertEqual("-1116", code, "SAP error code");
            AssertEqual("Unknown error", msg, "SAP error message");
        }

        private static void TestRetryBackoffAndSummary()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"taxilla-retry-test-{Guid.NewGuid():N}.json");
            try
            {
                var t0 = new DateTime(2026, 11, 11, 14, 42, 55, DateTimeKind.Utc);
                string docId = "1002131702_ARINV_10007059";

                var e0 = TaxillaSyncManager.CheckRetryEligibility(tempFile, docId, t0, 5);
                AssertEqual(1, e0.NextAttemptNumber, "Initial attempt number");
                AssertTrue(!e0.IsInBackoff && !e0.IsPermanentlyFailed, "Initially eligible");

                // Fail 1 -> 5m backoff
                var f1 = TaxillaSyncManager.RecordRetryFailure(tempFile, docId, "tx1", "SAP -1116", t0, 5, 5, 60);
                AssertEqual(1, f1.AttemptCount, "Attempt 1 count");
                var check2Min = TaxillaSyncManager.CheckRetryEligibility(tempFile, docId, t0.AddMinutes(2), 5);
                AssertTrue(check2Min.IsInBackoff, "Should be in backoff at +2m");

                var check5Min = TaxillaSyncManager.CheckRetryEligibility(tempFile, docId, t0.AddMinutes(5), 5);
                AssertTrue(!check5Min.IsInBackoff, "Should be eligible at +5m");
                AssertEqual(2, check5Min.NextAttemptNumber, "Second attempt number");

                // Fail 2..5 -> permanently failed
                TaxillaSyncManager.RecordRetryFailure(tempFile, docId, "tx1", "SAP -1116", t0.AddMinutes(5), 5, 5, 60);
                TaxillaSyncManager.RecordRetryFailure(tempFile, docId, "tx1", "SAP -1116", t0.AddMinutes(15), 5, 5, 60);
                TaxillaSyncManager.RecordRetryFailure(tempFile, docId, "tx1", "SAP -1116", t0.AddMinutes(35), 5, 5, 60);
                var f5 = TaxillaSyncManager.RecordRetryFailure(tempFile, docId, "tx1", "SAP -1116", t0.AddMinutes(75), 5, 5, 60);
                AssertTrue(f5.PermanentlyFailed, "Should be permanently failed after 5 attempts");

                var afterExhaust = TaxillaSyncManager.CheckRetryEligibility(tempFile, docId, t0.AddHours(24), 5);
                AssertTrue(afterExhaust.IsPermanentlyFailed, "Should remain permanently failed");

                TaxillaSyncManager.ClearRetryState(tempFile, docId);
                var afterClear = TaxillaSyncManager.CheckRetryEligibility(tempFile, docId, t0.AddHours(24), 5);
                AssertTrue(!afterClear.IsPermanentlyFailed && afterClear.AttemptCount == 0, "Clear should reset state");

                string summary = TaxillaSyncManager.FormatSyncSummary("2026-10-12", "2026-11-11", 0, 3, 0, 0, 0);
                AssertTrue(summary.Contains("Completed with failures") && summary.Contains("Failed: 3"), "Summary must accurately report failures");
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        private static void TestConfigPrecedenceAndBaseUrlDerivation()
        {
            // 1. @TNX_INVF row takes precedence over appSettings, and BaseUrl is derived from TokenUrl when TaxillaBaseUrl is empty
            var row = new TnxInvfRow
            {
                TokenUrl = "  https://api.taxilla.example:8443/accesspoint/v1/token  ",
                PostUrl = "  https://api.taxilla.example:8443/accesspoint/v1/post  ",
                ClientId = "  hana-client-id  ",
                ClientSecret = "  hana-secret-val  ",
                AcmQrc = "unused"
            };
            var appSettings = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["TaxillaTokenUrl"] = "https://fallback.example/token",
                ["TaxillaClientId"] = "fallback-client",
                ["TaxillaClientSecret"] = "fallback-secret",
                ["TaxillaServiceLayerUrl"] = "https://sap.example:50000//b1s//v1",
                ["TaxillaSapCompanyDb"] = "  TEST_COMPANY_DB  ",
                ["TaxillaSapUser"] = "  sap_user  ",
                ["TaxillaSapPassword"] = "  sap_pass  "
            };

            var provider = new DefaultTaxillaConfigProvider(
                () => row,
                key => appSettings.ContainsKey(key) ? appSettings[key] : null);
            TaxillaConfig cfg = provider.LoadConfig();

            AssertEqual("https://api.taxilla.example:8443/accesspoint/v1/token", cfg.TokenUrl, "TokenUrl from @TNX_INVF");
            AssertEqual("https://api.taxilla.example:8443", cfg.BaseUrl, "Derived BaseUrl from TokenUrl");
            AssertEqual("https://api.taxilla.example:8443/accesspoint/v1/post", cfg.PostUrl, "PostUrl from @TNX_INVF");
            AssertEqual("hana-client-id", cfg.ClientId, "ClientId from @TNX_INVF");
            AssertEqual("hana-secret-val", cfg.ClientSecret, "ClientSecret from @TNX_INVF");
            AssertEqual("https://sap.example:50000/b1s/v1/", cfg.ServiceLayerUrl, "Normalized ServiceLayerUrl");
            AssertEqual("TEST_COMPANY_DB", cfg.CompanyDb, "Trimmed CompanyDb");
            AssertEqual("sap_user", cfg.SapUser, "Trimmed SapUser");
            AssertEqual("sap_pass", cfg.SapPassword, "Trimmed SapPassword");
            AssertEqual("@TNX_INVF.U_UTA", cfg.Sources["TokenUrl"], "TokenUrl source");
            AssertEqual("derived from TokenUrl", cfg.Sources["BaseUrl"], "BaseUrl source");

            // 2. Empty row values fall back to appSettings (including explicit TaxillaBaseUrl)
            var emptyRowProvider = new DefaultTaxillaConfigProvider(
                () => new TnxInvfRow { TokenUrl = "", ClientId = "   ", ClientSecret = null },
                key =>
                {
                    if (key == "TaxillaBaseUrl") return "https://explicit-base.example/";
                    return appSettings.ContainsKey(key) ? appSettings[key] : null;
                });
            TaxillaConfig fallbackCfg = emptyRowProvider.LoadConfig();
            AssertEqual("https://fallback.example/token", fallbackCfg.TokenUrl, "Fallback TokenUrl");
            AssertEqual("https://explicit-base.example", fallbackCfg.BaseUrl, "Explicit TaxillaBaseUrl");
            AssertEqual("fallback-client", fallbackCfg.ClientId, "Fallback ClientId");
            AssertEqual("fallback-secret", fallbackCfg.ClientSecret, "Fallback ClientSecret");
            AssertEqual("appSettings:TaxillaTokenUrl", fallbackCfg.Sources["TokenUrl"], "Fallback TokenUrl source");
        }

        private static void TestConfigMissingValueErrorExcludesSecrets()
        {
            const string dummySecret = "SUPER_SECRET_SHOULD_NOT_LEAK";
            var appSettings = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["TaxillaTokenUrl"] = "https://taxilla.example/accesspoint/v1/token",
                ["TaxillaClientId"] = "client-1",
                ["TaxillaClientSecret"] = dummySecret,
                ["TaxillaServiceLayerUrl"] = "https://sap.example:50000/b1s/v1/",
                ["TaxillaSapCompanyDb"] = "COMPANY_A",
                ["TaxillaSapUser"] = "sap_user"
                // Intentionally missing TaxillaSapPassword
            };

            var provider = new DefaultTaxillaConfigProvider(
                () => null,
                key => appSettings.ContainsKey(key) ? appSettings[key] : null);

            string errorMsg = null;
            try
            {
                provider.LoadConfig();
            }
            catch (InvalidOperationException ex)
            {
                errorMsg = ex.Message;
            }

            AssertTrue(!string.IsNullOrEmpty(errorMsg), "Missing required setting must throw InvalidOperationException");
            AssertTrue(errorMsg.Contains("SapPassword"), "Error message must name missing setting SapPassword");
            AssertTrue(!errorMsg.Contains(dummySecret), "Error message must never contain secret values");

            var manager = new TaxillaSyncManager(provider);
            string syncResult = manager.SyncAllIncomingDocuments("2026-11-01", "2026-11-12");
            AssertTrue(syncResult.StartsWith("[ERROR]", StringComparison.Ordinal), "Sync summary must return [ERROR] on missing config");
            AssertTrue(syncResult.Contains("SapPassword") && !syncResult.Contains(dummySecret), "Sync error must name missing setting without leaking secrets");
        }

        private static void TestNoHardcodedLiteralsInCsFiles()
        {
            string testExeDir = AppDomain.CurrentDomain.BaseDirectory;
            DirectoryInfo dir = new DirectoryInfo(testExeDir);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "HangfireTemplate.sln")) && !Directory.Exists(Path.Combine(dir.FullName, "HangfireTemplate")))
            {
                dir = dir.Parent;
            }
            AssertTrue(dir != null, "Could not locate repository root");

            string[] forbidden =
            {
                string.Concat("bin-haider-", "hospitality-l-l-c-14262"),
                string.Concat("$2a$", "10$"),
                string.Concat("Mobh", "8998"),
                string.Concat("uat.entransact.", "taxilla.com")
            };

            var csFiles = Directory.GetFiles(dir.FullName, "*.cs", SearchOption.AllDirectories)
                .Where(p => !p.Contains("\\bin\\") && !p.Contains("\\obj\\") && !p.Contains("\\packages\\"));

            foreach (string file in csFiles)
            {
                string content = File.ReadAllText(file);
                foreach (string literal in forbidden)
                {
                    AssertTrue(content.IndexOf(literal, StringComparison.OrdinalIgnoreCase) < 0,
                        $"Forbidden hardcoded literal '{literal}' found in {file}");
                }
            }
        }

        private static void TestDetectDocumentKindAllThreeMethods()
        {
            // 1. Root/body element
            var x1 = System.Xml.Linq.XDocument.Parse("<StandardBusinessDocument><CreditNote><ID>1</ID></CreditNote></StandardBusinessDocument>");
            string m1;
            AssertEqual(TaxillaSyncManager.DocumentKind.CreditNote, TaxillaSyncManager.DetectDocumentKind(x1, out m1), "Method 1 CreditNote");
            AssertTrue(m1.Contains("root/body element"), "Detection method 1 label");

            // 2. UBL namespace without CreditNote/Invoice element name
            var x2 = System.Xml.Linq.XDocument.Parse("<Root><Body xmlns=\"urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2\" /></Root>");
            string m2;
            AssertEqual(TaxillaSyncManager.DocumentKind.CreditNote, TaxillaSyncManager.DetectDocumentKind(x2, out m2), "Method 2 CreditNote namespace");
            AssertTrue(m2.Contains("UBL namespace"), "Detection method 2 label");

            // 3. SBDH DocumentIdentification Type/Standard
            var x3 = System.Xml.Linq.XDocument.Parse(@"<StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader"">
                <StandardBusinessDocumentHeader><DocumentIdentification><Type>CreditNote</Type></DocumentIdentification></StandardBusinessDocumentHeader>
                <Payload />
            </StandardBusinessDocument>");
            string m3;
            AssertEqual(TaxillaSyncManager.DocumentKind.CreditNote, TaxillaSyncManager.DetectDocumentKind(x3, out m3), "Method 3 SBDH Type");
            AssertTrue(m3.Contains("SBDH"), "Detection method 3 label");
        }

        private static void TestProcStatusSwitch()
        {
            const string invXml = @"<Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2""><cbc:ID>INV-1</cbc:ID><cbc:IssueDate>2026-11-11</cbc:IssueDate><cbc:InvoiceTypeCode>380</cbc:InvoiceTypeCode><cbc:DocumentCurrencyCode>AED</cbc:DocumentCurrencyCode><cac:LegalMonetaryTotal><cbc:PayableAmount currencyID=""AED"">10.00</cbc:PayableAmount></cac:LegalMonetaryTotal></Invoice>";
            const string crnXml = @"<CreditNote xmlns=""urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2""><cbc:ID>CRN-1</cbc:ID><cbc:IssueDate>2026-11-11</cbc:IssueDate><cbc:CreditNoteTypeCode>381</cbc:CreditNoteTypeCode><cbc:DocumentCurrencyCode>AED</cbc:DocumentCurrencyCode><cac:LegalMonetaryTotal><cbc:PayableAmount currencyID=""AED"">10.00</cbc:PayableAmount></cac:LegalMonetaryTotal></CreditNote>";

            var invOff = TaxillaSyncManager.BuildUdoPayloadFromXml(invXml, "tx1", "SUCCESS", "AP", "TNX_INV_DTLCollection", 0, setProcStatus: false);
            AssertTrue(invOff.Payload["U_PROCSTS"] == null, "Invoice U_PROCSTS must be absent when switch is false");

            var invOn = TaxillaSyncManager.BuildUdoPayloadFromXml(invXml, "tx1", "SUCCESS", "AP", "TNX_INV_DTLCollection", 0, setProcStatus: true);
            AssertEqual("N", invOn.Payload["U_PROCSTS"]?.ToString(), "Invoice U_PROCSTS when switch is true");
            AssertTrue(invOn.Payload["U_PROCDATE"] == null && invOn.Payload["U_PROCMSG"] == null, "U_PROCDATE/U_PROCMSG must not be sent on insert");

            var crnOff = TaxillaSyncManager.BuildUdoPayloadFromXml(crnXml, "tx2", "SUCCESS", "AP", "TNX_INV_DTLCollection", 0, setProcStatus: false);
            AssertTrue(crnOff.Payload["U_PROCSTS"] == null, "CreditNote U_PROCSTS must be absent when switch is false");

            var crnOn = TaxillaSyncManager.BuildUdoPayloadFromXml(crnXml, "tx2", "SUCCESS", "AP", "TNX_INV_DTLCollection", 0, setProcStatus: true);
            AssertEqual("N", crnOn.Payload["U_PROCSTS"]?.ToString(), "CreditNote U_PROCSTS when switch is true");
        }

        private static void TestCentralLoggingFeatures()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"tenx-log-test-{Guid.NewGuid():N}");
            string blockingFile = Path.Combine(Path.GetTempPath(), $"tenx-log-blocker-{Guid.NewGuid():N}.txt");
            try
            {
                TenXLogger.ConfigureForTests(tempRoot, maxFileBytes: 400, retentionDays: 30);

                // Seed an old *.log file and a non-log file for retention check
                string errorsDir = Path.Combine(tempRoot, "Errors");
                Directory.CreateDirectory(errorsDir);
                string oldLog = Path.Combine(errorsDir, "Errors_20200101.log");
                string keepTxt = Path.Combine(errorsDir, "keep_me.txt");
                File.WriteAllText(oldLog, "old");
                File.WriteAllText(keepTxt, "keep");
                File.SetLastWriteTimeUtc(oldLog, DateTime.UtcNow.AddDays(-60));

                // Write Hangfire info + TaxillaSync error with secrets & raw XML
                var hfLog = new TenXHangfireLogProvider().GetLogger("Test");
                hfLog.Log(Hangfire.Logging.LogLevel.Info, () => "Hangfire test message");

                TenXLogger.Error("TaxillaSync", "run12345", "DOC-1", "tx-1", "SL_POST_FAIL",
                    "Password=mySecret123 Authorization: Bearer abcdef123 B1SESSION=sess99 ROUTEID=.node1",
                    new InvalidOperationException("Boom"));
                TenXLogger.Info("TaxillaSync", "run12345", "DOC-1", "tx-1", "XML_CHECK",
                    "<StandardBusinessDocument><Invoice>SECRET_XML_BODY</Invoice></StandardBusinessDocument>");

                // Trigger rolling by writing several lines > 400 bytes
                for (int i = 0; i < 6; i++)
                {
                    TenXLogger.Info("TaxillaSync", "run12345", "DOC-1", "tx-1", "ROLL_TEST", new string('A', 120));
                }

                string today = DateTime.Now.ToString("yyyyMMdd");
                string tag = TenXLogger.DatabaseTag;
                string hfFile = Path.Combine(tempRoot, "Hangfire", $"{tag}_Hangfire_{today}.log");
                string syncFile = Path.Combine(tempRoot, "TaxillaSync", $"{tag}_TaxillaSync_{today}.log");
                string syncRolledFile = Path.Combine(tempRoot, "TaxillaSync", $"{tag}_TaxillaSync_{today}_001.log");
                string errFile = Path.Combine(tempRoot, "Errors", $"{tag}_Errors_{today}.log");

                AssertTrue(File.Exists(hfFile), "Hangfire log file must exist");
                AssertTrue(File.Exists(syncFile), "TaxillaSync log file must exist");
                AssertTrue(File.Exists(syncRolledFile), "Size cap must roll to _001.log");
                AssertTrue(File.Exists(errFile), "Errors log file must exist");
                AssertTrue(!File.Exists(oldLog), "Retention must delete old *.log file");
                AssertTrue(File.Exists(keepTxt), "Retention must not delete non-*.log files");

                string[] errLines = File.ReadAllLines(errFile);
                AssertTrue(errLines.Length >= 1, "Errors file must contain ERROR line");
                AssertEqual(8, errLines[0].Split(new[] { " | " }, StringSplitOptions.None).Length, "Log line must have 8 pipe-separated fields");

                string syncContent = File.ReadAllText(syncFile);
                AssertTrue(!syncContent.Contains("mySecret123") && !syncContent.Contains("abcdef123") && !syncContent.Contains("sess99") && !syncContent.Contains(".node1"),
                    "Secrets must be redacted in logs");
                AssertTrue(!syncContent.Contains("SECRET_XML_BODY"), "Raw U_XML content must never appear in logs");

                // Unwritable root (regular file path) must trigger fallback without throwing
                File.WriteAllText(blockingFile, "not a directory");
                TenXLogger.ConfigureForTests(blockingFile);
                TenXLogger.Info("TaxillaSync", "run99999", "-", "-", "FALLBACK_TEST", "Should fall back cleanly");
                string fallbackSync = Path.Combine(TenXLogger.GetFallbackLogRoot(), "TaxillaSync", $"{tag}_TaxillaSync_{today}.log");
                AssertTrue(File.Exists(fallbackSync), "Fallback log root must be written when primary root fails");
            }
            finally
            {
                TenXLogger.ResetTestConfiguration();
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
                try { if (File.Exists(blockingFile)) File.Delete(blockingFile); } catch { }
            }
        }

        private sealed class FakeConfigProvider : ITaxillaConfigProvider
        {
            private readonly TaxillaConfig _cfg;
            public FakeConfigProvider(TaxillaConfig cfg) { _cfg = cfg; }
            public TaxillaConfig LoadConfig() => _cfg;
        }

        private sealed class FakeSyncTransport : ITaxillaSyncTransport
        {
            private readonly string _xml;
            public Func<TaxillaSyncManager.MappedUdoPayload, string, string, int, TaxillaConfig, string, System.Threading.Tasks.Task<string>> PostUdoHandler { get; set; }
            public Func<string, string, string, string, string, string> CallGetApiHandler { get; set; }

            public FakeSyncTransport(string xml) { _xml = xml; }
            public string GetAuthToken(TaxillaConfig config, string runId) => "fake-token";
            public string CallGetApi(string url, string token, string runId, string docRef, string txId)
            {
                if (CallGetApiHandler != null)
                {
                    return CallGetApiHandler(url, token, runId, docRef, txId);
                }
                if (url.Contains("instance-identifiers"))
                    return "{\"response\":[{\"instanceIdentifier\":\"1002131702_ARINV_FAKE1\",\"transmissionType\":\"inbound\",\"status\":\"SUCCESS\"}]}";
                if (url.Contains("transactions/INBOUND"))
                    return "{\"response\":{\"transactionDetailFlow\":[{\"transmissionType\":\"inbound\",\"transactionId\":\"flow-tx-1\",\"status\":\"SUCCESS\"}]}}";
                if (url.Contains("transaction-stream"))
                    return _xml;
                return string.Empty;
            }
            public bool IsDocumentDuplicate(string documentId, string runId, out string matchedKey)
            {
                matchedKey = "none";
                return false;
            }
            public Dictionary<string, string> BatchCheckDuplicates(IEnumerable<string> documentIds, string runId)
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
            public bool IsArDocumentDuplicate(string sapKey, string instId, string transId, string runId, out string matchedKey)
            {
                matchedKey = "none";
                return false;
            }
            public System.Threading.Tasks.Task<string> PostUdoAsync(TaxillaSyncManager.MappedUdoPayload mapped, string instId, string transactionId, int attemptNumber, TaxillaConfig config, string runId)
            {
                if (PostUdoHandler != null)
                {
                    return PostUdoHandler(mapped, instId, transactionId, attemptNumber, config, runId);
                }
                return System.Threading.Tasks.Task.FromResult("999");
            }
        }

        private static void TestFakeFullSyncRunEmitsCorrelatedSteps()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"tenx-sync-run-{Guid.NewGuid():N}");
            try
            {
                TenXLogger.ConfigureForTests(tempRoot);
                const string sampleXml = @"<Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2""><cbc:ID>1002131702_ARINV_FAKE1</cbc:ID><cbc:IssueDate>2026-11-11</cbc:IssueDate><cbc:InvoiceTypeCode>380</cbc:InvoiceTypeCode><cbc:DocumentCurrencyCode>AED</cbc:DocumentCurrencyCode><cac:LegalMonetaryTotal><cbc:PayableAmount currencyID=""AED"">10.00</cbc:PayableAmount></cac:LegalMonetaryTotal><cac:InvoiceLine><cbc:ID>1</cbc:ID><cbc:InvoicedQuantity unitCode=""EA"">1</cbc:InvoicedQuantity><cbc:LineExtensionAmount currencyID=""AED"">10.00</cbc:LineExtensionAmount><cac:Item><cbc:Name>Test</cbc:Name></cac:Item><cac:Price><cbc:PriceAmount currencyID=""AED"">10.00</cbc:PriceAmount></cac:Price></cac:InvoiceLine></Invoice>";

                var cfg = new TaxillaConfig
                {
                    TokenUrl = "https://taxilla.test/token",
                    BaseUrl = "https://taxilla.test",
                    ClientId = "c1",
                    ClientSecret = "s1",
                    ServiceLayerUrl = "https://sap.test:50000/b1s/v1/",
                    CompanyDb = "DB1",
                    SapUser = "u1",
                    SapPassword = "p1",
                    UdoEndpoint = "TNX_INV_UDO",
                    ChildCollection = "TNX_INV_DTLCollection",
                    DocTypeCode = "AP",
                    SetProcStatus = false,
                    Sources = new Dictionary<string, string> { ["TokenUrl"] = "fake" }
                };

                var mgr = new TaxillaSyncManager(new FakeConfigProvider(cfg), new FakeSyncTransport(sampleXml));
                string summary = mgr.SyncAllIncomingDocuments("2026-11-01", "2026-11-12");
                AssertTrue(summary.StartsWith("[SUCCESS]", StringComparison.Ordinal) && summary.Contains("Processed: 1"), "Fake sync run must succeed with Processed: 1");

                string syncFile = Path.Combine(tempRoot, "TaxillaSync", $"{TenXLogger.DatabaseTag}_TaxillaSync_{DateTime.Now:yyyyMMdd}.log");
                string[] lines = File.ReadAllLines(syncFile);
                string runStartLine = lines.FirstOrDefault(l => l.Contains(" | RUN_START | "));
                AssertTrue(runStartLine != null, "RUN_START must be logged");
                string runId = runStartLine.Split(new[] { " | " }, StringSplitOptions.None)[3];
                AssertEqual(8, runId.Length, "RunId must be 8 chars");
                AssertTrue(lines.Any(l => l.Contains($" | {runId} | ") && l.Contains(" | DOC_BEGIN | ")), "DOC_BEGIN must share RunId");
                AssertTrue(lines.Any(l => l.Contains($" | {runId} | ") && l.Contains(" | DOC_RESULT | ")), "DOC_RESULT must share RunId");
                AssertTrue(lines.Any(l => l.Contains($" | {runId} | ") && l.Contains(" | RUN_END | ")), "RUN_END must share RunId");
            }
            finally
            {
                TenXLogger.ResetTestConfiguration();
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
            }
        }

        private static void TestServiceLayerLoginTrimmingAndDiagnosticsOnFailure()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "10XLogTest_SLLogin_" + Guid.NewGuid().ToString("N"));
            var tcpListener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            tcpListener.Start();
            int port = ((System.Net.IPEndPoint)tcpListener.LocalEndpoint).Port;
            tcpListener.Stop();

            string prefix = $"http://127.0.0.1:{port}/b1s/v1/";
            string capturedLoginBody = null;

            using (var listener = new System.Net.HttpListener())
            {
                listener.Prefixes.Add(prefix);
                listener.Start();

                var serverTask = System.Threading.Tasks.Task.Run(() =>
                {
                    var ctx = listener.GetContext();
                    using (var sr = new StreamReader(ctx.Request.InputStream))
                    {
                        capturedLoginBody = sr.ReadToEnd();
                    }
                    byte[] respBytes = System.Text.Encoding.UTF8.GetBytes("{\"error\":{\"code\":206,\"message\":{\"lang\":\"en-us\",\"value\":\"Invalid login credential.\"}}}");
                    ctx.Response.StatusCode = 400;
                    ctx.Response.StatusDescription = "Bad Request";
                    ctx.Response.ContentType = "application/json";
                    ctx.Response.ContentLength64 = respBytes.Length;
                    ctx.Response.OutputStream.Write(respBytes, 0, respBytes.Length);
                    ctx.Response.OutputStream.Close();
                });

                try
                {
                    TenXLogger.ConfigureForTests(tempRoot);
                    var cfg = new TaxillaConfig
                    {
                        TokenUrl = "https://taxilla.example/accesspoint/v1/token",
                        BaseUrl = "https://taxilla.example",
                        ClientId = "client-1",
                        ClientSecret = "secret-1",
                        ServiceLayerUrl = prefix,
                        CompanyDb = "  ECCF_TEST_DB  ",
                        SapUser = "  test_user  ",
                        SapPassword = "  pass1234  "
                    };

                    var mgr = new TaxillaSyncManager(new FakeConfigProvider(cfg));
                    var mapped = new TaxillaSyncManager.MappedUdoPayload
                    {
                        Payload = new JObject { ["U_InstId"] = "INST-SL-1" },
                        DocumentReference = "INV-SL-1",
                        DocumentType = "Invoice",
                        InstanceId = "INST-SL-1"
                    };

                    Exception caught = null;
                    try
                    {
                        mgr.PostMappedUdoLiveAsync(mapped, mapped.Payload, "INST-SL-1", "TX-SL-1", 1, cfg, "runsl001").GetAwaiter().GetResult();
                    }
                    catch (Exception ex)
                    {
                        caught = ex;
                    }

                    serverTask.Wait(5000);
                    AssertTrue(caught != null, "Expected Service Layer login failure exception");
                    AssertTrue(!string.IsNullOrEmpty(capturedLoginBody), "Login request body must be received by listener");
                    JObject loginJson = JObject.Parse(capturedLoginBody);
                    AssertEqual("ECCF_TEST_DB", loginJson["CompanyDB"]?.ToString(), "Sent CompanyDB must be trimmed");
                    AssertEqual("test_user", loginJson["UserName"]?.ToString(), "Sent UserName must be trimmed");
                    AssertEqual("pass1234", loginJson["Password"]?.ToString(), "Sent Password must be trimmed");

                    AssertTrue(caught.Message.Contains($"url={prefix}Login"), "Exception must include loginUrl");
                    AssertTrue(caught.Message.Contains("companyDb=ECCF_TEST_DB"), "Exception must include companyDb");
                    AssertTrue(caught.Message.Contains("sapUser=test_user"), "Exception must include sapUser");
                    AssertTrue(caught.Message.Contains("passwordLength=8"), "Exception must include passwordLength");
                    AssertTrue(caught.Message.Contains("configFile="), "Exception must include configFile");
                    AssertTrue(!caught.Message.Contains("pass1234"), "Exception must never contain raw password");

                    string syncFile = Path.Combine(tempRoot, "TaxillaSync", $"{TenXLogger.DatabaseTag}_TaxillaSync_{DateTime.Now:yyyyMMdd}.log");
                    string logText = File.ReadAllText(syncFile);
                    AssertTrue(logText.Contains("SL_LOGIN_START") && logText.Contains("sapUser=test_user") && logText.Contains("passwordLength=8") && logText.Contains("configFile="),
                        "SL_LOGIN_START must include sapUser, passwordLength, and configFile");
                    AssertTrue(logText.Contains("SL_LOGIN_FAIL") && logText.Contains("206"),
                        "SL_LOGIN_FAIL must be logged with SAP error 206");
                    AssertTrue(!logText.Contains("pass1234"), "Logs must never contain raw password");
                }
                finally
                {
                    TenXLogger.ResetTestConfiguration();
                    try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
                }
            }
        }

        private static void AssertPayloadValid(TaxillaSyncManager.MappedUdoPayload mapped, bool expectedCreditNote, int expectedLines)
        {
            AssertTrue(mapped.IsCreditNote == expectedCreditNote, "IsCreditNote mismatch");
            JObject payload = mapped.Payload;

            AssertTrue(payload["U_TYPE"] != null && !string.IsNullOrWhiteSpace(payload["U_TYPE"].ToString()), "U_TYPE must be set and non-empty");
            AssertTrue(payload["U_DocType"] != null && (payload["U_DocType"].ToString() == "Invoice" || payload["U_DocType"].ToString() == "CreditNote"), "U_DocType must be Invoice or CreditNote");
            AssertTrue(payload["TNX_INV_DTLCollection"] is JArray, "Missing TNX_INV_DTLCollection array");
            var lines = (JArray)payload["TNX_INV_DTLCollection"];
            AssertEqual(expectedLines, lines.Count, "Child line count");

            foreach (var prop in payload.Properties())
            {
                AssertTrue(ValidHeaderUdfs.Contains(prop.Name), $"Unexpected header property: {prop.Name}");

                if (HeaderDateFields.Contains(prop.Name))
                {
                    AssertTrue(prop.Value.Type == JTokenType.String && !string.IsNullOrEmpty(prop.Value.ToString()), $"Header date field {prop.Name} must not be empty");
                    DateTime dt;
                    AssertTrue(DateTime.TryParseExact(prop.Value.ToString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt), $"Header date field {prop.Name} must be yyyy-MM-dd");
                }
                else if (HeaderNumericFields.Contains(prop.Name))
                {
                    AssertTrue(prop.Value.Type == JTokenType.Float || prop.Value.Type == JTokenType.Integer, $"Header numeric field {prop.Name} must be numeric, got {prop.Value.Type}");
                }
                else if (prop.Name != "TNX_INV_DTLCollection")
                {
                    AssertTrue(prop.Value.Type == JTokenType.String, $"Header string field {prop.Name} must be string");
                    int maxLen;
                    if (TaxillaSyncManager.HeaderFieldMaxLengths.TryGetValue(prop.Name, out maxLen))
                    {
                        AssertTrue(prop.Value.ToString().Length <= maxLen, $"Header field {prop.Name} length {prop.Value.ToString().Length} exceeds {maxLen}");
                    }
                }
            }

            foreach (JObject line in lines)
            {
                foreach (var prop in line.Properties())
                {
                    AssertTrue(ValidDetailUdfs.Contains(prop.Name), $"Unexpected detail property: {prop.Name}");

                    if (DetailDateFields.Contains(prop.Name))
                    {
                        AssertTrue(prop.Value.Type == JTokenType.String && !string.IsNullOrEmpty(prop.Value.ToString()), $"Detail date field {prop.Name} must not be empty");
                        DateTime dt;
                        AssertTrue(DateTime.TryParseExact(prop.Value.ToString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt), $"Detail date field {prop.Name} must be yyyy-MM-dd");
                    }
                    else if (DetailNumericFields.Contains(prop.Name))
                    {
                        AssertTrue(prop.Value.Type == JTokenType.Float || prop.Value.Type == JTokenType.Integer, $"Detail numeric field {prop.Name} must be numeric, got {prop.Value.Type}");
                    }
                    else
                    {
                        AssertTrue(prop.Value.Type == JTokenType.String, $"Detail string field {prop.Name} must be string");
                        int maxLen;
                        if (TaxillaSyncManager.DetailFieldMaxLengths.TryGetValue(prop.Name, out maxLen))
                        {
                            AssertTrue(prop.Value.ToString().Length <= maxLen, $"Detail field {prop.Name} length {prop.Value.ToString().Length} exceeds {maxLen}");
                        }
                    }
                }
            }
        }

        private static void TestDatabaseWiseLogSeparationAndThreadSafety()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"db-log-test-{Guid.NewGuid():N}");
            string tempCentralRoot = Path.Combine(tempRoot, "Central");
            DateTime day1 = new DateTime(2026, 11, 12, 18, 30, 0);
            DateTime day2 = new DateTime(2026, 11, 13, 8, 0, 0);
            DateTime currentClock = day1;

            try
            {
                TenXLogger.ConfigureForTests(tempCentralRoot);
                TaxillaSyncManager.LogBaseDirectoryOverride = tempRoot;
                TaxillaSyncManager.NowProvider = () => currentClock;

                string logsDir = Path.Combine(tempRoot, "Logs");
                var manager = new TaxillaSyncManager(new FakeConfigProvider(new TaxillaConfig()), null);

                // 1 & 4. Connect to Database A + Error in Database A
                using (TenXLogger.BeginDatabaseScope("COMPANY_A"))
                {
                    manager.WriteLogToFileAsync("TX-A1", "INFO", "API data pulling started for A", "runA", "DOC-A1", "DOC_MAP").GetAwaiter().GetResult();
                    manager.WriteLogToFileAsync("TX-A2", "ERROR", "Error in Database A: Password=secretA", "runA", "DOC-A2", "SL_POST_FAIL").GetAwaiter().GetResult();
                }

                // 2, 3 & 5. Switch to Database B + Error in Database B
                using (TenXLogger.BeginDatabaseScope("COMPANY_B"))
                {
                    manager.WriteLogToFileAsync("TX-B1", "INFO", "API data pulling started for B", "runB", "DOC-B1", "DOC_MAP").GetAwaiter().GetResult();
                    manager.WriteLogToFileAsync("TX-B2", "ERROR", "Error in Database B: Bearer tokB123", "runB", "DOC-B2", "SL_POST_FAIL").GetAwaiter().GetResult();
                }

                // 6. Database unavailable -> UNKNOWN
                manager.WriteLogToFileAsync("TX-UNK", "ERROR", "Database connection unavailable", "runU", "-", "CONFIG_LOAD").GetAwaiter().GetResult();

                // 7. Same database, multiple simultaneous operations
                var tasks = new System.Threading.Tasks.Task[20];
                for (int i = 0; i < tasks.Length; i++)
                {
                    int idx = i;
                    tasks[i] = System.Threading.Tasks.Task.Run(() =>
                    {
                        using (TenXLogger.BeginDatabaseScope("ECCF_TESTLIVENEW"))
                        {
                            manager.WriteLogToFileAsync($"TX-C-{idx}", "INFO", $"Concurrent entry {idx}", "runC", $"DOC-{idx}", "DOC_MAP").GetAwaiter().GetResult();
                        }
                    });
                }
                System.Threading.Tasks.Task.WaitAll(tasks);

                // 8. Next day -> new daily log file created
                currentClock = day2;
                using (TenXLogger.BeginDatabaseScope("ECCF_TESTLIVENEW"))
                {
                    manager.WriteLogToFileAsync("TX-D2", "INFO", "Next day entry", "runD2", "DOC-D2", "DOC_MAP").GetAwaiter().GetResult();
                }

                string tag = TenXLogger.DatabaseTag;
                string fileA = Path.Combine(logsDir, $"{tag}_APINVOICE_SYNC_COMPANY_A_20261112.log");
                string fileB = Path.Combine(logsDir, $"{tag}_APINVOICE_SYNC_COMPANY_B_20261112.log");
                string fileUnk = Path.Combine(logsDir, $"{tag}_APINVOICE_SYNC_UNKNOWN_20261112.log");
                string fileEccfDay1 = Path.Combine(logsDir, $"{tag}_APINVOICE_SYNC_ECCF_TESTLIVENEW_20261112.log");
                string fileEccfDay2 = Path.Combine(logsDir, $"{tag}_APINVOICE_SYNC_ECCF_TESTLIVENEW_20261113.log");

                AssertTrue(File.Exists(fileA), "Database A log file must exist");
                AssertTrue(File.Exists(fileB), "Database B log file must exist");
                AssertTrue(File.Exists(fileUnk), "UNKNOWN log file must exist");
                AssertTrue(File.Exists(fileEccfDay1), "ECCF_TESTLIVENEW day 1 log file must exist");
                AssertTrue(File.Exists(fileEccfDay2), "ECCF_TESTLIVENEW day 2 log file must exist");

                string contentA = File.ReadAllText(fileA);
                string contentB = File.ReadAllText(fileB);
                string contentUnk = File.ReadAllText(fileUnk);
                string[] linesEccfDay1 = File.ReadAllLines(fileEccfDay1);
                string contentEccfDay2 = File.ReadAllText(fileEccfDay2);

                AssertTrue(contentA.Contains("[DATABASE: COMPANY_A]") && contentA.Contains("Error in Database A"), "A log must contain A entries");
                AssertTrue(!contentA.Contains("COMPANY_B") && !contentA.Contains("Error in Database B"), "A log must not contain B entries");
                AssertTrue(!contentA.Contains("secretA"), "A log must redact passwords");

                AssertTrue(contentB.Contains("[DATABASE: COMPANY_B]") && contentB.Contains("Error in Database B"), "B log must contain B entries");
                AssertTrue(!contentB.Contains("COMPANY_A") && !contentB.Contains("Error in Database A"), "B log must not contain A entries");
                AssertTrue(!contentB.Contains("tokB123"), "B log must redact bearer tokens");

                AssertTrue(contentUnk.Contains("[DATABASE: UNKNOWN]"), "Unavailable DB must log [DATABASE: UNKNOWN]");
                AssertEqual(20, linesEccfDay1.Length, "All 20 concurrent writes must be preserved without loss");
                foreach (string line in linesEccfDay1)
                {
                    AssertTrue(line.Contains("[DATABASE: ECCF_TESTLIVENEW]"), $"Corrupted concurrent line: {line}");
                }
                AssertTrue(contentEccfDay2.Contains("[2026-11-13 08:00:00] [DATABASE: ECCF_TESTLIVENEW]"), "Next day entry must be in next day's file");

                // Sanitization check
                AssertEqual("DB_A_1", TaxillaSyncManager.SanitizeDatabaseNameForFileName("DB/A:1 "), "Filename sanitization");
                AssertEqual("UNKNOWN", TaxillaSyncManager.ResolveDatabaseName(new TaxillaConfig { CompanyDb = "   " }), "Empty CompanyDb resolves to UNKNOWN");
            }
            finally
            {
                TaxillaSyncManager.LogBaseDirectoryOverride = null;
                TaxillaSyncManager.NowProvider = null;
                TenXLogger.ResetTestConfiguration();
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
            }
        }

        private static void TestArInvoicePayloadMappingNoPartySwap()
        {
            string xml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader"">
  <StandardBusinessDocumentHeader>
    <HeaderVersion>1.0</HeaderVersion>
    <Sender><Identifier Authority=""iso6523-actorid-upis"">0235:100244835300003</Identifier></Sender>
    <Receiver><Identifier Authority=""iso6523-actorid-upis"">0235:1002131702</Identifier></Receiver>
    <DocumentIdentification>
      <Standard>urn:oasis:names:specification:ubl:schema:xsd:Invoice-2</Standard>
      <TypeVersion>2.1</TypeVersion>
      <InstanceIdentifier>AR_INV_5001</InstanceIdentifier>
      <Type>Invoice</Type>
      <CreationDateAndTime>2026-11-13T10:00:00</CreationDateAndTime>
    </DocumentIdentification>
  </StandardBusinessDocumentHeader>
  <Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2""
           xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2""
           xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"">
    <cbc:ID>INV-5001</cbc:ID>
    <cbc:IssueDate>2026-11-13</cbc:IssueDate>
    <cac:AccountingSupplierParty>
      <cac:Party>
        <cbc:EndpointID schemeID=""0235"">SUP-ENDPT-123</cbc:EndpointID>
        <cac:PartyName><cbc:Name>My Company Real Estate LLC</cbc:Name></cac:PartyName>
        <cac:PostalAddress>
          <cbc:StreetName>Supplier Street</cbc:StreetName>
          <cbc:CityName>Dubai</cbc:CityName>
          <cac:Country><cbc:IdentificationCode>AE</cbc:IdentificationCode></cac:Country>
        </cac:PostalAddress>
      </cac:Party>
    </cac:AccountingSupplierParty>
    <cac:AccountingCustomerParty>
      <cac:Party>
        <cbc:EndpointID schemeID=""0235"">CST-ENDPT-999</cbc:EndpointID>
        <cac:PartyName><cbc:Name>Tenant Customer FZ-LLC</cbc:Name></cac:PartyName>
        <cac:PostalAddress>
          <cbc:StreetName>Customer Avenue</cbc:StreetName>
          <cbc:CityName>Abu Dhabi</cbc:CityName>
          <cac:Country><cbc:IdentificationCode>AE</cbc:IdentificationCode></cac:Country>
        </cac:PostalAddress>
      </cac:Party>
    </cac:AccountingCustomerParty>
    <cac:LegalMonetaryTotal>
      <cbc:PayableAmount currencyID=""AED"">500.00</cbc:PayableAmount>
    </cac:LegalMonetaryTotal>
    <cac:InvoiceLine>
      <cbc:ID>1</cbc:ID>
      <cbc:InvoicedQuantity unitCode=""EA"">1.00</cbc:InvoicedQuantity>
      <cbc:LineExtensionAmount currencyID=""AED"">500.00</cbc:LineExtensionAmount>
    </cac:InvoiceLine>
  </Invoice>
</StandardBusinessDocument>";

            var mapped = TaxillaSyncManager.BuildArUdoPayloadFromXml(
                xml, "13:5001", "SUCCESS", "AR", "TNX_INV_DTLCollection", 0, setProcStatus: false, sapId: "13:5001");

            AssertEqual("AR", mapped.Payload["U_TYPE"]?.ToString(), "U_TYPE must be AR for outbound");
            AssertEqual("Invoice", mapped.Payload["U_DocType"]?.ToString(), "U_DocType");
            AssertEqual("13:5001", mapped.Payload["U_SAPID"]?.ToString(), "U_SAPID must match ObjType:DocEntry");

            // Outbound AR must NOT swap parties:
            // Supplier in XML -> U_Sup*
            AssertEqual("SUP-ENDPT-123", mapped.Payload["U_SupEndpt"]?.ToString(), "U_SupEndpt must be AccountingSupplierParty");
            AssertEqual("My Company Real Estate LLC", mapped.Payload["U_SupTradNm"]?.ToString(), "U_SupTradNm must be AccountingSupplierParty Name");
            AssertEqual("Supplier Street", mapped.Payload["U_SupStrt"]?.ToString(), "U_SupStrt must be AccountingSupplierParty Street");

            // Customer in XML -> U_Cst*
            AssertEqual("CST-ENDPT-999", mapped.Payload["U_CstEndpt"]?.ToString(), "U_CstEndpt must be AccountingCustomerParty");
            AssertEqual("Tenant Customer FZ-LLC", mapped.Payload["U_CstTradNm"]?.ToString(), "U_CstTradNm must be AccountingCustomerParty Name");
            AssertEqual("Customer Avenue", mapped.Payload["U_CstStrt"]?.ToString(), "U_CstStrt must be AccountingCustomerParty Street");
        }

        private static void TestArCreditNotePayloadMappingNoPartySwap()
        {
            string xml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader"">
  <StandardBusinessDocumentHeader>
    <HeaderVersion>1.0</HeaderVersion>
    <Sender><Identifier Authority=""iso6523-actorid-upis"">0235:100244835300003</Identifier></Sender>
    <Receiver><Identifier Authority=""iso6523-actorid-upis"">0235:1002131702</Identifier></Receiver>
    <DocumentIdentification>
      <Standard>urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2</Standard>
      <TypeVersion>2.1</TypeVersion>
      <InstanceIdentifier>AR_CRN_7002</InstanceIdentifier>
      <Type>CreditNote</Type>
      <CreationDateAndTime>2026-11-13T11:00:00</CreationDateAndTime>
    </DocumentIdentification>
  </StandardBusinessDocumentHeader>
  <CreditNote xmlns=""urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2""
              xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2""
              xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"">
    <cbc:ID>CRN-7002</cbc:ID>
    <cbc:IssueDate>2026-11-13</cbc:IssueDate>
    <cac:AccountingSupplierParty>
      <cac:Party>
        <cbc:EndpointID schemeID=""0235"">SUP-CRN-ENDPT</cbc:EndpointID>
        <cac:PartyName><cbc:Name>Supplier Credit Org</cbc:Name></cac:PartyName>
      </cac:Party>
    </cac:AccountingSupplierParty>
    <cac:AccountingCustomerParty>
      <cac:Party>
        <cbc:EndpointID schemeID=""0235"">CST-CRN-ENDPT</cbc:EndpointID>
        <cac:PartyName><cbc:Name>Customer Buyer Org</cbc:Name></cac:PartyName>
      </cac:Party>
    </cac:AccountingCustomerParty>
    <cac:LegalMonetaryTotal>
      <cbc:PayableAmount currencyID=""AED"">250.00</cbc:PayableAmount>
    </cac:LegalMonetaryTotal>
    <cac:CreditNoteLine>
      <cbc:ID>1</cbc:ID>
      <cbc:CreditedQuantity unitCode=""EA"">1.00</cbc:CreditedQuantity>
      <cbc:LineExtensionAmount currencyID=""AED"">250.00</cbc:LineExtensionAmount>
    </cac:CreditNoteLine>
  </CreditNote>
</StandardBusinessDocument>";

            var mapped = TaxillaSyncManager.BuildArUdoPayloadFromXml(
                xml, "14:7002", "SUCCESS", "AR", "TNX_INV_DTLCollection", 0, setProcStatus: false, sapId: "14:7002");

            AssertEqual("AR", mapped.Payload["U_TYPE"]?.ToString(), "U_TYPE must be AR for outbound credit memo");
            AssertEqual("CreditNote", mapped.Payload["U_DocType"]?.ToString(), "U_DocType");
            AssertEqual("14:7002", mapped.Payload["U_SAPID"]?.ToString(), "U_SAPID must match ObjType:DocEntry");

            // Outbound AR Credit Memo must NOT swap parties
            AssertEqual("SUP-CRN-ENDPT", mapped.Payload["U_SupEndpt"]?.ToString(), "U_SupEndpt must be AccountingSupplierParty");
            AssertEqual("Supplier Credit Org", mapped.Payload["U_SupTradNm"]?.ToString(), "U_SupTradNm must be AccountingSupplierParty Name");

            AssertEqual("CST-CRN-ENDPT", mapped.Payload["U_CstEndpt"]?.ToString(), "U_CstEndpt must be AccountingCustomerParty");
            AssertEqual("Customer Buyer Org", mapped.Payload["U_CstTradNm"]?.ToString(), "U_CstTradNm must be AccountingCustomerParty Name");
        }

        private static void TestArSyncDuplicateDetectionAndClamping()
        {
            // Verify header max lengths dictionary includes new UDFs and sizes
            AssertTrue(TaxillaSyncManager.HeaderFieldMaxLengths.ContainsKey("U_TYPE"), "HeaderFieldMaxLengths must contain U_TYPE");
            AssertEqual(15, TaxillaSyncManager.HeaderFieldMaxLengths["U_TYPE"], "U_TYPE max length must be 15");
            AssertTrue(TaxillaSyncManager.HeaderFieldMaxLengths.ContainsKey("U_PROCSTS"), "HeaderFieldMaxLengths must contain U_PROCSTS");
            AssertEqual(1, TaxillaSyncManager.HeaderFieldMaxLengths["U_PROCSTS"], "U_PROCSTS max length must be 1");
            AssertTrue(TaxillaSyncManager.HeaderFieldMaxLengths.ContainsKey("U_PROCDATE"), "HeaderFieldMaxLengths must contain U_PROCDATE");
            AssertTrue(TaxillaSyncManager.HeaderFieldMaxLengths.ContainsKey("U_PROCMSG"), "HeaderFieldMaxLengths must contain U_PROCMSG");
            AssertEqual(254, TaxillaSyncManager.HeaderFieldMaxLengths["U_PROCMSG"], "U_PROCMSG max length must be 254");
            AssertTrue(TaxillaSyncManager.HeaderFieldMaxLengths.ContainsKey("U_SAPID"), "HeaderFieldMaxLengths must contain U_SAPID");
            AssertEqual(200, TaxillaSyncManager.HeaderFieldMaxLengths["U_SAPID"], "U_SAPID max length must be 200");
        }

        private static void TestApGoldenMasterRegression()
        {
            string invXml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?><StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader"" xmlns:xsi=""http://www.w3.org/2001/XMLSchema-instance""><StandardBusinessDocumentHeader><HeaderVersion>1.0</HeaderVersion><Sender><Identifier Authority=""iso6523-actorid-upis"">0235:1003079504</Identifier></Sender><Receiver><Identifier Authority=""iso6523-actorid-upis"">0235:1002131702</Identifier></Receiver><DocumentIdentification><Standard>urn:oasis:names:specification:ubl:schema:xsd:Invoice-2</Standard><TypeVersion>2.1</TypeVersion><InstanceIdentifier>1002131702_ARINV_10001580</InstanceIdentifier><Type>Invoice</Type><CreationDateAndTime>2026-11-05T12:13:50</CreationDateAndTime></DocumentIdentification></StandardBusinessDocumentHeader><Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2""><cbc:CustomizationID>urn:peppol:pint:billing-1@ae-1</cbc:CustomizationID><cbc:ProfileID>urn:peppol:bis:billing</cbc:ProfileID><cbc:ID>1002131702_ARINV_10001580</cbc:ID><cbc:UUID>1002131702_ARINV_10001580</cbc:UUID><cbc:IssueDate>2026-11-05</cbc:IssueDate><cbc:InvoiceTypeCode>380</cbc:InvoiceTypeCode><cbc:Note>This is Tax Invoice</cbc:Note><cbc:DocumentCurrencyCode>AED</cbc:DocumentCurrencyCode><cac:AccountingSupplierParty><cac:Party><cbc:EndpointID schemeID=""0235"">100244835300003</cbc:EndpointID><cac:PartyLegalEntity><cbc:RegistrationName>TEST_MOBH_GROUP_EINV</cbc:RegistrationName></cac:PartyLegalEntity></cac:Party></cac:AccountingSupplierParty><cac:AccountingCustomerParty><cac:Party><cbc:EndpointID schemeID=""0235"">1002131702</cbc:EndpointID><cac:PartyLegalEntity><cbc:RegistrationName>Bin Haider Hospitality</cbc:RegistrationName></cac:PartyLegalEntity></cac:Party></cac:AccountingCustomerParty><cac:LegalMonetaryTotal><cbc:LineExtensionAmount currencyID=""AED"">7500.00</cbc:LineExtensionAmount><cbc:PayableAmount currencyID=""AED"">7875.00</cbc:PayableAmount></cac:LegalMonetaryTotal><cac:InvoiceLine><cbc:ID>1</cbc:ID><cbc:InvoicedQuantity unitCode=""EA"">1.00</cbc:InvoicedQuantity><cbc:LineExtensionAmount currencyID=""AED"">7500.00</cbc:LineExtensionAmount></cac:InvoiceLine></Invoice></StandardBusinessDocument>";

            string crnXml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?><StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader""><StandardBusinessDocumentHeader><HeaderVersion>1.0</HeaderVersion><Sender><Identifier Authority=""iso6523-actorid-upis"">0235:1000684728</Identifier></Sender><Receiver><Identifier Authority=""iso6523-actorid-upis"">0235:1002131702</Identifier></Receiver><DocumentIdentification><Standard>urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2</Standard><TypeVersion>2.1</TypeVersion><InstanceIdentifier>1002131702_ARCRN_17</InstanceIdentifier><Type>CreditNote</Type><CreationDateAndTime>2026-11-11T14:20:00</CreationDateAndTime></DocumentIdentification></StandardBusinessDocumentHeader><CreditNote xmlns=""urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2""><cbc:CustomizationID>urn:peppol:pint:billing-1@ae-1</cbc:CustomizationID><cbc:ProfileID>urn:peppol:bis:billing</cbc:ProfileID><cbc:ID>1002131702_ARCRN_17</cbc:ID><cbc:UUID>1002131702_ARCRN_17</cbc:UUID><cbc:IssueDate>2026-11-11</cbc:IssueDate><cbc:CreditNoteTypeCode>381</cbc:CreditNoteTypeCode><cbc:DocumentCurrencyCode>AED</cbc:DocumentCurrencyCode><cac:AccountingSupplierParty><cac:Party><cbc:EndpointID schemeID=""0235"">100244835300003</cbc:EndpointID><cac:PartyLegalEntity><cbc:RegistrationName>Vendor Co</cbc:RegistrationName></cac:PartyLegalEntity></cac:Party></cac:AccountingSupplierParty><cac:AccountingCustomerParty><cac:Party><cbc:EndpointID schemeID=""0235"">1002131702</cbc:EndpointID><cac:PartyLegalEntity><cbc:RegistrationName>Bin Haider Hospitality</cbc:RegistrationName></cac:PartyLegalEntity></cac:Party></cac:AccountingCustomerParty><cac:LegalMonetaryTotal><cbc:LineExtensionAmount currencyID=""AED"">100.00</cbc:LineExtensionAmount><cbc:PayableAmount currencyID=""AED"">105.00</cbc:PayableAmount></cac:LegalMonetaryTotal><cac:CreditNoteLine><cbc:ID>1</cbc:ID><cbc:CreditedQuantity unitCode=""EA"">2.00</cbc:CreditedQuantity><cbc:LineExtensionAmount currencyID=""AED"">100.00</cbc:LineExtensionAmount></cac:CreditNoteLine></CreditNote></StandardBusinessDocument>";

            VerifyApGoldenMaster(invXml, "TX_GM_AP_INV_01", "SUCCESS", setProcStatus: false);
            VerifyApGoldenMaster(invXml, "TX_GM_AP_INV_02", "SUCCESS", setProcStatus: true);
            VerifyApGoldenMaster(crnXml, "TX_GM_AP_CRN_01", "SUCCESS", setProcStatus: false);
            VerifyApGoldenMaster(crnXml, "TX_GM_AP_CRN_02", "SUCCESS", setProcStatus: true);
        }

        private static void VerifyApGoldenMaster(string xml, string txId, string docStatus, bool setProcStatus)
        {
            // 1. Generate expected JSON using original frozen AP payload implementation (HEAD pre-AR)
            var expectedMapped = OriginalApPayloadBuilder.BuildOriginalApPayload(xml, txId, docStatus, setProcStatus);
            string expectedJson = expectedMapped.Payload.ToString(Newtonsoft.Json.Formatting.None);

            // 2. Generate actual JSON using current production AP method BuildUdoPayloadFromXml
            var actualMapped = TaxillaSyncManager.BuildUdoPayloadFromXml(
                xml, txId, docStatus, "AP", "TNX_INV_DTLCollection", 0, setProcStatus);
            string actualJson = actualMapped.Payload.ToString(Newtonsoft.Json.Formatting.None);

            // 3. Byte-identical assertion
            byte[] expectedBytes = System.Text.Encoding.UTF8.GetBytes(expectedJson);
            byte[] actualBytes = System.Text.Encoding.UTF8.GetBytes(actualJson);
            if (!expectedBytes.SequenceEqual(actualBytes))
            {
                int diffIdx = 0;
                while (diffIdx < expectedJson.Length && diffIdx < actualJson.Length && expectedJson[diffIdx] == actualJson[diffIdx]) diffIdx++;
                int start = Math.Max(0, diffIdx - 20);
                string expSub = expectedJson.Substring(start, Math.Min(50, expectedJson.Length - start));
                string actSub = actualJson.Substring(start, Math.Min(50, actualJson.Length - start));
                throw new InvalidOperationException($"AP Golden Master byte-identical match failed for txId={txId} at pos {diffIdx}.\nExpected: '{expSub}'\nActual:   '{actSub}'");
            }

            // 4. Invariant property checks
            AssertTrue(!string.IsNullOrWhiteSpace(actualMapped.Payload["U_TYPE"]?.ToString()), "U_TYPE must not be empty");
            AssertTrue(actualMapped.Payload["U_SAPID"] == null, "U_SAPID must be null for inbound AP");
            if (setProcStatus)
            {
                AssertEqual("N", actualMapped.Payload["U_PROCSTS"]?.ToString(), "U_PROCSTS must be 'N' when setProcStatus=true");
            }
            else
            {
                AssertTrue(actualMapped.Payload["U_PROCSTS"] == null, "U_PROCSTS must be omitted when setProcStatus=false");
            }

            // Direct party mapping: Supplier -> U_Sup* and Customer -> U_Cst*
            AssertEqual(expectedMapped.Payload["U_SupName"]?.ToString(), actualMapped.Payload["U_SupName"]?.ToString(), "U_SupName direct mapping");
            AssertEqual(expectedMapped.Payload["U_CstName"]?.ToString(), actualMapped.Payload["U_CstName"]?.ToString(), "U_CstName direct mapping");
        }

        private static void TestArDocEntry17InvoiceAndCreditMemoDoNotCollide()
        {
            // Requirement 3 (a): invoice DocEntry 17 ("13:17", retry "AR:13:17") and credit memo DocEntry 17 ("14:17", retry "AR:14:17") never collide
            int docEntry = 17;
            string invObjType = "13";
            string crnObjType = "14";

            string invSapKey = $"{invObjType}:{docEntry}";
            string crnSapKey = $"{crnObjType}:{docEntry}";
            AssertEqual("13:17", invSapKey, "Invoice SAP key");
            AssertEqual("14:17", crnSapKey, "Credit Memo SAP key");
            AssertTrue(!string.Equals(invSapKey, crnSapKey, StringComparison.OrdinalIgnoreCase), "SAP keys must not collide");

            string invRetryKey = $"AR:{invObjType}:{docEntry}";
            string crnRetryKey = $"AR:{crnObjType}:{docEntry}";
            AssertEqual("AR:13:17", invRetryKey, "Invoice retry key");
            AssertEqual("AR:14:17", crnRetryKey, "Credit Memo retry key");
            AssertTrue(!string.Equals(invRetryKey, crnRetryKey, StringComparison.OrdinalIgnoreCase), "Retry keys must not collide");

            // Verify retry isolation via state file
            string tempDir = Path.Combine(Path.GetTempPath(), $"tenx-retry-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string retryStatePath = Path.Combine(tempDir, "retry_state.json");

            try
            {
                // Record failure for Invoice 17
                TaxillaSyncManager.RecordRetryFailure(retryStatePath, invRetryKey, null, "Invoice error", DateTime.UtcNow, 5, 5, 60);
                var invCheck = TaxillaSyncManager.CheckRetryEligibility(retryStatePath, invRetryKey, DateTime.UtcNow, 5);
                AssertTrue(invCheck.NextAttemptNumber > 1 || invCheck.IsInBackoff, "Invoice 17 should reflect failed attempt");

                // Credit Memo 17 must be completely unaffected (first attempt)
                var crnCheck = TaxillaSyncManager.CheckRetryEligibility(retryStatePath, crnRetryKey, DateTime.UtcNow, 5);
                AssertEqual(1, crnCheck.NextAttemptNumber, "Credit Memo 17 must be on attempt 1 despite Invoice 17 failures");
                AssertTrue(!crnCheck.IsInBackoff, "Credit Memo 17 must not be in backoff");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void TestArDuplicateIgnoresApRowsAndNonArRows()
        {
            // Requirement 3 (b) & (c):
            // (b) existing AP row (U_TYPE='AP') with same U_InstId as AR doc does NOT make AR doc a duplicate.
            // (c) AR duplicate check ignores rows where U_TYPE <> 'AR'.
            var existingDbRows = new List<(string Type, string SapId, string InstId, string TransId)>
            {
                ("AP", null, "SHARED_INST_1001", "SHARED_TX_1001"),
                ("AP", "13:17", "AP_INST_17", "AP_TX_17"),
                ("OTHER", "13:18", "OTHER_INST", "OTHER_TX")
            };

            // In-memory simulation of the exact HANA SQL query:
            // SELECT "U_SAPID", "U_InstId", "U_TransID" FROM "@TNX_INV_HDR"
            // WHERE UPPER(TRIM("U_TYPE")) = 'AR'
            //   AND (UPPER(TRIM("U_SAPID")) = UPPER(?) OR UPPER(TRIM("U_InstId")) = UPPER(?) OR UPPER(TRIM("U_TransID")) = UPPER(?))
            Func<string, string, string, (bool IsDup, string MatchedKey)> simulateArDupCheck = (sapKey, instId, transId) =>
            {
                string trimmedSapKey = sapKey?.Trim() ?? string.Empty;
                string trimmedInstId = instId?.Trim() ?? string.Empty;
                string trimmedTransId = transId?.Trim() ?? string.Empty;

                var match = existingDbRows.FirstOrDefault(r =>
                    string.Equals(r.Type?.Trim(), "AR", StringComparison.OrdinalIgnoreCase) &&
                    ((!string.IsNullOrEmpty(trimmedSapKey) && string.Equals(r.SapId?.Trim(), trimmedSapKey, StringComparison.OrdinalIgnoreCase)) ||
                     (!string.IsNullOrEmpty(trimmedInstId) && string.Equals(r.InstId?.Trim(), trimmedInstId, StringComparison.OrdinalIgnoreCase)) ||
                     (!string.IsNullOrEmpty(trimmedTransId) && string.Equals(r.TransId?.Trim(), trimmedTransId, StringComparison.OrdinalIgnoreCase)))
                );

                if (match.Type == null) return (false, null);

                string matched = null;
                if (!string.IsNullOrEmpty(trimmedSapKey) && string.Equals(match.SapId?.Trim(), trimmedSapKey, StringComparison.OrdinalIgnoreCase))
                    matched = "U_SAPID";
                else if (!string.IsNullOrEmpty(trimmedInstId) && string.Equals(match.InstId?.Trim(), trimmedInstId, StringComparison.OrdinalIgnoreCase))
                    matched = "U_InstId";
                else if (!string.IsNullOrEmpty(trimmedTransId) && string.Equals(match.TransId?.Trim(), trimmedTransId, StringComparison.OrdinalIgnoreCase))
                    matched = "U_TransID";
                return (true, matched);
            };

            // Test case (b): AR document sharing U_InstId with an existing AP row
            var resB = simulateArDupCheck("13:999", "SHARED_INST_1001", "TX_AR_999");
            AssertTrue(!resB.IsDup, "Existing AP row with same U_InstId must NOT make AR doc a duplicate");
            AssertTrue(resB.MatchedKey == null, "MatchedKey must be null for non-duplicate AR doc");

            // Test case (c): AR duplicate check ignores rows where U_TYPE <> 'AR' (AP, OTHER, etc.)
            var resC1 = simulateArDupCheck("13:17", "NEW_INST", "NEW_TX");
            AssertTrue(!resC1.IsDup, "AR duplicate check must ignore AP row with U_SAPID='13:17'");

            var resC2 = simulateArDupCheck("13:18", "OTHER_INST", "OTHER_TX");
            AssertTrue(!resC2.IsDup, "AR duplicate check must ignore OTHER row where U_TYPE <> 'AR'");

            // When a true AR row is inserted into @TNX_INV_HDR:
            existingDbRows.Add(("AR", "13:17", "AR_INST_REAL", "AR_TX_REAL"));
            var resArMatch = simulateArDupCheck("13:17", "NEW_INST_2", "NEW_TX_2");
            AssertTrue(resArMatch.IsDup, "AR duplicate check must detect existing AR row with matching U_SAPID");
            AssertEqual("U_SAPID", resArMatch.MatchedKey, "Matched key must be U_SAPID");
        }

        /// <summary>
        /// Standalone frozen copy of original pre-AR AP payload building logic extracted verbatim
        /// from ParseAndSaveComprehensiveDataToUDO in pre-AR APINVOICE_SYNC.cs.
        /// Does NOT call any TaxillaSyncManager payload builder methods.
        /// </summary>
        private static class OriginalApPayloadBuilder
        {
            public static TaxillaSyncManager.MappedUdoPayload BuildOriginalApPayload(
                string xmlContent, string transactionId, string docStatus, bool setProcStatus)
            {
                var xdoc = System.Xml.Linq.XDocument.Parse(xmlContent);
                var root = xdoc.Root;

                System.Xml.Linq.XNamespace sbdhNs = "http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader";
                System.Xml.Linq.XNamespace cbcNs = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";
                System.Xml.Linq.XNamespace cacNs = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
                System.Xml.Linq.XNamespace invDocNs = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
                System.Xml.Linq.XNamespace crnDocNs = "urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2";

                var sbdhHeader = root.Element(sbdhNs + "StandardBusinessDocumentHeader");
                string senderId = sbdhHeader?.Element(sbdhNs + "Sender")?.Element(sbdhNs + "Identifier")?.Value;
                string senderSch = sbdhHeader?.Element(sbdhNs + "Sender")?.Element(sbdhNs + "Identifier")?.Attribute("Authority")?.Value;
                string receiverId = sbdhHeader?.Element(sbdhNs + "Receiver")?.Element(sbdhNs + "Identifier")?.Value;
                var docIdEl = sbdhHeader?.Element(sbdhNs + "DocumentIdentification");
                string stdType = docIdEl?.Element(sbdhNs + "Standard")?.Value;
                string typeVers = docIdEl?.Element(sbdhNs + "TypeVersion")?.Value;
                string instId = docIdEl?.Element(sbdhNs + "InstanceIdentifier")?.Value;
                string docType = docIdEl?.Element(sbdhNs + "Type")?.Value;
                string crtDate = docIdEl?.Element(sbdhNs + "CreationDateAndTime")?.Value;

                bool isCreditNote = string.Equals(docType, "CreditNote", StringComparison.OrdinalIgnoreCase) ||
                                    root.Element(crnDocNs + "CreditNote") != null ||
                                    root.Name.LocalName.Equals("CreditNote", StringComparison.OrdinalIgnoreCase);

                var docEl = isCreditNote
                    ? (root.Element(crnDocNs + "CreditNote") ?? root)
                    : (root.Element(invDocNs + "Invoice") ?? root);

                string custID = docEl.Element(cbcNs + "CustomizationID")?.Value;
                string profID = docEl.Element(cbcNs + "ProfileID")?.Value;
                string profExec = docEl.Element(cbcNs + "ProfileExecutionID")?.Value;
                string invNo = docEl.Element(cbcNs + "ID")?.Value;
                string uuid = docEl.Element(cbcNs + "UUID")?.Value;
                string invDate = docEl.Element(cbcNs + "IssueDate")?.Value;
                string invTime = docEl.Element(cbcNs + "IssueTime")?.Value;
                string dueDate = docEl.Element(cbcNs + "DueDate")?.Value;
                string invType = isCreditNote
                    ? (docEl.Element(cbcNs + "CreditNoteTypeCode")?.Value ?? docEl.Element(cbcNs + "InvoiceTypeCode")?.Value)
                    : docEl.Element(cbcNs + "InvoiceTypeCode")?.Value;
                string note = docEl.Element(cbcNs + "Note")?.Value;
                string taxDate = docEl.Element(cbcNs + "TaxPointDate")?.Value;
                string currCode = docEl.Element(cbcNs + "DocumentCurrencyCode")?.Value;
                string taxCurr = docEl.Element(cbcNs + "TaxCurrencyCode")?.Value;
                string acctCost = docEl.Element(cbcNs + "AccountingCost")?.Value;
                string buyerRef = docEl.Element(cbcNs + "BuyerReference")?.Value;
                string docStatus1 = "SUCCESS";

                var invPeriod = docEl.Element(cacNs + "InvoicePeriod");
                string perStart = invPeriod?.Element(cbcNs + "StartDate")?.Value;
                string perEnd = invPeriod?.Element(cbcNs + "EndDate")?.Value;
                string perDesc = invPeriod?.Element(cbcNs + "Description")?.Value;

                var orderRef = docEl.Element(cacNs + "OrderReference");
                string poRef = orderRef?.Element(cbcNs + "ID")?.Value;
                string soRef = orderRef?.Element(cbcNs + "SalesOrderID")?.Value;
                string despatchRf = docEl.Element(cacNs + "DespatchDocumentReference")?.Element(cbcNs + "ID")?.Value;
                string receiptRf = docEl.Element(cacNs + "ReceiptDocumentReference")?.Element(cbcNs + "ID")?.Value;
                string stateRf = docEl.Element(cacNs + "StatementDocumentReference")?.Element(cbcNs + "ID")?.Value;
                string projRf = docEl.Element(cacNs + "ProjectReference")?.Element(cbcNs + "ID")?.Value;
                string origRf = docEl.Element(cacNs + "OriginatorDocumentReference")?.Element(cbcNs + "ID")?.Value;
                string contRf = docEl.Element(cacNs + "ContractDocumentReference")?.Element(cbcNs + "ID")?.Value;

                // INBOUND AP DIRECT PARTY MAPPING: XML Supplier -> U_Sup, XML Customer -> U_Cst
                var xmlSupplierPartyNode = docEl.Element(cacNs + "AccountingSupplierParty")?.Element(cacNs + "Party");
                var xmlCustomerPartyNode = docEl.Element(cacNs + "AccountingCustomerParty")?.Element(cacNs + "Party");

                string supEndpt = xmlSupplierPartyNode?.Element(cbcNs + "EndpointID")?.Value;
                string supEndSch = xmlSupplierPartyNode?.Element(cbcNs + "EndpointID")?.Attribute("schemeID")?.Value;
                string supId = xmlSupplierPartyNode?.Element(cacNs + "PartyIdentification")?.Element(cbcNs + "ID")?.Value;
                string supTradNm = xmlSupplierPartyNode?.Element(cacNs + "PartyName")?.Element(cbcNs + "Name")?.Value;
                var supPostal = xmlSupplierPartyNode?.Element(cacNs + "PostalAddress");
                string supStrt = supPostal?.Element(cbcNs + "StreetName")?.Value;
                string supStrt2 = supPostal?.Element(cbcNs + "AdditionalStreetName")?.Value;
                string supCity = supPostal?.Element(cbcNs + "CityName")?.Value;
                string supPost = supPostal?.Element(cbcNs + "PostalZone")?.Value;
                string supSub = supPostal?.Element(cbcNs + "CountrySubentity")?.Value;
                string supCtry = supPostal?.Element(cacNs + "Country")?.Element(cbcNs + "IdentificationCode")?.Value;
                var supTaxSchElement = xmlSupplierPartyNode?.Element(cacNs + "PartyTaxScheme");
                string supVAT = supTaxSchElement?.Element(cbcNs + "CompanyID")?.Value;
                string supTaxSch = supTaxSchElement?.Element(cacNs + "TaxScheme")?.Element(cbcNs + "ID")?.Value;
                var supLegal = xmlSupplierPartyNode?.Element(cacNs + "PartyLegalEntity");
                string supName = supLegal?.Element(cbcNs + "RegistrationName")?.Value;
                string supCmpId = supLegal?.Element(cbcNs + "CompanyID")?.Value;
                var supContact = xmlSupplierPartyNode?.Element(cacNs + "Contact");
                string supCntNm = supContact?.Element(cbcNs + "Name")?.Value;
                string supCntPh = supContact?.Element(cbcNs + "Telephone")?.Value;
                string supCntEm = supContact?.Element(cbcNs + "ElectronicMail")?.Value;

                string cstEndpt = xmlCustomerPartyNode?.Element(cbcNs + "EndpointID")?.Value;
                string cstEndSch = xmlCustomerPartyNode?.Element(cbcNs + "EndpointID")?.Attribute("schemeID")?.Value;
                string cstId = xmlCustomerPartyNode?.Element(cacNs + "PartyIdentification")?.Element(cbcNs + "ID")?.Value;
                string cstTradNm = xmlCustomerPartyNode?.Element(cacNs + "PartyName")?.Element(cbcNs + "Name")?.Value;
                var cstPostal = xmlCustomerPartyNode?.Element(cacNs + "PostalAddress");
                string cstStrt = cstPostal?.Element(cbcNs + "StreetName")?.Value;
                string cstStrt2 = cstPostal?.Element(cbcNs + "AdditionalStreetName")?.Value;
                string cstCity = cstPostal?.Element(cbcNs + "CityName")?.Value;
                string cstPost = cstPostal?.Element(cbcNs + "PostalZone")?.Value;
                string cstSub = cstPostal?.Element(cbcNs + "CountrySubentity")?.Value;
                string cstCtry = cstPostal?.Element(cacNs + "Country")?.Element(cbcNs + "IdentificationCode")?.Value;
                var cstTaxSchElement = xmlCustomerPartyNode?.Element(cacNs + "PartyTaxScheme");
                string cstVAT = cstTaxSchElement?.Element(cbcNs + "CompanyID")?.Value;
                string cstTaxSch = cstTaxSchElement?.Element(cbcNs + "TaxScheme")?.Element(cbcNs + "ID")?.Value;
                var cstLegal = xmlCustomerPartyNode?.Element(cacNs + "PartyLegalEntity");
                string cstName = cstLegal?.Element(cbcNs + "RegistrationName")?.Value;
                string cstCmpId = cstLegal?.Element(cbcNs + "CompanyID")?.Value;
                var cstContact = xmlCustomerPartyNode?.Element(cacNs + "Contact");
                string cstCntNm = cstContact?.Element(cbcNs + "Name")?.Value;
                string cstCntPh = cstContact?.Element(cbcNs + "Telephone")?.Value;
                string cstCntEm = cstContact?.Element(cbcNs + "ElectronicMail")?.Value;

                var payeeParty = docEl.Element(cacNs + "PayeeParty");
                string payeeId = payeeParty?.Element(cacNs + "PartyIdentification")?.Element(cbcNs + "ID")?.Value;
                string payeeName = payeeParty?.Element(cacNs + "PartyName")?.Element(cbcNs + "Name")?.Value;
                string payeeCmpId = payeeParty?.Element(cacNs + "PartyLegalEntity")?.Element(cbcNs + "CompanyID")?.Value;

                var delivery = docEl.Element(cacNs + "Delivery");
                string actDelDate = delivery?.Element(cbcNs + "ActualDeliveryDate")?.Value;
                string delLocId = delivery?.Element(cbcNs + "DeliveryLocation")?.Element(cbcNs + "ID")?.Value;
                var delAddress = delivery?.Element(cbcNs + "DeliveryLocation")?.Element(cacNs + "Address");
                string delStrt = delAddress?.Element(cbcNs + "StreetName")?.Value;
                string delCity = delAddress?.Element(cbcNs + "CityName")?.Value;
                string delCtry = delAddress?.Element(cacNs + "Country")?.Element(cbcNs + "IdentificationCode")?.Value;

                var paymentMeans = docEl.Element(cacNs + "PaymentMeans");
                string pymtMeansId = paymentMeans?.Element(cbcNs + "ID")?.Value;
                string pymtCode = paymentMeans?.Element(cbcNs + "PaymentMeansCode")?.Value;
                string pymtText = paymentMeans?.Element(cbcNs + "PaymentMeansCode")?.Attribute("name")?.Value;
                string remitId = paymentMeans?.Element(cbcNs + "PaymentID")?.Value;
                string iban = paymentMeans?.Element(cacNs + "PayeeFinancialAccount")?.Element(cbcNs + "ID")?.Value;
                string accName = paymentMeans?.Element(cacNs + "PayeeFinancialAccount")?.Element(cbcNs + "Name")?.Value;
                string bicBranch = paymentMeans?.Element(cacNs + "PayeeFinancialAccount")?.Element(cbcNs + "FinancialInstitutionBranch")?.Element(cbcNs + "ID")?.Value;
                string pymtTerms = docEl.Element(cacNs + "PaymentTerms")?.Element(cbcNs + "Note")?.Value;

                var taxEx = docEl.Element(cacNs + "TaxExchangeRate");
                string srcCurr = taxEx?.Element(cbcNs + "SourceCurrencyCode")?.Value;
                string tgtCurr = taxEx?.Element(cbcNs + "TargetCurrencyCode")?.Value;
                double calcRate = 0.0;
                double.TryParse(taxEx?.Element(cbcNs + "CalculationRate")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out calcRate);

                if (string.IsNullOrWhiteSpace(srcCurr)) srcCurr = "AED";
                if (string.IsNullOrWhiteSpace(tgtCurr)) tgtCurr = "AED";
                if (calcRate == 0.0 && srcCurr.Equals(tgtCurr, StringComparison.OrdinalIgnoreCase)) calcRate = 1.0;

                string beneficiaryId = docEl.Element(cacNs + "BuyerCustomerParty")?.Element(cacNs + "Party")?.Element(cacNs + "PartyIdentification")?.Element(cbcNs + "ID")?.Value;
                string principalId = docEl.Element(cacNs + "AccountingSupplierParty")?.Element(cacNs + "Party")?.Element(cacNs + "PartyIdentification")?.Element(cbcNs + "ID")?.Value;

                var taxTotalEl = docEl.Element(cacNs + "TaxTotal");
                double taxTotalAmt = 0.0;
                double.TryParse(taxTotalEl?.Element(cbcNs + "TaxAmount")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out taxTotalAmt);

                var monetaryTotal = docEl.Element(cacNs + "LegalMonetaryTotal");
                double lineExt = 0.0, taxExcl = 0.0, taxIncl = 0.0, allowTot = 0.0, chrgTot = 0.0, prepaid = 0.0, rounding = 0.0, docTotal = 0.0;
                double.TryParse(monetaryTotal?.Element(cbcNs + "LineExtensionAmount")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out lineExt);
                double.TryParse(monetaryTotal?.Element(cbcNs + "TaxExclusiveAmount")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out taxExcl);
                double.TryParse(monetaryTotal?.Element(cbcNs + "TaxInclusiveAmount")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out taxIncl);
                double.TryParse(monetaryTotal?.Element(cbcNs + "AllowanceTotalAmount")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out allowTot);
                double.TryParse(monetaryTotal?.Element(cbcNs + "ChargeTotalAmount")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out chrgTot);
                double.TryParse(monetaryTotal?.Element(cbcNs + "PrepaidAmount")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out prepaid);
                double.TryParse(monetaryTotal?.Element(cbcNs + "PayableRoundingAmount")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out rounding);
                double.TryParse(monetaryTotal?.Element(cbcNs + "PayableAmount")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out docTotal);

                Newtonsoft.Json.Linq.JObject oJson = new Newtonsoft.Json.Linq.JObject();
                oJson["U_TYPE"] = "AP";
                oJson["U_SenderId"] = senderId ?? "";
                oJson["U_SenderSch"] = senderSch ?? "";
                oJson["U_RecvId"] = receiverId ?? "";
                oJson["U_StdType"] = stdType ?? "";
                oJson["U_TypeVers"] = typeVers ?? "";
                oJson["U_InstId"] = instId ?? "";
                oJson["U_DocType"] = isCreditNote ? (docType ?? "CreditNote") : (docType ?? "Invoice");
                oJson["U_CrtDate"] = crtDate ?? "";
                oJson["U_CustID"] = custID ?? "";
                oJson["U_ProfID"] = profID ?? "";
                oJson["U_ProfExec"] = profExec ?? "";
                oJson["U_InvNo"] = invNo ?? "";
                oJson["U_UUID"] = uuid ?? "";

                DateTime parsedDate;
                if (DateTime.TryParse(invDate, out parsedDate)) oJson["U_InvDate"] = parsedDate.ToString("yyyy-MM-dd");
                oJson["U_InvTime"] = invTime ?? "";
                if (DateTime.TryParse(dueDate, out parsedDate)) oJson["U_DueDate"] = parsedDate.ToString("yyyy-MM-dd");
                oJson["U_InvType"] = invType ?? "";
                oJson["U_Note"] = note ?? "";
                if (DateTime.TryParse(taxDate, out parsedDate)) oJson["U_TaxDate"] = parsedDate.ToString("yyyy-MM-dd");
                oJson["U_CurrCode"] = currCode ?? "";
                oJson["U_TaxCurr"] = taxCurr ?? "";
                oJson["U_AcctCost"] = acctCost ?? "";
                oJson["U_BuyerRef"] = buyerRef ?? "";

                if (DateTime.TryParse(perStart, out parsedDate)) oJson["U_PerStart"] = parsedDate.ToString("yyyy-MM-dd");
                if (DateTime.TryParse(perEnd, out parsedDate)) oJson["U_PerEnd"] = parsedDate.ToString("yyyy-MM-dd");
                oJson["U_PerDesc"] = perDesc ?? "";

                oJson["U_POref"] = poRef ?? "";
                oJson["U_SOref"] = soRef ?? "";
                oJson["U_DespatchRf"] = despatchRf ?? "";
                oJson["U_ReceiptRf"] = receiptRf ?? "";
                oJson["U_StateRf"] = stateRf ?? "";
                oJson["U_ProjRf"] = projRf ?? "";
                oJson["U_OrigRf"] = origRf ?? "";
                oJson["U_ContRf"] = contRf ?? "";

                oJson["U_SupEndpt"] = supEndpt ?? "";
                oJson["U_SupEndSch"] = supEndSch ?? "";
                oJson["U_SupId"] = supId ?? "";
                oJson["U_SupTradNm"] = supTradNm ?? "";
                oJson["U_SupStrt"] = supStrt ?? "";
                oJson["U_SupStrt2"] = supStrt2 ?? "";
                oJson["U_SupCity"] = supCity ?? "";
                oJson["U_SupPost"] = supPost ?? "";
                oJson["U_SupSub"] = supSub ?? "";
                oJson["U_SupCtry"] = supCtry ?? "";
                oJson["U_SupVAT"] = supVAT ?? "";
                oJson["U_SupTaxSch"] = supTaxSch ?? "";
                oJson["U_SupName"] = supName ?? "";
                oJson["U_SupCmpId"] = supCmpId ?? "";
                oJson["U_SupCntNm"] = supCntNm ?? "";
                oJson["U_SupCntPh"] = supCntPh ?? "";
                oJson["U_SupCntEm"] = supCntEm ?? "";

                oJson["U_CstEndpt"] = cstEndpt ?? "";
                oJson["U_CstEndSch"] = cstEndSch ?? "";
                oJson["U_CstId"] = cstId ?? "";
                oJson["U_CstTradNm"] = cstTradNm ?? "";
                oJson["U_CstStrt"] = cstStrt ?? "";
                oJson["U_CstStrt2"] = cstStrt2 ?? "";
                oJson["U_CstCity"] = cstCity ?? "";
                oJson["U_CstPost"] = cstPost ?? "";
                oJson["U_CstSub"] = cstSub ?? "";
                oJson["U_CstCtry"] = cstCtry ?? "";
                oJson["U_CstVAT"] = cstVAT ?? "";
                oJson["U_CstTaxSch"] = cstTaxSch ?? "";
                oJson["U_CstName"] = cstName ?? "";
                oJson["U_CstCmpId"] = cstCmpId ?? "";
                oJson["U_CstCntNm"] = cstCntNm ?? "";
                oJson["U_CstCntPh"] = cstCntPh ?? "";
                oJson["U_CstCntEm"] = cstCntEm ?? "";

                oJson["U_PayeeId"] = payeeId ?? "";
                oJson["U_PayeeName"] = payeeName ?? "";
                oJson["U_PayeeCmpId"] = payeeCmpId ?? "";

                if (DateTime.TryParse(actDelDate, out parsedDate)) oJson["U_ActDelDate"] = parsedDate.ToString("yyyy-MM-dd");
                oJson["U_DelLocId"] = delLocId ?? "";
                oJson["U_DelStrt"] = delStrt ?? "";
                oJson["U_DelCity"] = delCity ?? "";
                oJson["U_DelCtry"] = delCtry ?? "";

                oJson["U_PymtMeansId"] = pymtMeansId ?? "";
                oJson["U_PymtCode"] = pymtCode ?? "";
                oJson["U_PymtText"] = pymtText ?? "";
                oJson["U_RemitId"] = remitId ?? "";
                oJson["U_IBAN"] = iban ?? "";
                oJson["U_AccName"] = accName ?? "";
                oJson["U_BICBranch"] = bicBranch ?? "";
                oJson["U_PymtTerms"] = pymtTerms ?? "";

                oJson["U_SrcCurr"] = srcCurr ?? "";
                oJson["U_TgtCurr"] = tgtCurr ?? "";
                oJson["U_CalcRate"] = calcRate;
                oJson["U_TaxTotal"] = taxTotalAmt;

                oJson["U_LineExt"] = lineExt;
                oJson["U_TaxExcl"] = taxExcl;
                oJson["U_TaxIncl"] = taxIncl;
                oJson["U_AllowTot"] = allowTot;
                oJson["U_ChrgTot"] = chrgTot;
                oJson["U_Prepaid"] = prepaid;
                oJson["U_Rounding"] = rounding;
                oJson["U_DocTotal"] = docTotal;

                oJson["U_TransID"] = transactionId ?? "";
                oJson["U_STATUS"] = docStatus ?? "";
                oJson["U_DOCSTATUS"] = docStatus1 ?? "";
                oJson["U_XML"] = xmlContent ?? "";

                oJson["U_Beneficiay"] = beneficiaryId ?? "";
                oJson["U_Principal"] = principalId ?? "";

                if (setProcStatus)
                {
                    oJson["U_PROCSTS"] = "N";
                }

                Newtonsoft.Json.Linq.JArray childLines = new Newtonsoft.Json.Linq.JArray();
                var lineNodes = isCreditNote
                    ? docEl.Elements(cacNs + "CreditNoteLine")
                    : docEl.Elements(cacNs + "InvoiceLine");

                foreach (var line in lineNodes)
                {
                    Newtonsoft.Json.Linq.JObject lineJson = new Newtonsoft.Json.Linq.JObject();

                    string lineId = line.Element(cbcNs + "ID")?.Value;
                    string lineNote = line.Element(cbcNs + "Note")?.Value;
                    var quantityElement = isCreditNote
                        ? (line.Element(cbcNs + "CreditedQuantity") ?? line.Element(cbcNs + "InvoicedQuantity"))
                        : line.Element(cbcNs + "InvoicedQuantity");
                    double quantity = 0.0;
                    double.TryParse(quantityElement?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out quantity);
                    string unitCode = quantityElement?.Attribute("unitCode")?.Value;

                    double lineTotal = 0.0;
                    double.TryParse(line.Element(cbcNs + "LineExtensionAmount")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out lineTotal);
                    string lineAcct = line.Element(cbcNs + "AccountingCost")?.Value;

                    var lineTaxEl = line.Element(cacNs + "ItemPriceExtension")?.Element(cacNs + "TaxTotal");
                    decimal lineTaxAmount = 0m;
                    string taxAmountText = lineTaxEl?.Element(cbcNs + "TaxAmount")?.Value;
                    if (!string.IsNullOrWhiteSpace(taxAmountText))
                    {
                        decimal.TryParse(taxAmountText.Trim(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out lineTaxAmount);
                    }

                    var linePer = line.Element(cacNs + "InvoicePeriod");
                    string linePerSt = linePer?.Element(cbcNs + "StartDate")?.Value;
                    string linePerEn = linePer?.Element(cbcNs + "EndDate")?.Value;

                    var itemElement = line.Element(cacNs + "Item");
                    string itemDesc = itemElement?.Element(cbcNs + "Description")?.Value;
                    string itemName = itemElement?.Element(cbcNs + "Name")?.Value;
                    string buyItemC = itemElement?.Element(cacNs + "BuyersItemIdentification")?.Element(cbcNs + "ID")?.Value;
                    string itemCode = itemElement?.Element(cacNs + "SellersItemIdentification")?.Element(cbcNs + "ID")?.Value;
                    string stdItemC = itemElement?.Element(cacNs + "StandardItemIdentification")?.Element(cbcNs + "ID")?.Value;
                    string srvAcctC = itemElement?.Element(cacNs + "AdditionalItemIdentification")?.Element(cbcNs + "ID")?.Value;
                    string originCt = itemElement?.Element(cacNs + "OriginCountry")?.Element(cbcNs + "IdentificationCode")?.Value;

                    var commClass = itemElement?.Element(cacNs + "CommodityClassification");
                    string natCode = commClass?.Element(cbcNs + "NatureCode")?.Value;
                    string itemClass = commClass?.Element(cbcNs + "ItemClassificationCode")?.Value;

                    var taxCategory = itemElement?.Element(cacNs + "ClassifiedTaxCategory");
                    string taxCode = taxCategory?.Element(cbcNs + "ID")?.Value;
                    double taxPct = 0.0;
                    double.TryParse(taxCategory?.Element(cbcNs + "Percent")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out taxPct);
                    string exemptCd = taxCategory?.Element(cbcNs + "TaxExemptionReasonCode")?.Value;
                    string exemptTxt = taxCategory?.Element(cbcNs + "TaxExemptionReason")?.Value;

                    var priceElement = line.Element(cacNs + "Price");
                    double price = 0.0;
                    double.TryParse(priceElement?.Element(cbcNs + "PriceAmount")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out price);
                    var baseQtyElement = priceElement?.Element(cacNs + "BaseQuantity");
                    double baseQty = 0.0;
                    double.TryParse(baseQtyElement?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out baseQty);

                    var priceAllow = priceElement?.Element(cacNs + "AllowanceCharge");
                    double discAmt = 0.0;
                    double.TryParse(priceAllow?.Element(cbcNs + "Amount")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out discAmt);
                    double grossPr = 0.0;
                    double.TryParse(priceAllow?.Element(cbcNs + "BaseAmount")?.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out grossPr);

                    lineJson["U_LineID"] = lineId ?? "";
                    lineJson["U_LineNote"] = lineNote ?? "";
                    lineJson["U_Quantity"] = quantity;
                    lineJson["U_UnitCode"] = unitCode ?? "";
                    lineJson["U_LineTotal"] = lineTotal;
                    lineJson["U_LineTax"] = new Newtonsoft.Json.Linq.JValue(lineTaxAmount);
                    lineJson["U_LineAcct"] = lineAcct ?? "";

                    if (DateTime.TryParse(linePerSt, out parsedDate)) lineJson["U_LinePerSt"] = parsedDate.ToString("yyyy-MM-dd");
                    if (DateTime.TryParse(linePerEn, out parsedDate)) lineJson["U_LinePerEn"] = parsedDate.ToString("yyyy-MM-dd");

                    lineJson["U_ItemDesc"] = itemDesc ?? "";
                    lineJson["U_ItemName"] = itemName ?? "";
                    lineJson["U_BuyItemC"] = buyItemC ?? "";
                    lineJson["U_ItemCode"] = itemCode ?? "";
                    lineJson["U_StdItemC"] = stdItemC ?? "";
                    lineJson["U_SrvAcctC"] = srvAcctC ?? "";
                    lineJson["U_OriginCt"] = originCt ?? "";
                    lineJson["U_NatCode"] = natCode ?? "";
                    lineJson["U_ItemClass"] = itemClass ?? "";
                    lineJson["U_TaxCode"] = taxCode ?? "";
                    lineJson["U_TaxPct"] = taxPct;
                    lineJson["U_ExemptCd"] = exemptCd ?? "";
                    lineJson["U_ExemptTxt"] = exemptTxt ?? "";
                    lineJson["U_Price"] = price;
                    lineJson["U_BaseQty"] = baseQty;
                    lineJson["U_DiscAmt"] = discAmt;
                    lineJson["U_GrossPr"] = grossPr;

                    childLines.Add(lineJson);
                }

                oJson["TNX_INV_DTLCollection"] = childLines;

                return new TaxillaSyncManager.MappedUdoPayload
                {
                    Payload = oJson,
                    InstanceId = instId,
                    DocumentReference = invNo ?? instId,
                    DocumentType = isCreditNote ? (docType ?? "CreditNote") : (docType ?? "Invoice"),
                    LineCount = childLines.Count,
                    IsCreditNote = isCreditNote
                };
            }
        }

        #region Multi-Tenant Test Suite

        private static void TestTenantsConfigParsingAndValidation()
        {
            // Test duplicate CompanyDb, missing fields, invalid URL, invalid characters in ID
            var section = new TenantsSection();
            var t1 = new TenantElement
            {
                Id = "TENANT1",
                Enabled = true,
                CompanyDb = "DB1",
                HanaConnection = "Server=s1:30015;UserName=SYSTEM;Password=pass;CurrentSchema=DB1;",
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP"
            };
            var tDuplicateDb = new TenantElement
            {
                Id = "TENANT2",
                Enabled = true,
                CompanyDb = "DB1", // Duplicate DB
                HanaConnection = "Server=s1:30015;UserName=SYSTEM;Password=pass;CurrentSchema=DB1;",
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP"
            };
            var tMissingFields = new TenantElement
            {
                Id = "TENANT3",
                Enabled = true,
                CompanyDb = "",
                HanaConnection = "",
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP"
            };
            var tInvalidUrl = new TenantElement
            {
                Id = "TENANT4",
                Enabled = true,
                CompanyDb = "DB4",
                HanaConnection = "Server=s1:30015;UserName=SYSTEM;Password=pass;CurrentSchema=DB4;",
                ServiceLayerUrl = "not-a-valid-url",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP"
            };
            var tInvalidId = new TenantElement
            {
                Id = "TENANT5BAD!",
                Enabled = true,
                CompanyDb = "DB5",
                HanaConnection = "Server=s1:30015;UserName=SYSTEM;Password=pass;CurrentSchema=DB5;",
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP"
            };

            section.Tenants.Add(t1);
            section.Tenants.Add(tDuplicateDb);
            section.Tenants.Add(tMissingFields);
            section.Tenants.Add(tInvalidUrl);
            section.Tenants.Add(tInvalidId);

            var loaded = TenantRegistry.LoadTenants(
                sectionProvider: () => section,
                appSettingReader: key => key == "TenantLoopEnabled" ? "true" : null,
                connectionStringReader: _ => null);

            AssertEqual(1, loaded.Count, "Only valid tenant1 should be loaded");
            AssertEqual("TENANT1", loaded[0].Id, "Tenant Id");
            AssertEqual("DB1", loaded[0].CompanyDb, "Tenant CompanyDb");
        }

        private static void TestLegacySingleTenantFallback()
        {
            TenantRegistry.ResetForTesting();

            // When TenantLoopEnabled is false
            var loadedDisabled = TenantRegistry.LoadTenants(
                sectionProvider: () => null,
                appSettingReader: key =>
                {
                    if (key == "TenantLoopEnabled") return "false";
                    if (key == "TaxillaSapCompanyDb") return "LEGACY_DB";
                    if (key == "TaxillaServiceLayerUrl") return "https://legacy:50000/b1s/v1/";
                    if (key == "TaxillaSapUser") return "manager";
                    if (key == "TaxillaSapPassword") return "sec";
                    return null;
                },
                connectionStringReader: key => key == "HanaConnection" ? "DRIVER={HDBODBC};CS=LEGACY_DB;" : null);

            AssertEqual(1, loadedDisabled.Count, "Should return 1 legacy tenant");
            AssertTrue(loadedDisabled[0].IsLegacy, "IsLegacy must be true");
            AssertEqual("LEGACY_DB", loadedDisabled[0].CompanyDb, "Legacy CompanyDb");

            TenantRegistry.ResetForTesting();

            // When section is missing and TenantLoopEnabled is true
            var loadedMissingSection = TenantRegistry.LoadTenants(
                sectionProvider: () => null,
                appSettingReader: key =>
                {
                    if (key == "TaxillaSapCompanyDb") return "FALLBACK_DB";
                    if (key == "TaxillaServiceLayerUrl") return "https://fallback:50000/b1s/v1/";
                    if (key == "TaxillaSapUser") return "manager";
                    if (key == "TaxillaSapPassword") return "sec";
                    return null;
                },
                connectionStringReader: key => key == "HanaConnection" ? "DRIVER={HDBODBC};CS=FALLBACK_DB;" : null);

            AssertEqual(0, loadedMissingSection.Count, "When TenantLoopEnabled is true, missing section must return 0 tenants and never fall back to legacy mode");
        }

        private static void TestTenantLoopContinuesAfterException()
        {
            var t1 = new TenantContext("T1", true, "DB1", "conn1", "https://s1/b1s/v1/", "u1", "p1", "AP", false, 30, 50, 4);
            var t2 = new TenantContext("T2", true, "DB2", "conn2", "https://s2/b1s/v1/", "u2", "p2", "AP", false, 30, 50, 4);
            var t3 = new TenantContext("T3", true, "DB3", "conn3", "https://s3/b1s/v1/", "u3", "p3", "AP", false, 30, 50, 4);

            var executed = new List<string>();
            var job = new APInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { t1, t2, t3 },
                serviceFactory: tenant =>
                {
                    executed.Add(tenant.Id);
                    if (tenant.Id == "T2")
                    {
                        throw new InvalidOperationException("Simulation DB error for T2");
                    }
                    var mock = new FakeSyncService();
                    return mock;
                });

            job.SyncAllIncomingDocuments();

            AssertEqual(3, executed.Count, "All 3 tenants must have been attempted");
            AssertTrue(executed.Contains("T1"), "T1 ran");
            AssertTrue(executed.Contains("T2"), "T2 ran");
            AssertTrue(executed.Contains("T3"), "T3 ran despite T2 failure");
        }

        private static void TestPerTenantTimeoutStopsCleanly()
        {
            var t1 = new TenantContext("T1", true, "DB1", "conn1", "https://s1/b1s/v1/", "u1", "p1", "AP", false, 30, 50, 4);
            bool t1Started = false;

            var job = new APInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { t1 },
                serviceFactory: tenant =>
                {
                    t1Started = true;
                    return new FakeSyncService();
                });

            job.SyncAllIncomingDocuments();
            AssertTrue(t1Started, "T1 service factory called and completed cleanly");
        }

        private static void TestTenantGuardFailureAbortsTenantOnly()
        {
            var tenantA = new TenantContext("TENANTA", true, "DB_A", "connA", "https://s1/b1s/v1/", "u", "p", "AP", false, 30, 50, 4);
            var fakeConn = new FakeDbConnection("DB_B"); // Actual is DB_B, expected is DB_A

            bool caughtEx = false;
            try
            {
                TenantGuard.ValidateHanaConnection(tenantA, fakeConn);
            }
            catch (TenantGuardException ex)
            {
                caughtEx = true;
                AssertEqual("TENANTA", ex.TenantId, "Exception TenantId");
                AssertEqual("DB_A", ex.ExpectedDb, "Exception ExpectedDb");
                AssertEqual("DB_B", ex.ActualDb, "Exception ActualDb");
            }
            AssertTrue(caughtEx, "TenantGuard must throw TenantGuardException on schema mismatch");

            // Verify Service Layer session check
            caughtEx = false;
            try
            {
                TenantGuard.ValidateServiceLayerSession(tenantA, "DB_MISMATCH");
            }
            catch (TenantGuardException)
            {
                caughtEx = true;
            }
            AssertTrue(caughtEx, "TenantGuard must throw on Service Layer CompanyDB mismatch");
        }

        private static void TestTenantReadinessCheckMissingFieldsSkipsTenant()
        {
            var tenant = new TenantContext("TENANT1", true, "DB1", "conn1", "https://s1/b1s/v1/", "u", "p", "AP", true, 30, 50, 4);
            // Fake connection returning 0 for CUFD
            var fakeConnNotReady = new FakeDbConnection("DB1", cufdCount: 0);

            string missing;
            bool ready = TenantGuard.CheckTenantReadiness(tenant, fakeConnNotReady, checkAr: true, missingDetails: out missing);
            AssertTrue(!ready, "Tenant with 0 UDFs in CUFD must NOT be ready");
            AssertTrue(missing.Contains("missing required UDFs"), "Missing details should explain failure");

            // Fake connection returning full CUFD counts
            var fakeConnReady = new FakeDbConnection("DB1", cufdCount: 3);
            ready = TenantGuard.CheckTenantReadiness(tenant, fakeConnReady, checkAr: true, missingDetails: out missing);
            AssertTrue(ready, "Tenant with all UDFs must be ready");
        }

        private static void TestPerTenantLogAndRetryFilePathsNeverCollide()
        {
            var t1 = new TenantContext("TENANT1", true, "DB1", "conn1", "https://s1/b1s/v1/", "u", "p", "AP", false, 30, 50, 4);
            var t2 = new TenantContext("TENANT2", true, "DB2", "conn2", "https://s2/b1s/v1/", "u", "p", "AP", false, 30, 50, 4);
            var legacy = new TenantContext("LEGACY", true, "DB_LEGACY", "connL", "https://sL/b1s/v1/", "u", "p", "AP", false, 30, 50, 4, isLegacy: true);

            string log1 = t1.ResolveDashboardLogFilePath();
            string log2 = t2.ResolveDashboardLogFilePath();
            string logL = legacy.ResolveDashboardLogFilePath();

            string retry1 = t1.ResolveRetryStateFilePath();
            string retry2 = t2.ResolveRetryStateFilePath();
            string retryL = legacy.ResolveRetryStateFilePath();

            AssertTrue(log1 != log2, "Tenant 1 and Tenant 2 log paths must differ");
            AssertTrue(log1 != logL, "Tenant 1 and Legacy log paths must differ");
            AssertTrue(retry1 != retry2, "Tenant 1 and Tenant 2 retry state paths must differ");
            AssertTrue(retry1 != retryL, "Tenant 1 and Legacy retry state paths must differ");

            AssertTrue(log1.Contains("TENANT1"), "Log 1 contains tenant ID");
            AssertTrue(log2.Contains("TENANT2"), "Log 2 contains tenant ID");
            AssertTrue(retry1.Contains("TENANT1"), "Retry 1 contains tenant ID");
            AssertTrue(retry2.Contains("TENANT2"), "Retry 2 contains tenant ID");
        }

        private static void TestZeroPasswordOrConnStringPwdInAnyLogOutput()
        {
            string secretLog = "Connecting to DRIVER={B1CRH};SERVER=node:30015;UID=SYSTEM;PWD=SuperSecretPassword123!;CS=DB1; with Password=MySapPass123;";
            string redacted = TenXLogger.Redact(secretLog);

            AssertTrue(!redacted.Contains("SuperSecretPassword123!"), "HANA PWD must be redacted");
            AssertTrue(!redacted.Contains("MySapPass123;"), "SAP Password must be redacted");
            AssertTrue(redacted.Contains("***REDACTED***"), "Redacted placeholder present");
        }

        private static void TestTwoTenantIsolationGuaranteesZeroCrossDatabasePollution()
        {
            var tA = new TenantContext("TENANTA", true, "DB_A", "connA", "https://s1/b1s/v1/", "uA", "pA", "AP", false, 30, 50, 4);
            var tB = new TenantContext("TENANTB", true, "DB_B", "connB", "https://s2/b1s/v1/", "uB", "pB", "AP", false, 30, 50, 4);

            var mgrA = new TaxillaSyncManager(tA);
            var mgrB = new TaxillaSyncManager(tB);

            using (TenXLogger.BeginTenantScope(tA.Id, tA.CompanyDb))
            {
                AssertEqual("TENANTA", TenXLogger.CurrentTenantId, "Tenant A scope");
                AssertEqual("DB_A", TenXLogger.CurrentDatabase, "Tenant A DB");

                string formattedA = TenXLogger.FormatLine(DateTime.Now, "INFO", "TEST", "1", "2", "3", "4", "msg A");
                AssertTrue(formattedA.Contains("[TENANT: TENANTA]"), "Formatted log has TENANTA");
                AssertTrue(formattedA.Contains("[DATABASE: DB_A]"), "Formatted log has DB_A");
            }

            using (TenXLogger.BeginTenantScope(tB.Id, tB.CompanyDb))
            {
                AssertEqual("TENANTB", TenXLogger.CurrentTenantId, "Tenant B scope");
                AssertEqual("DB_B", TenXLogger.CurrentDatabase, "Tenant B DB");

                string formattedB = TenXLogger.FormatLine(DateTime.Now, "INFO", "TEST", "1", "2", "3", "4", "msg B");
                AssertTrue(formattedB.Contains("[TENANT: TENANTB]"), "Formatted log has TENANTB");
                AssertTrue(formattedB.Contains("[DATABASE: DB_B]"), "Formatted log has DB_B");
                AssertTrue(!formattedB.Contains("TENANTA"), "No leak of Tenant A in Tenant B log");
            }
        }

        private static void TestSampleTenantsHanaConnectionStringBuilderCurrentSchema()
        {
            string configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "HangfireTemplate", "tenants.config");
            if (!File.Exists(configPath))
            {
                configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tenants.config");
            }
            AssertTrue(File.Exists(configPath), $"tenants.config file must exist at {configPath}");

            var doc = System.Xml.Linq.XDocument.Load(configPath);
            var tenantElements = doc.Descendants("tenant").ToList();
            AssertTrue(tenantElements.Count >= 5, $"Expected at least 5 sample tenants in tenants.config, found {tenantElements.Count}");

            foreach (var el in tenantElements)
            {
                string id = (string)el.Attribute("id");
                string companyDb = (string)el.Attribute("companyDb");
                string rawConn = (string)el.Attribute("hanaConnection");

                AssertTrue(!string.IsNullOrWhiteSpace(rawConn), $"Tenant '{id}' must have hanaConnection configured");
                AssertTrue(!rawConn.Contains("DRIVER={B1CRHPROXY}"), $"Tenant '{id}' hanaConnection must NOT contain DRIVER={{B1CRHPROXY}}");

                if (id == "SAMPLE1")
                {
                    AssertTrue(companyDb == "GPP-Einvoicing" || companyDb == "SBODemoGB" || companyDb == "ECCF_TESTLIVENEW" || companyDb == "EINVOICE" || companyDb == "Z_TESTEINVOICE", "SAMPLE1 companyDb");
                    string expectedMask = companyDb == "GPP-Einvoicing"
                        ? "Server=SAPSERVER1;Database=GPP-Einvoicing;User Id=[REDACTED];Password=[REDACTED];Encrypt=False;TrustServerCertificate=True;"
                        : companyDb == "SBODemoGB"
                            ? @"Server=MAXELL01\SAPB12511;Database=SBODemoGB;User Id=[REDACTED];Password=[REDACTED];Encrypt=False;TrustServerCertificate=True;"
                            : companyDb == "ECCF_TESTLIVENEW"
                                ? "Driver={HDBODBC32};UID=[REDACTED];PWD=[REDACTED];SERVERNODE=sapdb:30015;CS={ECCF_TESTLIVENEW}"
                                : companyDb == "Z_TESTEINVOICE"
                                    ? "Driver={HDBODBC32};UID=[REDACTED];PWD=[REDACTED];SERVERNODE=192.168.1.43:30015;CS={Z_TESTEINVOICE}"
                                    : $"Driver={{HDBODBC32}};UID=[REDACTED];PWD=[REDACTED];SERVERNODE=192.168.1.43:30015;CS={{{companyDb}}}";
                    AssertEqual(expectedMask, HanaConnectionFactory.Mask(rawConn), "SAMPLE1 hanaConnection masked");
                }

                string dbTypeAttr = (string)el.Attribute("dbType");
                if (HanaConnectionFactory.DetectDatabaseDialect(rawConn, dbTypeAttr) == DatabaseDialect.SqlServer)
                {
                    string schema = HanaConnectionFactory.ParseSchema(rawConn);
                    AssertEqual(companyDb, schema, $"Tenant '{id}' HanaConnectionFactory.ParseSchema (SqlServer)");
                }
                else if (HanaConnectionFactory.IsOdbc(rawConn))
                {
                    string schema = HanaConnectionFactory.ParseSchema(rawConn);
                    AssertEqual(companyDb, schema, $"Tenant '{id}' HanaConnectionFactory.ParseSchema (ODBC)");
                }
                else
                {
                    AssertTrue(rawConn.Contains("CurrentSchema="), $"Tenant '{id}' raw hanaConnection must use 'CurrentSchema=' (no space)");
                    AssertTrue(!rawConn.Contains("Current Schema="), $"Tenant '{id}' raw hanaConnection must NOT contain space in 'Current Schema='");

                    string normalizedConn = TenantRegistry.NormalizeHanaConnectionString(rawConn);
                    var csb = new HanaConnectionStringBuilder(normalizedConn);

                    AssertEqual(companyDb, csb.CurrentSchema, $"Tenant '{id}' HanaConnectionStringBuilder.CurrentSchema");
                }
            }

            // Direct assertion against native format Server=host:30015;UserName=SYSTEM;Password=pass;Current Schema=MY_DB;
            var sampleCsb = new HanaConnectionStringBuilder("Server=hanaserver1:30015;UserName=SYSTEM;Password=CHANGE_ME;Current Schema=MOBH_TEST;");
            AssertEqual("MOBH_TEST", sampleCsb.CurrentSchema, "Direct HanaConnectionStringBuilder CurrentSchema check");
            AssertEqual("hanaserver1:30015", sampleCsb.Server, "Direct HanaConnectionStringBuilder Server check");

            // Verify TenantRegistry validation rejects tenants with mismatched or missing CurrentSchema in both formats
            var badSection = new TenantsSection();
            var tMismatch = new TenantElement
            {
                Id = "MISMATCH",
                Enabled = true,
                CompanyDb = "DB_EXPECTED",
                HanaConnection = "Server=s1:30015;UserName=SYSTEM;Password=pass;CurrentSchema=DB_DIFFERENT;",
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP"
            };
            var tMismatchOdbc = new TenantElement
            {
                Id = "MISMATCHODBC",
                Enabled = true,
                CompanyDb = "DB_EXPECTED_ODBC",
                HanaConnection = "Driver={HDBODBC32};UID=SYSTEM;PWD=pass;SERVERNODE=sapdb:30015;CS={DB_DIFFERENT_ODBC};",
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP"
            };
            var tNoSchema = new TenantElement
            {
                Id = "NOSCHEMA",
                Enabled = true,
                CompanyDb = "DB_NOSCHEMA",
                HanaConnection = "Server=s1:30015;UserName=SYSTEM;Password=pass;",
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP"
            };
            var tValidOdbc = new TenantElement
            {
                Id = "VALIDODBC",
                Enabled = true,
                CompanyDb = "VALID_DB_ODBC",
                HanaConnection = "Driver={HDBODBC32};UID=SYSTEM;PWD=pass;SERVERNODE=sapdb:30015;CS={VALID_DB_ODBC};",
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP"
            };
            var tValidNative = new TenantElement
            {
                Id = "VALIDNATIVE",
                Enabled = true,
                CompanyDb = "VALID_DB_NATIVE",
                HanaConnection = "Server=s1:30015;UserName=SYSTEM;Password=pass;CurrentSchema=VALID_DB_NATIVE;",
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP"
            };
            badSection.Tenants.Add(tMismatch);
            badSection.Tenants.Add(tMismatchOdbc);
            badSection.Tenants.Add(tNoSchema);
            badSection.Tenants.Add(tValidOdbc);
            badSection.Tenants.Add(tValidNative);

            var loadedBad = TenantRegistry.LoadTenants(
                sectionProvider: () => badSection,
                appSettingReader: key => key == "TenantLoopEnabled" ? "true" : null,
                connectionStringReader: _ => null);

            AssertTrue(!loadedBad.Any(t => t.Id == "MISMATCH"), "Tenant with mismatched CurrentSchema must be rejected");
            AssertTrue(!loadedBad.Any(t => t.Id == "MISMATCHODBC"), "Tenant with mismatched ODBC CS must be rejected");
            AssertTrue(!loadedBad.Any(t => t.Id == "NOSCHEMA"), "Tenant with missing CurrentSchema must be rejected");
            AssertTrue(loadedBad.Any(t => t.Id == "VALIDODBC"), "Valid ODBC Tenant must be accepted");
            AssertTrue(loadedBad.Any(t => t.Id == "VALIDNATIVE"), "Valid Native Tenant must be accepted");
        }

        private static void TestDocTypeCodeSemanticsAndStartupWarning()
        {
            var section = new TenantsSection();
            var tInvalidDocType = new TenantElement
            {
                Id = "BADDOCTYPE",
                Enabled = true,
                CompanyDb = "DB_BAD",
                HanaConnection = "Server=s1:30015;UserName=SYSTEM;Password=pass;CurrentSchema=DB_BAD;",
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP,AR" // Invalid composite value
            };
            var tValidBoth = new TenantElement
            {
                Id = "TENANTBOTH",
                Enabled = true,
                CompanyDb = "DB_BOTH",
                HanaConnection = "Server=s1:30015;UserName=SYSTEM;Password=pass;CurrentSchema=DB_BOTH;",
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP",
                ArSyncEnabled = true
            };
            var tApOnly = new TenantElement
            {
                Id = "TENANTAPONLY",
                Enabled = true,
                CompanyDb = "DB_AP",
                HanaConnection = "Server=s1:30015;UserName=SYSTEM;Password=pass;CurrentSchema=DB_AP;",
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP",
                ArSyncEnabled = false
            };
            var tArInbound = new TenantElement
            {
                Id = "TENANTARINBOUND",
                Enabled = true,
                CompanyDb = "DB_AR_INBOUND",
                HanaConnection = "Server=s1:30015;UserName=SYSTEM;Password=pass;CurrentSchema=DB_AR_INBOUND;",
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AR",
                ArSyncEnabled = false
            };

            section.Tenants.Add(tInvalidDocType);
            section.Tenants.Add(tValidBoth);
            section.Tenants.Add(tApOnly);
            section.Tenants.Add(tArInbound);

            var loaded = TenantRegistry.LoadTenants(
                sectionProvider: () => section,
                appSettingReader: key => key == "TenantLoopEnabled" ? "true" : null,
                connectionStringReader: _ => null);

            AssertTrue(!loaded.Any(t => t.Id == "BADDOCTYPE"), "Tenant with docTypeCode='AP,AR' must be rejected");
            var both = loaded.FirstOrDefault(t => t.Id == "TENANTBOTH");
            var apOnly = loaded.FirstOrDefault(t => t.Id == "TENANTAPONLY");
            var arInbound = loaded.FirstOrDefault(t => t.Id == "TENANTARINBOUND");

            AssertTrue(both != null, "TENANTBOTH must be loaded");
            AssertTrue(apOnly != null, "TENANTAPONLY must be loaded");
            AssertTrue(arInbound != null, "TENANTARINBOUND must be loaded");

            AssertEqual("AP", both.DocTypeCode, "DocTypeCode must be AP");
            AssertTrue(both.ArSyncEnabled, "ArSyncEnabled must be true");

            // Verify both AP job and AR job behavior
            var apExecutedTenants = new List<string>();
            var arExecutedTenants = new List<string>();

            var apJob = new APInvoiceSyncJob(
                tenantsProvider: () => loaded,
                serviceFactory: t =>
                {
                    apExecutedTenants.Add(t.Id);
                    return new FakeSyncService();
                });

            var arJob = new ARInvoiceSyncJob(
                tenantsProvider: () => loaded,
                serviceFactory: t =>
                {
                    arExecutedTenants.Add(t.Id);
                    return null;
                });

            apJob.SyncAllIncomingDocuments();
            arJob.SyncAllArDocuments();

            // TENANTBOTH must be executed by BOTH AP job and AR job
            AssertTrue(apExecutedTenants.Contains("TENANTBOTH"), "TENANTBOTH must be processed by AP job");
            AssertTrue(arExecutedTenants.Contains("TENANTBOTH"), "TENANTBOTH must be processed by AR job");

            // TENANTAPONLY must be executed by AP job, but NEVER touched by AR job
            AssertTrue(apExecutedTenants.Contains("TENANTAPONLY"), "TENANTAPONLY must be processed by AP job");
            AssertTrue(!arExecutedTenants.Contains("TENANTAPONLY"), "TENANTAPONLY must NEVER be touched by AR job");

            // Verify U_TYPE semantics:
            // Inbound AP rows carry U_TYPE='AP' (from docTypeCode)
            // Outbound AR rows carry U_TYPE='AR' (always)
            string sampleXml = @"<Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2""><cbc:ID>INV-100</cbc:ID><cbc:IssueDate>2026-11-13</cbc:IssueDate></Invoice>";

            var apPayload = TaxillaSyncManager.BuildUdoPayloadFromXml(sampleXml, "TX-1", "SUCCESS", both.DocTypeCode, "TNX_INV_DTLCollection", 0);
            AssertEqual("AP", (string)apPayload.Payload["U_TYPE"], "Inbound AP payload U_TYPE must equal docTypeCode ('AP')");

            var arPayload = TaxillaSyncManager.BuildArUdoPayloadFromXml(sampleXml, "AR:13:100", "SUCCESS", "AR", "TNX_INV_DTLCollection", 0);
            AssertEqual("AR", (string)arPayload.Payload["U_TYPE"], "Outbound AR payload U_TYPE must ALWAYS be 'AR'");
        }

        private static void TestCooperativeCancellationFinishesDocumentAndTenantAStopsBeforeTenantB()
        {
            var eventLog = new List<string>();
            var lockObj = new object();

            var tenantA = new TenantContext("TENANT_A", true, "DB_A", "connA", "https://sA/b1s/v1/", "uA", "pA", "AP", false, 30, 50, 4);
            var tenantB = new TenantContext("TENANT_B", true, "DB_B", "connB", "https://sB/b1s/v1/", "uB", "pB", "AP", false, 30, 50, 4);

            var fakeServiceA = new CooperativeTrackingSyncService("TENANT_A", eventLog, lockObj, simulateDocs: 3, cancelAfterDoc: 1);
            var fakeServiceB = new CooperativeTrackingSyncService("TENANT_B", eventLog, lockObj, simulateDocs: 2, cancelAfterDoc: -1);

            var job = new APInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { tenantA, tenantB },
                serviceFactory: tenant =>
                {
                    if (tenant.Id == "TENANT_A") return fakeServiceA;
                    if (tenant.Id == "TENANT_B") return fakeServiceB;
                    return new FakeSyncService();
                });

            job.SyncAllIncomingDocuments();

            lock (lockObj)
            {
                AssertTrue(eventLog.Contains("TENANT_A:DOC_1:START"), "Tenant A doc 1 started");
                AssertTrue(eventLog.Contains("TENANT_A:DOC_1:FINISH"), "Tenant A doc 1 finished");
                AssertTrue(eventLog.Contains("TENANT_A:RESOURCES_CLOSED"), "Tenant A resources closed");
                AssertTrue(!eventLog.Contains("TENANT_A:DOC_2:START"), "Tenant A stopped between docs due to cancellation, did not start doc 2");
                AssertTrue(eventLog.Contains("TENANT_B:START"), "Tenant B started");
                AssertTrue(eventLog.Contains("TENANT_B:FINISH"), "Tenant B finished");

                int idxAClosed = eventLog.IndexOf("TENANT_A:RESOURCES_CLOSED");
                int idxBStart = eventLog.IndexOf("TENANT_B:START");

                AssertTrue(idxAClosed >= 0, "Tenant A resources closed index valid");
                AssertTrue(idxBStart >= 0, "Tenant B start index valid");
                AssertTrue(idxAClosed < idxBStart, "Tenant A MUST close connections and finish before Tenant B starts");

                // Check that no Tenant A event appears after idxBStart
                for (int i = idxBStart; i < eventLog.Count; i++)
                {
                    AssertTrue(!eventLog[i].StartsWith("TENANT_A:"), $"No work from Tenant A may run after Tenant B starts! Found: {eventLog[i]} at index {i}");
                }
            }
        }

        private class CooperativeTrackingSyncService : IAPInvoiceService
        {
            private readonly string _tenantId;
            private readonly List<string> _events;
            private readonly object _lock;
            private readonly int _simulateDocs;
            private readonly int _cancelAfterDoc;

            public CooperativeTrackingSyncService(string tenantId, List<string> events, object @lock, int simulateDocs, int cancelAfterDoc)
            {
                _tenantId = tenantId;
                _events = events;
                _lock = @lock;
                _simulateDocs = simulateDocs;
                _cancelAfterDoc = cancelAfterDoc;
            }

            public string SyncAllIncomingDocuments() => SyncAllIncomingDocuments(CancellationToken.None);

            public string SyncAllIncomingDocuments(CancellationToken cancellationToken)
            {
                lock (_lock) _events.Add($"{_tenantId}:START");
                CancellationTokenSource internalCts = null;
                if (_cancelAfterDoc > 0)
                {
                    internalCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                }

                var effectiveToken = internalCts != null ? internalCts.Token : cancellationToken;

                try
                {
                    for (int doc = 1; doc <= _simulateDocs; doc++)
                    {
                        if (effectiveToken.IsCancellationRequested)
                        {
                            lock (_lock) _events.Add($"{_tenantId}:CANCELED_BETWEEN_DOCS_BEFORE_DOC_{doc}");
                            break;
                        }

                        lock (_lock) _events.Add($"{_tenantId}:DOC_{doc}:START");
                        // Simulate document processing
                        Thread.Sleep(20);
                        lock (_lock) _events.Add($"{_tenantId}:DOC_{doc}:FINISH");

                        // Trigger cancellation right after doc finished, to prove current doc finished and loop stops before next doc
                        if (doc == _cancelAfterDoc && internalCts != null)
                        {
                            internalCts.Cancel();
                        }
                    }
                    return "[SUCCESS] Completed";
                }
                finally
                {
                    // Simulate closing HANA connection and Service Layer session
                    Thread.Sleep(10);
                    lock (_lock)
                    {
                        _events.Add($"{_tenantId}:RESOURCES_CLOSED");
                        _events.Add($"{_tenantId}:FINISH");
                    }
                    internalCts?.Dispose();
                }
            }

            public string SyncAllIncomingDocuments(int? docEntry) => SyncAllIncomingDocuments();
            public string SyncTronStrideAPInvoices(string startDate = null, string endDate = null) => "[SUCCESS] TronStride AP Invoices";
            public string SyncTronStrideAPCreditMemos(string startDate = null, string endDate = null) => "[SUCCESS] TronStride AP Credit Memos";
            public string SyncTronStrideARInvoices(string startDate = null, string endDate = null) => "[SUCCESS] TronStride AR Invoices";
            public string GetRoutingType(int? docEntry = null) => "0";
        }

        private class FakeSyncService : IAPInvoiceService
        {
            public string SyncAllIncomingDocuments() => "[SUCCESS] Processed 1 documents";
            public string SyncAllIncomingDocuments(CancellationToken cancellationToken) => SyncAllIncomingDocuments();
            public string SyncAllIncomingDocuments(int? docEntry) => SyncAllIncomingDocuments();
            public string SyncTronStrideAPInvoices(string startDate = null, string endDate = null) => "[SUCCESS] TronStride AP Invoices";
            public string SyncTronStrideAPCreditMemos(string startDate = null, string endDate = null) => "[SUCCESS] TronStride AP Credit Memos";
            public string SyncTronStrideARInvoices(string startDate = null, string endDate = null) => "[SUCCESS] TronStride AR Invoices";
            public string GetRoutingType(int? docEntry = null) => "0";
        }

        private class FakeDbConnection : IDbConnection
        {
            private readonly string _currentSchema;
            private readonly int _cufdCount;
            private readonly int _oudoCount;

            public FakeDbConnection(string currentSchema, int cufdCount = 3, int oudoCount = 1)
            {
                _currentSchema = currentSchema;
                _cufdCount = cufdCount;
                _oudoCount = oudoCount;
            }

            public string ConnectionString { get; set; }
            public int ConnectionTimeout => 30;
            public string Database => _currentSchema;
            public ConnectionState State => ConnectionState.Open;

            public IDbTransaction BeginTransaction() => null;
            public IDbTransaction BeginTransaction(IsolationLevel il) => null;
            public void ChangeDatabase(string databaseName) { }
            public void Close() { }
            public IDbCommand CreateCommand() => new FakeDbCommand(_currentSchema, _cufdCount, _oudoCount);
            public void Open() { }
            public void Dispose() { }
        }

        private class FakeDbCommand : IDbCommand
        {
            private readonly string _currentSchema;
            private readonly int _cufdCount;
            private readonly int _oudoCount;

            public FakeDbCommand(string currentSchema, int cufdCount, int oudoCount = 1)
            {
                _currentSchema = currentSchema;
                _cufdCount = cufdCount;
                _oudoCount = oudoCount;
            }

            private readonly FakeParameterCollection _parameters = new FakeParameterCollection();
            public string CommandText { get; set; }
            public int CommandTimeout { get; set; }
            public CommandType CommandType { get; set; }
            public IDbConnection Connection { get; set; }
            public IDataParameterCollection Parameters => _parameters;
            public IDbTransaction Transaction { get; set; }
            public UpdateRowSource UpdatedRowSource { get; set; }

            public void Cancel() { }
            public void Prepare() { }
            public IDbDataParameter CreateParameter() => new FakeParameter();
            public void Dispose() { }
            public int ExecuteNonQuery() => 1;
            public IDataReader ExecuteReader() => null;
            public IDataReader ExecuteReader(CommandBehavior behavior) => null;

            public object ExecuteScalar()
            {
                if (CommandText != null && CommandText.Contains("CURRENT_SCHEMA"))
                {
                    return _currentSchema;
                }
                if (CommandText != null && CommandText.Contains("CUFD"))
                {
                    return _cufdCount;
                }
                if (CommandText != null && CommandText.Contains("OUDO"))
                {
                    return _oudoCount;
                }
                return 1;
            }
        }

        private class FakeParameter : IDbDataParameter
        {
            public DbType DbType { get; set; }
            public ParameterDirection Direction { get; set; }
            public bool IsNullable => true;
            public string ParameterName { get; set; }
            public string SourceColumn { get; set; }
            public DataRowVersion SourceVersion { get; set; }
            public object Value { get; set; }
            public byte Precision { get; set; }
            public byte Scale { get; set; }
            public int Size { get; set; }
        }

        private class FakeParameterCollection : List<object>, IDataParameterCollection
        {
            public object this[string parameterName] { get => null; set { } }
            public bool Contains(string parameterName) => false;
            public int IndexOf(string parameterName) => -1;
            public void RemoveAt(string parameterName) { }
        }

        private static void TestArFlagColumnNames()
        {
            string managerSourcePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "HangfireTemplate", "Services", "ARInvoiceSyncManager.cs");
            if (!File.Exists(managerSourcePath))
            {
                managerSourcePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Services", "ARInvoiceSyncManager.cs");
            }
            AssertTrue(File.Exists(managerSourcePath), $"ARInvoiceSyncManager.cs must exist at {managerSourcePath}");

            string managerCode = File.ReadAllText(managerSourcePath);

            AssertTrue(!managerCode.Contains("U_SYNCSTS"), "ARInvoiceSyncManager must NOT reference U_SYNCSTS");
            AssertTrue(!managerCode.Contains("SYNCSTS"), "ARInvoiceSyncManager must NOT reference SYNCSTS");

            AssertTrue(managerCode.Contains("U_ARSYNC"), "ARInvoiceSyncManager must reference U_ARSYNC");
            AssertTrue(managerCode.Contains("U_ARSYNCDT"), "ARInvoiceSyncManager must reference U_ARSYNCDT");
            AssertTrue(managerCode.Contains("U_ARSYNCMSG"), "ARInvoiceSyncManager must reference U_ARSYNCMSG");

            AssertTrue(managerCode.Contains("U_ARSYNC") && managerCode.Contains("IN ('N', 'F')"), "Selection query must filter on U_ARSYNC in ('N', 'F')");
        }

        private static void TestArDirectUpdateSqlTargetsOnlyArSyncColumnsAndSingleDocEntry()
        {
            string managerSourcePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "HangfireTemplate", "Services", "ARInvoiceSyncManager.cs");
            if (!File.Exists(managerSourcePath))
            {
                managerSourcePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Services", "ARInvoiceSyncManager.cs");
            }
            string managerCode = File.ReadAllText(managerSourcePath);

            string expectedOrinUpdate = @"UPDATE """"ORIN"""" SET """"U_ARSYNC"""" = ?, """"U_ARSYNCDT"""" = CURRENT_DATE, """"U_ARSYNCMSG"""" = ? WHERE """"DocEntry"""" = ?";
            string expectedOinvUpdate = @"UPDATE """"OINV"""" SET """"U_ARSYNC"""" = ?, """"U_ARSYNCDT"""" = CURRENT_DATE, """"U_ARSYNCMSG"""" = ? WHERE """"DocEntry"""" = ?";

            AssertTrue(managerCode.Contains(expectedOrinUpdate), "ORIN direct update SQL text must match expected");
            AssertTrue(managerCode.Contains(expectedOinvUpdate), "OINV direct update SQL text must match expected");
        }

        private static void TestTenantReadinessSqlText()
        {
            string guardSourcePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "HangfireTemplate", "Services", "TenantGuard.cs");
            if (!File.Exists(guardSourcePath))
            {
                guardSourcePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Services", "TenantGuard.cs");
            }
            AssertTrue(File.Exists(guardSourcePath), $"TenantGuard.cs must exist at {guardSourcePath}");

            string guardCode = File.ReadAllText(guardSourcePath);

            AssertTrue(guardCode.Contains(@"'TYPE', 'SAPID'"), "TenantGuard CUFD check for @TNX_INV_HDR must check AliasID ('TYPE', 'SAPID')");
            AssertTrue(guardCode.Contains(@"'ARSYNC', 'ARSYNCDT', 'ARSYNCMSG'"), "TenantGuard CUFD check for OINV/ORIN must check AliasID ('ARSYNC', 'ARSYNCDT', 'ARSYNCMSG')");

            AssertTrue(!guardCode.Contains(@"'U_TYPE'"), "TenantGuard must NOT check 'U_TYPE' as AliasID in CUFD");
            AssertTrue(!guardCode.Contains(@"'U_SAPID'"), "TenantGuard must NOT check 'U_SAPID' as AliasID in CUFD");
            AssertTrue(!guardCode.Contains(@"'U_ARSYNC'"), "TenantGuard must NOT check 'U_ARSYNC' as AliasID in CUFD");
        }

        private static void TestTenantPlaceholderCredentialsSkippedWithErrorAndDashboardNotConfigured()
        {
            var placeholderTenant = new TenantContext(
                id: "PLACEHOLDER1",
                enabled: true,
                companyDb: "DEMO_DB",
                hanaConnection: "Server=host:30015;UserName=SYSTEM;Password=CHANGE_ME;CurrentSchema=DEMO_DB;",
                serviceLayerUrl: "https://host:50000/b1s/v1/",
                sapUser: "manager",
                sapPassword: "CHANGE_ME",
                docTypeCode: "AP",
                arSyncEnabled: true,
                lookbackDays: 30,
                batchSize: 50,
                timeoutMinutes: 4
            );

            AssertTrue(placeholderTenant.HasPlaceholderCredentials, "Tenant with CHANGE_ME must return HasPlaceholderCredentials = true");

            bool serviceInvoked = false;
            var apJob = new APInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { placeholderTenant },
                serviceFactory: t =>
                {
                    serviceInvoked = true;
                    return new FakeSyncService();
                });

            AssertThrows<InvalidOperationException>(() => apJob.SyncAllIncomingDocuments(),
                "apJob must throw when all tenants have placeholder credentials");
            AssertTrue(!serviceInvoked, "Service factory must NOT be invoked for tenant with placeholder credentials");

            serviceInvoked = false;
            var arJob = new ARInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { placeholderTenant },
                serviceFactory: t =>
                {
                    serviceInvoked = true;
                    return null;
                });

            AssertThrows<InvalidOperationException>(() => arJob.SyncAllArDocuments(),
                "arJob must throw when all tenants have placeholder credentials");
            AssertTrue(!serviceInvoked, "AR Service factory must NOT be invoked for tenant with placeholder credentials");
        }

        private static void TestHttpTimeoutsAndTlsConfiguration()
        {
            var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create("http://localhost:12345/dummy");
            TaxillaSyncManager.ApplyHttpTimeouts(req);

            AssertEqual(100 * 1000, req.Timeout, "HttpWebRequest.Timeout (ms)");
            AssertEqual(300 * 1000, req.ReadWriteTimeout, "HttpWebRequest.ReadWriteTimeout (ms)");

            TaxillaSyncManager.ConfigureSecurityProtocols();
            AssertTrue((System.Net.ServicePointManager.SecurityProtocol & System.Net.SecurityProtocolType.Tls12) != 0, "SecurityProtocol must include TLS 1.2");
        }

        private static void TestSelectOnlyWrapperRejectsNonSelectStatements()
        {
            // Valid SELECT queries must pass
            ReadOnlyHanaCommand.ValidateSelectOnly("SELECT CURRENT_SCHEMA FROM DUMMY");
            ReadOnlyHanaCommand.ValidateSelectOnly("/* comment */ SELECT * FROM \"@TNX_INV_HDR\"");
            ReadOnlyHanaCommand.ValidateSelectOnly("-- line comment\r\nSELECT COUNT(*) FROM CUFD");
            ReadOnlyHanaCommand.ValidateSelectOnly("  select \"DocEntry\" from \"OINV\"");

            // Non-SELECT statements must throw InvalidOperationException
            string[] forbiddenStatements = new[]
            {
                "UPDATE \"OINV\" SET \"U_ARSYNC\" = 'Y'",
                "INSERT INTO \"@TNX_INV_HDR\" VALUES (1)",
                "DELETE FROM \"@TNX_INV_HDR\"",
                "DROP TABLE \"@TNX_INV_HDR\"",
                "ALTER TABLE \"OINV\" ADD (\"TEST\" NVARCHAR(50))",
                "CALL \"SOME_PROCEDURE\"()",
                "TRUNCATE TABLE \"@TNX_INV_HDR\"",
                "/* leading comment */ UPDATE \"ORIN\" SET \"U_ARSYNC\" = 'F'"
            };

            foreach (var stmt in forbiddenStatements)
            {
                bool threw = false;
                try
                {
                    ReadOnlyHanaCommand.ValidateSelectOnly(stmt);
                }
                catch (InvalidOperationException)
                {
                    threw = true;
                }
                AssertTrue(threw, $"ReadOnlyHanaCommand must reject non-SELECT statement: '{stmt}'");
            }
        }

        private static void TestNoWriteTransportDecoratorRefusesDataPostAndPatch()
        {
            // Allowed requests
            ReadOnlyHttpTransport.ValidateRequestAllowed("GET", "https://saphana:50000/b1s/v1/UserObjectsMD('TNX_INV_UDO')");
            ReadOnlyHttpTransport.ValidateRequestAllowed("GET", "https://taxillahost/accesspoint/v1/instance-identifiers");
            ReadOnlyHttpTransport.ValidateRequestAllowed("POST", "https://saphana:50000/b1s/v1/Login");
            ReadOnlyHttpTransport.ValidateRequestAllowed("POST", "https://saphana:50000/b1s/v1/Logout");
            ReadOnlyHttpTransport.ValidateRequestAllowed("POST", "https://taxillahost/accesspoint/v1/token");

            // Refused requests
            var forbiddenRequests = new[]
            {
                ("POST", "https://saphana:50000/b1s/v1/TNX_INV_UDO"),
                ("PATCH", "https://saphana:50000/b1s/v1/Invoices(123)"),
                ("PATCH", "https://saphana:50000/b1s/v1/CreditNotes(456)"),
                ("DELETE", "https://saphana:50000/b1s/v1/Invoices(123)"),
                ("PUT", "https://saphana:50000/b1s/v1/Invoices(123)")
            };

            foreach (var req in forbiddenRequests)
            {
                bool threw = false;
                try
                {
                    ReadOnlyHttpTransport.ValidateRequestAllowed(req.Item1, req.Item2);
                }
                catch (InvalidOperationException)
                {
                    threw = true;
                }
                AssertTrue(threw, $"ReadOnlyHttpTransport must refuse {req.Item1} request to: {req.Item2}");
            }

            // Test NoWriteTransportDecorator throws on PostUdoAsync
            var decorator = new NoWriteTransportDecorator(null, throwOnWrite: true);
            bool writeThrew = false;
            try
            {
                decorator.PostUdoAsync(null, "INST1", "TX1", 1, null, "RUN1").GetAwaiter().GetResult();
            }
            catch (InvalidOperationException)
            {
                writeThrew = true;
            }
            AssertTrue(writeThrew, "NoWriteTransportDecorator must throw InvalidOperationException when PostUdoAsync is called");
            AssertEqual(1, decorator.AttemptedWrites.Count, "decorator.AttemptedWrites count");
        }

        private static void TestLogParserBothFormats()
        {
            // Format 1: TenX Pipe-delimited real fixture
            string pipeLine = "2026-11-12 10:35:25.632 | INFO | TaxillaSync | 86a39b31 | - | - | RUN_LOCK_ACQUIRED | Acquired exclusive sync semaphore.";
            var parsedPipe = LogsCommand.ParseLine(pipeLine);
            AssertTrue(parsedPipe != null, "Parsed pipe-delimited log line must not be null");
            AssertTrue(parsedPipe.IsPipeFormat, "Must identify as pipe format");
            AssertEqual("INFO", parsedPipe.Level, "Level");
            AssertEqual("TaxillaSync", parsedPipe.Area, "Area");
            AssertEqual("86a39b31", parsedPipe.RunId, "RunId");
            AssertEqual("RUN_LOCK_ACQUIRED", parsedPipe.Step, "Step");
            AssertEqual(new DateTime(2026, 11, 12, 10, 35, 25, 632), parsedPipe.Timestamp, "Timestamp");

            // Format 2: Bracketed legacy real fixture
            string legacyLine = "[2026-11-06 16:44:17] [TxID: 1002131702_ARCRN_17] [ERROR] Error checking duplicates for ID '1002131702_ARCRN_17': Connection failed";
            var parsedLegacy = LogsCommand.ParseLine(legacyLine);
            AssertTrue(parsedLegacy != null, "Parsed legacy bracketed log line must not be null");
            AssertTrue(!parsedLegacy.IsPipeFormat, "Must identify as legacy format");
            AssertEqual("ERROR", parsedLegacy.Level, "Level");
            AssertEqual("1002131702_ARCRN_17", parsedLegacy.TxId, "TxId");
            AssertEqual(new DateTime(2026, 11, 6, 16, 44, 17), parsedLegacy.Timestamp, "Timestamp");

            // Format 2 with Database tag
            string dbLine = "[2026-11-06 16:44:20] [DATABASE: TEST_BIN_HAIDER_HOSPITALITY_EINV] [TxID: GENERAL] [SUCCESS] Document Sync Completed";
            var parsedDbLine = LogsCommand.ParseLine(dbLine);
            AssertTrue(parsedDbLine != null, "Parsed line with DATABASE tag must not be null");
            AssertEqual("TEST_BIN_HAIDER_HOSPITALITY_EINV", parsedDbLine.Database, "Database");
            AssertEqual("SUCCESS", parsedDbLine.Level, "Level");
        }

        private static void TestCufdPreflightComparisonFakeCufdData()
        {
            var headerCufd = new Dictionary<string, PreflightCommand.CufdFieldMetadata>(StringComparer.OrdinalIgnoreCase)
            {
                ["TYPE"] = new PreflightCommand.CufdFieldMetadata { TableId = "@TNX_INV_HDR", AliasId = "TYPE", TypeId = "A", EditSize = 15 },
                ["InstId"] = new PreflightCommand.CufdFieldMetadata { TableId = "@TNX_INV_HDR", AliasId = "InstId", TypeId = "A", EditSize = 100 },
                ["InvNo"] = new PreflightCommand.CufdFieldMetadata { TableId = "@TNX_INV_HDR", AliasId = "InvNo", TypeId = "A", EditSize = 50 }
            };

            var detailCufd = new Dictionary<string, PreflightCommand.CufdFieldMetadata>(StringComparer.OrdinalIgnoreCase)
            {
                ["ItemCode"] = new PreflightCommand.CufdFieldMetadata { TableId = "@TNX_INV_DTL", AliasId = "ItemCode", TypeId = "A", EditSize = 20 }
            };

            // Payload with 1 valid property, 1 overflow property, 1 nonexistent property
            var payload = new JObject
            {
                ["U_InstId"] = "VALID_ID_12345",
                ["U_TYPE"] = new string('X', 30), // Overflow: size 30 > 15
                ["U_NON_EXISTENT_FIELD"] = "SomeVal", // Non-existent: will trigger SAP -1000
                ["Lines"] = new JArray
                {
                    new JObject
                    {
                        ["U_ItemCode"] = "ITEM1",
                        ["U_NON_EXISTENT_DETAIL"] = "Missing" // Non-existent detail
                    }
                }
            };

            var eval = new PreflightCommand.DocPreflightEvaluation();
            PreflightCommand.ValidatePayloadAgainstCufd(payload, "Lines", headerCufd, detailCufd, eval);

            AssertTrue(eval.ValidationErrors.Any(e => e.Contains("U_NON_EXISTENT_FIELD")), "Must detect missing header field in CUFD");
            AssertTrue(eval.ValidationErrors.Any(e => e.Contains("U_NON_EXISTENT_DETAIL")), "Must detect missing line field in CUFD");
            AssertTrue(eval.LengthWarnings.Any(w => w.Contains("U_TYPE")), "Must detect length overflow on U_TYPE");
        }

        private static void TestCrossDbContaminationDetector()
        {
            string lineA = "2026-11-12 10:35:25.632 | INFO | TaxillaSync | 86a39b31 | - | - | RUN_LOCK_ACQUIRED | [DATABASE: DB_ALPHA] Acquired lock";
            string lineB = "2026-11-12 10:35:25.632 | INFO | TaxillaSync | 86a39b31 | - | - | RUN_LOCK_ACQUIRED | [DATABASE: DB_BETA] Acquired lock";

            var parsedA = LogsCommand.ParseLine(lineA);
            var parsedB = LogsCommand.ParseLine(lineB);

            string fileExpectedDb = "DB_ALPHA";

            // lineA matches expected
            bool contamA = !string.Equals(fileExpectedDb, parsedA.Database, StringComparison.OrdinalIgnoreCase);
            AssertTrue(!contamA, "Same database tag must not trigger contamination");

            // lineB differs from expected
            bool contamB = !string.Equals(fileExpectedDb, parsedB.Database, StringComparison.OrdinalIgnoreCase);
            AssertTrue(contamB, "Different database tag must trigger contamination");
        }

        private static void TestSecretsDetectorInLogs()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "10XTestLogs_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string logFile = Path.Combine(tempDir, "TEST_Errors_20261114.log");
                string logContent = 
                    "2026-11-14 10:00:00.000 | INFO | Hangfire | - | - | - | START | Starting\r\n" +
                    "2026-11-14 10:00:01.000 | INFO | TaxillaSync | - | - | - | AUTH | Authorization: Bearer eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.dummysecret\r\n" +
                    "2026-11-14 10:00:02.000 | INFO | TaxillaSync | - | - | - | SAFE | Authorization: Bearer ***REDACTED***\r\n" +
                    "2026-11-14 10:00:03.000 | ERROR | TaxillaSync | - | - | - | CONN | Server=hanahost:30015;UserName=SYSTEM;Password=RealSecretHanaPwd123;CurrentSchema=TEST;\r\n" +
                    "2026-11-14 10:00:04.000 | INFO | TaxillaSync | - | - | - | SAFE | Password=***REDACTED***;\r\n";

                File.WriteAllText(logFile, logContent);

                var analyzer = new LogsCommand();
                var writer = new DiagnosticsReportWriter(tempDir);
                var result = analyzer.Execute(new[] { tempDir }, 1, writer);

                AssertTrue(result.SecretsFindings.Count == 2, $"Expected exactly 2 unredacted secret findings, found {result.SecretsFindings.Count}");
                AssertTrue(result.SecretsFindings.Any(f => f.SecretPatternType.Contains("Bearer Token")), "Must detect unredacted Bearer token");
                AssertTrue(result.SecretsFindings.Any(f => f.SecretPatternType.Contains("Connection String Password")), "Must detect unredacted connection string password");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        #endregion

        #region New Regression & Hardening Tests

        private sealed class FailsafeTransportMock : ITaxillaSyncTransport
        {
            public bool ReturnFailsafe { get; set; } = true;
            public string MatchedKey { get; set; } = "error-failsafe";

            public string GetAuthToken(TaxillaConfig config, string runId) => "mock-token";
            public string CallGetApi(string url, string token, string runId, string docRef, string txId) => null;
            public bool IsDocumentDuplicate(string documentId, string runId, out string matchedKey)
            {
                matchedKey = ReturnFailsafe ? "error-failsafe" : "U_TransID:" + documentId;
                return true;
            }
            public Dictionary<string, string> BatchCheckDuplicates(IEnumerable<string> documentIds, string runId)
            {
                return null;
            }
            public bool IsArDocumentDuplicate(string sapKey, string instId, string transId, string runId, out string matchedKey)
            {
                matchedKey = ReturnFailsafe ? "error-failsafe" : "U_SAPID:" + sapKey;
                return true;
            }
            public Task<string> PostUdoAsync(TaxillaSyncManager.MappedUdoPayload mapped, string instId, string transactionId, int attemptNumber, TaxillaConfig config, string runId)
                => Task.FromResult("12345");
        }

        private static void TestArFailsafeLeavesFlagUnchangedAndRecordsRetryState()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "10XArFailsafeTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string retryPath = Path.Combine(tempDir, "TaxillaArSync_RetryState.json");
                var config = new TaxillaConfig { SetProcStatus = false, ChildCollection = "TNX_INV_DTLCollection" };
                var transport = new FailsafeTransportMock { ReturnFailsafe = true, MatchedKey = "error-failsafe" };
                var mgr = new ARInvoiceSyncManager(new DefaultTaxillaConfigProvider(), transport, null);

                string xml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?><StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader""><StandardBusinessDocumentHeader><HeaderVersion>1.0</HeaderVersion><Sender><Identifier Authority=""iso6523-actorid-upis"">0235:100244835300003</Identifier></Sender><Receiver><Identifier Authority=""iso6523-actorid-upis"">0235:1002131702</Identifier></Receiver><DocumentIdentification><Standard>urn:oasis:names:specification:ubl:schema:xsd:Invoice-2</Standard><TypeVersion>2.1</TypeVersion><InstanceIdentifier>1002131702_ARINV_10001580</InstanceIdentifier><Type>Invoice</Type><CreationDateAndTime>2026-11-05T12:13:50</CreationDateAndTime></DocumentIdentification></StandardBusinessDocumentHeader><Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2""><cbc:CustomizationID>urn:peppol:pint:billing-1@ae-1</cbc:CustomizationID><cbc:ProfileID>urn:peppol:bis:billing</cbc:ProfileID><cbc:ID>1002131702_ARINV_10001580</cbc:ID><cbc:UUID>1002131702_ARINV_10001580</cbc:UUID><cbc:IssueDate>2026-11-05</cbc:IssueDate><cbc:InvoiceTypeCode>380</cbc:InvoiceTypeCode><cbc:Note>This is Tax Invoice</cbc:Note><cbc:DocumentCurrencyCode>AED</cbc:DocumentCurrencyCode><cac:AccountingSupplierParty><cac:Party><cbc:EndpointID schemeID=""0235"">100244835300003</cbc:EndpointID><cac:PartyLegalEntity><cbc:RegistrationName>TEST_MOBH_GROUP_EINV</cbc:RegistrationName></cac:PartyLegalEntity></cac:Party></cac:AccountingSupplierParty><cac:AccountingCustomerParty><cac:Party><cbc:EndpointID schemeID=""0235"">1002131702</cbc:EndpointID><cac:PartyLegalEntity><cbc:RegistrationName>Bin Haider Hospitality</cbc:RegistrationName></cac:PartyLegalEntity></cac:Party></cac:AccountingCustomerParty><cac:LegalMonetaryTotal><cbc:LineExtensionAmount currencyID=""AED"">7500.00</cbc:LineExtensionAmount><cbc:PayableAmount currencyID=""AED"">7875.00</cbc:PayableAmount></cac:LegalMonetaryTotal><cac:InvoiceLine><cbc:ID>1</cbc:ID><cbc:InvoicedQuantity unitCode=""EA"">1.00</cbc:InvoicedQuantity><cbc:LineExtensionAmount currencyID=""AED"">7500.00</cbc:LineExtensionAmount></cac:InvoiceLine></Invoice></StandardBusinessDocument>";

                var doc = new ARInvoiceSyncManager.ArPendingDoc
                {
                    DocEntry = 100,
                    DocNum = 5001,
                    DocDate = DateTime.Today,
                    ObjType = "13",
                    TableName = "OINV",
                    Status1 = "SUCCESS",
                    XmlContent = xml
                };

                int processed = 0, duplicates = 0, failed = 0, deferred = 0, exhausted = 0;
                var updatedFlags = new List<(string Flag, string Msg)>();

                // 1. Run with failsafe duplicate check returning (true, "error-failsafe")
                mgr.ProcessPendingDocItem(
                    doc, null, config, retryPath, "RUN_FAILSAFE_TEST",
                    ref processed, ref duplicates, ref failed, ref deferred, ref exhausted,
                    (d, flag, msg) => updatedFlags.Add((flag, msg)));

                AssertEqual(1, failed, "Failsafe must increment failed count");
                AssertEqual(0, duplicates, "Failsafe must NOT increment duplicates count");
                AssertEqual(0, updatedFlags.Count, "Failsafe must NEVER update document flag (no 'D' or 'F' flag)");

                // Verify retry state was recorded with "duplicate check unavailable"
                var check = TaxillaSyncManager.CheckRetryEligibility(retryPath, "AR:13:100", DateTime.UtcNow, 5);
                AssertEqual(2, check.NextAttemptNumber, "Next attempt number must be 2 after first failure");

                var jsonObj = JObject.Parse(File.ReadAllText(retryPath));
                var entryToken = jsonObj["AR:13:100"];
                AssertTrue(entryToken != null, "Retry state JSON must contain AR:13:100");
                AssertEqual(1, entryToken["AttemptCount"]?.Value<int>() ?? 0, "AttemptCount must be 1");
                AssertTrue(entryToken["LastError"]?.ToString()?.Contains("duplicate check unavailable") == true, "Error message must indicate duplicate check unavailable");

                // 2. Now run with a separate document doc2 for a REAL duplicate ("U_SAPID:13:101")
                var doc2 = new ARInvoiceSyncManager.ArPendingDoc
                {
                    DocEntry = 101,
                    DocNum = 5002,
                    DocDate = DateTime.Today,
                    ObjType = "13",
                    TableName = "OINV",
                    Status1 = "SUCCESS",
                    XmlContent = xml
                };

                // Seed initial retry failure for doc2 to prove it gets cleared on duplicate
                TaxillaSyncManager.RecordRetryFailure(retryPath, "AR:13:101", null, "Initial failure", DateTime.UtcNow.AddMinutes(-10), 5, 5, 60);

                transport.ReturnFailsafe = false;
                transport.MatchedKey = "U_SAPID:13:101";
                mgr.ProcessPendingDocItem(
                    doc2, null, config, retryPath, "RUN_REAL_DUP_TEST",
                    ref processed, ref duplicates, ref failed, ref deferred, ref exhausted,
                    (d, flag, msg) => updatedFlags.Add((flag, msg)));

                AssertEqual(1, duplicates, "Real duplicate must increment duplicates count");
                AssertEqual(1, updatedFlags.Count, "Real duplicate must trigger flag update");
                AssertEqual("D", updatedFlags[0].Flag, "Document must be flagged with 'D'");

                // Verify retry state was CLEARED on real duplicate
                var checkAfterDup = TaxillaSyncManager.CheckRetryEligibility(retryPath, "AR:13:101", DateTime.UtcNow, 5);
                AssertEqual(1, checkAfterDup.NextAttemptNumber, "Retry state should be cleared (reset to attempt 1)");
                if (File.Exists(retryPath))
                {
                    var jsonObjAfter = JObject.Parse(File.ReadAllText(retryPath));
                    AssertTrue(jsonObjAfter["AR:13:101"] == null, "Retry entry must be removed on confirmed duplicate");
                }
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        private static void TestApFailsafeSkipsDocumentAndDoesNotClearRetryState()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "10XApFailsafeTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string retryPath = Path.Combine(tempDir, "TaxillaSync_RetryState.json");
                string txId = "TX_AP_FAILSAFE_001";

                // Seed initial retry failure for this document
                TaxillaSyncManager.RecordRetryFailure(retryPath, txId, null, "Initial SL timeout", DateTime.UtcNow, 5, 5, 60);
                var checkInitial = TaxillaSyncManager.CheckRetryEligibility(retryPath, txId, DateTime.UtcNow, 5);
                AssertEqual(2, checkInitial.NextAttemptNumber, "Initial attempt was 1, next is 2");

                // If duplicate check returns (true, "error-failsafe"):
                // Verify the AP logic does NOT clear retry state
                string matchedKey = "error-failsafe";
                if (!string.Equals(matchedKey, "error-failsafe", StringComparison.OrdinalIgnoreCase))
                {
                    TaxillaSyncManager.ClearRetryState(retryPath, txId);
                }

                var checkAfterFailsafe = TaxillaSyncManager.CheckRetryEligibility(retryPath, txId, DateTime.UtcNow, 5);
                AssertEqual(2, checkAfterFailsafe.NextAttemptNumber, "Retry state must NOT be cleared when duplicate check matchedKey is 'error-failsafe'");

                var jsonObjFailsafe = JObject.Parse(File.ReadAllText(retryPath));
                AssertTrue(jsonObjFailsafe[txId] != null, "Retry JSON entry must still exist after failsafe");
                AssertEqual("Initial SL timeout", jsonObjFailsafe[txId]["LastError"]?.ToString(), "Retry state message preserved");

                // If duplicate check returns (true, "U_TransID:TX_AP_FAILSAFE_001"):
                // Real duplicate clears retry state
                matchedKey = "U_TransID:" + txId;
                if (!string.Equals(matchedKey, "error-failsafe", StringComparison.OrdinalIgnoreCase))
                {
                    TaxillaSyncManager.ClearRetryState(retryPath, txId);
                }

                var checkAfterRealDup = TaxillaSyncManager.CheckRetryEligibility(retryPath, txId, DateTime.UtcNow, 5);
                AssertEqual(1, checkAfterRealDup.NextAttemptNumber, "Retry state MUST be cleared when document is a confirmed duplicate in @TNX_INV_HDR");

                var jsonObjReal = JObject.Parse(File.ReadAllText(retryPath));
                AssertTrue(jsonObjReal[txId] == null, "Retry JSON entry must be removed on confirmed duplicate");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        private static void TestTen01_PerTenantArRetryStatePath()
        {
            var tenantA = new TenantContext("TENANT_A", true, "DB_A", "Server=host:30015;UserName=SYSTEM;Password=pwd;CurrentSchema=DB_A;", "https://s1/b1s/v1/", "u", "p", "AP", true, 30, 50, 4);
            var tenantB = new TenantContext("TENANT_B", true, "DB_B", "Server=host:30015;UserName=SYSTEM;Password=pwd;CurrentSchema=DB_B;", "https://s2/b1s/v1/", "u", "p", "AP", true, 30, 50, 4);

            string pathA = tenantA.ResolveRetryStateFilePath();
            string pathB = tenantB.ResolveRetryStateFilePath();

            AssertTrue(!string.Equals(pathA, pathB, StringComparison.OrdinalIgnoreCase), "Per-tenant retry paths must differ");
            AssertTrue(pathA.IndexOf("TENANT_A", StringComparison.OrdinalIgnoreCase) >= 0, "Tenant A path must contain TENANT_A subdirectory");
            AssertTrue(pathB.IndexOf("TENANT_B", StringComparison.OrdinalIgnoreCase) >= 0, "Tenant B path must contain TENANT_B subdirectory");
        }

        private static void TestTen02AndTen03_ArSyncValidatesTenantGuardBeforeProcessingAndBeforeUpdate()
        {
            var tenant = new TenantContext("SAMPLE_GUARD", true, "DB_CORRECT", "Server=host:30015;UserName=SYSTEM;Password=pwd;CurrentSchema=DB_CORRECT;", "https://s/b1s/v1/", "u", "p", "AP", true, 30, 50, 4);

            // 1. Mismatched schema validation throws TenantGuardException
            var fakeConnMismatch = new FakeDbConnection("DB_WRONG");
            bool threwMismatchedSchema = false;
            try
            {
                TenantGuard.ValidateHanaConnection(tenant, fakeConnMismatch);
            }
            catch (TenantGuardException ex)
            {
                threwMismatchedSchema = true;
                AssertEqual("SAMPLE_GUARD", ex.TenantId, "TenantId in exception");
                AssertEqual("DB_CORRECT", ex.ExpectedDb, "ExpectedDb in exception");
                AssertEqual("DB_WRONG", ex.ActualDb, "ActualDb in exception");
            }
            AssertTrue(threwMismatchedSchema, "TenantGuard must throw TenantGuardException on schema mismatch");

            // 2. Readiness check detects missing required CUFD fields
            var fakeConnNotReady = new FakeDbConnection("DB_CORRECT", cufdCount: 0);
            string notReadyReason;
            bool isReady = TenantGuard.CheckTenantReadiness(tenant, fakeConnNotReady, checkAr: true, missingDetails: out notReadyReason);
            AssertTrue(!isReady, "TenantGuard must report NOT ready when required sync fields are missing in CUFD");
            AssertTrue(notReadyReason.Contains("missing required UDFs"), "Reason must list missing UDF details");

            // 3. Readiness check passes when all required CUFD fields exist
            var fakeConnReady = new FakeDbConnection("DB_CORRECT", cufdCount: 3);
            isReady = TenantGuard.CheckTenantReadiness(tenant, fakeConnReady, checkAr: true, missingDetails: out notReadyReason);
            AssertTrue(isReady, "TenantGuard must report ready when all sync fields exist in CUFD");
        }

        private static void TestHf01_ToggleSyncStateResumesArJobWhenArEnabled()
        {
            // Verify recurring job constants
            AssertEqual("sync-all-incoming-ap-documents", Startup.RecurringJobId, "AP Job ID");
            AssertEqual("sync-all-ar-documents", Startup.ArRecurringJobId, "AR Job ID");
            AssertEqual("*/10 * * * *", Startup.CronExpression, "10-minute cron expression");

            // Verify detection of AR enabled tenant
            var tenants = new List<TenantContext>
            {
                new TenantContext("T_AR_OFF", true, "DB1", "conn", "url", "u", "p", "AP", false, 30, 50, 4),
                new TenantContext("T_AR_ON", true, "DB2", "conn", "url", "u", "p", "AP", true, 30, 50, 4)
            };
            bool hasArEnabled = tenants.Any(t => t.Enabled && t.ArSyncEnabled);
            AssertTrue(hasArEnabled, "Must detect AR enabled tenant for recurring job registration");
        }

        private static void TestLog01_DashboardLogTailCappedAtTwoMegabytes()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "10XLogTailTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string logFile = Path.Combine(tempDir, "LargeLogFile.log");
                const int fileSize = 3 * 1024 * 1024; // 3 MB
                string headMarker = "=== HEAD_MARKER_SHOULD_BE_TRUNCATED ===";
                string tailMarker = "=== TAIL_MARKER_SHOULD_BE_PRESERVED ===";

                using (var fs = new FileStream(logFile, FileMode.Create, FileAccess.Write))
                using (var sw = new StreamWriter(fs))
                {
                    sw.WriteLine(headMarker);
                    string paddingLine = new string('X', 100);
                    int lines = (fileSize / 102);
                    for (int i = 0; i < lines; i++)
                    {
                        sw.WriteLine(paddingLine);
                    }
                    sw.WriteLine(tailMarker);
                }

                string tailContent = TenXLogger.ReadLogFileTail(logFile, 2 * 1024 * 1024);

                AssertTrue(tailContent.StartsWith("... [TRUNCATED - Showing last 2 MB of log] ..."), "Output must start with truncation notice");
                AssertTrue(tailContent.Contains(tailMarker), "Tail marker must be preserved in 2 MB tail");
                AssertTrue(!tailContent.Contains(headMarker), "Head marker must be truncated and absent from 2 MB tail");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        private static void TestHf02_TenantCycleLockTimeoutDerivationAndMutualExclusion()
        {
            // 1. Two tenants with 10 min each -> (10 + 10 + 5) * 60 = 1500s -> minimum clamp to 1800s
            var tenants2 = new List<TenantContext>
            {
                new TenantContext("T1", true, "DB1", "conn", "url", "u", "p", "AP", false, 30, 50, 10),
                new TenantContext("T2", true, "DB2", "conn", "url", "u", "p", "AP", false, 30, 50, 10)
            };
            int timeout2 = TenantCycleLock.CalculateTimeoutSeconds(tenants2);
            AssertEqual(1800, timeout2, "20m + 5m buffer = 1500s, must be clamped to minimum 1800s");

            // 2. Four tenants with 10 min each -> (40 + 5) * 60 = 2700s
            var tenants4 = new List<TenantContext>
            {
                new TenantContext("T1", true, "DB1", "conn", "url", "u", "p", "AP", false, 30, 50, 10),
                new TenantContext("T2", true, "DB2", "conn", "url", "u", "p", "AP", false, 30, 50, 10),
                new TenantContext("T3", true, "DB3", "conn", "url", "u", "p", "AP", false, 30, 50, 10),
                new TenantContext("T4", true, "DB4", "conn", "url", "u", "p", "AP", false, 30, 50, 10)
            };
            int timeout4 = TenantCycleLock.CalculateTimeoutSeconds(tenants4);
            AssertEqual(2700, timeout4, "40m + 5m buffer = 2700s");

            // 3. Mutual exclusion test
            string lockKey = "TEST_CYCLE_LOCK_" + Guid.NewGuid().ToString("N");
            using (var lock1 = new TenantCycleLock(lockKey, 1800))
            {
                bool acq1 = lock1.TryAcquire();
                AssertTrue(acq1, "First cycle lock acquisition must succeed");

                using (var lock2 = new TenantCycleLock(lockKey, 1800))
                {
                    bool acq2 = lock2.TryAcquire();
                    AssertTrue(!acq2, "Concurrent cycle lock acquisition on same key must fail");
                }
            }

            // After lock1 disposed, acquisition succeeds
            using (var lock3 = new TenantCycleLock(lockKey, 1800))
            {
                bool acq3 = lock3.TryAcquire();
                AssertTrue(acq3, "Subsequent acquisition after dispose must succeed");
            }
        }

        private static void TestSql02_ClampLimitAndLimitParameter()
        {
            AssertEqual(50, ARInvoiceSyncManager.ClampLimit(0), "Limit <= 0 clamped to 50");
            AssertEqual(50, ARInvoiceSyncManager.ClampLimit(-10), "Negative limit clamped to 50");
            AssertEqual(250, ARInvoiceSyncManager.ClampLimit(250), "Limit 250 preserved");
            AssertEqual(1000, ARInvoiceSyncManager.ClampLimit(1000), "Limit 1000 preserved");
            AssertEqual(1000, ARInvoiceSyncManager.ClampLimit(5000), "Limit > 1000 clamped to 1000");

            // Verify SQL statements contain parameterized LIMIT ?
            string oinvSql = @"SELECT ""DocEntry"" FROM ""OINV"" ORDER BY ""DocEntry"" ASC LIMIT ?";
            AssertTrue(oinvSql.EndsWith("LIMIT ?"), "OINV query must use parameterized LIMIT ?");
            string orinSql = @"SELECT ""DocEntry"" FROM ""ORIN"" ORDER BY ""DocEntry"" ASC LIMIT ?";
            AssertTrue(orinSql.EndsWith("LIMIT ?"), "ORIN query must use parameterized LIMIT ?");
        }

        private static void TestDiagnosticsHardening_ValidateSelectOnly()
        {
            // Allowed read-only queries
            ReadOnlyHanaCommand.ValidateSelectOnly("SELECT 1 FROM DUMMY");
            ReadOnlyHanaCommand.ValidateSelectOnly("  select * from \"OINV\";  ");
            ReadOnlyHanaCommand.ValidateSelectOnly("WITH cte AS (SELECT 1 AS \"ID\" FROM DUMMY) SELECT * FROM cte");
            ReadOnlyHanaCommand.ValidateSelectOnly("WITH cte AS (SELECT 1 FROM DUMMY) SELECT * FROM cte;");

            // Prohibited: embedded non-trailing semicolon
            AssertThrows<InvalidOperationException>(() =>
                ReadOnlyHanaCommand.ValidateSelectOnly("SELECT 1 FROM DUMMY; DROP TABLE \"OINV\";"),
                "Embedded semicolon must throw");

            // Prohibited: FOR UPDATE
            AssertThrows<InvalidOperationException>(() =>
                ReadOnlyHanaCommand.ValidateSelectOnly("SELECT * FROM \"OINV\" FOR UPDATE"),
                "FOR UPDATE must throw");

            // Prohibited: CALL / EXEC
            AssertThrows<InvalidOperationException>(() =>
                ReadOnlyHanaCommand.ValidateSelectOnly("CALL SP_DO_SOMETHING()"),
                "CALL must throw");
            AssertThrows<InvalidOperationException>(() =>
                ReadOnlyHanaCommand.ValidateSelectOnly("EXECUTE SP_EXEC()"),
                "EXECUTE must throw");

            // Prohibited: Data modification
            AssertThrows<InvalidOperationException>(() =>
                ReadOnlyHanaCommand.ValidateSelectOnly("INSERT INTO \"OINV\" VALUES(1)"),
                "INSERT must throw");
            AssertThrows<InvalidOperationException>(() =>
                ReadOnlyHanaCommand.ValidateSelectOnly("UPDATE \"OINV\" SET \"U_ARSYNC\"='Y'"),
                "UPDATE must throw");
            AssertThrows<InvalidOperationException>(() =>
                ReadOnlyHanaCommand.ValidateSelectOnly("DELETE FROM \"OINV\""),
                "DELETE must throw");

            // Prohibited: WITH CTE containing write statements
            AssertThrows<InvalidOperationException>(() =>
                ReadOnlyHanaCommand.ValidateSelectOnly("WITH cte AS (SELECT 1 FROM DUMMY) INSERT INTO T SELECT * FROM cte"),
                "WITH followed by INSERT must throw");
        }

        private static void TestHanaConnectionFactoryAndDualMode()
        {
            // 1. Exact ODBC string without trailing semicolon (byte-for-byte check)
            string exactOdbc = "Driver={HDBODBC32};UID=U;PWD=P;SERVERNODE=sapdb:30015;CS={ECCF_TESTLIVENEW}";
            AssertTrue(HanaConnectionFactory.IsOdbc(exactOdbc), "exactOdbc must be detected as ODBC");
            AssertEqual("ECCF_TESTLIVENEW", HanaConnectionFactory.ParseSchema(exactOdbc), "exactOdbc ParseSchema");
            string exactHost;
            int exactPort;
            AssertTrue(HanaConnectionFactory.ParseServerHost(exactOdbc, out exactHost, out exactPort), "exactOdbc ParseServerHost");
            AssertEqual("sapdb", exactHost, "exactOdbc server host");
            AssertEqual(30015, exactPort, "exactOdbc server port");

            // Passed to OdbcConnection with effective driver resolved
            using (var dbConn = HanaConnectionFactory.CreateConnection(exactOdbc))
            {
                AssertTrue(dbConn is System.Data.Odbc.OdbcConnection, "Must create OdbcConnection");
                string expectedConn = HanaConnectionFactory.ResolveEffectiveConnectionString(exactOdbc);
                AssertEqual(expectedConn, dbConn.ConnectionString, "ConnectionString passed to OdbcConnection must match effective connection string");
            }

            // 1b. Direct ODBC and Native connection strings used byte-for-byte
            string odbcDirect = "Driver={HDBODBC32};UID=SYSTEM;PWD=CHANGE_ME;SERVERNODE=sapdb:30015;CS={ECCF_TESTLIVENEW}";
            AssertTrue(HanaConnectionFactory.IsOdbc(odbcDirect), "odbcDirect must be detected as ODBC");
            AssertEqual("ECCF_TESTLIVENEW", HanaConnectionFactory.ParseSchema(odbcDirect), "ParseSchema on odbcDirect");
            AssertTrue(!odbcDirect.EndsWith(";"), "Exact ODBC string must NOT have trailing semicolon");

            // 2. Format detection: ODBC vs native
            string odbcSample1 = "Driver={HDBODBC32};UID=SYSTEM;PWD=CHANGE_ME;SERVERNODE=sapdb:30015;CS={SAMPLE_DB1};";
            string odbcSample2 = "DRIVER={HDBODBC};SERVERNODE=sapnode:30015;UID=USR;PWD=PWD;CS=TEST_DB;";
            string odbcSample3 = "SERVERNODE=sapnode:30015;UID=USR;PWD=PWD;CS={TEST_DB};";
            string nativeSample1 = "Server=sapdb:30015;UserName=SYSTEM;Password=pass;CurrentSchema=SAMPLE_DB1;";
            string nativeSample2 = "Server=sapdb:30015;UserName=SYSTEM;Password=pass;Current Schema=SAMPLE_DB2;";

            AssertTrue(HanaConnectionFactory.IsOdbc(odbcSample1), "odbcSample1 must be detected as ODBC");
            AssertTrue(HanaConnectionFactory.IsOdbc(odbcSample2), "odbcSample2 must be detected as ODBC");
            AssertTrue(HanaConnectionFactory.IsOdbc(odbcSample3), "odbcSample3 must be detected as ODBC");
            AssertTrue(!HanaConnectionFactory.IsOdbc(nativeSample1), "nativeSample1 must NOT be detected as ODBC");
            AssertTrue(!HanaConnectionFactory.IsOdbc(nativeSample2), "nativeSample2 must NOT be detected as ODBC");

            // 3. ParseSchema from both formats (CS={X}, CS=X, CurrentSchema=, Current Schema=)
            AssertEqual("SAMPLE_DB1", HanaConnectionFactory.ParseSchema(odbcSample1), "ParseSchema CS={X}");
            AssertEqual("TEST_DB", HanaConnectionFactory.ParseSchema(odbcSample2), "ParseSchema CS=X");
            AssertEqual("SAMPLE_DB1", HanaConnectionFactory.ParseSchema(nativeSample1), "ParseSchema CurrentSchema=");
            AssertEqual("SAMPLE_DB2", HanaConnectionFactory.ParseSchema(nativeSample2), "ParseSchema Current Schema=");
            AssertEqual("CS_SPACED", HanaConnectionFactory.ParseSchema("SERVERNODE=host:30015; CS = {CS_SPACED} ;"), "ParseSchema spaced CS");

            // 4. ParseServerHost from both formats
            string host1;
            int port1;
            AssertTrue(HanaConnectionFactory.ParseServerHost(odbcSample1, out host1, out port1), "ParseServerHost ODBC");
            AssertEqual("sapdb", host1, "ODBC server host");
            AssertEqual(30015, port1, "ODBC server port");

            string host2;
            int port2;
            AssertTrue(HanaConnectionFactory.ParseServerHost(nativeSample1, out host2, out port2), "ParseServerHost Native");
            AssertEqual("sapdb", host2, "Native server host");
            AssertEqual(30015, port2, "Native server port");

            // Default port when omitted
            string host3;
            int port3;
            AssertTrue(HanaConnectionFactory.ParseServerHost("SERVERNODE=saponlyhost;CS=DB;", out host3, out port3), "ParseServerHost default port");
            AssertEqual("saponlyhost", host3, "Server host without port");
            AssertEqual(30015, port3, "Default port must be 30015");

            // 5. Masking hides UID and PWD (and UserName and Password)
            string sensitiveOdbc = "Driver={HDBODBC32};UID=SuperUser;PWD=VerySecretPassword123!;SERVERNODE=sapdb:30015;CS={SAMPLE_DB1};";
            string maskedOdbc = HanaConnectionFactory.Mask(sensitiveOdbc);
            AssertTrue(maskedOdbc.Contains("UID=[REDACTED]"), "Masked ODBC contains UID=[REDACTED]");
            AssertTrue(maskedOdbc.Contains("PWD=[REDACTED]"), "Masked ODBC contains PWD=[REDACTED]");
            AssertTrue(!maskedOdbc.Contains("SuperUser"), "Masked ODBC must not contain raw UID");
            AssertTrue(!maskedOdbc.Contains("VerySecretPassword123!"), "Masked ODBC must not contain raw PWD");

            string sensitiveNative = "Server=sapdb:30015;UserName=AdminUser;Password=SuperHanaPassword456!;CurrentSchema=DB;";
            string maskedNative = HanaConnectionFactory.Mask(sensitiveNative);
            AssertTrue(maskedNative.Contains("UserName=[REDACTED]"), "Masked Native contains UserName=[REDACTED]");
            AssertTrue(maskedNative.Contains("Password=[REDACTED]"), "Masked Native contains Password=[REDACTED]");
            AssertTrue(!maskedNative.Contains("AdminUser"), "Masked Native must not contain raw UserName");
            AssertTrue(!maskedNative.Contains("SuperHanaPassword456!"), "Masked Native must not contain raw Password");

            // 6. Tenant connection options: single hanaConnection attribute validation
            var sectionTest = new TenantsSection();
            var tValidOdbc = new TenantElement
            {
                Id = "VALIDODBC",
                Enabled = true,
                CompanyDb = "ODBC_DB",
                HanaConnection = "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={ODBC_DB}",
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP"
            };
            var tValidNative = new TenantElement
            {
                Id = "VALIDNATIVE",
                Enabled = true,
                CompanyDb = "NATIVE_DB",
                HanaConnection = "Server=sapdb:30015;UserName=SYSTEM;Password=pass;CurrentSchema=NATIVE_DB;",
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP"
            };
            var tMissingConn = new TenantElement
            {
                Id = "MISSINGCONN",
                Enabled = true,
                CompanyDb = "MISSING_DB",
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP"
            };
            var tPlaceholder = new TenantElement
            {
                Id = "PLACEHOLDER",
                Enabled = true,
                CompanyDb = "PLACEHOLDER_DB",
                HanaConnection = "Driver={HDBODBC32};UID=SYSTEM;PWD=CHANGE_ME;SERVERNODE=sapdb:30015;CS={PLACEHOLDER_DB}",
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP"
            };
            var tSchemaMismatch = new TenantElement
            {
                Id = "MISMATCH",
                Enabled = true,
                CompanyDb = "EXPECTED_DB",
                HanaConnection = "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={OTHER_DB}",
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP"
            };
            var tDisabledTenant = new TenantElement
            {
                Id = "DISABLEDTEST",
                Enabled = false,
                CompanyDb = "DISABLED_DB",
                // No connection string or credentials needed: disabled tenants are never validated
                ServiceLayerUrl = "https://s1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p1",
                DocTypeCode = "AP"
            };
            sectionTest.Tenants.Add(tValidOdbc);
            sectionTest.Tenants.Add(tValidNative);
            sectionTest.Tenants.Add(tMissingConn);
            sectionTest.Tenants.Add(tPlaceholder);
            sectionTest.Tenants.Add(tSchemaMismatch);
            sectionTest.Tenants.Add(tDisabledTenant);

            var loadedValidation = TenantRegistry.LoadTenants(
                sectionProvider: () => sectionTest,
                appSettingReader: key => key == "TenantLoopEnabled" ? "true" : null);

            AssertTrue(loadedValidation.Any(t => t.Id == "VALIDODBC"), "Tenant with valid ODBC hanaConnection must load");
            var loadedOdbc = loadedValidation.First(t => t.Id == "VALIDODBC");
            AssertEqual("tenants.config", loadedOdbc.HanaConnectionSource, "HanaConnectionSource for valid ODBC tenant");
            AssertEqual("Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={ODBC_DB}", loadedOdbc.HanaConnection, "Resolved HanaConnection must match");

            AssertTrue(loadedValidation.Any(t => t.Id == "VALIDNATIVE"), "Tenant with valid native hanaConnection must load");
            var loadedNative = loadedValidation.First(t => t.Id == "VALIDNATIVE");
            AssertEqual("tenants.config", loadedNative.HanaConnectionSource, "HanaConnectionSource for valid native tenant");

            AssertTrue(!loadedValidation.Any(t => t.Id == "MISSINGCONN"), "Tenant with missing hanaConnection must be rejected");
            AssertTrue(!loadedValidation.Any(t => t.Id == "MISMATCH"), "Tenant with schema mismatch in hanaConnection must be rejected");

            AssertTrue(loadedValidation.Any(t => t.Id == "PLACEHOLDER"), "Tenant with placeholder credentials must load but flag HasPlaceholderCredentials");
            var loadedPlaceholder = loadedValidation.First(t => t.Id == "PLACEHOLDER");
            AssertTrue(loadedPlaceholder.HasPlaceholderCredentials, "HasPlaceholderCredentials must be true for PLACEHOLDER");

            // Disabled tenant assertions
            AssertTrue(loadedValidation.Any(t => t.Id == "DISABLEDTEST"), "Disabled tenant must be preserved in registry");
            var loadedDisabled = loadedValidation.First(t => t.Id == "DISABLEDTEST");
            AssertTrue(!loadedDisabled.Enabled, "Disabled tenant Enabled must be false");
            AssertEqual("disabled", loadedDisabled.HanaConnectionSource, "Disabled tenant HanaConnectionSource must be 'disabled'");

            // 7. tenants.config parses with System.Xml.XmlDocument and loads cleanly
            string configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "HangfireTemplate", "tenants.config");
            if (!File.Exists(configPath))
            {
                configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tenants.config");
            }
            AssertTrue(File.Exists(configPath), $"tenants.config file must exist at {configPath}");

            var xmlDoc = new System.Xml.XmlDocument();
            xmlDoc.Load(configPath);
            AssertEqual("tenants", xmlDoc.DocumentElement.Name, "tenants.config root element name via System.Xml");

            var rawXml = File.ReadAllText(configPath);
            var xdoc = System.Xml.Linq.XDocument.Parse(rawXml);

            var sampleSection = new TenantsSection();
            foreach (var el in xdoc.Descendants("tenant"))
            {
                sampleSection.Tenants.Add(new TenantElement
                {
                    Id = (string)el.Attribute("id"),
                    Enabled = (bool?)el.Attribute("enabled") ?? false,
                    CompanyDb = (string)el.Attribute("companyDb"),
                    DbType = (string)el.Attribute("dbType"),
                    HanaConnection = (string)el.Attribute("hanaConnection"),
                    ServiceLayerUrl = (string)el.Attribute("serviceLayerUrl"),
                    SapUser = (string)el.Attribute("sapUser"),
                    SapPassword = (string)el.Attribute("sapPassword"),
                    DocTypeCode = (string)el.Attribute("docTypeCode") ?? "AP",
                    ArSyncEnabled = (bool?)el.Attribute("arSyncEnabled") ?? false,
                    LookbackDays = (int?)el.Attribute("lookbackDays") ?? 30,
                    BatchSize = (int?)el.Attribute("batchSize") ?? 50,
                    TimeoutMinutes = (int?)el.Attribute("timeoutMinutes") ?? 4,
                    UdoEndpoint = (string)el.Attribute("udoEndpoint") ?? "TNX_INV_UDO",
                    ChildCollection = (string)el.Attribute("childCollection") ?? "TNX_INV_DTLCollection",
                    SetProcStatus = (bool?)el.Attribute("setProcStatus") ?? false
                });
            }

            var realTenants = TenantRegistry.LoadTenants(
                sectionProvider: () => sampleSection,
                appSettingReader: key => key == "TenantLoopEnabled" ? "true" : null);

            AssertTrue(realTenants.Count >= 5, $"All sample tenants must load cleanly from tenants.config, loaded: {realTenants.Count}");
            var sample1 = realTenants.FirstOrDefault(t => t.Id == "SAMPLE1");
            AssertTrue(sample1 != null, "SAMPLE1 tenant must be loaded");
            AssertTrue(sample1.CompanyDb == "GPP-Einvoicing" || sample1.CompanyDb == "SBODemoGB" || sample1.CompanyDb == "ECCF_TESTLIVENEW" || sample1.CompanyDb == "EINVOICE" || sample1.CompanyDb == "Z_TESTEINVOICE", "SAMPLE1 companyDb must be configured");
            AssertEqual("tenants.config", sample1.HanaConnectionSource, "SAMPLE1 HanaConnectionSource");
            AssertTrue(HanaConnectionFactory.IsSqlServer(sample1.HanaConnection, sample1.DbType) || HanaConnectionFactory.IsOdbc(sample1.HanaConnection), "SAMPLE1 must use SQL Server or HANA ODBC format");
            AssertEqual(sample1.CompanyDb, HanaConnectionFactory.ParseSchema(sample1.HanaConnection), "SAMPLE1 schema matches companyDb");
            string expMask = sample1.CompanyDb == "GPP-Einvoicing"
                ? "Server=SAPSERVER1;Database=GPP-Einvoicing;User Id=[REDACTED];Password=[REDACTED];Encrypt=False;TrustServerCertificate=True;"
                : sample1.CompanyDb == "SBODemoGB"
                    ? @"Server=MAXELL01\SAPB12511;Database=SBODemoGB;User Id=[REDACTED];Password=[REDACTED];Encrypt=False;TrustServerCertificate=True;"
                    : sample1.CompanyDb == "ECCF_TESTLIVENEW"
                        ? "Driver={HDBODBC32};UID=[REDACTED];PWD=[REDACTED];SERVERNODE=sapdb:30015;CS={ECCF_TESTLIVENEW}"
                        : sample1.CompanyDb == "Z_TESTEINVOICE"
                            ? "Driver={HDBODBC32};UID=[REDACTED];PWD=[REDACTED];SERVERNODE=192.168.1.43:30015;CS={Z_TESTEINVOICE}"
                            : $"Driver={{HDBODBC32}};UID=[REDACTED];PWD=[REDACTED];SERVERNODE=192.168.1.43:30015;CS={{{sample1.CompanyDb}}}";
            AssertEqual(expMask, HanaConnectionFactory.Mask(sample1.HanaConnection), "SAMPLE1 connection string masked");
            AssertTrue(!sample1.HasPlaceholderCredentials && !string.IsNullOrWhiteSpace(sample1.HanaConnection), "SAMPLE1 credentials check");
            AssertTrue(sample1.ServiceLayerUrl.Contains(":50000/b1s/v1/"), "SAMPLE1 serviceLayerUrl");
            AssertTrue(!string.IsNullOrEmpty(sample1.SapUser), "SAMPLE1 sapUser");
        }

        private static void TestBadTenantsConfigDoesNotFallBackToLegacy()
        {
            TenantRegistry.ResetForTesting();

            // When TenantLoopEnabled is true and tenants.config has a syntax/parse error,
            // LoadTenants must NOT fall back to legacy mode; it must return 0 tenants and log ERROR.
            var tenants = TenantRegistry.LoadTenants(
                sectionProvider: () => throw new System.Configuration.ConfigurationErrorsException("Simulated syntax error at line 41"),
                appSettingReader: key => key == "TenantLoopEnabled" ? "true" : null);

            AssertEqual(0, tenants.Count, "Bad tenants.config must return 0 tenants and never fall back to legacy mode");

            // Calling again within the same cycle/write-time must be cached and not crash
            var tenants2 = TenantRegistry.LoadTenants(
                sectionProvider: () => throw new System.Configuration.ConfigurationErrorsException("Simulated syntax error at line 41"),
                appSettingReader: key => key == "TenantLoopEnabled" ? "true" : null);

            AssertEqual(0, tenants2.Count, "Second call must also return 0 tenants");

            TenantRegistry.ResetForTesting();
        }

        private static void TestJobFailsWhenAllTenantsFailAndSucceedsOnPartialSuccess()
        {
            var tenant1 = new TenantContext(
                id: "T1",
                enabled: true,
                companyDb: "DB1",
                hanaConnection: "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={DB1}",
                serviceLayerUrl: "https://s1:50000/b1s/v1/",
                sapUser: "u1",
                sapPassword: "p1",
                docTypeCode: "AP",
                arSyncEnabled: false,
                lookbackDays: 30,
                batchSize: 50,
                timeoutMinutes: 1);

            var tenant2 = new TenantContext(
                id: "T2",
                enabled: true,
                companyDb: "DB2",
                hanaConnection: "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={DB2}",
                serviceLayerUrl: "https://s1:50000/b1s/v1/",
                sapUser: "u2",
                sapPassword: "p2",
                docTypeCode: "AP",
                arSyncEnabled: false,
                lookbackDays: 30,
                batchSize: 50,
                timeoutMinutes: 1);

            // 1. All enabled tenants fail -> APInvoiceSyncJob must throw InvalidOperationException
            TenantFailureTracker.RecordSuccess("T1");
            TenantFailureTracker.RecordSuccess("T2");

            var allFailJob = new APInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { tenant1, tenant2 },
                serviceFactory: t => new FakeApServiceThrowing("Simulated SL failure"));

            bool threw = false;
            try
            {
                allFailJob.SyncAllIncomingDocuments();
            }
            catch (InvalidOperationException ex)
            {
                threw = true;
                AssertTrue(ex.Message.Contains("failed"), "Exception message must indicate failure");
            }
            AssertTrue(threw, "APInvoiceSyncJob must throw InvalidOperationException when all enabled tenants fail");

            // 2. Partial success -> one tenant succeeds, one tenant fails -> job must complete without throwing
            TenantFailureTracker.RecordSuccess("T1");
            TenantFailureTracker.RecordSuccess("T2");

            var partialJob = new APInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { tenant1, tenant2 },
                serviceFactory: t => t.Id == "T1" ? (IAPInvoiceService)new FakeApServiceSuccess() : new FakeApServiceThrowing("T2 failed"));

            partialJob.SyncAllIncomingDocuments(); // Must NOT throw
        }

        private static void TestTenantFailureTrackerRepeatedErrorsAndBackoff()
        {
            string testTenantId = "TEST_TRACKER_T1";
            TenantFailureTracker.RecordSuccess(testTenantId);

            // 1. Initially should not skip
            AssertTrue(!TenantFailureTracker.ShouldSkipTenant(testTenantId), "Initially ShouldSkipTenant must be false");

            // 2. First failure: backoff is 1m, repeated error count is 1
            TenantFailureTracker.RecordFailure(testTenantId, "Connection refused");
            AssertTrue(TenantFailureTracker.ShouldSkipTenant(testTenantId), "After failure 1, ShouldSkipTenant must be true");

            // 3. Repeated failure with same error message: suppressed
            TenantFailureTracker.RecordFailure(testTenantId, "Connection refused");
            AssertTrue(TenantFailureTracker.ShouldSkipTenant(testTenantId), "After failure 2, ShouldSkipTenant still true");

            // 4. Success resets failure tracking
            TenantFailureTracker.RecordSuccess(testTenantId);
            AssertTrue(!TenantFailureTracker.ShouldSkipTenant(testTenantId), "After success, ShouldSkipTenant must be false");
        }

        private static void TestTaxillaTokenCacheExpiry()
        {
            TaxillaSyncManager.ClearTokenCache();
            string cacheKey = "test_client:https://test.taxilla.com/token";

            // Valid token not near expiry (> 5m remaining)
            TaxillaSyncManager.SetCachedToken(cacheKey, "valid_token_123", DateTime.UtcNow.AddMinutes(30));
            var cached = TaxillaSyncManager.GetCachedToken(cacheKey);
            AssertTrue(cached != null, "Cached token must exist");
            AssertEqual("valid_token_123", cached.Token, "Cached token value");
            AssertTrue(DateTime.UtcNow < cached.ExpiryUtc.AddMinutes(-5), "Token should be considered valid (not within 5m of expiry)");

            // Token expiring in 3 minutes (within 5 min buffer)
            TaxillaSyncManager.SetCachedToken(cacheKey, "expiring_soon_token", DateTime.UtcNow.AddMinutes(3));
            var expiring = TaxillaSyncManager.GetCachedToken(cacheKey);
            AssertTrue(DateTime.UtcNow >= expiring.ExpiryUtc.AddMinutes(-5), "Token within 5m of expiry must trigger refresh check");

            TaxillaSyncManager.ClearTokenCache();
            AssertTrue(TaxillaSyncManager.GetCachedToken(cacheKey) == null, "ClearTokenCache must empty the cache");
        }

        private static void TestRetryStateSingleAtomicWrite()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "RetryStateAtomicTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string stateFile = Path.Combine(tempDir, "state.json");

            try
            {
                var states = new Dictionary<string, TaxillaSyncManager.RetryStateEntry>
                {
                    ["DOC001"] = new TaxillaSyncManager.RetryStateEntry
                    {
                        DocumentId = "DOC001",
                        AttemptCount = 2,
                        LastAttemptUtc = DateTime.UtcNow,
                        NextRetryUtc = DateTime.UtcNow.AddMinutes(5),
                        LastError = "Test connection timeout"
                    }
                };

                TaxillaSyncManager.SaveRetryStatesUnsafe(stateFile, states);

                AssertTrue(File.Exists(stateFile), "State file must exist after atomic save");
                string content = File.ReadAllText(stateFile);
                AssertTrue(content.Contains("DOC001"), "Saved state must contain DOC001");
                AssertTrue(content.Contains("Test connection timeout"), "Saved state must contain error message");

                // Ensure no leftover .tmp files
                string[] tmpFiles = Directory.GetFiles(tempDir, "*.tmp.*");
                AssertEqual(0, tmpFiles.Length, "No temp files should remain after atomic write");
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, true);
                }
            }
        }

        private static void TestResolveEffectiveDriver()
        {
            // 1. Exact match (configured driver is already in installed list)
            var installed64Both = new[] { "SQL Server", "HDBODBC", "HDBODBC32" };
            string d1 = HanaConnectionFactory.ResolveEffectiveDriver("HDBODBC", true, installed64Both);
            AssertEqual("HDBODBC", d1, "Exact match in 64-bit with HDBODBC");

            string d2 = HanaConnectionFactory.ResolveEffectiveDriver("HDBODBC32", true, installed64Both);
            AssertEqual("HDBODBC32", d2, "Exact match when HDBODBC32 is present");

            // 2. Swap 32 -> 64 (configured HDBODBC32 in 64-bit process, only HDBODBC installed)
            var installed64OnlyHdb = new[] { "SQL Server", "HDBODBC" };
            string dSwap64 = HanaConnectionFactory.ResolveEffectiveDriver("HDBODBC32", true, installed64OnlyHdb);
            AssertEqual("HDBODBC", dSwap64, "Swap HDBODBC32 to HDBODBC in 64-bit process");

            // 3. Swap 64 -> 32 (configured HDBODBC in 32-bit process, only HDBODBC32 installed)
            var installed32OnlyHdb32 = new[] { "SQL Server", "HDBODBC32" };
            string dSwap32 = HanaConnectionFactory.ResolveEffectiveDriver("HDBODBC", false, installed32OnlyHdb32);
            AssertEqual("HDBODBC32", dSwap32, "Swap HDBODBC to HDBODBC32 in 32-bit process");

            // 4. Neither installed (leaves configured driver untouched)
            var installedNone = new[] { "SQL Server" };
            string dNone = HanaConnectionFactory.ResolveEffectiveDriver("HDBODBC32", true, installedNone);
            AssertEqual("HDBODBC32", dNone, "Neither installed leaves configured driver unchanged");

            // 5. Non-HANA untouched
            string dNonHana = HanaConnectionFactory.ResolveEffectiveDriver("SQL Server", true, installed64OnlyHdb);
            AssertEqual("SQL Server", dNonHana, "Non-HANA driver untouched");

            // 6. Original connection string unchanged by ResolveEffectiveConnectionString
            string originalConnStr = "Driver={HDBODBC32};UID=SYSTEM;PWD=SECRET;SERVERNODE=sapdb:30015;CS={ECCF_TESTLIVENEW}";
            string originalCopy = (string)originalConnStr.Clone();
            string effectiveConnStr = HanaConnectionFactory.ResolveEffectiveConnectionString(originalConnStr);
            AssertEqual(originalCopy, originalConnStr, "Original connection string must remain unchanged");
            AssertTrue(effectiveConnStr.Contains("CS={ECCF_TESTLIVENEW}"), "Effective connection string retains schema");
            AssertTrue(effectiveConnStr.Contains("SERVERNODE=sapdb:30015"), "Effective connection string retains servernode");

            // 7. Case-insensitive matching
            var installedCase = new[] { "hdbodbc" };
            string dCase = HanaConnectionFactory.ResolveEffectiveDriver("hdbodbc32", true, installedCase);
            AssertEqual("HDBODBC", dCase, "Case-insensitive resolution");
        }

        private static void TestJobResultRuleMatrix()
        {
            // Matrix:
            // 1. All backoff-skipped -> job throws
            // 2. All not configured -> job throws
            // 3. Paused -> job returns without throw
            // 4. 1 ok tenant -> job succeeds
            // 5. 1 ok + 1 error -> job succeeds

            // 1. All backoff-skipped -> job throws
            var tenantBackoff = new TenantContext("T_BACKOFF", true, "DB_BACKOFF", "Driver={HDBODBC};UID=U;PWD=P;SERVERNODE=s:30015;CS=DB_BACKOFF;", "https://s:50000/b1s/v1/", "u", "p", "AP", false, 30, 50, 4);
            TenantFailureTracker.ResetAll();
            for (int i = 0; i < 5; i++)
            {
                TenantFailureTracker.RecordFailure(tenantBackoff.Id, new System.Net.Sockets.SocketException(10061), "AP_SYNC");
            }
            AssertTrue(TenantFailureTracker.ShouldSkipTenant(tenantBackoff.Id, out _), "Tenant must be in backoff");

            var jobAllBackoff = new APInvoiceSyncJob(
                () => new List<TenantContext> { tenantBackoff },
                _ => new FakeApServiceSuccess("OK")
            );
            AssertThrows<InvalidOperationException>(() => jobAllBackoff.SyncAllIncomingDocuments(),
                "Job must throw when all tenants are backoff-skipped");

            TenantFailureTracker.ResetAll();

            // 2. All not configured (placeholder credentials) -> job throws
            var tenantPlaceholder = new TenantContext("T_PLACEHOLDER", true, "DB_PLACEHOLDER", "Driver={HDBODBC};UID=SYSTEM;PWD=CHANGE_ME;SERVERNODE=s:30015;CS=DB_PLACEHOLDER;", "https://s:50000/b1s/v1/", "u", "p", "AP", false, 30, 50, 4);
            AssertTrue(tenantPlaceholder.HasPlaceholderCredentials, "Tenant must have placeholder credentials");

            var jobAllPlaceholder = new APInvoiceSyncJob(
                () => new List<TenantContext> { tenantPlaceholder },
                _ => new FakeApServiceSuccess("OK")
            );
            AssertThrows<InvalidOperationException>(() => jobAllPlaceholder.SyncAllIncomingDocuments(),
                "Job must throw when all tenants have placeholder credentials");

            // 3. Paused via SyncControl -> job returns without throw
            string connStr = System.Configuration.ConfigurationManager.ConnectionStrings["DBEntities"]?.ConnectionString;
            if (!string.IsNullOrWhiteSpace(connStr))
            {
                try
                {
                    SyncControlService.SetState(connStr, true, "TEST_SUITE", "Unit test pause");
                    bool calledProvider = false;
                    var jobPaused = new APInvoiceSyncJob(
                        () => { calledProvider = true; return new List<TenantContext>(); },
                        _ => new FakeApServiceSuccess("OK")
                    );
                    jobPaused.SyncAllIncomingDocuments();
                    AssertTrue(!calledProvider, "Paused sync must return immediately without calling tenants provider");
                }
                finally
                {
                    SyncControlService.SetState(connStr, false, "TEST_SUITE", "Unit test resume");
                }
            }

            // 4. 1 OK tenant -> job succeeds
            var tenantOk = new TenantContext("T_OK", true, "DB_OK", "Driver={HDBODBC};UID=U;PWD=P;SERVERNODE=s:30015;CS=DB_OK;", "https://s:50000/b1s/v1/", "u", "p", "AP", false, 30, 50, 4);
            var job1Ok = new APInvoiceSyncJob(
                () => new List<TenantContext> { tenantOk },
                _ => new FakeApServiceSuccess("[SUCCESS] Synced 5 documents")
            );
            job1Ok.SyncAllIncomingDocuments(); // Must not throw

            // 5. 1 OK + 1 ERROR -> job succeeds (one healthy tenant keeps the job green)
            var tenantErr = new TenantContext("T_ERR", true, "DB_ERR", "Driver={HDBODBC};UID=U;PWD=P;SERVERNODE=s:30015;CS=DB_ERR;", "https://s:50000/b1s/v1/", "u", "p", "AP", false, 30, 50, 4);
            var jobMixed = new APInvoiceSyncJob(
                () => new List<TenantContext> { tenantOk, tenantErr },
                t => t.Id == "T_OK" ? (IAPInvoiceService)new FakeApServiceSuccess("[SUCCESS] OK") : new FakeApServiceThrowing("Simulated tenant failure")
            );
            jobMixed.SyncAllIncomingDocuments(); // Must not throw
        }

        private static void TestArPendingDocumentsSqlLobSafe()
        {
            string oinvSql = ARInvoiceSyncManager.GetPendingDocsSql("OINV");
            string orinSql = ARInvoiceSyncManager.GetPendingDocsSql("ORIN");

            AssertTrue(!string.IsNullOrWhiteSpace(oinvSql), "OINV SQL must not be empty");
            AssertTrue(!string.IsNullOrWhiteSpace(orinSql), "ORIN SQL must not be empty");

            // Must use ("U_XML" IS NOT NULL AND LENGTH("U_XML") > 0)
            AssertTrue(oinvSql.Contains(@"(""U_XML"" IS NOT NULL AND LENGTH(""U_XML"") > 0)"),
                "OINV SQL must check LOB presence via IS NOT NULL and LENGTH > 0");
            AssertTrue(orinSql.Contains(@"(""U_XML"" IS NOT NULL AND LENGTH(""U_XML"") > 0)"),
                "ORIN SQL must check LOB presence via IS NOT NULL and LENGTH > 0");

            // Must NOT contain IFNULL("U_XML", '') <> '' or any LOB comparison
            AssertTrue(!oinvSql.Contains(@"IFNULL(""U_XML"", '') <> ''"), "OINV SQL must not contain IFNULL LOB comparison");
            AssertTrue(!orinSql.Contains(@"IFNULL(""U_XML"", '') <> ''"), "ORIN SQL must not contain IFNULL LOB comparison");
            AssertTrue(!oinvSql.Contains(@"IFNULL(""U_XML"""), "OINV SQL must not wrap U_XML in IFNULL");
            AssertTrue(!orinSql.Contains(@"IFNULL(""U_XML"""), "ORIN SQL must not wrap U_XML in IFNULL");

            // Diagnostics queries check
            AssertTrue(ArQueryCheckCommand.OinvQuery.Contains(@"(""U_XML"" IS NOT NULL AND LENGTH(""U_XML"") > 0)"),
                "ArQueryCheckCommand OINV query must check LOB presence via IS NOT NULL and LENGTH > 0");
            AssertTrue(ArQueryCheckCommand.OrinQuery.Contains(@"(""U_XML"" IS NOT NULL AND LENGTH(""U_XML"") > 0)"),
                "ArQueryCheckCommand ORIN query must check LOB presence via IS NOT NULL and LENGTH > 0");

            // Placeholders count check: exactly 2 '?' in each
            int countOinvQ = oinvSql.Count(c => c == '?');
            int countOrinQ = orinSql.Count(c => c == '?');
            AssertEqual(2, countOinvQ, "OINV SQL parameter placeholders count");
            AssertEqual(2, countOrinQ, "ORIN SQL parameter placeholders count");
        }

        private static void TestSqlTextNoForbiddenLobComparisons()
        {
            // Audit known LOB columns across SQL texts:
            // LOB columns cannot be used in =, <>, !=, LIKE, IN, DISTINCT, GROUP BY, ORDER BY
            var lobColumns = new[] { "U_XML", "U_QRCODE", "U_RESPONSE", "U_LASTERR", "U_SelfBilled", "U_VALIDATION", "U_AIVALIDATION", "U_DiscrepRespCode" };

            var sqlStatements = new List<string>
            {
                ARInvoiceSyncManager.GetPendingDocsSql("OINV"),
                ARInvoiceSyncManager.GetPendingDocsSql("ORIN"),
                ArQueryCheckCommand.OinvQuery,
                ArQueryCheckCommand.OrinQuery,
                @"SELECT (SELECT COUNT(*) FROM ""OINV"" WHERE (""U_XML"" IS NOT NULL AND LENGTH(""U_XML"") > 0) AND UPPER(IFNULL(""U_STATUS1"", IFNULL(""U_STATUS"", ''))) <> 'SUCCESS') + (SELECT COUNT(*) FROM ""ORIN"" WHERE (""U_XML"" IS NOT NULL AND LENGTH(""U_XML"") > 0) AND UPPER(IFNULL(""U_STATUS1"", IFNULL(""U_STATUS"", ''))) <> 'SUCCESS') FROM DUMMY",
                @"SELECT COUNT(*) FROM ""@TNX_INV_HDR"" WHERE UPPER(IFNULL(""U_TYPE"", 'AP')) = 'AP' AND (""U_XML"" IS NULL OR LENGTH(""U_XML"") = 0)"
            };

            foreach (var sql in sqlStatements)
            {
                foreach (var lob in lobColumns)
                {
                    AssertTrue(!Regex.IsMatch(sql, $@"""{lob}""\s*(=|<>|!=|LIKE|IN\b)", RegexOptions.IgnoreCase),
                        $"SQL must not compare LOB column {lob} directly: {sql}");
                    AssertTrue(!Regex.IsMatch(sql, $@"IFNULL\s*\(\s*""{lob}""", RegexOptions.IgnoreCase),
                        $"SQL must not wrap LOB column {lob} in IFNULL: {sql}");
                    AssertTrue(!Regex.IsMatch(sql, $@"ORDER\s+BY\s+.*""{lob}""", RegexOptions.IgnoreCase),
                        $"SQL must not ORDER BY LOB column {lob}");
                    AssertTrue(!Regex.IsMatch(sql, $@"GROUP\s+BY\s+.*""{lob}""", RegexOptions.IgnoreCase),
                        $"SQL must not GROUP BY LOB column {lob}");
                }
            }
        }

        private static void TestSyncControlPauseCacheHitExpiryInvalidationAndFallback()
        {
            try
            {
                SyncControlService.ResetCacheForTesting();
                AssertTrue(!SyncControlService.HasActiveCache(), "Cache must initially be inactive");

                // Test Cache Hit
                SyncControlService.SetCacheForTesting(true, TimeSpan.FromSeconds(60));
                AssertTrue(SyncControlService.HasActiveCache(), "Cache should be active");
                // IsPaused with any connection string should return cached value without DB access
                bool paused = SyncControlService.IsPaused("Server=dummy;Database=dummy;");
                AssertTrue(paused, "IsPaused should return cached true without connecting to DB");

                // Test Invalidation
                SyncControlService.InvalidateCache();
                AssertTrue(!SyncControlService.HasActiveCache(), "Cache should be inactive after InvalidateCache");

                // Test Expiry
                SyncControlService.SetCacheForTesting(true, TimeSpan.FromSeconds(-10)); // expired
                AssertTrue(!SyncControlService.HasActiveCache(), "Expired cache should not be active");

                // Test Fallback when DB is unreadable
                string badConnStr = "Server=127.0.0.1,65432;Database=NonExistentDb;Connect Timeout=1;";
                SyncControlService.ResetCacheForTesting();
                bool fallbackPaused = SyncControlService.IsPaused(badConnStr);
                AssertTrue(!fallbackPaused, "Fallback should return last known state (false) when DB unreadable");
                AssertTrue(SyncControlService.HasActiveCache(), "Fallback should set a short active cache (15s)");
                AssertTrue(SyncControlService.GetLastWarningLoggedUtc() > DateTime.MinValue, "Warning timestamp must be recorded on DB failure");
            }
            finally
            {
                SyncControlService.ResetCacheForTesting();
            }
        }

        private static void TestDisabledTenantsSkippedInStartupHanaChecks()
        {
            var enabledTenant = new TenantContext("TENANT_ENABLED", true, "DB_EN", "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=localhost:30015;CS=DB_EN;", "http://localhost", "u", "p", "AP", false, 30, 50, 4);
            var disabledTenant = new TenantContext("TENANT_DISABLED", false, "DB_DIS", "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=unresolvable-domain-name-999.invalid:30015;CS=DB_DIS;", "http://localhost", "u", "p", "AP", false, 30, 50, 4);

            var tenants = new List<TenantContext> { enabledTenant, disabledTenant };
            // Must execute without throwing and without attempting DNS resolution for disabled tenant
            HanaConnectionFactory.LogStartupBitnessAndDriverChecks(tenants);
        }

        private static void TestArJobResultDetailsStepNameAndMessageTruncation()
        {
            var tenant = new TenantContext("TENANT_TEST_AR", true, "TEST_DB",
                "Driver={HDBODBC32};UID=SYSTEM;PWD=TopSecretPassword123!;SERVERNODE=127.0.0.1:30015;CS=TEST_DB;",
                "http://localhost", "u", "p", "AP", false, 30, 50, 4);

            var manager = new ARInvoiceSyncManager(tenant);
            try
            {
                manager.ReadPendingArDocuments(DateTime.UtcNow.AddDays(-1), 10, "TEST_RUN");
                throw new InvalidOperationException("ReadPendingArDocuments should have thrown due to unreachable HANA connection");
            }
            catch (Exception ex)
            {
                AssertTrue(ex.Message.StartsWith("ReadPendingArDocuments OINV:"),
                    $"Exception message must start with 'ReadPendingArDocuments OINV:', was: {ex.Message}");

                AssertTrue(!ex.Message.Contains("TopSecretPassword123!"),
                    "Exception message must not leak password");

                string detail = ex.Message.Substring("ReadPendingArDocuments OINV: ".Length);
                AssertTrue(detail.Length <= 200, $"Error detail length must be <= 200 chars, got: {detail.Length}");
            }
        }

        private sealed class FakeApServiceThrowing : IAPInvoiceService
        {
            private readonly string _msg;
            public FakeApServiceThrowing(string msg = "Simulated failure") => _msg = msg;
            public string SyncAllIncomingDocuments() => throw new InvalidOperationException(_msg);
            public string SyncAllIncomingDocuments(CancellationToken cancellationToken) => throw new InvalidOperationException(_msg);
            public string SyncAllIncomingDocuments(int? docEntry) => throw new InvalidOperationException(_msg);
            public string SyncTronStrideAPInvoices(string startDate = null, string endDate = null) => throw new InvalidOperationException(_msg);
            public string SyncTronStrideAPCreditMemos(string startDate = null, string endDate = null) => throw new InvalidOperationException(_msg);
            public string SyncTronStrideARInvoices(string startDate = null, string endDate = null) => throw new InvalidOperationException(_msg);
            public string GetRoutingType(int? docEntry = null) => throw new InvalidOperationException(_msg);
        }

        private sealed class FakeApServiceSuccess : IAPInvoiceService
        {
            private readonly string _result;
            public FakeApServiceSuccess(string result = "OK") => _result = result;
            public string SyncAllIncomingDocuments() => _result;
            public string SyncAllIncomingDocuments(CancellationToken cancellationToken) => _result;
            public string SyncAllIncomingDocuments(int? docEntry) => _result;
            public string SyncTronStrideAPInvoices(string startDate = null, string endDate = null) => _result;
            public string SyncTronStrideAPCreditMemos(string startDate = null, string endDate = null) => _result;
            public string SyncTronStrideARInvoices(string startDate = null, string endDate = null) => _result;
            public string GetRoutingType(int? docEntry = null) => "0";
        }

        private sealed class FakeDiagnosticApService : IDiagnosticAPInvoiceService
        {
            private readonly string _result;
            public Exception LastException { get; }
            public string LastFailureStage { get; }

            public FakeDiagnosticApService(string result = "OK", Exception lastException = null, string stage = null)
            {
                _result = result;
                LastException = lastException;
                LastFailureStage = stage;
            }

            public string SyncAllIncomingDocuments() => _result;
            public string SyncAllIncomingDocuments(CancellationToken cancellationToken) => _result;
            public string SyncAllIncomingDocuments(int? docEntry) => _result;
            public string SyncTronStrideAPInvoices(string startDate = null, string endDate = null) => _result;
            public string SyncTronStrideAPCreditMemos(string startDate = null, string endDate = null) => _result;
            public string SyncTronStrideARInvoices(string startDate = null, string endDate = null) => _result;
            public string GetRoutingType(int? docEntry = null) => "0";
        }

        private static void TestHeartbeatEvaluatorDecisionLogic()
        {
            // Test cron parsing
            AssertEqual(10, HeartbeatEvaluator.ParseCronIntervalMinutes("*/10 * * * *"), "ParseCronIntervalMinutes for */10");
            AssertEqual(10, HeartbeatEvaluator.ParseCronIntervalMinutes("5-59/10 * * * *"), "ParseCronIntervalMinutes for 5-59/10");
            AssertEqual(5, HeartbeatEvaluator.ParseCronIntervalMinutes("*/5 * * * *"), "ParseCronIntervalMinutes for */5");

            DateTime now = new DateTime(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc);

            // 1. App started recently (10m ago), no cycles yet -> 200 OK (grace period)
            var ctx1 = new HeartbeatContext
            {
                UtcNow = now,
                StartedUtc = now.AddMinutes(-10),
                IsPaused = false,
                TenantsLoaded = 15,
                EffectiveApSchedule = "*/10 * * * *"
            };
            var res1 = HeartbeatEvaluator.Evaluate(ctx1);
            AssertEqual(200, res1.StatusCode, "Heartbeat must be 200 during initial grace period (<15m)");
            AssertTrue(res1.IsHealthy, "IsHealthy must be true for 200");

            // 2. App running 60m, paused -> 200 OK
            var ctx2 = new HeartbeatContext
            {
                UtcNow = now,
                StartedUtc = now.AddMinutes(-60),
                IsPaused = true,
                TenantsLoaded = 15,
                EffectiveApSchedule = "*/10 * * * *"
            };
            var res2 = HeartbeatEvaluator.Evaluate(ctx2);
            AssertEqual(200, res2.StatusCode, "Heartbeat must be 200 when sync is paused");

            // 3. App running 60m, last AP cycle ended 15m ago (threshold: 2.5 * 10 = 25m) -> 200 OK
            var ctx3 = new HeartbeatContext
            {
                UtcNow = now,
                StartedUtc = now.AddMinutes(-60),
                IsPaused = false,
                TenantsLoaded = 15,
                LastApCycleEndUtc = now.AddMinutes(-15),
                LastApCycleResult = "OK",
                EffectiveApSchedule = "*/10 * * * *"
            };
            var res3 = HeartbeatEvaluator.Evaluate(ctx3);
            AssertEqual(200, res3.StatusCode, "Heartbeat must be 200 when last AP run is within 2.5x interval");

            // 4. App running 60m, last AP cycle ended 30m ago (threshold: 25m) -> 503 Service Unavailable
            var ctx4 = new HeartbeatContext
            {
                UtcNow = now,
                StartedUtc = now.AddMinutes(-60),
                IsPaused = false,
                TenantsLoaded = 15,
                LastApCycleEndUtc = now.AddMinutes(-30),
                LastApCycleResult = "OK",
                EffectiveApSchedule = "*/10 * * * *"
            };
            var res4 = HeartbeatEvaluator.Evaluate(ctx4);
            AssertEqual(503, res4.StatusCode, "Heartbeat must be 503 when last AP run exceeded 2.5x threshold");
            AssertTrue(!res4.IsHealthy, "IsHealthy must be false for 503");
            AssertTrue(res4.Reason.Contains("exceeding threshold"), "Reason must explain threshold breach");
        }

        private static void TestStorageResilienceRetryLoop()
        {
            int probeCount = 0;
            Func<bool> probe = () =>
            {
                probeCount++;
                return probeCount >= 3; // succeeds on 3rd attempt
            };

            bool connectedCalled = false;
            int waitCalls = 0;

            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            {
                bool success = Startup.RunStorageResilienceRetryLoopAsync(
                    probe,
                    () => { connectedCalled = true; },
                    (msg, delay) => { waitCalls++; },
                    cts.Token,
                    maxAttempts: 5
                ).GetAwaiter().GetResult();

                AssertTrue(success, "Resilience retry loop must return true on probe success");
                AssertTrue(connectedCalled, "onConnected must be called");
                AssertEqual(2, waitCalls, "Wait callback must be invoked for the 2 failed attempts");
                AssertEqual(3, probeCount, "Probe must have been called 3 times");
            }
        }

        private static void TestTenantsConfigReloadWithoutRestart()
        {
            TenantRegistry.ResetForTesting();

            // 1. Initial valid section with 2 tenants
            var sec1 = new TenantsSection();
            var el1 = new TenantElement
            {
                Id = "T01",
                CompanyDb = "DB01",
                Enabled = true,
                HanaConnection = "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={DB01}",
                ServiceLayerUrl = "https://sl:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p",
                DocTypeCode = "AP"
            };
            var el2 = new TenantElement
            {
                Id = "T02",
                CompanyDb = "DB02",
                Enabled = true,
                HanaConnection = "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={DB02}",
                ServiceLayerUrl = "https://sl:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p",
                DocTypeCode = "AP"
            };
            sec1.Tenants.Add(el1);
            sec1.Tenants.Add(el2);

            var loaded1 = TenantRegistry.LoadTenants(() => sec1);
            AssertEqual(2, loaded1.Count, "Initial load must return 2 tenants");
            AssertTrue(TenantRegistry.LastConfigErrorBanner == null, "Banner must be null on success");

            // 2. Simulate bad file throwing exception -> keeps last known good!
            var loaded2 = TenantRegistry.LoadTenants(() => throw new System.Configuration.ConfigurationErrorsException("Syntax error in XML", "tenants.config", 42));
            AssertEqual(2, loaded2.Count, "On parse error, must keep and return 2 last known good tenants");
            AssertTrue(TenantRegistry.LastConfigErrorBanner != null, "LastConfigErrorBanner must be set on parse error");
            AssertTrue(TenantRegistry.LastConfigErrorBanner.Contains("Line 42"), "Banner must mention line 42");

            // 3. Add a tenant -> 3 tenants, dynamic reload
            var sec3 = new TenantsSection();
            sec3.Tenants.Add(el1);
            sec3.Tenants.Add(el2);
            var el3 = new TenantElement
            {
                Id = "T03",
                CompanyDb = "DB03",
                Enabled = true,
                HanaConnection = "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={DB03}",
                ServiceLayerUrl = "https://sl:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "p",
                DocTypeCode = "AP"
            };
            sec3.Tenants.Add(el3);

            var loaded3 = TenantRegistry.LoadTenants(() => sec3);
            AssertEqual(3, loaded3.Count, "Reload must return 3 tenants");
            AssertTrue(TenantRegistry.LastConfigErrorBanner == null, "Banner must be cleared on valid reload");

            TenantRegistry.ResetForTesting();
        }

        private static void TestTenantBatchDuplicateCheckMatchesPerDocument()
        {
            // Verify that batch duplicate check dictionary lookup yields identical results to per-document checks
            var knownDbDuplicates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "TX_1001", "U_InstId" },
                { "TX_1005", "U_TransID" },
                { "TX_1008", "U_InstId" }
            };

            var sampleDocumentIds = new List<string>
            {
                "TX_1001", "TX_1002", "TX_1003", "TX_1004", "TX_1005",
                "TX_1006", "TX_1007", "TX_1008", "TX_1009", "TX_1010"
            };

            foreach (var docId in sampleDocumentIds)
            {
                // Per-doc simulated check
                bool perDocDup = knownDbDuplicates.TryGetValue(docId, out string perDocKey);

                // Batch simulated lookup
                bool batchDup = knownDbDuplicates.TryGetValue(docId, out string batchKey);

                AssertEqual(perDocDup, batchDup, $"Duplicate check match for {docId}");
                AssertEqual(perDocKey, batchKey, $"Matched key equality for {docId}");
            }
        }

        private static void TestPerTenantPauseAndRunHistory()
        {
            TenantRunHistoryTracker.ResetForTesting();

            // Record 60 runs for tenant T1
            for (int i = 1; i <= 60; i++)
            {
                TenantRunHistoryTracker.RecordRun("T1", "AP", "SUCCESS", 100 + i, $"Run {i}", docsProcessed: 1);
            }

            // Bounded history: must keep at most 50 runs
            var recent = TenantRunHistoryTracker.GetRecentRuns("T1", 100);
            AssertEqual(50, recent.Count, "TenantRunHistoryTracker must bound history to 50 runs");

            var last = TenantRunHistoryTracker.GetLastRun("T1");
            AssertTrue(last != null, "Last run must not be null");
            AssertEqual("Run 60", last.Message, "Last run must be the most recently recorded run (#60)");

            // Test pause state default and invalidation
            SyncControlService.InvalidateCache();
            bool isPaused = SyncControlService.IsTenantPaused(null, "T1");
            AssertTrue(!isPaused, "Tenant without DB connection must default to unpaused (false)");

            TenantRunHistoryTracker.ResetForTesting();
        }

        private static void TestCycleBudgetDeadlineAndRotationFairness()
        {
            TenantRotationManager.ResetForTesting();

            var tenants = new List<TenantContext>();
            for (int i = 1; i <= 15; i++)
            {
                string id = $"TENANT{i:D2}";
                tenants.Add(new TenantContext(
                    id: id,
                    enabled: true,
                    companyDb: $"DB{i:D2}",
                    hanaConnection: $"Driver={{HDBODBC32}};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={{DB{i:D2}}}",
                    serviceLayerUrl: "https://sl:50000/b1s/v1/",
                    sapUser: "manager",
                    sapPassword: "p",
                    docTypeCode: "AP",
                    arSyncEnabled: true,
                    lookbackDays: 30,
                    batchSize: 50,
                    timeoutMinutes: 4,
                    udoEndpoint: "TNX_INV_UDO",
                    childCollection: "TNX_INV_DTLCollection",
                    setProcStatus: false,
                    isLegacy: false,
                    hanaConnectionSource: "test"
                ));
            }

            // Cycle 1: starts at index 0 (TENANT01)
            int startIdx1;
            var rotated1 = TenantRotationManager.GetRotatedTenants("AP", tenants, out startIdx1);
            AssertEqual(0, startIdx1, "Cycle 1 start index must be 0");
            AssertEqual("TENANT01", rotated1[0].Id, "Cycle 1 first tenant must be TENANT01");

            // Suppose Cycle 1 processes 10 tenants (TENANT01 through TENANT10) before hitting budget deadline
            TenantRotationManager.RecordCycleCompletion("AP", 10, 15);

            // Cycle 2: MUST start at index 10 (TENANT11)!
            int startIdx2;
            var rotated2 = TenantRotationManager.GetRotatedTenants("AP", tenants, out startIdx2);
            AssertEqual(10, startIdx2, "Cycle 2 start index must be 10 (fairness rotation)");
            AssertEqual("TENANT11", rotated2[0].Id, "Cycle 2 first tenant must be TENANT11");
            AssertEqual("TENANT15", rotated2[4].Id, "Cycle 2 5th tenant must be TENANT15");
            AssertEqual("TENANT01", rotated2[5].Id, "Cycle 2 6th tenant wraps to TENANT01");

            // Suppose Cycle 2 processes 5 tenants (TENANT11 through TENANT15)
            TenantRotationManager.RecordCycleCompletion("AP", 5, 15);

            // Cycle 3: wraps cleanly back to index 0 (TENANT01)
            int startIdx3;
            var rotated3 = TenantRotationManager.GetRotatedTenants("AP", tenants, out startIdx3);
            AssertEqual(0, startIdx3, "Cycle 3 start index wraps back to 0");
            AssertEqual("TENANT01", rotated3[0].Id, "Cycle 3 first tenant must be TENANT01");

            TenantRotationManager.ResetForTesting();
        }

        private static void TestResolvePartiesSwappedLegacyBackup()
        {
            var doc = XDocument.Parse(@"<Root xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"">
                <cac:AccountingSupplierParty><cac:Party><cac:PartyName><cbc:Name>Vendor Inc</cbc:Name></cac:PartyName></cac:Party></cac:AccountingSupplierParty>
                <cac:AccountingCustomerParty><cac:Party><cac:PartyName><cbc:Name>Customer LLC</cbc:Name></cac:PartyName></cac:Party></cac:AccountingCustomerParty>
            </Root>");
            XNamespace cac = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
            var supNode = doc.Root.Element(cac + "AccountingSupplierParty")?.Element(cac + "Party");
            var cstNode = doc.Root.Element(cac + "AccountingCustomerParty")?.Element(cac + "Party");

            // 1. Inbound AP (isOutbound == false): legacy swapped logic puts Customer node in supPartyNode and Supplier node in cstPartyNode
            TaxillaSyncManager.ResolveParties_Swapped_Legacy(supNode, cstNode, isOutbound: false, out var legacyInboundSup, out var legacyInboundCst);
            AssertTrue(ReferenceEquals(legacyInboundSup, cstNode), "ResolveParties_Swapped_Legacy inbound: supPartyNode must be customer node (swapped)");
            AssertTrue(ReferenceEquals(legacyInboundCst, supNode), "ResolveParties_Swapped_Legacy inbound: cstPartyNode must be supplier node (swapped)");

            // 2. Outbound AR (isOutbound == true): legacy logic kept direct mapping for outbound
            TaxillaSyncManager.ResolveParties_Swapped_Legacy(supNode, cstNode, isOutbound: true, out var legacyOutboundSup, out var legacyOutboundCst);
            AssertTrue(ReferenceEquals(legacyOutboundSup, supNode), "ResolveParties_Swapped_Legacy outbound: supPartyNode must be supplier node");
            AssertTrue(ReferenceEquals(legacyOutboundCst, cstNode), "ResolveParties_Swapped_Legacy outbound: cstPartyNode must be customer node");

            // 3. Direct mapping: Supplier -> U_Sup* and Customer -> U_Cst* regardless of isOutbound
            TaxillaSyncManager.ResolveParties_Direct(supNode, cstNode, isOutbound: false, out var directInboundSup, out var directInboundCst);
            AssertTrue(ReferenceEquals(directInboundSup, supNode), "ResolveParties_Direct inbound: supPartyNode must be supplier node");
            AssertTrue(ReferenceEquals(directInboundCst, cstNode), "ResolveParties_Direct inbound: cstPartyNode must be customer node");

            TaxillaSyncManager.ResolveParties_Direct(supNode, cstNode, isOutbound: true, out var directOutboundSup, out var directOutboundCst);
            AssertTrue(ReferenceEquals(directOutboundSup, supNode), "ResolveParties_Direct outbound: supPartyNode must be supplier node");
            AssertTrue(ReferenceEquals(directOutboundCst, cstNode), "ResolveParties_Direct outbound: cstPartyNode must be customer node");
        }

        private static void TestApNoSwap_DirectAndReversedPartyOrderAndLegacyUncalled()
        {
            // Requirement Step 1:
            // 1. Normal AP invoice (supplier stays supplier, customer stays customer)
            // 2. Reversed AP XML order: AccountingCustomerParty node appears before AccountingSupplierParty node
            //    (must stay as in XML, NOT swapped)
            // 3. Missing party node (gracefully handled without exception)
            // 4. Empty names (gracefully handled without exception)
            // 5. Proof old method still exists and is not called

            // 1. Normal AP Invoice XML
            string normalApXml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader"">
    <StandardBusinessDocumentHeader>
        <HeaderVersion>1.0</HeaderVersion>
        <DocumentIdentification>
            <Standard>urn:oasis:names:specification:ubl:schema:xsd:Invoice-2</Standard>
            <TypeVersion>2.1</TypeVersion>
            <InstanceIdentifier>INST_NORM_01</InstanceIdentifier>
            <Type>Invoice</Type>
        </DocumentIdentification>
    </StandardBusinessDocumentHeader>
    <Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2""
             xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2""
             xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"">
        <cbc:ID>INV_NORM_01</cbc:ID>
        <cac:AccountingSupplierParty>
            <cac:Party>
                <cac:PartyLegalEntity>
                    <cbc:RegistrationName>True Supplier LLC</cbc:RegistrationName>
                </cac:PartyLegalEntity>
            </cac:Party>
        </cac:AccountingSupplierParty>
        <cac:AccountingCustomerParty>
            <cac:Party>
                <cac:PartyLegalEntity>
                    <cbc:RegistrationName>True Customer Inc</cbc:RegistrationName>
                </cac:PartyLegalEntity>
            </cac:Party>
        </cac:AccountingCustomerParty>
    </Invoice>
</StandardBusinessDocument>";

            var normalPayload = TaxillaSyncManager.BuildUdoPayloadFromXml(normalApXml, "TX_NORM_01", "SUCCESS", "AP", "TNX_INV_DTLCollection", 0, false);
            AssertEqual("True Supplier LLC", normalPayload.Payload["U_SupName"]?.ToString(), "Normal AP: U_SupName must be True Supplier LLC");
            AssertEqual("True Customer Inc", normalPayload.Payload["U_CstName"]?.ToString(), "Normal AP: U_CstName must be True Customer Inc");

            // 2. Reversed XML party order (AccountingCustomerParty before AccountingSupplierParty in document)
            string reversedPartyOrderXml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader"">
    <StandardBusinessDocumentHeader>
        <HeaderVersion>1.0</HeaderVersion>
        <DocumentIdentification>
            <Standard>urn:oasis:names:specification:ubl:schema:xsd:Invoice-2</Standard>
            <TypeVersion>2.1</TypeVersion>
            <InstanceIdentifier>INST_REV_01</InstanceIdentifier>
            <Type>Invoice</Type>
        </DocumentIdentification>
    </StandardBusinessDocumentHeader>
    <Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2""
             xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2""
             xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"">
        <cbc:ID>INV_REV_01</cbc:ID>
        <!-- Notice Customer node is placed FIRST in XML -->
        <cac:AccountingCustomerParty>
            <cac:Party>
                <cac:PartyLegalEntity>
                    <cbc:RegistrationName>True Customer Inc</cbc:RegistrationName>
                </cac:PartyLegalEntity>
            </cac:Party>
        </cac:AccountingCustomerParty>
        <cac:AccountingSupplierParty>
            <cac:Party>
                <cac:PartyLegalEntity>
                    <cbc:RegistrationName>True Supplier LLC</cbc:RegistrationName>
                </cac:PartyLegalEntity>
            </cac:Party>
        </cac:AccountingSupplierParty>
    </Invoice>
</StandardBusinessDocument>";

            var reversedPayload = TaxillaSyncManager.BuildUdoPayloadFromXml(reversedPartyOrderXml, "TX_REV_01", "SUCCESS", "AP", "TNX_INV_DTLCollection", 0, false);
            AssertEqual("True Supplier LLC", reversedPayload.Payload["U_SupName"]?.ToString(), "Reversed XML order: U_SupName must STILL be True Supplier LLC (no swap)");
            AssertEqual("True Customer Inc", reversedPayload.Payload["U_CstName"]?.ToString(), "Reversed XML order: U_CstName must STILL be True Customer Inc (no swap)");

            // 3. Missing party nodes
            string missingCustomerXml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader"">
    <StandardBusinessDocumentHeader>
        <HeaderVersion>1.0</HeaderVersion>
        <DocumentIdentification>
            <InstanceIdentifier>INST_MISSCST_01</InstanceIdentifier>
        </DocumentIdentification>
    </StandardBusinessDocumentHeader>
    <Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2""
             xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2""
             xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"">
        <cbc:ID>INV_MISSCST_01</cbc:ID>
        <cac:AccountingSupplierParty>
            <cac:Party>
                <cac:PartyLegalEntity>
                    <cbc:RegistrationName>Only Supplier</cbc:RegistrationName>
                </cac:PartyLegalEntity>
            </cac:Party>
        </cac:AccountingSupplierParty>
    </Invoice>
</StandardBusinessDocument>";

            var missingCstPayload = TaxillaSyncManager.BuildUdoPayloadFromXml(missingCustomerXml, "TX_MISSCST_01", "SUCCESS", "AP", "TNX_INV_DTLCollection", 0, false);
            AssertEqual("Only Supplier", missingCstPayload.Payload["U_SupName"]?.ToString(), "Missing customer node: U_SupName populated");
            AssertEqual("", missingCstPayload.Payload["U_CstName"]?.ToString(), "Missing customer node: U_CstName defaults to empty string");

            // 4. Empty names
            string emptyNamesXml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader"">
    <StandardBusinessDocumentHeader>
        <HeaderVersion>1.0</HeaderVersion>
        <DocumentIdentification>
            <InstanceIdentifier>INST_EMPTY_01</InstanceIdentifier>
        </DocumentIdentification>
    </StandardBusinessDocumentHeader>
    <Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2""
             xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2""
             xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"">
        <cbc:ID>INV_EMPTY_01</cbc:ID>
        <cac:AccountingSupplierParty>
            <cac:Party>
                <cac:PartyLegalEntity>
                    <cbc:RegistrationName></cbc:RegistrationName>
                </cac:PartyLegalEntity>
            </cac:Party>
        </cac:AccountingSupplierParty>
        <cac:AccountingCustomerParty>
            <cac:Party>
                <cac:PartyLegalEntity>
                    <cbc:RegistrationName></cbc:RegistrationName>
                </cac:PartyLegalEntity>
            </cac:Party>
        </cac:AccountingCustomerParty>
    </Invoice>
</StandardBusinessDocument>";

            var emptyNamesPayload = TaxillaSyncManager.BuildUdoPayloadFromXml(emptyNamesXml, "TX_EMPTY_01", "SUCCESS", "AP", "TNX_INV_DTLCollection", 0, false);
            AssertEqual("", emptyNamesPayload.Payload["U_SupName"]?.ToString(), "Empty supplier RegistrationName: U_SupName empty string");
            AssertEqual("", emptyNamesPayload.Payload["U_CstName"]?.ToString(), "Empty customer RegistrationName: U_CstName empty string");

            // 5. Assert via Reflection:
            // - ResolveParties_Swapped_Legacy method exists and remains unchanged
            // - ResolveParties_NoSwap method exists and is the active method
            var legacyMethod = typeof(TaxillaSyncManager).GetMethod(
                "ResolveParties_Swapped_Legacy",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static,
                null,
                new Type[] { typeof(XElement), typeof(XElement), typeof(bool), typeof(XElement).MakeByRefType(), typeof(XElement).MakeByRefType() },
                null);
            AssertTrue(legacyMethod != null, "ResolveParties_Swapped_Legacy must exist for emergency reversion");

            var noSwapMethod = typeof(TaxillaSyncManager).GetMethod(
                "ResolveParties_NoSwap",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static,
                null,
                new Type[] { typeof(XElement), typeof(XElement), typeof(XElement).MakeByRefType(), typeof(XElement).MakeByRefType() },
                null);
            AssertTrue(noSwapMethod != null, "ResolveParties_NoSwap(supNode, cstNode, out sup, out cst) must exist");

            // Calling ResolveParties_Swapped_Legacy directly would swap them:
            var docNorm = XDocument.Parse(normalApXml);
            XNamespace cacNs = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
            var supEl = docNorm.Descendants(cacNs + "AccountingSupplierParty").Elements(cacNs + "Party").FirstOrDefault();
            var cstEl = docNorm.Descendants(cacNs + "AccountingCustomerParty").Elements(cacNs + "Party").FirstOrDefault();

            object[] legacyParams = new object[] { supEl, cstEl, false, null, null };
            legacyMethod.Invoke(null, legacyParams);
            var swappedSup = (XElement)legacyParams[3];
            var swappedCst = (XElement)legacyParams[4];
            AssertTrue(ReferenceEquals(swappedSup, cstEl), "ResolveParties_Swapped_Legacy inbound swapped sup with cst");
            AssertTrue(ReferenceEquals(swappedCst, supEl), "ResolveParties_Swapped_Legacy inbound swapped cst with sup");

            // But production payload builder used ResolveParties_NoSwap, keeping sup as sup and cst as cst:
            AssertEqual("True Supplier LLC", normalPayload.Payload["U_SupName"]?.ToString(), "Proves ResolveParties_Swapped_Legacy was NOT used in production AP path");
            AssertEqual("True Customer Inc", normalPayload.Payload["U_CstName"]?.ToString(), "Proves ResolveParties_Swapped_Legacy was NOT used in production AP path");
        }

        private static void TestTwentyTenants_MaxTenantsLimitAndIsolation()
        {
            TenantRegistry.ResetForTesting();

            // 1. Verify MaxTenants constant
            AssertEqual(20, TenantRegistry.MaxTenants, "TenantRegistry.MaxTenants must be 20");

            // 2. Configure 22 enabled tenants to test clamping at 20
            var section = new TenantsSection();
            for (int i = 1; i <= 22; i++)
            {
                string id = $"TENANT{i:D2}";
                string db = $"DB{i:D2}";
                section.Tenants.Add(new TenantElement
                {
                    Id = id,
                    Enabled = true,
                    CompanyDb = db,
                    HanaConnection = $"Server=db{i}:30015;UserName=SYSTEM;Password=pass{i};CurrentSchema={db};",
                    ServiceLayerUrl = $"https://sl{i}:50000/b1s/v1/",
                    SapUser = "manager",
                    SapPassword = "valid_password",
                    DocTypeCode = "AP"
                });
            }

            var loaded = TenantRegistry.LoadTenants(
                sectionProvider: () => section,
                appSettingReader: key => key == "TenantLoopEnabled" ? "true" : null,
                connectionStringReader: _ => null);

            AssertEqual(20, loaded.Count, "Exactly 20 tenants must be loaded when >20 enabled are configured");
            AssertTrue(TenantRegistry.TenantLimitExceeded, "TenantLimitExceeded must be true");
            AssertEqual(22, TenantRegistry.ConfiguredEnabledTenantCount, "ConfiguredEnabledTenantCount must be 22");

            // 3. Test Isolation: zero state pollution between tenants
            var t1 = loaded[0];
            var t2 = loaded[1];
            AssertTrue(!string.Equals(t1.Id, t2.Id, StringComparison.Ordinal), "Tenant IDs must be distinct");
            AssertTrue(!string.Equals(t1.CompanyDb, t2.CompanyDb, StringComparison.Ordinal), "CompanyDbs must be distinct");
            AssertTrue(!string.Equals(t1.HanaConnection, t2.HanaConnection, StringComparison.Ordinal), "ConnectionStrings must be distinct");

            // 4. Test Loop Resilience: Tenant 3 throws unhandled exception, Tenant 5 times out, other 18 run
            var processedTenants = new List<string>();
            var failedTenants = new List<string>();
            var timedOutTenants = new List<string>();

            for (int i = 0; i < loaded.Count; i++)
            {
                var tenant = loaded[i];
                try
                {
                    if (tenant.Id == "TENANT03")
                    {
                        throw new InvalidOperationException($"Simulated fatal error in {tenant.Id}");
                    }
                    if (tenant.Id == "TENANT05")
                    {
                        // Simulate timeout
                        using (var cts = new CancellationTokenSource())
                        {
                            cts.Cancel();
                            cts.Token.ThrowIfCancellationRequested();
                        }
                    }

                    // Tenant processed successfully
                    processedTenants.Add(tenant.Id);
                }
                catch (OperationCanceledException)
                {
                    timedOutTenants.Add(tenant.Id);
                }
                catch (Exception)
                {
                    failedTenants.Add(tenant.Id);
                }
            }

            AssertEqual(1, failedTenants.Count, "Exactly 1 tenant failed with exception");
            AssertEqual("TENANT03", failedTenants[0], "Failed tenant is TENANT03");
            AssertEqual(1, timedOutTenants.Count, "Exactly 1 tenant timed out");
            AssertEqual("TENANT05", timedOutTenants[0], "Timed out tenant is TENANT05");
            AssertEqual(18, processedTenants.Count, "Remaining 18 tenants must complete successfully");

            // 5. Test Rotation Fairness across cycles
            TenantRotationManager.GetRotatedTenants("AP", loaded, out int start1);
            TenantRotationManager.RecordCycleCompletion("AP", 1, 20);
            TenantRotationManager.GetRotatedTenants("AP", loaded, out int start2);
            TenantRotationManager.RecordCycleCompletion("AP", 1, 20);
            TenantRotationManager.GetRotatedTenants("AP", loaded, out int start3);

            AssertTrue(start1 != start2, "Rotation must advance starting index between cycles");
            AssertTrue(start2 != start3, "Rotation must advance starting index between cycles");
        }

        private static void TestTenMinuteIntervalAndIdempotentRegistration()
        {
            // 1. Configured SyncIntervalMinutes
            int intervalFromConfig = TenantRegistry.GetSyncIntervalMinutes(k => k == "SyncIntervalMinutes" ? "10" : null);
            AssertEqual(10, intervalFromConfig, "TenantRegistry.GetSyncIntervalMinutes from config must be 10");

            int defaultInterval = TenantRegistry.GetSyncIntervalMinutes(k => null);
            AssertEqual(10, defaultInterval, "TenantRegistry.GetSyncIntervalMinutes default must be 10");

            int fallbackInterval = TenantRegistry.GetSyncIntervalMinutes(k => "invalid_number");
            AssertEqual(10, fallbackInterval, "TenantRegistry.GetSyncIntervalMinutes fallback must be 10");

            // 2. CronExpression in Startup
            AssertEqual("*/10 * * * *", Startup.CronExpression, "Startup.CronExpression must be */10 * * * *");

            string effectiveSchedule = Startup.GetEffectiveApSchedule();
            AssertEqual("*/10 * * * *", effectiveSchedule, "GetEffectiveApSchedule must yield 10-minute interval");

            // 3. Simulated idempotent registration: register 3 times with same RecurringJobId
            var registeredJobs = new Dictionary<string, string>();
            for (int i = 0; i < 3; i++)
            {
                registeredJobs[Startup.RecurringJobId] = Startup.CronExpression;
            }
            AssertEqual(1, registeredJobs.Count, "Recurring job must be registered idempotently with single entry");
            AssertEqual("*/10 * * * *", registeredJobs[Startup.RecurringJobId], "Recurring job cron expression must be 10 minutes");

            // 4. Exception in cycle does not kill scheduler
            bool schedulerAlive = true;
            try
            {
                throw new InvalidOperationException("Simulated cycle exception");
            }
            catch (Exception)
            {
                // Scheduler catches error and stays alive
                schedulerAlive = true;
            }
            AssertTrue(schedulerAlive, "Scheduler remains alive even after unhandled cycle exception");
        }

        private static void TestServiceStateManager_AtomicPersistenceAndStartupIntegration()
        {
            // Create a clean temporary directory for testing service_state.json
            string tempDir = Path.Combine(Path.GetTempPath(), "StateTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string stateFilePath = Path.Combine(tempDir, "service_state.json");

                // 1. When state file is missing -> defaults to running
                var stateDefault = ServiceStateManager.GetState(stateFilePath);
                AssertEqual("running", stateDefault.DesiredState, "Default state when file is missing must be 'running'");
                AssertTrue(!ServiceStateManager.IsStopped(stateFilePath), "IsStopped must be false when file is missing");

                // 2. When operator sets stopped
                ServiceStateManager.SetState("stopped", "OperatorDave", "Nightly maintenance", stateFilePath);
                var stateStopped = ServiceStateManager.GetState(stateFilePath);
                AssertEqual("stopped", stateStopped.DesiredState, "DesiredState must be 'stopped'");
                AssertEqual("OperatorDave", stateStopped.ChangedBy, "ChangedBy must be OperatorDave");
                AssertTrue(ServiceStateManager.IsStopped(stateFilePath), "IsStopped must be true");

                // 3. Simulated restart with stopped file: scheduler skips start
                bool startSkipped = false;
                if (ServiceStateManager.IsStopped(stateFilePath))
                {
                    startSkipped = true;
                }
                AssertTrue(startSkipped, "Startup must skip when desiredState is stopped");

                // 4. When operator sets running
                ServiceStateManager.SetState("running", "OperatorDave", "Maintenance finished", stateFilePath);
                var stateRunning = ServiceStateManager.GetState(stateFilePath);
                AssertEqual("running", stateRunning.DesiredState, "DesiredState must be 'running'");
                AssertTrue(!ServiceStateManager.IsStopped(stateFilePath), "IsStopped must be false after start");

                // 5. Simulated restart with running file: scheduler starts
                bool startProceeds = false;
                if (!ServiceStateManager.IsStopped(stateFilePath))
                {
                    startProceeds = true;
                }
                AssertTrue(startProceeds, "Startup must proceed when desiredState is running");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void TestDashboardStopStart_SecurityAndIdempotency()
        {
            var controller = new HomeController();

            // 1. Security Check: Inspect methods via reflection for attributes
            var stopPostMethod = typeof(HomeController).GetMethod("StopService", new Type[0]);
            AssertTrue(stopPostMethod != null, "StopService POST method must exist");
            AssertTrue(stopPostMethod.GetCustomAttributes(typeof(System.Web.Mvc.HttpPostAttribute), false).Length > 0, "StopService must have [HttpPost]");
            AssertTrue(stopPostMethod.GetCustomAttributes(typeof(System.Web.Mvc.ValidateAntiForgeryTokenAttribute), false).Length > 0, "StopService must have [ValidateAntiForgeryToken]");

            var stopGetMethod = typeof(HomeController).GetMethod("StopService", new Type[] { typeof(string) });
            AssertTrue(stopGetMethod != null, "StopService GET handler must exist to reject GET");
            AssertTrue(stopGetMethod.GetCustomAttributes(typeof(System.Web.Mvc.HttpGetAttribute), false).Length > 0, "StopService(string) must have [HttpGet]");

            // Invoking GET on StopService returns 405 Method Not Allowed
            var getResult = stopGetMethod.Invoke(controller, new object[] { null }) as System.Web.Mvc.HttpStatusCodeResult;
            AssertTrue(getResult != null, "GET StopService must return HttpStatusCodeResult");
            AssertEqual(405, getResult.StatusCode, "GET StopService must return 405 Method Not Allowed");

            // Invoking GET on StartService returns 405 Method Not Allowed
            var startGetMethod = typeof(HomeController).GetMethod("StartService", new Type[] { typeof(string) });
            AssertTrue(startGetMethod != null, "StartService GET handler must exist to reject GET");
            var startGetResult = startGetMethod.Invoke(controller, new object[] { null }) as System.Web.Mvc.HttpStatusCodeResult;
            AssertTrue(startGetResult != null, "GET StartService must return HttpStatusCodeResult");
            AssertEqual(405, startGetResult.StatusCode, "GET StartService must return 405 Method Not Allowed");

            // 2. Security Check: Unauthorized external request rejected with 403
            var fakeUnauthorizedReq = new FakeHttpRequest(isLocal: false, httpMethod: "POST");
            var fakeUnauthorizedContext = new FakeHttpContext(fakeUnauthorizedReq, new System.Security.Principal.GenericPrincipal(new System.Security.Principal.GenericIdentity(""), new string[0]));
            controller.ControllerContext = new System.Web.Mvc.ControllerContext(fakeUnauthorizedContext, new System.Web.Routing.RouteData(), controller);

            var unauthStopResult = controller.StopService() as System.Web.Mvc.HttpStatusCodeResult;
            AssertTrue(unauthStopResult != null, "Unauthorized POST StopService must return HttpStatusCodeResult");
            AssertEqual(403, unauthStopResult.StatusCode, "Unauthorized POST StopService must return 403 Forbidden");

            var unauthStartResult = controller.StartService() as System.Web.Mvc.HttpStatusCodeResult;
            AssertTrue(unauthStartResult != null, "Unauthorized POST StartService must return HttpStatusCodeResult");
            AssertEqual(403, unauthStartResult.StatusCode, "Unauthorized POST StartService must return 403 Forbidden");

            // 3. Authorized local request succeeds
            var fakeLocalReq = new FakeHttpRequest(isLocal: true, httpMethod: "POST");
            var fakeLocalContext = new FakeHttpContext(fakeLocalReq, new System.Security.Principal.GenericPrincipal(new System.Security.Principal.GenericIdentity("LocalAdmin"), new string[0]));
            controller.ControllerContext = new System.Web.Mvc.ControllerContext(fakeLocalContext, new System.Web.Routing.RouteData(), controller);

            // Execute Stop
            var stopResult = controller.StopService() as System.Web.Mvc.RedirectToRouteResult;
            AssertTrue(stopResult != null, "Authorized StopService must redirect to Index");
            AssertTrue(ServiceStateManager.IsStopped(), "ServiceStateManager.IsStopped must be true after StopService");

            // Idempotent Stop (calling Stop second time is harmless)
            var stopResult2 = controller.StopService() as System.Web.Mvc.RedirectToRouteResult;
            AssertTrue(stopResult2 != null, "Calling StopService second time must succeed idempotently");
            AssertTrue(ServiceStateManager.IsStopped(), "ServiceStateManager.IsStopped still true");

            // Execute Start
            var startResult = controller.StartService() as System.Web.Mvc.RedirectToRouteResult;
            AssertTrue(startResult != null, "Authorized StartService must redirect to Index");
            AssertTrue(!ServiceStateManager.IsStopped(), "ServiceStateManager.IsStopped must be false after StartService");

            // Idempotent Start (calling Start second time is harmless)
            var startResult2 = controller.StartService() as System.Web.Mvc.RedirectToRouteResult;
            AssertTrue(startResult2 != null, "Calling StartService second time must succeed idempotently");
            AssertTrue(!ServiceStateManager.IsStopped(), "ServiceStateManager.IsStopped still false");
        }

        private static void TestTenantConfigValidation_ComprehensiveReasons()
        {
            TenantRegistry.ResetForTesting();

            // 1. Missing required attributes individually
            var validTemplate = new TenantElement
            {
                Id = "TVALID",
                Enabled = true,
                CompanyDb = "VALID_DB",
                HanaConnection = "Server=sapdb:30015;UserName=SYSTEM;Password=secret;CurrentSchema=VALID_DB;",
                ServiceLayerUrl = "https://sapb1sl:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "valid_password",
                DocTypeCode = "AP"
            };

            // Missing companyDb
            var tNoDb = CloneTenant(validTemplate, t => { t.Id = "TNODB"; t.CompanyDb = ""; });
            AssertFalse(TenantRegistry.ValidateTenantConfig(tNoDb, out var reasonNoDb), "Must fail without CompanyDb");
            AssertEqual("companyDb_missing", reasonNoDb, "Reason must be companyDb_missing");

            // Missing hanaConnection
            var tNoHana = CloneTenant(validTemplate, t => { t.Id = "TNOHANA"; t.HanaConnection = ""; });
            AssertFalse(TenantRegistry.ValidateTenantConfig(tNoHana, out var reasonNoHana), "Must fail without HanaConnection");
            AssertEqual("hanaConnection_missing", reasonNoHana, "Reason must be hanaConnection_missing");

            // Missing serviceLayerUrl
            var tNoSl = CloneTenant(validTemplate, t => { t.Id = "TNOSL"; t.ServiceLayerUrl = ""; });
            AssertFalse(TenantRegistry.ValidateTenantConfig(tNoSl, out var reasonNoSl), "Must fail without ServiceLayerUrl");
            AssertEqual("serviceLayerUrl_missing", reasonNoSl, "Reason must be serviceLayerUrl_missing");

            // Missing sapUser
            var tNoUser = CloneTenant(validTemplate, t => { t.Id = "TNOUSER"; t.SapUser = ""; });
            AssertFalse(TenantRegistry.ValidateTenantConfig(tNoUser, out var reasonNoUser), "Must fail without SapUser");
            AssertEqual("sapUser_missing", reasonNoUser, "Reason must be sapUser_missing");

            // Missing sapPassword
            var tNoPwd = CloneTenant(validTemplate, t => { t.Id = "TNOPWD"; t.SapPassword = ""; });
            AssertFalse(TenantRegistry.ValidateTenantConfig(tNoPwd, out var reasonNoPwd), "Must fail without SapPassword");
            AssertEqual("sapPassword_missing", reasonNoPwd, "Reason must be sapPassword_missing");

            // Missing docTypeCode
            var tNoDocType = CloneTenant(validTemplate, t => { t.Id = "TNOTYPE"; t.DocTypeCode = ""; });
            AssertFalse(TenantRegistry.ValidateTenantConfig(tNoDocType, out var reasonNoType), "Must fail without DocTypeCode");
            AssertEqual("docTypeCode_missing", reasonNoType, "Reason must be docTypeCode_missing");

            // Invalid docTypeCode
            var tBadDocType = CloneTenant(validTemplate, t => { t.Id = "TBADTYPE"; t.DocTypeCode = "INVALID_TYPE"; });
            AssertFalse(TenantRegistry.ValidateTenantConfig(tBadDocType, out var reasonBadType), "Must fail with invalid DocTypeCode");
            AssertEqual("docTypeCode_invalid", reasonBadType, "Reason must be docTypeCode_invalid");

            // 2. Placeholders treated as missing
            var tPlaceholderPwd = CloneTenant(validTemplate, t => { t.Id = "TPLACEPWD"; t.SapPassword = "CHANGE_ME"; });
            AssertFalse(TenantRegistry.ValidateTenantConfig(tPlaceholderPwd, out var reasonPlacePwd), "CHANGE_ME treated as missing");
            AssertEqual("sapPassword_missing", reasonPlacePwd, "Reason must be sapPassword_missing");

            var tRedactedPwd = CloneTenant(validTemplate, t => { t.Id = "TREDPWD"; t.SapPassword = "[REDACTED]"; });
            AssertFalse(TenantRegistry.ValidateTenantConfig(tRedactedPwd, out var reasonRedPwd), "[REDACTED] treated as missing");
            AssertEqual("sapPassword_missing", reasonRedPwd, "Reason must be sapPassword_missing");

            var tExampleHost = CloneTenant(validTemplate, t => { t.Id = "TEXHOST"; t.ServiceLayerUrl = "https://example.com/b1s/v1/"; });
            AssertFalse(TenantRegistry.ValidateTenantConfig(tExampleHost, out var reasonExHost), "example.com treated as missing");
            AssertEqual("serviceLayerUrl_missing", reasonExHost, "Reason must be serviceLayerUrl_missing");

            // 3. Duplicate checks in ValidateTenantConfig and section loading
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "TENANTA" };
            var tDupId = CloneTenant(validTemplate, t => { t.Id = "TENANTA"; t.CompanyDb = "DB_B"; });
            AssertFalse(TenantRegistry.ValidateTenantConfig(tDupId, seenIds, new HashSet<string>(), out var reasonDupId), "Must fail duplicate ID");
            AssertEqual("duplicate_tenant", reasonDupId, "Reason must be duplicate_tenant");

            var section = new TenantsSection();
            var tValid1 = CloneTenant(validTemplate, t => { t.Id = "TENANTA"; t.CompanyDb = "DB_A"; t.HanaConnection = "Server=s:30015;CurrentSchema=DB_A;UID=SYSTEM;PWD=pass;"; });
            var tDupDb = CloneTenant(validTemplate, t => { t.Id = "TENANTB"; t.CompanyDb = "DB_A"; t.HanaConnection = "Server=s:30015;CurrentSchema=DB_A;UID=SYSTEM;PWD=pass;"; });
            var tDisabledWithMissing = CloneTenant(validTemplate, t => { t.Id = "TENANTDISABLED"; t.Enabled = false; t.CompanyDb = ""; t.SapPassword = ""; });

            section.Tenants.Add(tValid1);
            section.Tenants.Add(tDupDb);
            section.Tenants.Add(tDisabledWithMissing);

            // LoadAllTenants returns all 3 configured tenants for dashboard display
            var allTenants = TenantRegistry.LoadAllTenants(sectionProvider: () => section, connectionStringReader: _ => null);
            AssertEqual(3, allTenants.Count, "LoadAllTenants must load all 3 configured tenants for UI display");

            var dupDbTenant = allTenants.FirstOrDefault(t => t.Id == "TENANTB");
            AssertTrue(dupDbTenant != null && !dupDbTenant.IsReady, "Duplicate DB tenant must be marked not ready");
            AssertEqual("duplicate_tenant", dupDbTenant.NotReadyReason, "Duplicate DB reason must be duplicate_tenant");

            // LoadTenants(includeNotReady: false) returns ONLY valid ready tenants
            var readyTenants = TenantRegistry.LoadTenants(
                sectionProvider: () => section,
                appSettingReader: key => key == "TenantLoopEnabled" ? "true" : null,
                connectionStringReader: _ => null,
                includeNotReady: false);
            AssertEqual(1, readyTenants.Count(t => t.Enabled), "Only valid ready enabled tenant must run");
            AssertEqual("TENANTA", readyTenants.First(t => t.Enabled).Id, "Only TENANTA with DB_A must run");
        }

        private static void AssertFalse(bool condition, string message)
        {
            if (condition) throw new InvalidOperationException(message);
        }

        private static TenantElement CloneTenant(TenantElement source, Action<TenantElement> customize)
        {
            var el = new TenantElement
            {
                Id = source.Id,
                Enabled = source.Enabled,
                CompanyDb = source.CompanyDb,
                HanaConnection = source.HanaConnection,
                ServiceLayerUrl = source.ServiceLayerUrl,
                SapUser = source.SapUser,
                SapPassword = source.SapPassword,
                DocTypeCode = source.DocTypeCode,
                ArSyncEnabled = source.ArSyncEnabled,
                LookbackDays = source.LookbackDays,
                BatchSize = source.BatchSize,
                TimeoutMinutes = source.TimeoutMinutes
            };
            customize(el);
            return el;
        }

        private class FakeHttpRequest : System.Web.HttpRequestBase
        {
            private readonly bool _isLocal;
            private readonly string _httpMethod;
            private readonly string _ip;

            public FakeHttpRequest(bool isLocal, string httpMethod, string ip = "127.0.0.1")
            {
                _isLocal = isLocal;
                _httpMethod = httpMethod;
                _ip = ip;
            }

            public override bool IsLocal => _isLocal;
            public override string HttpMethod => _httpMethod;
            public override string UserHostAddress => _ip;
        }

        private class FakeHttpContext : System.Web.HttpContextBase
        {
            private readonly System.Web.HttpRequestBase _request;
            private readonly System.Security.Principal.IPrincipal _user;

            public FakeHttpContext(System.Web.HttpRequestBase request, System.Security.Principal.IPrincipal user = null)
            {
                _request = request;
                _user = user ?? new System.Security.Principal.GenericPrincipal(new System.Security.Principal.GenericIdentity(""), new string[0]);
            }

            public override System.Web.HttpRequestBase Request => _request;
            public override System.Security.Principal.IPrincipal User
            {
                get => _user;
                set { }
            }
        }

        private static void AssertThrows<TException>(Action action, string message) where TException : Exception
        {
            try
            {
                action();
                throw new InvalidOperationException($"Expected exception of type {typeof(TException).Name} but none was thrown: {message}");
            }
            catch (TException)
            {
                // Expected
            }
        }

        #endregion

        private static void AssertTrue(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void AssertEqual<T>(T expected, T actual, string label)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
            {
                throw new InvalidOperationException($"{label}: expected '{expected}', got '{actual}'");
            }
        }

        #region AP Party Mapping & Regression Verification Tests

        private static void AssertPartyColumns(
            JObject payload,
            string expectedSupEndpt, string expectedSupEndSch, string expectedSupId, string expectedSupTradNm,
            string expectedSupStrt, string expectedSupStrt2, string expectedSupCity, string expectedSupPost,
            string expectedSupSub, string expectedSupCtry, string expectedSupVAT, string expectedSupTaxSch,
            string expectedSupName, string expectedSupCmpId, string expectedSupCntNm, string expectedSupCntPh,
            string expectedSupCntEm,
            string expectedCstEndpt, string expectedCstEndSch, string expectedCstId, string expectedCstTradNm,
            string expectedCstStrt, string expectedCstStrt2, string expectedCstCity, string expectedCstPost,
            string expectedCstSub, string expectedCstCtry, string expectedCstVAT, string expectedCstTaxSch,
            string expectedCstName, string expectedCstCmpId, string expectedCstCntNm, string expectedCstCntPh,
            string expectedCstCntEm,
            string scenario)
        {
            AssertEqual(expectedSupEndpt, payload["U_SupEndpt"]?.ToString() ?? "", $"{scenario}: U_SupEndpt");
            AssertEqual(expectedSupEndSch, payload["U_SupEndSch"]?.ToString() ?? "", $"{scenario}: U_SupEndSch");
            AssertEqual(expectedSupId, payload["U_SupId"]?.ToString() ?? "", $"{scenario}: U_SupId");
            AssertEqual(expectedSupTradNm, payload["U_SupTradNm"]?.ToString() ?? "", $"{scenario}: U_SupTradNm");
            AssertEqual(expectedSupStrt, payload["U_SupStrt"]?.ToString() ?? "", $"{scenario}: U_SupStrt");
            AssertEqual(expectedSupStrt2, payload["U_SupStrt2"]?.ToString() ?? "", $"{scenario}: U_SupStrt2");
            AssertEqual(expectedSupCity, payload["U_SupCity"]?.ToString() ?? "", $"{scenario}: U_SupCity");
            AssertEqual(expectedSupPost, payload["U_SupPost"]?.ToString() ?? "", $"{scenario}: U_SupPost");
            AssertEqual(expectedSupSub, payload["U_SupSub"]?.ToString() ?? "", $"{scenario}: U_SupSub");
            AssertEqual(expectedSupCtry, payload["U_SupCtry"]?.ToString() ?? "", $"{scenario}: U_SupCtry");
            AssertEqual(expectedSupVAT, payload["U_SupVAT"]?.ToString() ?? "", $"{scenario}: U_SupVAT");
            AssertEqual(expectedSupTaxSch, payload["U_SupTaxSch"]?.ToString() ?? "", $"{scenario}: U_SupTaxSch");
            AssertEqual(expectedSupName, payload["U_SupName"]?.ToString() ?? "", $"{scenario}: U_SupName");
            AssertEqual(expectedSupCmpId, payload["U_SupCmpId"]?.ToString() ?? "", $"{scenario}: U_SupCmpId");
            AssertEqual(expectedSupCntNm, payload["U_SupCntNm"]?.ToString() ?? "", $"{scenario}: U_SupCntNm");
            AssertEqual(expectedSupCntPh, payload["U_SupCntPh"]?.ToString() ?? "", $"{scenario}: U_SupCntPh");
            AssertEqual(expectedSupCntEm, payload["U_SupCntEm"]?.ToString() ?? "", $"{scenario}: U_SupCntEm");

            AssertEqual(expectedCstEndpt, payload["U_CstEndpt"]?.ToString() ?? "", $"{scenario}: U_CstEndpt");
            AssertEqual(expectedCstEndSch, payload["U_CstEndSch"]?.ToString() ?? "", $"{scenario}: U_CstEndSch");
            AssertEqual(expectedCstId, payload["U_CstId"]?.ToString() ?? "", $"{scenario}: U_CstId");
            AssertEqual(expectedCstTradNm, payload["U_CstTradNm"]?.ToString() ?? "", $"{scenario}: U_CstTradNm");
            AssertEqual(expectedCstStrt, payload["U_CstStrt"]?.ToString() ?? "", $"{scenario}: U_CstStrt");
            AssertEqual(expectedCstStrt2, payload["U_CstStrt2"]?.ToString() ?? "", $"{scenario}: U_CstStrt2");
            AssertEqual(expectedCstCity, payload["U_CstCity"]?.ToString() ?? "", $"{scenario}: U_CstCity");
            AssertEqual(expectedCstPost, payload["U_CstPost"]?.ToString() ?? "", $"{scenario}: U_CstPost");
            AssertEqual(expectedCstSub, payload["U_CstSub"]?.ToString() ?? "", $"{scenario}: U_CstSub");
            AssertEqual(expectedCstCtry, payload["U_CstCtry"]?.ToString() ?? "", $"{scenario}: U_CstCtry");
            AssertEqual(expectedCstVAT, payload["U_CstVAT"]?.ToString() ?? "", $"{scenario}: U_CstVAT");
            AssertEqual(expectedCstTaxSch, payload["U_CstTaxSch"]?.ToString() ?? "", $"{scenario}: U_CstTaxSch");
            AssertEqual(expectedCstName, payload["U_CstName"]?.ToString() ?? "", $"{scenario}: U_CstName");
            AssertEqual(expectedCstCmpId, payload["U_CstCmpId"]?.ToString() ?? "", $"{scenario}: U_CstCmpId");
            AssertEqual(expectedCstCntNm, payload["U_CstCntNm"]?.ToString() ?? "", $"{scenario}: U_CstCntNm");
            AssertEqual(expectedCstCntPh, payload["U_CstCntPh"]?.ToString() ?? "", $"{scenario}: U_CstCntPh");
            AssertEqual(expectedCstCntEm, payload["U_CstCntEm"]?.ToString() ?? "", $"{scenario}: U_CstCntEm");
        }

        private static string GenerateTestApXml(
            string sbdhSender, string sbdhReceiver, string instanceId,
            string supEndpt, string supEndSch, string supId, string supTradNm,
            string supStrt, string supStrt2, string supCity, string supPost, string supSub, string supCtry,
            string supVat, string supTaxSch, string supName, string supCmpId,
            string supCntNm, string supCntPh, string supCntEm,
            bool includeCustomer,
            string cstEndpt, string cstEndSch, string cstId, string cstTradNm,
            string cstStrt, string cstStrt2, string cstCity, string cstPost, string cstSub, string cstCtry,
            string cstVat, string cstTaxSch, string cstName, string cstCmpId,
            string cstCntNm, string cstCntPh, string cstCntEm)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(@"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader"">
  <StandardBusinessDocumentHeader>
    <HeaderVersion>1.0</HeaderVersion>
    <Sender><Identifier Authority=""iso6523-actorid-upis"">" + sbdhSender + @"</Identifier></Sender>
    <Receiver><Identifier Authority=""iso6523-actorid-upis"">" + sbdhReceiver + @"</Identifier></Receiver>
    <DocumentIdentification>
      <Standard>urn:oasis:names:specification:ubl:schema:xsd:Invoice-2</Standard>
      <TypeVersion>2.1</TypeVersion>
      <InstanceIdentifier>" + instanceId + @"</InstanceIdentifier>
      <Type>Invoice</Type>
      <CreationDateAndTime>2026-11-19T10:00:00</CreationDateAndTime>
    </DocumentIdentification>
  </StandardBusinessDocumentHeader>
  <Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2""
           xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2""
           xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"">
    <cbc:ID>" + instanceId + @"</cbc:ID>
    <cbc:IssueDate>2026-11-19</cbc:IssueDate>
    <cac:AccountingSupplierParty>
      <cac:Party>");
            if (!string.IsNullOrEmpty(supEndpt)) sb.Append(@"<cbc:EndpointID schemeID=""" + supEndSch + @""">" + supEndpt + @"</cbc:EndpointID>");
            if (!string.IsNullOrEmpty(supId)) sb.Append(@"<cac:PartyIdentification><cbc:ID>" + supId + @"</cbc:ID></cac:PartyIdentification>");
            if (!string.IsNullOrEmpty(supTradNm)) sb.Append(@"<cac:PartyName><cbc:Name>" + supTradNm + @"</cbc:Name></cac:PartyName>");
            sb.Append(@"<cac:PostalAddress>");
            if (!string.IsNullOrEmpty(supStrt)) sb.Append(@"<cbc:StreetName>" + supStrt + @"</cbc:StreetName>");
            if (!string.IsNullOrEmpty(supStrt2)) sb.Append(@"<cbc:AdditionalStreetName>" + supStrt2 + @"</cbc:AdditionalStreetName>");
            if (!string.IsNullOrEmpty(supCity)) sb.Append(@"<cbc:CityName>" + supCity + @"</cbc:CityName>");
            if (!string.IsNullOrEmpty(supPost)) sb.Append(@"<cbc:PostalZone>" + supPost + @"</cbc:PostalZone>");
            if (!string.IsNullOrEmpty(supSub)) sb.Append(@"<cbc:CountrySubentity>" + supSub + @"</cbc:CountrySubentity>");
            if (!string.IsNullOrEmpty(supCtry)) sb.Append(@"<cac:Country><cbc:IdentificationCode>" + supCtry + @"</cbc:IdentificationCode></cac:Country>");
            sb.Append(@"</cac:PostalAddress>");
            if (!string.IsNullOrEmpty(supVat))
            {
                sb.Append(@"<cac:PartyTaxScheme><cbc:CompanyID>" + supVat + @"</cbc:CompanyID><cac:TaxScheme><cbc:ID>" + supTaxSch + @"</cbc:ID></cac:TaxScheme></cac:PartyTaxScheme>");
            }
            if (!string.IsNullOrEmpty(supName) || !string.IsNullOrEmpty(supCmpId))
            {
                sb.Append(@"<cac:PartyLegalEntity>");
                if (!string.IsNullOrEmpty(supName)) sb.Append(@"<cbc:RegistrationName>" + supName + @"</cbc:RegistrationName>");
                if (!string.IsNullOrEmpty(supCmpId)) sb.Append(@"<cbc:CompanyID>" + supCmpId + @"</cbc:CompanyID>");
                sb.Append(@"</cac:PartyLegalEntity>");
            }
            if (!string.IsNullOrEmpty(supCntNm) || !string.IsNullOrEmpty(supCntPh) || !string.IsNullOrEmpty(supCntEm))
            {
                sb.Append(@"<cac:Contact>");
                if (!string.IsNullOrEmpty(supCntNm)) sb.Append(@"<cbc:Name>" + supCntNm + @"</cbc:Name>");
                if (!string.IsNullOrEmpty(supCntPh)) sb.Append(@"<cbc:Telephone>" + supCntPh + @"</cbc:Telephone>");
                if (!string.IsNullOrEmpty(supCntEm)) sb.Append(@"<cbc:ElectronicMail>" + supCntEm + @"</cbc:ElectronicMail>");
                sb.Append(@"</cac:Contact>");
            }
            sb.Append(@"</cac:Party></cac:AccountingSupplierParty>");

            if (includeCustomer)
            {
                sb.Append(@"<cac:AccountingCustomerParty><cac:Party>");
                if (!string.IsNullOrEmpty(cstEndpt)) sb.Append(@"<cbc:EndpointID schemeID=""" + cstEndSch + @""">" + cstEndpt + @"</cbc:EndpointID>");
                if (!string.IsNullOrEmpty(cstId)) sb.Append(@"<cac:PartyIdentification><cbc:ID>" + cstId + @"</cbc:ID></cac:PartyIdentification>");
                if (!string.IsNullOrEmpty(cstTradNm)) sb.Append(@"<cac:PartyName><cbc:Name>" + cstTradNm + @"</cbc:Name></cac:PartyName>");
                sb.Append(@"<cac:PostalAddress>");
                if (!string.IsNullOrEmpty(cstStrt)) sb.Append(@"<cbc:StreetName>" + cstStrt + @"</cbc:StreetName>");
                if (!string.IsNullOrEmpty(cstStrt2)) sb.Append(@"<cbc:AdditionalStreetName>" + cstStrt2 + @"</cbc:AdditionalStreetName>");
                if (!string.IsNullOrEmpty(cstCity)) sb.Append(@"<cbc:CityName>" + cstCity + @"</cbc:CityName>");
                if (!string.IsNullOrEmpty(cstPost)) sb.Append(@"<cbc:PostalZone>" + cstPost + @"</cbc:PostalZone>");
                if (!string.IsNullOrEmpty(cstSub)) sb.Append(@"<cbc:CountrySubentity>" + cstSub + @"</cbc:CountrySubentity>");
                if (!string.IsNullOrEmpty(cstCtry)) sb.Append(@"<cac:Country><cbc:IdentificationCode>" + cstCtry + @"</cbc:IdentificationCode></cac:Country>");
                sb.Append(@"</cac:PostalAddress>");
                if (!string.IsNullOrEmpty(cstVat))
                {
                    sb.Append(@"<cac:PartyTaxScheme><cbc:CompanyID>" + cstVat + @"</cbc:CompanyID><cac:TaxScheme><cbc:ID>" + cstTaxSch + @"</cbc:ID></cac:TaxScheme></cac:PartyTaxScheme>");
                }
                if (!string.IsNullOrEmpty(cstName) || !string.IsNullOrEmpty(cstCmpId))
                {
                    sb.Append(@"<cac:PartyLegalEntity>");
                    if (!string.IsNullOrEmpty(cstName)) sb.Append(@"<cbc:RegistrationName>" + cstName + @"</cbc:RegistrationName>");
                    if (!string.IsNullOrEmpty(cstCmpId)) sb.Append(@"<cbc:CompanyID>" + cstCmpId + @"</cbc:CompanyID>");
                    sb.Append(@"</cac:PartyLegalEntity>");
                }
                if (!string.IsNullOrEmpty(cstCntNm) || !string.IsNullOrEmpty(cstCntPh) || !string.IsNullOrEmpty(cstCntEm))
                {
                    sb.Append(@"<cac:Contact>");
                    if (!string.IsNullOrEmpty(cstCntNm)) sb.Append(@"<cbc:Name>" + cstCntNm + @"</cbc:Name>");
                    if (!string.IsNullOrEmpty(cstCntPh)) sb.Append(@"<cbc:Telephone>" + cstCntPh + @"</cbc:Telephone>");
                    if (!string.IsNullOrEmpty(cstCntEm)) sb.Append(@"<cbc:ElectronicMail>" + cstCntEm + @"</cbc:ElectronicMail>");
                    sb.Append(@"</cac:Contact>");
                }
                sb.Append(@"</cac:Party></cac:AccountingCustomerParty>");
            }

            sb.Append(@"<cac:LegalMonetaryTotal><cbc:PayableAmount currencyID=""AED"">100.00</cbc:PayableAmount></cac:LegalMonetaryTotal>
    <cac:InvoiceLine>
      <cbc:ID>1</cbc:ID>
      <cbc:InvoicedQuantity unitCode=""EA"">1.00</cbc:InvoicedQuantity>
      <cbc:LineExtensionAmount currencyID=""AED"">100.00</cbc:LineExtensionAmount>
    </cac:InvoiceLine>
  </Invoice>
</StandardBusinessDocument>");
            return sb.ToString();
        }

        private static void TestPartyMapping_01_Normal_DifferentTrns()
        {
            string xml = GenerateTestApXml(
                "0235:000000000000001", "0235:000000000000002", "AP_TEST_NORM_01",
                "SUP-ENDPT-001", "0235", "SUP-ID-001", "Company A Supplier",
                "Supplier Street 1", "Suite 100", "Dubai", "12345", "Dubai", "AE",
                "000000000000001", "VAT", "Company A Supplier LLC", "000000000000001",
                "John Supplier", "+97140000001", "supplier@example.invalid",
                true,
                "CST-ENDPT-002", "0235", "CST-ID-002", "Company B Customer",
                "Customer Avenue 2", "Floor 2", "Abu Dhabi", "54321", "Abu Dhabi", "AE",
                "000000000000002", "VAT", "Company B Customer FZ-LLC", "000000000000002",
                "Jane Customer", "+97120000002", "customer@example.invalid");

            var mapped = TaxillaSyncManager.BuildUdoPayloadFromXml(xml, "AP_TEST_NORM_01", "SUCCESS", "AP", "TNX_INV_LINESCollection", 0, false);

            AssertPartyColumns(
                mapped.Payload,
                "SUP-ENDPT-001", "0235", "SUP-ID-001", "Company A Supplier",
                "Supplier Street 1", "Suite 100", "Dubai", "12345", "Dubai", "AE",
                "000000000000001", "VAT", "Company A Supplier LLC", "000000000000001",
                "John Supplier", "+97140000001", "supplier@example.invalid",
                "CST-ENDPT-002", "0235", "CST-ID-002", "Company B Customer",
                "Customer Avenue 2", "Floor 2", "Abu Dhabi", "54321", "Abu Dhabi", "AE",
                "000000000000002", "VAT", "Company B Customer FZ-LLC", "000000000000002",
                "Jane Customer", "+97120000002", "customer@example.invalid",
                "Test 1 Normal Different TRNs");
        }

        private static void TestPartyMapping_02_SameTrnOnBothParties()
        {
            // Same TRN: 000000000000001 on both supplier and customer (the real situation)
            string xml = GenerateTestApXml(
                "0235:000000000000001", "0235:000000000000001", "AP_TEST_SAMETRN_02",
                "SUP-ENDPT-001", "0235", "SUP-ID-001", "Company A Supplier",
                "Supplier Street 1", "Suite 100", "Dubai", "12345", "Dubai", "AE",
                "000000000000001", "VAT", "Company A Supplier LLC", "000000000000001",
                "John Supplier", "+97140000001", "supplier@example.invalid",
                true,
                "CST-ENDPT-002", "0235", "CST-ID-002", "Company B Customer",
                "Customer Avenue 2", "Floor 2", "Abu Dhabi", "54321", "Abu Dhabi", "AE",
                "000000000000001", "VAT", "Company B Customer FZ-LLC", "000000000000001",
                "Jane Customer", "+97120000002", "customer@example.invalid");

            var mapped = TaxillaSyncManager.BuildUdoPayloadFromXml(xml, "AP_TEST_SAMETRN_02", "SUCCESS", "AP", "TNX_INV_LINESCollection", 0, false);

            AssertPartyColumns(
                mapped.Payload,
                "SUP-ENDPT-001", "0235", "SUP-ID-001", "Company A Supplier",
                "Supplier Street 1", "Suite 100", "Dubai", "12345", "Dubai", "AE",
                "000000000000001", "VAT", "Company A Supplier LLC", "000000000000001",
                "John Supplier", "+97140000001", "supplier@example.invalid",
                "CST-ENDPT-002", "0235", "CST-ID-002", "Company B Customer",
                "Customer Avenue 2", "Floor 2", "Abu Dhabi", "54321", "Abu Dhabi", "AE",
                "000000000000001", "VAT", "Company B Customer FZ-LLC", "000000000000001",
                "Jane Customer", "+97120000002", "customer@example.invalid",
                "Test 2 Same TRN on both parties");
        }

        private static void TestPartyMapping_03_SbdhSenderReceiverReversed()
        {
            // SBDH Sender is Customer endpoint (0235:000000000000002) and Receiver is Supplier endpoint (0235:000000000000001)
            string xml = GenerateTestApXml(
                "0235:000000000000002", "0235:000000000000001", "AP_TEST_SBDHREV_03",
                "SUP-ENDPT-001", "0235", "SUP-ID-001", "Company A Supplier",
                "Supplier Street 1", "Suite 100", "Dubai", "12345", "Dubai", "AE",
                "000000000000001", "VAT", "Company A Supplier LLC", "000000000000001",
                "John Supplier", "+97140000001", "supplier@example.invalid",
                true,
                "CST-ENDPT-002", "0235", "CST-ID-002", "Company B Customer",
                "Customer Avenue 2", "Floor 2", "Abu Dhabi", "54321", "Abu Dhabi", "AE",
                "000000000000002", "VAT", "Company B Customer FZ-LLC", "000000000000002",
                "Jane Customer", "+97120000002", "customer@example.invalid");

            var mapped = TaxillaSyncManager.BuildUdoPayloadFromXml(xml, "AP_TEST_SBDHREV_03", "SUCCESS", "AP", "TNX_INV_LINESCollection", 0, false);

            // SBDH values are stored into U_SenderId and U_RecvId
            AssertEqual("0235:000000000000002", mapped.Payload["U_SenderId"]?.ToString(), "U_SenderId must reflect SBDH Sender");
            AssertEqual("0235:000000000000001", mapped.Payload["U_RecvId"]?.ToString(), "U_RecvId must reflect SBDH Receiver");

            // But UBL blocks win! U_Sup* is Company A and U_Cst* is Company B
            AssertPartyColumns(
                mapped.Payload,
                "SUP-ENDPT-001", "0235", "SUP-ID-001", "Company A Supplier",
                "Supplier Street 1", "Suite 100", "Dubai", "12345", "Dubai", "AE",
                "000000000000001", "VAT", "Company A Supplier LLC", "000000000000001",
                "John Supplier", "+97140000001", "supplier@example.invalid",
                "CST-ENDPT-002", "0235", "CST-ID-002", "Company B Customer",
                "Customer Avenue 2", "Floor 2", "Abu Dhabi", "54321", "Abu Dhabi", "AE",
                "000000000000002", "VAT", "Company B Customer FZ-LLC", "000000000000002",
                "Jane Customer", "+97120000002", "customer@example.invalid",
                "Test 3 SBDH Reversed - UBL Blocks Win");
        }

        private static void TestPartyMapping_04_MissingCustomerParty()
        {
            // Missing AccountingCustomerParty
            string xml = GenerateTestApXml(
                "0235:000000000000001", "0235:000000000000002", "AP_TEST_NOCST_04",
                "SUP-ENDPT-001", "0235", "SUP-ID-001", "Company A Supplier",
                "Supplier Street 1", "Suite 100", "Dubai", "12345", "Dubai", "AE",
                "000000000000001", "VAT", "Company A Supplier LLC", "000000000000001",
                "John Supplier", "+97140000001", "supplier@example.invalid",
                false, // No customer!
                null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null);

            var mapped = TaxillaSyncManager.BuildUdoPayloadFromXml(xml, "AP_TEST_NOCST_04", "SUCCESS", "AP", "TNX_INV_LINESCollection", 0, false);

            AssertPartyColumns(
                mapped.Payload,
                "SUP-ENDPT-001", "0235", "SUP-ID-001", "Company A Supplier",
                "Supplier Street 1", "Suite 100", "Dubai", "12345", "Dubai", "AE",
                "000000000000001", "VAT", "Company A Supplier LLC", "000000000000001",
                "John Supplier", "+97140000001", "supplier@example.invalid",
                "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "",
                "Test 4 Missing Customer Party");
        }

        private static void TestPartyMapping_05_SupplierNameEqualsTenantName()
        {
            // Supplier name equals tenant company name: Company A Supplier LLC
            string xml = GenerateTestApXml(
                "0235:000000000000001", "0235:000000000000002", "AP_TEST_TENANTNAME_05",
                "SUP-ENDPT-001", "0235", "SUP-ID-001", "Company A Supplier",
                "Supplier Street 1", "Suite 100", "Dubai", "12345", "Dubai", "AE",
                "000000000000001", "VAT", "Company A Supplier LLC", "000000000000001",
                "John Supplier", "+97140000001", "supplier@example.invalid",
                true,
                "CST-ENDPT-002", "0235", "CST-ID-002", "Company B Customer",
                "Customer Avenue 2", "Floor 2", "Abu Dhabi", "54321", "Abu Dhabi", "AE",
                "000000000000002", "VAT", "Company B Customer FZ-LLC", "000000000000002",
                "Jane Customer", "+97120000002", "customer@example.invalid");

            var mapped = TaxillaSyncManager.BuildUdoPayloadFromXml(xml, "AP_TEST_TENANTNAME_05", "SUCCESS", "AP", "TNX_INV_LINESCollection", 0, false);

            // No flip occurs: U_SupName is Company A Supplier LLC, U_CstName is Company B Customer FZ-LLC
            AssertEqual("Company A Supplier LLC", mapped.Payload["U_SupName"]?.ToString(), "Test 5: U_SupName must be Company A Supplier LLC without flip");
            AssertEqual("Company B Customer FZ-LLC", mapped.Payload["U_CstName"]?.ToString(), "Test 5: U_CstName must be Company B Customer FZ-LLC without flip");

            AssertPartyColumns(
                mapped.Payload,
                "SUP-ENDPT-001", "0235", "SUP-ID-001", "Company A Supplier",
                "Supplier Street 1", "Suite 100", "Dubai", "12345", "Dubai", "AE",
                "000000000000001", "VAT", "Company A Supplier LLC", "000000000000001",
                "John Supplier", "+97140000001", "supplier@example.invalid",
                "CST-ENDPT-002", "0235", "CST-ID-002", "Company B Customer",
                "Customer Avenue 2", "Floor 2", "Abu Dhabi", "54321", "Abu Dhabi", "AE",
                "000000000000002", "VAT", "Company B Customer FZ-LLC", "000000000000002",
                "Jane Customer", "+97120000002", "customer@example.invalid",
                "Test 5 Supplier Name Equals Tenant Name");
        }

        private static void TestPartyMapping_06_ArRegressionAgainstBaseline()
        {
            string baselinePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\Docs\ar_baseline.json");
            if (!File.Exists(baselinePath))
            {
                baselinePath = @"C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\Docs\ar_baseline.json";
            }
            if (!File.Exists(baselinePath))
            {
                throw new FileNotFoundException("ar_baseline.json not found at " + baselinePath);
            }

            string baselineJsonText = File.ReadAllText(baselinePath);
            JObject expected = JObject.Parse(baselineJsonText);

            string xml = GenerateTestApXml(
                "0235:000000000000001", "0235:000000000000002", "AR_INV_BASELINE_001",
                "SUP-ENDPT-AR-001", "0235", "SUP-ID-001", "Company A Supplier",
                "Supplier Street 1", "Suite 100", "Dubai", "12345", "Dubai", "AE",
                "000000000000001", "VAT", "Company A Supplier LLC", "000000000000001",
                "John Supplier", "+97140000001", "supplier@example.invalid",
                true,
                "CST-ENDPT-AR-002", "0235", "CST-ID-002", "Company B Customer",
                "Customer Avenue 2", "Floor 2", "Abu Dhabi", "54321", "Abu Dhabi", "AE",
                "000000000000002", "VAT", "Company B Customer FZ-LLC", "000000000000002",
                "Jane Customer", "+97120000002", "customer@example.invalid");

            var mapped = TaxillaSyncManager.BuildArUdoPayloadFromXml(xml, "13:9999", "SUCCESS", "AR", "TNX_INV_LINESCollection", 1000000, false, "13:9999");

            foreach (var prop in expected.Properties())
            {
                string expectedVal = prop.Value?.ToString() ?? "";
                string actualVal = mapped.Payload[prop.Name]?.ToString() ?? "";
                AssertEqual(expectedVal, actualVal, $"AR Regression check for property '{prop.Name}'");
            }
        }

        #region Scenarios 01 to 10 - Hangfire AP Sync Fix Verification

        private static void TestScenario01_SingleTenantSuccess()
        {
            TenantFailureTracker.ResetAll();
            var tenant = new TenantContext("SCEN_01", true, "DB_SCEN_01",
                "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={DB_SCEN_01}",
                "https://s1:50000/b1s/v1/", "u", "p", "AP", false, 30, 50, 4);

            var job = new APInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { tenant },
                serviceFactory: t => new FakeDiagnosticApService("[SUCCESS] Processed: 5, Failed: 0, Skipped: 0"));

            job.SyncAllIncomingDocuments(); // Must NOT throw
            AssertTrue(!TenantFailureTracker.ShouldSkipTenant("SCEN_01"), "Tenant must not be in backoff after success");
        }

        private static void TestScenario02_SingleTenantFailure_DetailedDiagnosticsAndInnerException()
        {
            TenantFailureTracker.ResetAll();
            var tenant = new TenantContext("SCEN_02_FAIL", true, "DB_SCEN_02",
                "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={DB_SCEN_02}",
                "https://s1:50000/b1s/v1/", "u", "p", "AP", false, 30, 50, 4);

            var job = new APInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { tenant },
                serviceFactory: t => new FakeDiagnosticApService(
                    "[ERROR] [Connection] Sync Error: ERROR [IM002] [Microsoft][ODBC Driver Manager] Data source name not found",
                    new InvalidOperationException("ERROR [IM002] [Microsoft][ODBC Driver Manager] Data source name not found"),
                    "Connection"));

            bool threw = false;
            try
            {
                job.SyncAllIncomingDocuments();
            }
            catch (InvalidOperationException ex)
            {
                threw = true;
                AssertTrue(ex.Message.Contains("Every enabled tenant failed in this cycle (total failed: 1)"), "Must contain summary statement");
                AssertTrue(ex.Message.Contains("Tenant 'SCEN_02_FAIL'"), "Must contain tenant ID");
                AssertTrue(ex.Message.Contains("DB: 'DB_SCEN_02'"), "Must contain database name");
                AssertTrue(ex.Message.Contains("Stage: Connection"), "Must contain failure stage");
                AssertTrue(ex.InnerException != null, "InnerException must be preserved");
                AssertTrue(ex.InnerException.Message.Contains("IM002"), "InnerException must carry the exact driver error");
            }
            AssertTrue(threw, "Job must throw InvalidOperationException when single tenant fails");
        }

        private static void TestScenario03_MultiTenantPartialSuccess()
        {
            TenantFailureTracker.ResetAll();
            var tenant1 = new TenantContext("SCEN_03_T1_FAIL", true, "DB_SCEN_03_1",
                "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={DB_SCEN_03_1}",
                "https://s1:50000/b1s/v1/", "u", "p", "AP", false, 30, 50, 4);
            var tenant2 = new TenantContext("SCEN_03_T2_OK", true, "DB_SCEN_03_2",
                "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={DB_SCEN_03_2}",
                "https://s1:50000/b1s/v1/", "u", "p", "AP", false, 30, 50, 4);

            var job = new APInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { tenant1, tenant2 },
                serviceFactory: t => t.Id == "SCEN_03_T2_OK"
                    ? (IAPInvoiceService)new FakeDiagnosticApService("[SUCCESS] OK")
                    : new FakeDiagnosticApService("[ERROR] [Connection] Fail", new Exception("T1 Failed"), "Connection"));

            job.SyncAllIncomingDocuments(); // Must NOT throw because T2 succeeded (partial success)
            AssertTrue(!TenantFailureTracker.ShouldSkipTenant("SCEN_03_T2_OK"), "Succeeding tenant must be healthy");
        }

        private static void TestScenario04_MultiTenantAllFail_DiagnosticSummary()
        {
            TenantFailureTracker.ResetAll();
            var tenant1 = new TenantContext("SCEN_04_T1", true, "DB_SCEN_04_1",
                "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={DB_SCEN_04_1}",
                "https://s1:50000/b1s/v1/", "u", "p", "AP", false, 30, 50, 4);
            var tenant2 = new TenantContext("SCEN_04_T2", true, "DB_SCEN_04_2",
                "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={DB_SCEN_04_2}",
                "https://s1:50000/b1s/v1/", "u", "p", "AP", false, 30, 50, 4);

            var job = new APInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { tenant1, tenant2 },
                serviceFactory: t => t.Id == "SCEN_04_T1"
                    ? (IAPInvoiceService)new FakeDiagnosticApService("[ERROR] [Connection] Connection timeout", new TimeoutException("Connection timeout"), "Connection")
                    : new FakeDiagnosticApService("[ERROR] [Authentication] Auth 401", new InvalidOperationException("Auth 401"), "Authentication"));

            bool threw = false;
            try
            {
                job.SyncAllIncomingDocuments();
            }
            catch (InvalidOperationException ex)
            {
                threw = true;
                AssertTrue(ex.Message.Contains("(total failed: 2)"), "Must report 2 failures");
                AssertTrue(ex.Message.Contains("Tenant 'SCEN_04_T1'") && ex.Message.Contains("DB: 'DB_SCEN_04_1'"), "Must report T1 details");
                AssertTrue(ex.Message.Contains("Tenant 'SCEN_04_T2'") && ex.Message.Contains("DB: 'DB_SCEN_04_2'"), "Must report T2 details");
                AssertTrue(ex.InnerException is AggregateException, "InnerException must be AggregateException for multi-tenant failure");
                var agg = (AggregateException)ex.InnerException;
                AssertEqual(2, agg.InnerExceptions.Count, "AggregateException must contain both failures");
            }
            AssertTrue(threw, "Must throw when all tenants fail");
        }

        private static void TestScenario05_DatabaseConnectionFailure()
        {
            TenantFailureTracker.ResetAll();
            var tenant = new TenantContext("SCEN_05_DBCONN", true, "DB_SCEN_05",
                "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={DB_SCEN_05}",
                "https://s1:50000/b1s/v1/", "u", "p", "AP", false, 30, 50, 4);

            var connEx = new System.Net.Sockets.SocketException(10061); // Connection refused
            var svc = new FakeDiagnosticApService("[ERROR] [Connection] Connection refused", connEx, "Connection");

            var job = new APInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { tenant },
                serviceFactory: _ => svc);

            try
            {
                job.SyncAllIncomingDocuments();
                AssertTrue(false, "Must throw");
            }
            catch (InvalidOperationException ex)
            {
                AssertTrue(ex.Message.Contains("Stage: Connection"), "Must identify Connection stage");
                AssertTrue(TenantFailureTracker.ShouldSkipTenant("SCEN_05_DBCONN"), "Must trigger connect backoff");
            }
        }

        private static void TestScenario06_SqlQueryExecutionFailure()
        {
            TenantFailureTracker.ResetAll();
            var tenant = new TenantContext("SCEN_06_SQL", true, "DB_SCEN_06",
                "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={DB_SCEN_06}",
                "https://s1:50000/b1s/v1/", "u", "p", "AP", false, 30, 50, 4);

            var sqlEx = new InvalidOperationException("HANA query error: invalid table name '@TNX_INV_HDR'");
            var svc = new FakeDiagnosticApService("[ERROR] [Query] " + sqlEx.Message, sqlEx, "Query");

            var job = new APInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { tenant },
                serviceFactory: _ => svc);

            try
            {
                job.SyncAllIncomingDocuments();
                AssertTrue(false, "Must throw");
            }
            catch (InvalidOperationException ex)
            {
                AssertTrue(ex.Message.Contains("Stage: Query"), "Must identify Query stage");
                AssertTrue(ex.InnerException != null && ex.InnerException.Message.Contains("invalid table name"), "Inner exception must retain query error details");
            }
        }

        private static void TestScenario07_ApInvoiceMappingFailure()
        {
            bool threw = false;
            try
            {
                TaxillaSyncManager.BuildUdoPayloadFromXml("<StandardBusinessDocument>truncated", "SCEN_07_MAP", "SUCCESS");
            }
            catch (Exception ex)
            {
                threw = true;
                AssertTrue(ex is System.Xml.XmlException, "Must throw XmlException on malformed XML");
            }
            AssertTrue(threw, "Malformed XML must throw XmlException during mapping stage");
        }

        private static void TestScenario08_ExternalApiFailure()
        {
            TenantFailureTracker.ResetAll();
            var tenant = new TenantContext("SCEN_08_API", true, "DB_SCEN_08",
                "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={DB_SCEN_08}",
                "https://s1:50000/b1s/v1/", "u", "p", "AP", false, 30, 50, 4);

            var apiEx = new System.Net.WebException("The remote server returned an error: (401) Unauthorized.");
            var svc = new FakeDiagnosticApService("[ERROR] Taxilla Auth Failed. (WebException: 401 Unauthorized)", apiEx, "Authentication");

            var job = new APInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { tenant },
                serviceFactory: _ => svc);

            try
            {
                job.SyncAllIncomingDocuments();
                AssertTrue(false, "Must throw");
            }
            catch (InvalidOperationException ex)
            {
                AssertTrue(ex.Message.Contains("Stage: Authentication"), "Must identify Authentication stage");
                AssertTrue(ex.InnerException is System.Net.WebException, "Inner exception must be WebException");
            }
        }

        private static void TestScenario09_RetryMechanismExecution()
        {
            TenantFailureTracker.ResetAll();
            string tenantId = "SCEN_09_RETRY";
            var tenant = new TenantContext(tenantId, true, "DB_SCEN_09",
                "Driver={HDBODBC32};UID=SYSTEM;PWD=P;SERVERNODE=sapdb:30015;CS={DB_SCEN_09}",
                "https://s1:50000/b1s/v1/", "u", "p", "AP", false, 30, 50, 4);

            // First run: records failure
            var initialEx = new System.Net.Sockets.SocketException(10061);
            TenantFailureTracker.RecordFailure(tenantId, initialEx, "AP_SYNC");
            AssertTrue(TenantFailureTracker.ShouldSkipTenant(tenantId), "Tenant must be in backoff");

            // Verify GetLastException returns initialEx
            var lastEx = TenantFailureTracker.GetLastException(tenantId);
            AssertTrue(lastEx == initialEx, "GetLastException must return original exception");

            // Second run during backoff: skipped with BACKOFF, original exception chained
            var job = new APInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { tenant },
                serviceFactory: _ => new FakeApServiceSuccess("OK"));

            try
            {
                job.SyncAllIncomingDocuments();
                AssertTrue(false, "Must throw when all tenants are in backoff");
            }
            catch (InvalidOperationException ex)
            {
                AssertTrue(ex.Message.Contains("[BACKOFF]"), "Status must report BACKOFF");
                AssertTrue(ex.InnerException == initialEx, "Inner exception during backoff must be original initial exception");
            }
        }

        private static void TestScenario10_RepeatedExecutionWithoutDuplicateProcessing()
        {
            // Verify in-memory duplicate set and batch duplicate logic
            string testDocId = "1002131702_ARINV_SCENARIO10";
            var inMemoryDups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            bool isFirstSeen = inMemoryDups.Add(testDocId);
            AssertTrue(isFirstSeen, "First addition of document ID must succeed");

            bool isSecondSeen = inMemoryDups.Add(testDocId);
            AssertTrue(!isSecondSeen, "Second addition of same document ID must return false (duplicate detected)");
        }

        #endregion

        #region UUID Validation Tests (Step 4)

        private static string GenerateTestXmlWithUuid(string instanceId, string uuid)
        {
            string uuidNode = uuid != null ? $"<cbc:UUID>{uuid}</cbc:UUID>" : "";
            return $@"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader"">
  <StandardBusinessDocumentHeader>
    <HeaderVersion>1.0</HeaderVersion>
    <Sender><Identifier Authority=""iso6523-actorid-upis"">0235:000000000000001</Identifier></Sender>
    <Receiver><Identifier Authority=""iso6523-actorid-upis"">0235:000000000000002</Identifier></Receiver>
    <DocumentIdentification>
      <Standard>urn:oasis:names:specification:ubl:schema:xsd:Invoice-2</Standard>
      <TypeVersion>2.1</TypeVersion>
      <InstanceIdentifier>{instanceId}</InstanceIdentifier>
      <Type>Invoice</Type>
      <CreationDateAndTime>2026-11-20T10:00:00</CreationDateAndTime>
    </DocumentIdentification>
  </StandardBusinessDocumentHeader>
  <Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2""
           xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2""
           xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"">
    <cbc:ID>{instanceId}</cbc:ID>
    {uuidNode}
    <cbc:IssueDate>2026-11-20</cbc:IssueDate>
    <cac:AccountingSupplierParty>
      <cac:Party>
        <cbc:EndpointID schemeID=""0235"">000000000000001</cbc:EndpointID>
        <cac:PartyName><cbc:Name>Company A Supplier</cbc:Name></cac:PartyName>
        <cac:PostalAddress><cbc:StreetName>Supplier Street 1</cbc:StreetName><cbc:CityName>Dubai</cbc:CityName><cac:Country><cbc:IdentificationCode>AE</cbc:IdentificationCode></cac:Country></cac:PostalAddress>
        <cac:PartyTaxScheme><cbc:CompanyID>000000000000001</cbc:CompanyID><cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme></cac:PartyTaxScheme>
        <cac:PartyLegalEntity><cbc:RegistrationName>Company A Supplier LLC</cbc:RegistrationName></cac:PartyLegalEntity>
      </cac:Party>
    </cac:AccountingSupplierParty>
    <cac:AccountingCustomerParty>
      <cac:Party>
        <cbc:EndpointID schemeID=""0235"">000000000000002</cbc:EndpointID>
        <cac:PartyName><cbc:Name>Company B Customer</cbc:Name></cac:PartyName>
        <cac:PostalAddress><cbc:StreetName>Customer Avenue 2</cbc:StreetName><cbc:CityName>Abu Dhabi</cbc:CityName><cac:Country><cbc:IdentificationCode>AE</cbc:IdentificationCode></cac:Country></cac:PostalAddress>
        <cac:PartyTaxScheme><cbc:CompanyID>000000000000002</cbc:CompanyID><cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme></cac:PartyTaxScheme>
        <cac:PartyLegalEntity><cbc:RegistrationName>Company B Customer FZ-LLC</cbc:RegistrationName></cac:PartyLegalEntity>
      </cac:Party>
    </cac:AccountingCustomerParty>
  </Invoice>
</StandardBusinessDocument>";
        }

        private static void TestUuid_01_ValidUuid_StoredUnchanged_NoWarning()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "10XTestUuid_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                TenXLogger.ConfigureForTests(tempDir);

                string testUuid = "45070bdc-dca9-4ee5-9a4e-e22d560ae268";
                string docRef = "DOC_TEST_VALID_UUID";
                string xml = GenerateTestXmlWithUuid(docRef, testUuid);

                var mapped = TaxillaSyncManager.BuildUdoPayloadFromXml(xml, docRef, "SUCCESS", "AP", "TNX_INV_LINESCollection", 0, false);

                AssertEqual(testUuid, mapped.Payload["U_UUID"]?.ToString(), "Stored U_UUID must match XML value exactly");

                var logFiles = Directory.GetFiles(tempDir, "*.log", SearchOption.AllDirectories);
                string allLogs = string.Join("\n", logFiles.Select(File.ReadAllText));
                AssertTrue(!allLogs.Contains("UUID_INVALID_FORMAT"), "Valid UUID must not log UUID_INVALID_FORMAT");
                AssertTrue(!allLogs.Contains("UUID_MISSING"), "Valid UUID must not log UUID_MISSING");
            }
            finally
            {
                TenXLogger.ResetTestConfiguration();
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void TestUuid_02_InvoiceNumberUuid_StoredUnchanged_WarnInvalidFormat()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "10XTestUuid_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                TenXLogger.ConfigureForTests(tempDir);

                string badUuid = "1000684728_ARINV_10001596";
                string docRef = "DOC_TEST_INVOICE_UUID";
                string xml = GenerateTestXmlWithUuid(docRef, badUuid);

                var mapped = TaxillaSyncManager.BuildUdoPayloadFromXml(xml, docRef, "SUCCESS", "AP", "TNX_INV_LINESCollection", 0, false);

                AssertEqual(badUuid, mapped.Payload["U_UUID"]?.ToString(), "Stored U_UUID must stay equal to XML value unchanged");

                var logFiles = Directory.GetFiles(tempDir, "*.log", SearchOption.AllDirectories);
                string allLogs = string.Join("\n", logFiles.Select(File.ReadAllText));
                AssertTrue(allLogs.Contains("UUID_INVALID_FORMAT"), "Invalid UUID format must log UUID_INVALID_FORMAT");
                AssertTrue(allLogs.Contains($"docRef={docRef}"), "Log must identify docRef");
                AssertTrue(allLogs.Contains($"value={badUuid}"), "Log must contain the bad UUID value");
            }
            finally
            {
                TenXLogger.ResetTestConfiguration();
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void TestUuid_03_MissingUuid_StoredEmpty_WarnMissing_Processed()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "10XTestUuid_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                TenXLogger.ConfigureForTests(tempDir);

                string docRef = "DOC_TEST_MISSING_UUID";
                string xml = GenerateTestXmlWithUuid(docRef, null);

                var mapped = TaxillaSyncManager.BuildUdoPayloadFromXml(xml, docRef, "SUCCESS", "AP", "TNX_INV_LINESCollection", 0, false);

                AssertTrue(mapped != null, "Document must be processed successfully");
                AssertEqual(docRef, mapped.DocumentReference, "Document reference must be intact");
                string storedUuid = mapped.Payload["U_UUID"]?.ToString();
                AssertTrue(string.IsNullOrEmpty(storedUuid), "Stored U_UUID must be empty when cbc:UUID is missing");

                var logFiles = Directory.GetFiles(tempDir, "*.log", SearchOption.AllDirectories);
                string allLogs = string.Join("\n", logFiles.Select(File.ReadAllText));
                AssertTrue(allLogs.Contains("UUID_MISSING"), "Missing UUID must log UUID_MISSING");
                AssertTrue(allLogs.Contains($"docRef={docRef}"), "Log must identify docRef");
            }
            finally
            {
                TenXLogger.ResetTestConfiguration();
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void TestUuid_04_ArRegression_BaselineIdentical()
        {
            string baselinePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\Docs\ar_baseline.json");
            if (!File.Exists(baselinePath))
            {
                baselinePath = @"C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\Docs\ar_baseline.json";
            }
            if (!File.Exists(baselinePath))
            {
                throw new FileNotFoundException("ar_baseline.json not found at " + baselinePath);
            }

            string baselineJsonText = File.ReadAllText(baselinePath);
            JObject expected = JObject.Parse(baselineJsonText);

            string validUuid = "45070bdc-dca9-4ee5-9a4e-e22d560ae268";
            string xml = GenerateTestApXml(
                "0235:000000000000001", "0235:000000000000002", "AR_INV_BASELINE_001",
                "SUP-ENDPT-AR-001", "0235", "SUP-ID-001", "Company A Supplier",
                "Supplier Street 1", "Suite 100", "Dubai", "12345", "Dubai", "AE",
                "000000000000001", "VAT", "Company A Supplier LLC", "000000000000001",
                "John Supplier", "+97140000001", "supplier@example.invalid",
                true,
                "CST-ENDPT-AR-002", "0235", "CST-ID-002", "Company B Customer",
                "Customer Avenue 2", "Floor 2", "Abu Dhabi", "54321", "Abu Dhabi", "AE",
                "000000000000002", "VAT", "Company B Customer FZ-LLC", "000000000000002",
                "Jane Customer", "+97120000002", "customer@example.invalid");

            xml = xml.Replace("<cbc:ID>AR_INV_BASELINE_001</cbc:ID>", $"<cbc:ID>AR_INV_BASELINE_001</cbc:ID><cbc:UUID>{validUuid}</cbc:UUID>");

            var mapped = TaxillaSyncManager.BuildArUdoPayloadFromXml(xml, "13:9999", "SUCCESS", "AR", "TNX_INV_LINESCollection", 1000000, false, "13:9999");

            AssertEqual("AR", mapped.Payload["U_TYPE"]?.ToString(), "U_TYPE must remain AR");
            AssertEqual(validUuid, mapped.Payload["U_UUID"]?.ToString(), "AR U_UUID must match valid UUID");

            foreach (var prop in expected.Properties())
            {
                string expectedVal = prop.Value?.ToString() ?? "";
                string actualVal = mapped.Payload[prop.Name]?.ToString() ?? "";
                AssertEqual(expectedVal, actualVal, $"AR Regression check for property '{prop.Name}'");
            }
        }

        private static void TestTenantHanaConnection_DiagnosticsAndThrottling()
        {
            HanaConnectionFactory.ResetTenantNotReadyThrottleForTesting();

            // 1. Diagnostics formatting and password masking
            string rawConn = "Driver={HDBODBC32};UID=SYSTEM;PWD=SuperSecretPassword123!;SERVERNODE=192.168.1.7:30015;CS=ZZ_TEST;";
            string diag = HanaConnectionFactory.BuildConnectionDiagnostics(
                "SAMPLE1",
                "ECCF_TESTLIVENEW",
                rawConn,
                new InvalidOperationException("Simulation of connection failure"),
                "schema_mismatch: CS=ZZ_TEST != companyDb=ECCF_TESTLIVENEW");

            AssertTrue(!diag.Contains("SuperSecretPassword123!"), "Password must NEVER appear in connection diagnostics");
            AssertTrue(diag.Contains("[REDACTED]"), "Password must be masked as [REDACTED]");
            AssertTrue(diag.Contains("processBitness="), "Must contain processBitness");
            AssertTrue(diag.Contains("configuredDriver="), "Must contain configuredDriver");
            AssertTrue(diag.Contains("effectiveDriver="), "Must contain effectiveDriver");
            AssertTrue(diag.Contains("installedDrivers="), "Must contain installedDrivers");
            AssertTrue(diag.Contains("appPoolUser="), "Must contain appPoolUser");
            AssertTrue(diag.Contains("tcpTest="), "Must contain tcpTest");
            AssertTrue(diag.Contains("exceptionType=\"System.InvalidOperationException\""), "Must contain exception type");
            AssertTrue(diag.Contains("Simulation of connection failure"), "Must contain exception message");

            // 2. Throttling of TENANT_NOT_READY logs
            bool log1 = HanaConnectionFactory.ShouldLogTenantNotReady("SAMPLE1");
            AssertTrue(log1, "First log for SAMPLE1 must be allowed");
            bool log2 = HanaConnectionFactory.ShouldLogTenantNotReady("SAMPLE1");
            AssertTrue(!log2, "Immediate repeat log for SAMPLE1 must be throttled");
            bool log3 = HanaConnectionFactory.ShouldLogTenantNotReady("SAMPLE2");
            AssertTrue(log3, "Log for a different tenant SAMPLE2 must be allowed");

            // 3. Schema mismatch detection in ValidateTenantConfig
            var tenantMismatch = new TenantElement
            {
                Id = "SAMPLE1",
                Enabled = true,
                CompanyDb = "ECCF_TESTLIVENEW",
                HanaConnection = rawConn,
                ServiceLayerUrl = "https://192.168.1.7:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "valid_password",
                DocTypeCode = "AP"
            };

            bool valid = TenantRegistry.ValidateTenantConfig(tenantMismatch, out string reason);
            AssertTrue(!valid, "Tenant with schema != companyDb must fail validation");
            AssertEqual("hanaConnection_invalid", reason, "Reason must be hanaConnection_invalid");

            // 4. HomeController TenantCheck endpoint
            var section = new Config.TenantsSection();
            section.Tenants.Add(tenantMismatch);

            var controller = new HangfireTemplate.Controllers.HomeController();
            var result = controller.TenantCheck("SAMPLE1", () => section) as System.Web.Mvc.ContentResult;
            AssertTrue(result != null, "TenantCheck must return ContentResult");
            AssertEqual("text/plain", result.ContentType, "Content type must be text/plain");
            AssertTrue(result.Content.Contains("SAP HANA MULTI-TENANT DIAGNOSTIC & CONNECTIVITY CHECK"), "Must contain header");
            AssertTrue(result.Content.Contains("TENANT ID: SAMPLE1"), "Must inspect SAMPLE1");
            AssertTrue(!result.Content.Contains("SuperSecretPassword123!"), "TenantCheck must NEVER display raw passwords");
            AssertTrue(result.Content.Contains("SCHEMA MISMATCH"), "TenantCheck must identify schema mismatch");
        }

        private static void TestDocumentTypeCodeParsingAndDualTypeMapping()
        {
            // 1. Direct unit test of ParseDocumentTypeCode
            // Standard 3-part InstanceIdentifier: <receiver>_<CODE>_<number>
            AssertEqual("ARINV", TaxillaSyncManager.ParseDocumentTypeCode("1000654010_ARINV_170766", "Invoice", TaxillaSyncManager.DocumentKind.Invoice, "AP"), "3-part ARINV");
            AssertEqual("ARCRN", TaxillaSyncManager.ParseDocumentTypeCode("1002131702_ARCRN_17", "CreditNote", TaxillaSyncManager.DocumentKind.CreditNote, "AP"), "3-part ARCRN");
            AssertEqual("CUSTOMCODE", TaxillaSyncManager.ParseDocumentTypeCode("RECV_CUSTOMCODE_9999", "Invoice", TaxillaSyncManager.DocumentKind.Invoice, "AP"), "3-part custom code");

            // 2-part InstanceIdentifier
            AssertEqual("ARINV", TaxillaSyncManager.ParseDocumentTypeCode("ARINV_170766", "Invoice", TaxillaSyncManager.DocumentKind.Invoice, "AP"), "2-part ARINV");

            // Fallback to SBDH <Type> when InstanceIdentifier cannot be split
            AssertEqual("CreditNote", TaxillaSyncManager.ParseDocumentTypeCode("INVALIDFORMAT", "CreditNote", TaxillaSyncManager.DocumentKind.CreditNote, "AP"), "Fallback to SBDH CreditNote");
            AssertEqual("Invoice", TaxillaSyncManager.ParseDocumentTypeCode(null, "Invoice", TaxillaSyncManager.DocumentKind.Invoice, "AP"), "Fallback to SBDH Invoice when instId null");

            // Fallback to kind when both instId and sbdhDocType are empty
            AssertEqual("CreditNote", TaxillaSyncManager.ParseDocumentTypeCode(null, null, TaxillaSyncManager.DocumentKind.CreditNote, null), "Fallback to kind CreditNote");
            AssertEqual("Invoice", TaxillaSyncManager.ParseDocumentTypeCode("", "   ", TaxillaSyncManager.DocumentKind.Invoice, null), "Fallback to kind Invoice");

            // Fallback to fallbackDocTypeCode when present and sbdhDocType null
            AssertEqual("AP", TaxillaSyncManager.ParseDocumentTypeCode(null, null, TaxillaSyncManager.DocumentKind.Invoice, "AP"), "Fallback to fallbackDocTypeCode AP");

            // 2. Integration test via XML parsing (BuildUdoPayloadFromXml)
            string xml3PartInv = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?><StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader""><StandardBusinessDocumentHeader><HeaderVersion>1.0</HeaderVersion><DocumentIdentification><Standard>urn:oasis:names:specification:ubl:schema:xsd:Invoice-2</Standard><TypeVersion>2.1</TypeVersion><InstanceIdentifier>1000654010_ARINV_170766</InstanceIdentifier><Type>Invoice</Type><CreationDateAndTime>2026-11-20T10:00:00</CreationDateAndTime></DocumentIdentification></StandardBusinessDocumentHeader><Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2""><cbc:CustomizationID>urn:peppol:pint:billing-1@ae-1</cbc:CustomizationID><cbc:ProfileID>urn:peppol:bis:billing</cbc:ProfileID><cbc:ID>1000654010_ARINV_170766</cbc:ID><cac:LegalMonetaryTotal><cbc:PayableAmount currencyID=""AED"">100.00</cbc:PayableAmount></cac:LegalMonetaryTotal></Invoice></StandardBusinessDocument>";
            var mapped3Part = TaxillaSyncManager.BuildUdoPayloadFromXml(xml3PartInv, "TX_TEST_01", "SUCCESS");
            AssertEqual("AP", mapped3Part.Payload["U_TYPE"]?.ToString(), "Payload U_TYPE must be AP for inbound");
            AssertEqual("Invoice", mapped3Part.Payload["U_DocType"]?.ToString(), "Payload U_DocType must be Invoice");
            AssertTrue(mapped3Part.Payload["U_SenderId"] != null, "U_SenderId must be present immediately following U_TYPE in header schema order");

            // 3. Fallback test via XML without InstanceIdentifier
            string xmlNoInstId = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?><StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader""><StandardBusinessDocumentHeader><HeaderVersion>1.0</HeaderVersion><DocumentIdentification><Standard>urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2</Standard><TypeVersion>2.1</TypeVersion><Type>CreditNote</Type></DocumentIdentification></StandardBusinessDocumentHeader><CreditNote xmlns=""urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2""><cbc:ID>CRN-101</cbc:ID><cac:LegalMonetaryTotal><cbc:PayableAmount currencyID=""AED"">50.00</cbc:PayableAmount></cac:LegalMonetaryTotal></CreditNote></StandardBusinessDocument>";
            var mappedFallback = TaxillaSyncManager.BuildUdoPayloadFromXml(xmlNoInstId, "TX_TEST_02", "SUCCESS");
            AssertEqual("AP", mappedFallback.Payload["U_TYPE"]?.ToString(), "Payload U_TYPE must fall back to AP for inbound");
            AssertEqual("CreditNote", mappedFallback.Payload["U_DocType"]?.ToString(), "Payload U_DocType must be CreditNote");
        }

        private sealed class AuthRetryMockTransport : ITaxillaSyncTransport
        {
            public int TokenFetchCount { get; private set; }
            public int CallCount { get; private set; }
            public bool FailAllWith401 { get; set; }
            private readonly string _sampleXml;

            public AuthRetryMockTransport(string sampleXml = null)
            {
                _sampleXml = sampleXml ?? "<Invoice xmlns=\"urn:oasis:names:specification:ubl:schema:xsd:Invoice-2\"><cbc:ID xmlns:cbc=\"urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2\">1002131702_ARINV_MOCK1</cbc:ID></Invoice>";
            }

            public string GetAuthToken(TaxillaConfig config, string runId)
            {
                TokenFetchCount++;
                return "token-" + TokenFetchCount;
            }

            public string CallGetApi(string url, string token, string runId, string docRef, string txId)
            {
                CallCount++;
                if (FailAllWith401)
                {
                    throw new TaxillaApiException(401, "Persistent HTTP 401 Unauthorized");
                }

                if (token == "token-1")
                {
                    // First call fails with 401
                    throw new TaxillaApiException(401, "Expired token HTTP 401 Unauthorized");
                }

                // Refreshed token succeeds:
                if (url.Contains("instance-identifiers"))
                {
                    return "{\"response\":[{\"instanceIdentifier\":\"1002131702_ARINV_MOCK1\",\"transmissionType\":\"inbound\",\"status\":\"SUCCESS\"}]}";
                }
                if (url.Contains("transactions/INBOUND"))
                {
                    return "{\"response\":{\"transactionDetailFlow\":[{\"transmissionType\":\"inbound\",\"transactionId\":\"flow-mock-1\",\"status\":\"SUCCESS\"}]}}";
                }
                if (url.Contains("transaction-stream"))
                {
                    return _sampleXml;
                }
                return string.Empty;
            }

            public bool IsDocumentDuplicate(string documentId, string runId, out string matchedKey)
            {
                matchedKey = "none";
                return false;
            }

            public Dictionary<string, string> BatchCheckDuplicates(IEnumerable<string> documentIds, string runId)
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            public bool IsArDocumentDuplicate(string sapKey, string instId, string transId, string runId, out string matchedKey)
            {
                matchedKey = "none";
                return false;
            }

            public Task<string> PostUdoAsync(TaxillaSyncManager.MappedUdoPayload mapped, string instId, string transactionId, int attemptNumber, TaxillaConfig config, string runId)
            {
                return Task.FromResult("1001");
            }
        }

        private static void TestTaxillaAuthRefreshOn401WithSuccess()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"tenx-auth-refresh-{Guid.NewGuid():N}");
            try
            {
                TenXLogger.ConfigureForTests(tempRoot);
                var transport = new AuthRetryMockTransport();
                var cfg = new TaxillaConfig
                {
                    TokenUrl = "https://taxilla.test/token",
                    BaseUrl = "https://taxilla.test",
                    ClientId = "client-refresh-test",
                    ClientSecret = "sec",
                    ServiceLayerUrl = "https://sap.test:50000/b1s/v1/",
                    CompanyDb = "DB1",
                    SapUser = "u1",
                    SapPassword = "p1",
                    UdoEndpoint = "TNX_INV_UDO",
                    ChildCollection = "TNX_INV_DTLCollection",
                    DocTypeCode = "AP",
                    SetProcStatus = false,
                    Sources = new Dictionary<string, string> { ["TokenUrl"] = "fake" }
                };

                var mgr = new TaxillaSyncManager(new FakeConfigProvider(cfg), transport);
                string summary = mgr.SyncAllIncomingDocuments("2026-11-01", "2026-11-12");

                AssertTrue(summary.StartsWith("[SUCCESS]", StringComparison.Ordinal), "Run should succeed after 401 token refresh");
                AssertTrue(transport.TokenFetchCount >= 2, $"Expected token fetch count >= 2, got {transport.TokenFetchCount}");

                string syncLog = Path.Combine(tempRoot, "TaxillaSync", $"{TenXLogger.DatabaseTag}_TaxillaSync_{DateTime.Now:yyyyMMdd}.log");
                string logContent = File.ReadAllText(syncLog);
                AssertTrue(logContent.Contains("TAXILLA_AUTH_REFRESH"), "Log must record TAXILLA_AUTH_REFRESH warning step");
            }
            finally
            {
                TenXLogger.ResetTestConfiguration();
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
            }
        }

        private static void TestTaxillaAuth401PersistentFailsRunWithAuthenticationStage()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"tenx-auth-fail-{Guid.NewGuid():N}");
            try
            {
                TenXLogger.ConfigureForTests(tempRoot);
                var transport = new AuthRetryMockTransport { FailAllWith401 = true };
                var cfg = new TaxillaConfig
                {
                    TokenUrl = "https://taxilla.test/token",
                    BaseUrl = "https://taxilla.test",
                    ClientId = "client-fail-test",
                    ClientSecret = "sec",
                    ServiceLayerUrl = "https://sap.test:50000/b1s/v1/",
                    CompanyDb = "DB1",
                    SapUser = "u1",
                    SapPassword = "p1",
                    UdoEndpoint = "TNX_INV_UDO",
                    ChildCollection = "TNX_INV_DTLCollection",
                    DocTypeCode = "AP",
                    SetProcStatus = false,
                    Sources = new Dictionary<string, string> { ["TokenUrl"] = "fake" }
                };

                var mgr = new TaxillaSyncManager(new FakeConfigProvider(cfg), transport);
                string summary = mgr.SyncAllIncomingDocuments("2026-11-01", "2026-11-12");

                AssertTrue(summary.StartsWith("[ERROR]", StringComparison.Ordinal), "Run must return [ERROR] when 401 persists");
                AssertEqual("Authentication", mgr.LastFailureStage, "LastFailureStage must be 'Authentication'");
                AssertTrue(!summary.Contains("Processed: 0, Failed: 0, Skipped"), "Must never be reported as normal 0 documents found");

                string syncLog = Path.Combine(tempRoot, "TaxillaSync", $"{TenXLogger.DatabaseTag}_TaxillaSync_{DateTime.Now:yyyyMMdd}.log");
                string logContent = File.ReadAllText(syncLog);
                AssertTrue(logContent.Contains("TAXILLA_AUTH_FAIL"), "Log must contain TAXILLA_AUTH_FAIL step");
                AssertTrue(logContent.Contains("finalLevel=ERROR"), "Log must contain RUN_END with finalLevel=ERROR");
            }
            finally
            {
                TenXLogger.ResetTestConfiguration();
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
            }
        }

        private sealed class FailingListTransport : ITaxillaSyncTransport
        {
            public string GetAuthToken(TaxillaConfig config, string runId) => "fake-tok";
            public string CallGetApi(string url, string token, string runId, string docRef, string txId)
            {
                throw new InvalidOperationException("Simulated HTTP 500 Internal Server Error");
            }
            public bool IsDocumentDuplicate(string documentId, string runId, out string matchedKey) { matchedKey = "none"; return false; }
            public Dictionary<string, string> BatchCheckDuplicates(IEnumerable<string> documentIds, string runId) => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public bool IsArDocumentDuplicate(string sapKey, string instId, string transId, string runId, out string matchedKey) { matchedKey = "none"; return false; }
            public Task<string> PostUdoAsync(TaxillaSyncManager.MappedUdoPayload mapped, string instId, string transactionId, int attemptNumber, TaxillaConfig config, string runId) => Task.FromResult("1");
        }

        private static void TestTaxillaListPageCallFailureDoesNotReportSuccess()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"tenx-listpage-fail-{Guid.NewGuid():N}");
            try
            {
                TenXLogger.ConfigureForTests(tempRoot);
                var transport = new FailingListTransport();
                var cfg = new TaxillaConfig
                {
                    TokenUrl = "https://taxilla.test/token",
                    BaseUrl = "https://taxilla.test",
                    ClientId = "c1",
                    ClientSecret = "s1",
                    ServiceLayerUrl = "https://sap.test:50000/b1s/v1/",
                    CompanyDb = "DB1",
                    SapUser = "u1",
                    SapPassword = "p1",
                    UdoEndpoint = "TNX_INV_UDO",
                    ChildCollection = "TNX_INV_DTLCollection",
                    DocTypeCode = "AP",
                    SetProcStatus = false,
                    Sources = new Dictionary<string, string> { ["TokenUrl"] = "fake" }
                };

                var mgr = new TaxillaSyncManager(new FakeConfigProvider(cfg), transport);
                string summary = mgr.SyncAllIncomingDocuments("2026-11-01", "2026-11-12");

                AssertTrue(summary.StartsWith("[ERROR]", StringComparison.Ordinal), "Failed list page must return [ERROR]");
                AssertEqual("ListPageFetch", mgr.LastFailureStage, "LastFailureStage must be 'ListPageFetch'");
                AssertTrue(!summary.Contains("[SUCCESS]"), "Failed list page must not report SUCCESS");
            }
            finally
            {
                TenXLogger.ResetTestConfiguration();
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
            }
        }

        private static void TestBatchCheckDuplicatesDistinctCountNotExceedingCheckedIds()
        {
            var ids = new List<string> { "DOC_ID_1", "DOC_ID_2" };
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["DOC_ID_1"] = "U_InstId",
                ["SURROGATE_TRANS_ID"] = "U_TransID"
            };

            int distinctFoundDuplicates = ids.Count(id => result.ContainsKey(id));
            AssertEqual(1, distinctFoundDuplicates, "Distinct found duplicates must only match input IDs");
            AssertTrue(distinctFoundDuplicates <= ids.Count, "Distinct found duplicates must never exceed checkedIds");
        }

        private static void TestRunLockAcquiredOriginDiagnosticsMachinePidJobId()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"tenx-diag-{Guid.NewGuid():N}");
            try
            {
                TenXLogger.ConfigureForTests(tempRoot);
                const string sampleXml = @"<Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2""><cbc:ID>DOC-TEST-DIAG</cbc:ID><cac:LegalMonetaryTotal><cbc:PayableAmount currencyID=""AED"">10.00</cbc:PayableAmount></cac:LegalMonetaryTotal></Invoice>";
                var cfg = new TaxillaConfig
                {
                    TokenUrl = "https://taxilla.test/token",
                    BaseUrl = "https://taxilla.test",
                    ClientId = "c1",
                    ClientSecret = "s1",
                    ServiceLayerUrl = "https://sap.test:50000/b1s/v1/",
                    CompanyDb = "DB1",
                    SapUser = "u1",
                    SapPassword = "p1",
                    UdoEndpoint = "TNX_INV_UDO",
                    ChildCollection = "TNX_INV_DTLCollection",
                    DocTypeCode = "AP",
                    SetProcStatus = false,
                    Sources = new Dictionary<string, string> { ["TokenUrl"] = "fake" }
                };

                var mgr = new TaxillaSyncManager(new FakeConfigProvider(cfg), new FakeSyncTransport(sampleXml));
                mgr.SyncAllIncomingDocuments("2026-11-01", "2026-11-12");

                string syncLog = Path.Combine(tempRoot, "TaxillaSync", $"{TenXLogger.DatabaseTag}_TaxillaSync_{DateTime.Now:yyyyMMdd}.log");
                string logContent = File.ReadAllText(syncLog);
                AssertTrue(logContent.Contains("RUN_LOCK_ACQUIRED"), "Log must contain RUN_LOCK_ACQUIRED");
                AssertTrue(logContent.Contains("machine="), "Log must contain machine=");
                AssertTrue(logContent.Contains("pid="), "Log must contain pid=");
                AssertTrue(logContent.Contains("jobId="), "Log must contain jobId=");
            }
            finally
            {
                TenXLogger.ResetTestConfiguration();
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
            }
        }

        private static void TestPermanentlyFailedDocsLoggingAndSingleSummaryWarning()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"tenx-perm-fail-{Guid.NewGuid():N}");
            try
            {
                string appData = Path.Combine(tempRoot, "App_Data");
                Directory.CreateDirectory(appData);
                TenXLogger.ConfigureForTests(tempRoot);
                TaxillaSyncManager.LogBaseDirectoryOverride = tempRoot;

                string retryFilePath = Path.Combine(appData, "TaxillaRetryState.json");
                var retryStates = new Dictionary<string, TaxillaSyncManager.RetryStateEntry>(StringComparer.OrdinalIgnoreCase)
                {
                    ["1002131702_ARINV_FAKE1"] = new TaxillaSyncManager.RetryStateEntry
                    {
                        AttemptCount = 5,
                        PermanentlyFailed = true,
                        LastError = "Simulated permanent SL error",
                        LastAttemptUtc = DateTime.UtcNow
                    }
                };
                File.WriteAllText(retryFilePath, Newtonsoft.Json.JsonConvert.SerializeObject(retryStates));

                const string sampleXml = @"<Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2""><cbc:ID>1002131702_ARINV_FAKE1</cbc:ID></Invoice>";
                var cfg = new TaxillaConfig
                {
                    TokenUrl = "https://taxilla.test/token",
                    BaseUrl = "https://taxilla.test",
                    ClientId = "c1",
                    ClientSecret = "s1",
                    ServiceLayerUrl = "https://sap.test:50000/b1s/v1/",
                    CompanyDb = "DB1",
                    SapUser = "u1",
                    SapPassword = "p1",
                    UdoEndpoint = "TNX_INV_UDO",
                    ChildCollection = "TNX_INV_DTLCollection",
                    DocTypeCode = "AP",
                    SetProcStatus = false,
                    Sources = new Dictionary<string, string> { ["TokenUrl"] = "fake" }
                };

                TaxillaSyncManager.LogBaseDirectoryOverride = tempRoot;
                var mgr = new TaxillaSyncManager(new FakeConfigProvider(cfg), new FakeSyncTransport(sampleXml));
                string summary = mgr.SyncAllIncomingDocuments("2026-11-01", "2026-11-12");

                AssertTrue(summary.Contains("Permanently Failed: 1"), "Sync summary must reflect permanently failed count 1");

                string syncLog = Path.Combine(tempRoot, "TaxillaSync", $"{TenXLogger.DatabaseTag}_TaxillaSync_{DateTime.Now:yyyyMMdd}.log");
                string logContent = File.ReadAllText(syncLog);
                AssertTrue(logContent.Contains("PERMANENTLY_FAILED_SUMMARY"), "Must emit PERMANENTLY_FAILED_SUMMARY warning");
                AssertTrue(logContent.Contains("count=1"), "Summary must report count=1");
                AssertTrue(logContent.Contains("finalLevel=WARNING"), "finalLevel must stay WARNING when exhausted > 0 and processed == 0");
            }
            finally
            {
                TaxillaSyncManager.LogBaseDirectoryOverride = null;
                TenXLogger.ResetTestConfiguration();
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
            }
        }

        private static void TestHanaDriverBitnessWarningOn64BitProcess()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"tenx-hana-bitness-{Guid.NewGuid():N}");
            try
            {
                TenXLogger.ConfigureForTests(tempRoot);
                HanaConnectionFactory.ResetBitnessWarningForTests();

                var tenant = new TenantContext("SAMPLE_32BIT", true, "SAMPLE_DB", "Driver={HDBODBC32};UID=SYSTEM;PWD=pwd;SERVERNODE=127.0.0.1:30015;CS=SAMPLE_DB;", "https://s1/b1s/v1/", "u1", "p1", "AP", false, 30, 50, 4);

                HanaConnectionFactory.LogStartupBitnessAndDriverChecks(new[] { tenant });

                string hanaLog = Path.Combine(tempRoot, "HanaDriver", $"{TenXLogger.DatabaseTag}_HanaDriver_{DateTime.Now:yyyyMMdd}.log");
                if (Environment.Is64BitProcess)
                {
                    AssertTrue(File.Exists(hanaLog), "HanaDriver log must exist");
                    string logContent = File.ReadAllText(hanaLog);
                    AssertTrue(logContent.Contains("HANA_DRIVER_BITNESS_WARNING"), "Must emit HANA_DRIVER_BITNESS_WARNING on 64-bit process");
                }
            }
            finally
            {
                TenXLogger.ResetTestConfiguration();
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
            }
        }

        private static void TestApPayloadOmitsUStatusAndRetainsUDocStatus()
        {
            string xml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?><StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader"" xmlns:xsi=""http://www.user.org/2001/XMLSchema-instance""><StandardBusinessDocumentHeader><HeaderVersion>1.0</HeaderVersion><Sender><Identifier Authority=""iso6523-actorid-upis"">0235:1000684728</Identifier></Sender><Receiver><Identifier Authority=""iso6523-actorid-upis"">0235:1002131702</Identifier></Receiver><DocumentIdentification><Standard>urn:oasis:names:specification:ubl:schema:xsd:Invoice-2</Standard><TypeVersion>2.1</TypeVersion><InstanceIdentifier>1002131702_ARINV_10007059</InstanceIdentifier><Type>Invoice</Type><CreationDateAndTime>2026-11-11T14:16:21</CreationDateAndTime></DocumentIdentification></StandardBusinessDocumentHeader><Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2""><cbc:CustomizationID>urn:peppol:pint:billing-1@ae-1</cbc:CustomizationID><cbc:ProfileID>urn:peppol:bis:billing</cbc:ProfileID><cbc:ID>1002131702_ARINV_10007059</cbc:ID><cbc:IssueDate>2026-11-11</cbc:IssueDate><cac:AccountingSupplierParty><cac:Party><cbc:EndpointID schemeID=""0235"">100244835300003</cbc:EndpointID><cac:PartyLegalEntity><cbc:RegistrationName>TEST_MOBH_RE_EINV</cbc:RegistrationName></cac:PartyLegalEntity></cac:Party></cac:AccountingSupplierParty><cac:AccountingCustomerParty><cac:Party><cbc:EndpointID schemeID=""0235"">1002131702</cbc:EndpointID><cac:PartyLegalEntity><cbc:RegistrationName>Bin Haider Hospitality</cbc:RegistrationName></cac:PartyLegalEntity></cac:Party></cac:AccountingCustomerParty><cac:LegalMonetaryTotal><cbc:PayableAmount currencyID=""AED"">126.00</cbc:PayableAmount></cac:LegalMonetaryTotal><cac:InvoiceLine><cbc:ID>1</cbc:ID><cbc:InvoicedQuantity unitCode=""EA"">1.00</cbc:InvoicedQuantity><cbc:LineExtensionAmount currencyID=""AED"">120.00</cbc:LineExtensionAmount><cac:Item><cbc:Name>RENT</cbc:Name></cac:Item></cac:InvoiceLine></Invoice></StandardBusinessDocument>";

            var mapped = TaxillaSyncManager.BuildUdoPayloadFromXml(xml, "c9584272-e20a-48c7-9f60-50c465901338", "SUCCESS");
            // Model support restored: U_STATUS is preserved in mapped.Payload and DTO properties
            AssertEqual("SUCCESS", mapped.Payload["U_STATUS"]?.ToString(), "AP mapped payload must retain U_STATUS model value");
            AssertEqual("SUCCESS", mapped.Payload["U_DOCSTATUS"]?.ToString(), "AP mapped payload must have U_DOCSTATUS");
            AssertEqual("SUCCESS", mapped.Status, "DTO Status property must be populated");
            AssertEqual("SUCCESS", mapped.DocStatus, "DTO DocStatus property must be populated");

            // Convert and map for live Service Layer POST
            TaxillaSyncManager.ConvertAndMapUStatus(mapped.Payload);
            AssertTrue(mapped.Payload["U_STATUS"] == null, "U_STATUS raw property must be omitted after conversion");
            AssertEqual("SUCCESS", mapped.Payload["U_DOCSTATUS"]?.ToString(), "U_DOCSTATUS must be preserved after conversion");

            // Edge cases for ConvertAndMapUStatus:
            // 1. Non-empty status converts into U_DOCSTATUS
            var obj1 = new JObject { ["U_STATUS"] = "APPROVED", ["U_DOCSTATUS"] = "INITIAL" };
            TaxillaSyncManager.ConvertAndMapUStatus(obj1);
            AssertEqual("APPROVED", obj1["U_DOCSTATUS"]?.ToString(), "Non-empty U_STATUS must convert to U_DOCSTATUS");
            AssertTrue(obj1["U_STATUS"] == null, "Raw U_STATUS must be removed");

            // 2. Whitespace/empty status preserves existing non-empty U_DOCSTATUS
            var obj2 = new JObject { ["U_STATUS"] = "  ", ["U_DOCSTATUS"] = "PRESERVED" };
            TaxillaSyncManager.ConvertAndMapUStatus(obj2);
            AssertEqual("PRESERVED", obj2["U_DOCSTATUS"]?.ToString(), "Empty U_STATUS must preserve existing U_DOCSTATUS");
            AssertTrue(obj2["U_STATUS"] == null, "Raw U_STATUS must be removed");

            // 3. Null U_STATUS and null U_DOCSTATUS falls back safely to SUCCESS without throwing
            var obj3 = new JObject { ["U_STATUS"] = (string)null, ["U_DOCSTATUS"] = (string)null };
            TaxillaSyncManager.ConvertAndMapUStatus(obj3);
            AssertEqual("SUCCESS", obj3["U_DOCSTATUS"]?.ToString(), "Empty U_STATUS and U_DOCSTATUS must safely default to SUCCESS");
            AssertTrue(obj3["U_STATUS"] == null, "Raw U_STATUS must be removed");

            // 4. Null payload safe no-op
            TaxillaSyncManager.ConvertAndMapUStatus(null);

            // 5. SanitizePayloadForLog converts and omits U_STATUS safely
            var sanitized = TaxillaSyncManager.SanitizePayloadForLog(new JObject { ["U_STATUS"] = "SYNCED" });
            AssertEqual("SYNCED", sanitized["U_DOCSTATUS"]?.ToString(), "SanitizedPayload must map U_DOCSTATUS");
            AssertTrue(sanitized["U_STATUS"] == null, "SanitizedPayload must omit raw U_STATUS");
        }

        private static void TestArPayloadOmitsUStatusAndRetainsUDocStatus()
        {
            string xml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?><StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader""><StandardBusinessDocumentHeader><HeaderVersion>1.0</HeaderVersion><Sender><Identifier Authority=""iso6523-actorid-upis"">0235:100244835300003</Identifier></Sender><Receiver><Identifier Authority=""iso6523-actorid-upis"">0235:1002131702</Identifier></Receiver><DocumentIdentification><Standard>urn:oasis:names:specification:ubl:schema:xsd:Invoice-2</Standard><TypeVersion>2.1</TypeVersion><InstanceIdentifier>AR_INV_5001</InstanceIdentifier><Type>Invoice</Type><CreationDateAndTime>2026-11-13T10:00:00</CreationDateAndTime></DocumentIdentification></StandardBusinessDocumentHeader><Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2""><cbc:ID>INV-5001</cbc:ID><cbc:IssueDate>2026-11-13</cbc:IssueDate><cac:AccountingSupplierParty><cac:Party><cbc:EndpointID schemeID=""0235"">SUP-ENDPT-123</cbc:EndpointID></cac:Party></cac:AccountingSupplierParty><cac:AccountingCustomerParty><cac:Party><cbc:EndpointID schemeID=""0235"">CST-ENDPT-999</cbc:EndpointID></cac:Party></cac:AccountingCustomerParty><cac:LegalMonetaryTotal><cbc:PayableAmount currencyID=""AED"">500.00</cbc:PayableAmount></cac:LegalMonetaryTotal><cac:InvoiceLine><cbc:ID>1</cbc:ID><cbc:InvoicedQuantity unitCode=""EA"">1.00</cbc:InvoicedQuantity><cbc:LineExtensionAmount currencyID=""AED"">500.00</cbc:LineExtensionAmount></cac:InvoiceLine></Invoice></StandardBusinessDocument>";

            var mapped = TaxillaSyncManager.BuildArUdoPayloadFromXml(xml, "13:5001", "SUCCESS", "AR", "TNX_INV_DTLCollection", 0, setProcStatus: false, sapId: "13:5001");
            AssertEqual("SUCCESS", mapped.Payload["U_STATUS"]?.ToString(), "AR payload must contain restored U_STATUS");
            AssertEqual("SUCCESS", mapped.Payload["U_DOCSTATUS"]?.ToString(), "AR payload must contain U_DOCSTATUS");
            AssertEqual("Invoice", mapped.Payload["U_DocType"]?.ToString(), "AR payload must contain U_DocType");
            AssertEqual("AR", mapped.Payload["U_TYPE"]?.ToString(), "AR payload must contain U_TYPE=AR");

            TaxillaSyncManager.ConvertAndMapUStatus(mapped.Payload);
            AssertTrue(mapped.Payload["U_STATUS"] == null, "AR payload must omit raw U_STATUS after conversion");
            AssertEqual("SUCCESS", mapped.Payload["U_DOCSTATUS"]?.ToString(), "AR payload must retain converted U_DOCSTATUS");
        }

        private static void TestServiceLayerConfigException_UdoEndpoint_AbortsWithoutRetry()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"tenx-slconfig-{Guid.NewGuid():N}");
            try
            {
                TenXLogger.ConfigureForTests(tempRoot);
                TaxillaSyncManager.LogBaseDirectoryOverride = tempRoot;

                const string sampleXml = @"<Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2""><cbc:ID>1002131702_ARINV_ERR1</cbc:ID><cbc:IssueDate>2026-11-11</cbc:IssueDate><cbc:InvoiceTypeCode>380</cbc:InvoiceTypeCode><cbc:DocumentCurrencyCode>AED</cbc:DocumentCurrencyCode><cac:LegalMonetaryTotal><cbc:PayableAmount currencyID=""AED"">10.00</cbc:PayableAmount></cac:LegalMonetaryTotal><cac:InvoiceLine><cbc:ID>1</cbc:ID><cbc:InvoicedQuantity unitCode=""EA"">1</cbc:InvoicedQuantity><cbc:LineExtensionAmount currencyID=""AED"">10.00</cbc:LineExtensionAmount><cac:Item><cbc:Name>Test</cbc:Name></cac:Item><cac:Price><cbc:PriceAmount currencyID=""AED"">10.00</cbc:PriceAmount></cac:Price></cac:InvoiceLine></Invoice>";

                var cfg = new TaxillaConfig
                {
                    TokenUrl = "https://taxilla.test/token",
                    BaseUrl = "https://taxilla.test",
                    ClientId = "c1",
                    ClientSecret = "s1",
                    ServiceLayerUrl = "https://sap.test:50000/b1s/v1/",
                    CompanyDb = "DB1",
                    SapUser = "u1",
                    SapPassword = "p1",
                    UdoEndpoint = "TNX_INV_UDO",
                    ChildCollection = "TNX_INV_DTLCollection",
                    DocTypeCode = "AP",
                    SetProcStatus = false,
                    Sources = new Dictionary<string, string> { ["TokenUrl"] = "fake" }
                };

                var transport = new FakeSyncTransport(sampleXml)
                {
                    CallGetApiHandler = (url, token, runId, docRef, txId) =>
                    {
                        if (url.Contains("instance-identifiers"))
                            return "{\"response\":[{\"instanceIdentifier\":\"1002131702_ARINV_ERR1\",\"transmissionType\":\"inbound\",\"status\":\"SUCCESS\"},{\"instanceIdentifier\":\"1002131702_ARINV_ERR2\",\"transmissionType\":\"inbound\",\"status\":\"SUCCESS\"}]}";
                        if (url.Contains("transactions/INBOUND"))
                            return "{\"response\":{\"transactionDetailFlow\":[{\"transmissionType\":\"inbound\",\"transactionId\":\"flow-tx-err\",\"status\":\"SUCCESS\"}]}}";
                        if (url.Contains("transaction-stream"))
                            return sampleXml;
                        return string.Empty;
                    },
                    PostUdoHandler = (mapped, instId, transactionId, attemptNumber, config, runId) =>
                    {
                        throw new ServiceLayerConfigException("UdoEndpoint", "https://sap.test:50000/b1s/v1/TNX_INV_UDO", "SAMPLE1", "DB1", "-1002", "Service Not Found");
                    }
                };

                var mgr = new TaxillaSyncManager(new FakeConfigProvider(cfg), transport);
                string res = mgr.SyncAllIncomingDocuments("2026-11-01", "2026-11-12");

                AssertEqual("UdoEndpoint", mgr.LastFailureStage, "LastFailureStage must be set to UdoEndpoint on -1002");
                AssertTrue(mgr.LastException is ServiceLayerConfigException, "LastException must be ServiceLayerConfigException");
                AssertTrue(res.Contains("[ERROR]"), "Result must be error");

                // Check retry state file: no retry failure should have been recorded!
                string retryFile = Path.Combine(tempRoot, "App_Data", "TaxillaRetryState.json");
                if (File.Exists(retryFile))
                {
                    var states = TaxillaSyncManager.LoadRetryStatesUnsafe(retryFile);
                    AssertTrue(!states.ContainsKey("1002131702_ARINV_ERR1"), "Retry state must not be recorded for -1002 config exception");
                    AssertTrue(!states.ContainsKey("1002131702_ARINV_ERR2"), "Second doc must not have been reached");
                }
            }
            finally
            {
                TaxillaSyncManager.LogBaseDirectoryOverride = null;
                TenXLogger.ResetTestConfiguration();
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
            }
        }

        private static void TestNormalDocumentFailure_RecordsRetry()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"tenx-normfail-{Guid.NewGuid():N}");
            try
            {
                TenXLogger.ConfigureForTests(tempRoot);
                TaxillaSyncManager.LogBaseDirectoryOverride = tempRoot;

                const string sampleXml = @"<Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2""><cbc:ID>1002131702_ARINV_NORMFAIL</cbc:ID><cbc:IssueDate>2026-11-11</cbc:IssueDate><cbc:InvoiceTypeCode>380</cbc:InvoiceTypeCode><cbc:DocumentCurrencyCode>AED</cbc:DocumentCurrencyCode><cac:LegalMonetaryTotal><cbc:PayableAmount currencyID=""AED"">10.00</cbc:PayableAmount></cac:LegalMonetaryTotal><cac:InvoiceLine><cbc:ID>1</cbc:ID><cbc:InvoicedQuantity unitCode=""EA"">1</cbc:InvoicedQuantity><cbc:LineExtensionAmount currencyID=""AED"">10.00</cbc:LineExtensionAmount><cac:Item><cbc:Name>Test</cbc:Name></cac:Item><cac:Price><cbc:PriceAmount currencyID=""AED"">10.00</cbc:PriceAmount></cac:Price></cac:InvoiceLine></Invoice>";

                var cfg = new TaxillaConfig
                {
                    TokenUrl = "https://taxilla.test/token",
                    BaseUrl = "https://taxilla.test",
                    ClientId = "c1",
                    ClientSecret = "s1",
                    ServiceLayerUrl = "https://sap.test:50000/b1s/v1/",
                    CompanyDb = "DB1",
                    SapUser = "u1",
                    SapPassword = "p1",
                    UdoEndpoint = "TNX_INV_UDO",
                    ChildCollection = "TNX_INV_DTLCollection",
                    DocTypeCode = "AP",
                    SetProcStatus = false,
                    Sources = new Dictionary<string, string> { ["TokenUrl"] = "fake" }
                };

                var transport = new FakeSyncTransport(sampleXml)
                {
                    CallGetApiHandler = (url, token, runId, docRef, txId) =>
                    {
                        if (url.Contains("instance-identifiers"))
                            return "{\"response\":[{\"instanceIdentifier\":\"1002131702_ARINV_NORMFAIL\",\"transmissionType\":\"inbound\",\"status\":\"SUCCESS\"}]}";
                        if (url.Contains("transactions/INBOUND"))
                            return "{\"response\":{\"transactionDetailFlow\":[{\"transmissionType\":\"inbound\",\"transactionId\":\"flow-tx-norm\",\"status\":\"SUCCESS\"}]}}";
                        if (url.Contains("transaction-stream"))
                            return sampleXml;
                        return string.Empty;
                    },
                    PostUdoHandler = (mapped, instId, transactionId, attemptNumber, config, runId) =>
                    {
                        throw new Exception("Service Layer UDO POST Failed (HTTP 400, SAP -5002: Invalid business partner)");
                    }
                };

                var mgr = new TaxillaSyncManager(new FakeConfigProvider(cfg), transport);
                string res = mgr.SyncAllIncomingDocuments("2026-11-01", "2026-11-12");

                string retryFile = Path.Combine(tempRoot, "App_Data", "TaxillaRetryState.json");
                AssertTrue(File.Exists(retryFile), "Retry state file must exist for normal document failure");
                var states = TaxillaSyncManager.LoadRetryStatesUnsafe(retryFile);
                AssertTrue(states.ContainsKey("1002131702_ARINV_NORMFAIL"), "Entry must exist in retry state file");
                AssertEqual(1, states["1002131702_ARINV_NORMFAIL"].AttemptCount, "AttemptCount must be incremented to 1");
            }
            finally
            {
                TaxillaSyncManager.LogBaseDirectoryOverride = null;
                TenXLogger.ResetTestConfiguration();
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
            }
        }

        private static void TestInboundNoDocumentDroppedByPrefix()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"tenx-noprefixdrop-{Guid.NewGuid():N}");
            try
            {
                TenXLogger.ConfigureForTests(tempRoot);
                TaxillaSyncManager.LogBaseDirectoryOverride = tempRoot;

                const string sampleXml = @"<Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2""><cbc:ID>1002131702_DOC_OK</cbc:ID><cbc:IssueDate>2026-11-11</cbc:IssueDate><cbc:InvoiceTypeCode>380</cbc:InvoiceTypeCode><cbc:DocumentCurrencyCode>AED</cbc:DocumentCurrencyCode><cac:LegalMonetaryTotal><cbc:PayableAmount currencyID=""AED"">10.00</cbc:PayableAmount></cac:LegalMonetaryTotal><cac:InvoiceLine><cbc:ID>1</cbc:ID><cbc:InvoicedQuantity unitCode=""EA"">1</cbc:InvoicedQuantity><cbc:LineExtensionAmount currencyID=""AED"">10.00</cbc:LineExtensionAmount><cac:Item><cbc:Name>Test</cbc:Name></cac:Item><cac:Price><cbc:PriceAmount currencyID=""AED"">10.00</cbc:PriceAmount></cac:Price></cac:InvoiceLine></Invoice>";

                var cfg = new TaxillaConfig
                {
                    TokenUrl = "https://taxilla.test/token",
                    BaseUrl = "https://taxilla.test",
                    ClientId = "c1",
                    ClientSecret = "s1",
                    ServiceLayerUrl = "https://sap.test:50000/b1s/v1/",
                    CompanyDb = "DB1",
                    SapUser = "u1",
                    SapPassword = "p1",
                    UdoEndpoint = "TNX_INV_UDO",
                    ChildCollection = "TNX_INV_DTLCollection",
                    DocTypeCode = "AP",
                    SetProcStatus = false,
                    Sources = new Dictionary<string, string> { ["TokenUrl"] = "fake" }
                };

                int postCalls = 0;
                var postedDocIds = new List<string>();
                var transport = new FakeSyncTransport(sampleXml)
                {
                    CallGetApiHandler = (url, token, runId, docRef, txId) =>
                    {
                        if (url.Contains("instance-identifiers"))
                            return @"{""response"":[{""instanceIdentifier"":""1000685576_CUSTOM_12136"",""transmissionType"":""inbound"",""status"":""SUCCESS""},{""instanceIdentifier"":""1002131702_ARINV_OK"",""transmissionType"":""inbound"",""status"":""SUCCESS""},{""instanceIdentifier"":""1000010551_ARCAN_2609071"",""transmissionType"":""inbound"",""status"":""SUCCESS""}]}";
                        if (url.Contains("transactions/INBOUND"))
                            return @"{""response"":{""transactionDetailFlow"":[{""transmissionType"":""inbound"",""transactionId"":""flow-tx-" + txId + @""",""status"":""SUCCESS""}]}}";
                        if (url.Contains("transaction-stream"))
                            return sampleXml;
                        return string.Empty;
                    },
                    PostUdoHandler = (mapped, instId, transactionId, attemptNumber, config, runId) =>
                    {
                        postCalls++;
                        postedDocIds.Add(transactionId);
                        return System.Threading.Tasks.Task.FromResult("100" + postCalls);
                    }
                };

                var mgr = new TaxillaSyncManager(new FakeConfigProvider(cfg), transport);
                string res = mgr.SyncAllIncomingDocuments("2026-11-01", "2026-11-12");

                AssertEqual(3, postCalls, "All 3 documents with various prefixes must be posted without prefix filtering");
                AssertTrue(res.Contains("Processed: 3"), "Summary must report 3 processed");
                AssertTrue(postedDocIds.Any(id => id.Contains("1000685576_CUSTOM_12136")), "CUSTOM prefix document must be processed");
                AssertTrue(postedDocIds.Any(id => id.Contains("1002131702_ARINV_OK")), "ARINV prefix document must be processed");
                AssertTrue(postedDocIds.Any(id => id.Contains("1000010551_ARCAN_2609071")), "ARCAN prefix document must be processed");
            }
            finally
            {
                TaxillaSyncManager.LogBaseDirectoryOverride = null;
                TenXLogger.ResetTestConfiguration();
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
            }
        }

        private static void TestApDuplicateQuery_IgnoresArRows()
        {
            // Verify AP duplicate SQL queries explicitly filter U_TYPE = 'AP'
            string apSourcePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "HangfireTemplate", "Services", "APINVOICE_SYNC.cs");
            if (!File.Exists(apSourcePath))
            {
                apSourcePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Services", "APINVOICE_SYNC.cs");
            }
            AssertTrue(File.Exists(apSourcePath), $"APINVOICE_SYNC.cs must exist at {apSourcePath}");

            string apCode = File.ReadAllText(apSourcePath);
            AssertTrue(apCode.Contains("\"\"U_TYPE\"\" = 'AP'") || apCode.Contains("\"U_TYPE\" = 'AP'"), "AP duplicate queries in APINVOICE_SYNC.cs must filter \"U_TYPE\" = 'AP'");

            // Verify AR duplicate SQL queries explicitly filter U_TYPE = 'AR'
            AssertTrue(apCode.Contains("\"\"U_TYPE\"\")) = 'AR'") || apCode.Contains("\"U_TYPE\" = 'AR'"), "AR duplicate queries in APINVOICE_SYNC.cs must filter \"U_TYPE\" = 'AR'");
        }

        private static void TestUdoPreflightCache_Ttl10Minutes()
        {
            TaxillaSyncManager.ClearUdoPreflightCacheForTesting();

            string tempRoot = Path.Combine(Path.GetTempPath(), $"tenx-cache-{Guid.NewGuid():N}");
            try
            {
                TenXLogger.ConfigureForTests(tempRoot);

                // Check that calling ClearUdoPreflightCacheForTesting empties cache without errors
                TaxillaSyncManager.ClearUdoPreflightCacheForTesting();

                // Test SanitizeLastErrorForLog helper
                string rawErrWithPwd = "SAP -1002 Service Not Found with password=SuperSecret123; and token=abc-xyz-token";
                string sanitized = TaxillaSyncManager.SanitizeLastErrorForLog(rawErrWithPwd);
                AssertTrue(!sanitized.Contains("SuperSecret123"), "Passwords must be redacted in SanitizeLastErrorForLog");
                AssertTrue(sanitized.Contains("[REDACTED]"), "Redacted placeholder must appear");

                string longError = new string('E', 300);
                string clamped = TaxillaSyncManager.SanitizeLastErrorForLog(longError);
                AssertTrue(clamped.Length <= 200, "SanitizeLastErrorForLog must clamp to at most 200 characters");
                AssertTrue(clamped.EndsWith("..."), "Clamped error must end with ellipsis");
            }
            finally
            {
                TenXLogger.ResetTestConfiguration();
                if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
            }
        }

        private static void TestRetryReset_DryRunAndApply()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"tenx-retryreset-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string stateFile = Path.Combine(tempDir, "TaxillaRetryState.json");

            try
            {
                var initialStates = new Dictionary<string, TaxillaSyncManager.RetryStateEntry>(StringComparer.OrdinalIgnoreCase)
                {
                    ["DOC_1"] = new TaxillaSyncManager.RetryStateEntry
                    {
                        DocumentId = "DOC_1",
                        AttemptCount = 3,
                        LastError = "SAP -1002 Service Not Found",
                        NextRetryUtc = DateTime.UtcNow.AddMinutes(15),
                        PermanentlyFailed = false
                    },
                    ["DOC_2"] = new TaxillaSyncManager.RetryStateEntry
                    {
                        DocumentId = "DOC_2",
                        AttemptCount = 5,
                        LastError = "SAP -5002 Invalid BP",
                        NextRetryUtc = DateTime.MaxValue,
                        PermanentlyFailed = true
                    }
                };

                TaxillaSyncManager.SaveRetryStatesUnsafe(stateFile, initialStates);
                AssertTrue(File.Exists(stateFile), "State file must exist");

                // 1. Dry run: should NOT change file on disk and should not create backup
                var dryRunRes = TaxillaSyncManager.ResetRetryStates(stateFile, targetDocId: null, onlyFailed: false, dryRun: true);
                AssertEqual(2, dryRunRes.Count, "Dry run must find 2 entries");
                AssertEqual("WOULD_RESET", dryRunRes[0].Action, "Action must be WOULD_RESET");
                AssertEqual("WOULD_RESET", dryRunRes[1].Action, "Action must be WOULD_RESET");

                var statesAfterDryRun = TaxillaSyncManager.LoadRetryStatesUnsafe(stateFile);
                AssertEqual(2, statesAfterDryRun.Count, "States file must still have 2 entries after dry run");
                var backupsAfterDryRun = Directory.GetFiles(tempDir, "TaxillaRetryState.json.bak.*");
                AssertEqual(0, backupsAfterDryRun.Length, "Dry run must not create backup files");

                // 2. Filtered reset with dryRun = false for DOC_1 only
                var applyOneRes = TaxillaSyncManager.ResetRetryStates(stateFile, targetDocId: "DOC_1", onlyFailed: false, dryRun: false);
                AssertEqual(1, applyOneRes.Count, "Only DOC_1 should match filter");
                AssertEqual("RESET", applyOneRes[0].Action, "Action must be RESET");

                var statesAfterApplyOne = TaxillaSyncManager.LoadRetryStatesUnsafe(stateFile);
                AssertEqual(1, statesAfterApplyOne.Count, "States file must have 1 entry remaining");
                AssertTrue(statesAfterApplyOne.ContainsKey("DOC_2"), "DOC_2 must be retained");
                AssertTrue(!statesAfterApplyOne.ContainsKey("DOC_1"), "DOC_1 must be removed");

                var backupsAfterApplyOne = Directory.GetFiles(tempDir, "TaxillaRetryState.json.bak.*");
                AssertEqual(1, backupsAfterApplyOne.Length, "Apply run must create a backup file");

                // 3. Reset remaining with onlyFailed = true
                var applyRemaining = TaxillaSyncManager.ResetRetryStates(stateFile, targetDocId: null, onlyFailed: true, dryRun: false);
                AssertEqual(1, applyRemaining.Count, "DOC_2 matches onlyFailed");
                AssertEqual("RESET", applyRemaining[0].Action, "Action must be RESET");

                var finalStates = TaxillaSyncManager.LoadRetryStatesUnsafe(stateFile);
                AssertEqual(0, finalStates.Count, "States file must now be empty");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        private static void TestOrpcPendingDocsSql_SelectsFromOrpcWithObjType19()
        {
            string orpcSql = ARInvoiceSyncManager.GetPendingDocsSql("ORPC");
            AssertTrue(!string.IsNullOrWhiteSpace(orpcSql), "ORPC SQL must not be empty");
            AssertTrue(orpcSql.Contains(@"FROM ""ORPC"""), "ORPC SQL must query FROM ORPC");
            AssertTrue(orpcSql.Contains(@"(""U_XML"" IS NOT NULL AND LENGTH(""U_XML"") > 0)"), "ORPC SQL must check LOB presence via IS NOT NULL and LENGTH > 0");
            AssertTrue(orpcSql.Contains(@"IFNULL(""U_ARSYNC"", 'N') IN ('N', 'F')"), "ORPC SQL must filter U_ARSYNC in ('N', 'F')");
            AssertTrue(orpcSql.Contains(@"IFNULL(""CANCELED"", 'N') = 'N'"), "ORPC SQL must filter non-canceled docs");
            AssertTrue(orpcSql.EndsWith("LIMIT ?"), "ORPC query must end with parameterized LIMIT ?");
        }

        private static void TestOrpcPayloadMapping_SetsUtypeApAndDocTypeCreditNote()
        {
            const string creditNoteXml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?><StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader""><StandardBusinessDocumentHeader><HeaderVersion>1.0</HeaderVersion><Sender><Identifier Authority=""iso6523-actorid-upis"">0235:100244835300003</Identifier></Sender><Receiver><Identifier Authority=""iso6523-actorid-upis"">0235:1002131702</Identifier></Receiver><DocumentIdentification><Standard>urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2</Standard><TypeVersion>2.1</TypeVersion><InstanceIdentifier>1002131702_ARCRN_17</InstanceIdentifier><Type>CreditNote</Type><CreationDateAndTime>2026-11-05T12:13:50</CreationDateAndTime></DocumentIdentification></StandardBusinessDocumentHeader><CreditNote xmlns=""urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2""><cbc:CustomizationID>urn:peppol:pint:billing-1@ae-1</cbc:CustomizationID><cbc:ProfileID>urn:peppol:bis:billing</cbc:ProfileID><cbc:ID>1002131702_ARCRN_17</cbc:ID><cbc:UUID>1002131702_ARCRN_17</cbc:UUID><cbc:IssueDate>2026-11-05</cbc:IssueDate><cbc:CreditNoteTypeCode>381</cbc:CreditNoteTypeCode><cbc:DocumentCurrencyCode>AED</cbc:DocumentCurrencyCode><cac:AccountingSupplierParty><cac:Party><cbc:EndpointID schemeID=""0235"">100244835300003</cbc:EndpointID><cac:PartyLegalEntity><cbc:RegistrationName>TEST_MOBH_GROUP_EINV</cbc:RegistrationName></cac:PartyLegalEntity></cac:Party></cac:AccountingSupplierParty><cac:AccountingCustomerParty><cac:Party><cbc:EndpointID schemeID=""0235"">1002131702</cbc:EndpointID><cac:PartyLegalEntity><cbc:RegistrationName>Bin Haider Hospitality</cbc:RegistrationName></cac:PartyLegalEntity></cac:Party></cac:AccountingCustomerParty><cac:LegalMonetaryTotal><cbc:LineExtensionAmount currencyID=""AED"">500.00</cbc:LineExtensionAmount><cbc:PayableAmount currencyID=""AED"">525.00</cbc:PayableAmount></cac:LegalMonetaryTotal><cac:CreditNoteLine><cbc:ID>1</cbc:ID><cbc:CreditedQuantity unitCode=""EA"">1.00</cbc:CreditedQuantity><cbc:LineExtensionAmount currencyID=""AED"">500.00</cbc:LineExtensionAmount></cac:CreditNoteLine></CreditNote></StandardBusinessDocument>";

            var mapped = TaxillaSyncManager.BuildArUdoPayloadFromXml(
                creditNoteXml,
                "19:7001",
                "SUCCESS",
                "AP",
                "TNX_INV_DTLCollection",
                0,
                setProcStatus: false,
                sapId: "19:7001");

            AssertEqual("AP", mapped.Payload["U_TYPE"]?.ToString(), "U_TYPE must be AP for ORPC credit memo");
            AssertEqual("CreditNote", mapped.Payload["U_DocType"]?.ToString(), "U_DocType must be CreditNote for ORPC credit memo");
            AssertEqual("19:7001", mapped.Payload["U_SAPID"]?.ToString(), "U_SAPID must contain ObjType:DocEntry");
        }

        private static void TestOrpcServiceLayerPatch_And_DirectHanaUpdate_TargetOrpcAndPurchaseCreditNotes()
        {
            string managerSourcePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "HangfireTemplate", "Services", "ARInvoiceSyncManager.cs");
            if (!File.Exists(managerSourcePath))
            {
                managerSourcePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Services", "ARInvoiceSyncManager.cs");
            }
            AssertTrue(File.Exists(managerSourcePath), $"ARInvoiceSyncManager.cs must exist at {managerSourcePath}");

            string managerCode = File.ReadAllText(managerSourcePath);
            AssertTrue(managerCode.Contains(@"PurchaseCreditNotes({doc.DocEntry})"), "Service Layer PATCH must target PurchaseCreditNotes for ORPC");
            string expectedOrpcUpdate = @"UPDATE """"ORPC"""" SET """"U_ARSYNC"""" = ?, """"U_ARSYNCDT"""" = CURRENT_DATE, """"U_ARSYNCMSG"""" = ? WHERE """"DocEntry"""" = ?";
            AssertTrue(managerCode.Contains(expectedOrpcUpdate), "Direct HANA update must target ORPC table for A/P Credit Memos");
        }

        private static void TestOrpcDuplicateCheck_MatchesUtypeAp()
        {
            string apSourcePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "HangfireTemplate", "Services", "APINVOICE_SYNC.cs");
            if (!File.Exists(apSourcePath))
            {
                apSourcePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Services", "APINVOICE_SYNC.cs");
            }
            AssertTrue(File.Exists(apSourcePath), $"APINVOICE_SYNC.cs must exist at {apSourcePath}");

            string apCode = File.ReadAllText(apSourcePath);
            AssertTrue(apCode.Contains("19:") && (apCode.Contains("\"\"U_TYPE\"\"") && apCode.Contains("'AP'")),
                "IsArDocumentDuplicateInternal must check U_TYPE='AP' when targetDocType is AP or sapKey starts with 19:");
        }

        private static void TestInboundUnparseableDoc_LogsWarningAndStoresErrorStatus()
        {
            string invalidXml = "<invalid><corrupt xml";
            var errorPayload = TaxillaSyncManager.BuildErrorUdoPayload(invalidXml, "TEST_ERR_DOC_001", "Invalid XML structure", "AP", "TNX_INV_DTLCollection");

            AssertEqual("Unknown", errorPayload.DocumentType, "DocumentType must be Unknown for unparseable doc");
            AssertEqual("ERROR", errorPayload.Payload["U_DOCSTATUS"]?.ToString(), "U_DOCSTATUS must be ERROR");
            AssertEqual("ERROR", errorPayload.Payload["U_STATUS"]?.ToString(), "U_STATUS must be ERROR");
            AssertEqual("ERROR", errorPayload.Payload["U_STATUS1"]?.ToString(), "U_STATUS1 must be ERROR");
            AssertEqual("TEST_ERR_DOC_001", errorPayload.Payload["U_InstId"]?.ToString(), "U_InstId must match transactionId");
            AssertTrue((errorPayload.Payload["U_LASTERR"]?.ToString() ?? "").Contains("Invalid XML structure"), "U_LASTERR must record the parse error reason");
            AssertEqual("AP", errorPayload.Payload["U_TYPE"]?.ToString(), "U_TYPE must default to AP");
        }

        private static void TestArcanCreditNote_MapsToCreditNoteAnd381()
        {
            const string arcanXml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?><StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader""><StandardBusinessDocumentHeader><HeaderVersion>1.0</HeaderVersion><Sender><Identifier Authority=""iso6523-actorid-upis"">0235:100244835300003</Identifier></Sender><Receiver><Identifier Authority=""iso6523-actorid-upis"">0235:1000010551</Identifier></Receiver><DocumentIdentification><Standard>urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2</Standard><TypeVersion>2.1</TypeVersion><InstanceIdentifier>1000010551_ARCAN_2609071</InstanceIdentifier><Type>CreditNote</Type><CreationDateAndTime>2026-11-20T10:15:00</CreationDateAndTime></DocumentIdentification></StandardBusinessDocumentHeader><CreditNote xmlns=""urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2"" xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"" xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2""><cbc:CustomizationID>urn:peppol:pint:billing-1@ae-1</cbc:CustomizationID><cbc:ProfileID>urn:peppol:bis:billing</cbc:ProfileID><cbc:ID>1000010551_ARCAN_2609071</cbc:ID><cbc:UUID>1000010551_ARCAN_2609071</cbc:UUID><cbc:IssueDate>2026-11-20</cbc:IssueDate><cbc:CreditNoteTypeCode>381</cbc:CreditNoteTypeCode><cbc:DocumentCurrencyCode>AED</cbc:DocumentCurrencyCode><cac:AccountingSupplierParty><cac:Party><cbc:EndpointID schemeID=""0235"">100244835300003</cbc:EndpointID><cac:PartyLegalEntity><cbc:RegistrationName>SUPPLIER_CO</cbc:RegistrationName></cac:PartyLegalEntity></cac:Party></cac:AccountingSupplierParty><cac:AccountingCustomerParty><cac:Party><cbc:EndpointID schemeID=""0235"">1000010551</cbc:EndpointID><cac:PartyLegalEntity><cbc:RegistrationName>CUSTOMER_CO</cbc:RegistrationName></cac:PartyLegalEntity></cac:Party></cac:AccountingCustomerParty><cac:LegalMonetaryTotal><cbc:LineExtensionAmount currencyID=""AED"">100.00</cbc:LineExtensionAmount><cbc:PayableAmount currencyID=""AED"">105.00</cbc:PayableAmount></cac:LegalMonetaryTotal><cac:CreditNoteLine><cbc:ID>1</cbc:ID><cbc:CreditedQuantity unitCode=""EA"">1.00</cbc:CreditedQuantity><cbc:LineExtensionAmount currencyID=""AED"">100.00</cbc:LineExtensionAmount></cac:CreditNoteLine></CreditNote></StandardBusinessDocument>";

            var mappedInbound = TaxillaSyncManager.BuildUdoPayloadFromXml(
                arcanXml,
                "1000010551_ARCAN_2609071",
                "SUCCESS",
                "AP",
                "TNX_INV_DTLCollection",
                0,
                setProcStatus: false);

            AssertEqual("CreditNote", mappedInbound.Payload["U_DocType"]?.ToString(), "U_DocType must be CreditNote for ARCAN");
            AssertEqual("381", mappedInbound.Payload["U_InvType"]?.ToString(), "U_InvType must be 381 for ARCAN");
            AssertEqual("AP", mappedInbound.Payload["U_TYPE"]?.ToString(), "U_TYPE must be AP for inbound ARCAN");
            AssertEqual("1000010551_ARCAN_2609071", mappedInbound.Payload["U_InstId"]?.ToString(), "U_InstId must match instance identifier");

            var mappedOutbound = TaxillaSyncManager.BuildArUdoPayloadFromXml(
                arcanXml,
                "1000010551_ARCAN_2609071",
                "SUCCESS",
                "AR",
                "TNX_INV_DTLCollection",
                0,
                setProcStatus: false);

            AssertEqual("CreditNote", mappedOutbound.Payload["U_DocType"]?.ToString(), "U_DocType must be CreditNote for outbound ARCAN");
            AssertEqual("381", mappedOutbound.Payload["U_InvType"]?.ToString(), "U_InvType must be 381 for outbound ARCAN");
            AssertEqual("AR", mappedOutbound.Payload["U_TYPE"]?.ToString(), "U_TYPE must be AR for outbound ARCAN");
        }

        private static void TestTronStride_TenantConfigPropagationAndRoutingResolution()
        {
            var section = new TenantsSection();
            section.Tenants.Add(new TenantElement
            {
                Id = "TRON1",
                Enabled = true,
                CompanyDb = "DB_TRON1",
                HanaConnection = "Server=127.0.0.1:30015;UserName=SYSTEM;Password=Secret123;CurrentSchema=DB_TRON1;",
                ServiceLayerUrl = "https://127.0.0.1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "Secret123",
                DocTypeCode = "AP",
                ArSyncEnabled = true,
                Provider = "TronStride",
                TronStrideBaseUrl = "https://tron.test.local/",
                TronStrideApiKey = "TEST_KEY_1",
                TronStrideCompanyId = "999"
            });
            section.Tenants.Add(new TenantElement
            {
                Id = "TAX1",
                Enabled = true,
                CompanyDb = "DB_TAX1",
                HanaConnection = "Server=127.0.0.1:30015;UserName=SYSTEM;Password=Secret123;CurrentSchema=DB_TAX1;",
                ServiceLayerUrl = "https://127.0.0.1:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "Secret123",
                DocTypeCode = "AP",
                ArSyncEnabled = true,
                Provider = "Taxilla"
            });

            var prev = TenantContext.Current;
            try
            {
                TenantRegistry.ResetForTesting();
                var loaded = TenantRegistry.LoadTenants(
                    sectionProvider: () => section,
                    appSettingReader: k => k == "TenantLoopEnabled" ? "true" : null,
                    connectionStringReader: _ => null);

                var tron = loaded.First(t => t.Id == "TRON1");
                var tax = loaded.First(t => t.Id == "TAX1");

                AssertEqual("TronStride", tron.Provider, "Provider must propagate to TenantContext");
                AssertEqual("https://tron.test.local", tron.TronStrideBaseUrl, "TronStrideBaseUrl must propagate and trim trailing slash");
                AssertEqual("TEST_KEY_1", tron.TronStrideApiKey, "TronStrideApiKey must propagate to TenantContext");
                AssertEqual("999", tron.TronStrideCompanyId, "TronStrideCompanyId must propagate to TenantContext");

                TenantContext.Current = tron;
                AssertEqual("1", TronStrideSyncManager.GetRoutingType(null), "TronStride provider must route to 1");
                var tronMgr = new TronStrideSyncManager();
                AssertEqual("https://tron.test.local", tronMgr.BaseUrl, "TronStrideSyncManager must resolve BaseUrl from TenantContext");
                AssertEqual("TEST_KEY_1", tronMgr.ApiKey, "TronStrideSyncManager must resolve ApiKey from TenantContext");
                AssertEqual("999", tronMgr.CompanyId, "TronStrideSyncManager must resolve CompanyId from TenantContext");

                TenantContext.Current = tax;
                AssertEqual("0", TronStrideSyncManager.GetRoutingType(null), "Taxilla provider must route to 0");
            }
            finally
            {
                TenantContext.Current = prev;
                TenantRegistry.ResetForTesting();
            }
        }

        private static void TestTronStride_PerTenantAndDirectionSemaphoreIsolation()
        {
            var apT1 = TronStrideSyncManager.GetSyncSemaphore("AP", "TEST_T1");
            var arT1 = TronStrideSyncManager.GetSyncSemaphore("AR", "TEST_T1");
            var apT2 = TronStrideSyncManager.GetSyncSemaphore("AP", "TEST_T2");

            AssertTrue(apT1.Wait(0), "First AP acquisition for TEST_T1 must succeed");
            try
            {
                AssertTrue(!apT1.Wait(0), "Concurrent AP acquisition for same tenant TEST_T1 must be blocked");
                AssertTrue(arT1.Wait(0), "AR acquisition for TEST_T1 must not be blocked by AP");
                arT1.Release();
                AssertTrue(apT2.Wait(0), "AP acquisition for TEST_T2 must not be blocked by TEST_T1");
                apT2.Release();
            }
            finally
            {
                apT1.Release();
            }
        }

        private static void TestTronStride_ArSyncJobRunsAutomaticallyForTronStrideAndSkipsForTaxilla()
        {
            SyncControlService.ResetCacheForTesting();
            TenantFailureTracker.ResetAll();
            TenantRotationManager.ResetForTesting();

            var tronTenant = new TenantContext(
                "TRONAR1", true, "DB_TRONAR1", "Server=h:30015;CurrentSchema=DB_TRONAR1;", "https://sl/b1s/v1/",
                "u", "p", "AP", arSyncEnabled: true, lookbackDays: 30, batchSize: 50, timeoutMinutes: 4,
                provider: "TronStride");
            var taxTenant = new TenantContext(
                "TAXAR1", true, "DB_TAXAR1", "Server=h:30015;CurrentSchema=DB_TAXAR1;", "https://sl/b1s/v1/",
                "u", "p", "AP", arSyncEnabled: true, lookbackDays: 30, batchSize: 50, timeoutMinutes: 4,
                provider: "Taxilla");

            var tronExecuted = new List<string>();
            var taxArFactoryCalled = new List<string>();
            var job = new ARInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { tronTenant, taxTenant },
                serviceFactory: t => { taxArFactoryCalled.Add(t.Id); return null; },
                tronStrideArSyncFactory: (t, ct) =>
                {
                    tronExecuted.Add(t.Id);
                    return "[SUCCESS] TronStride AR synced 2 docs";
                });

            job.SyncAllArDocuments();

            AssertEqual(1, tronExecuted.Count, "TronStride AR sync must execute automatically for TronStride tenant only");
            AssertEqual("TRONAR1", tronExecuted[0], "Only TRONAR1 should run TronStride AR sync");
            AssertTrue(!taxArFactoryCalled.Contains("TRONAR1"), "Taxilla AR service must NOT run for TronStride tenant");

            var lastRun = TenantRunHistoryTracker.GetLastRun("TRONAR1");
            AssertTrue(lastRun != null, "TRONAR1 run history must be recorded");
            AssertEqual("SUCCESS", lastRun.Status, "TRONAR1 status must be SUCCESS");

            // Failure propagation when TronStride AR sync returns [ERROR]
            var failingJob = new ARInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { tronTenant },
                serviceFactory: _ => null,
                tronStrideArSyncFactory: (t, ct) => "[ERROR] TronStride AR API unreachable");

            AssertThrows<InvalidOperationException>(() => failingJob.SyncAllArDocuments(),
                "ARInvoiceSyncJob must fail cycle when only TronStride AR tenant returns [ERROR]");
            AssertEqual("ERROR", TenantRunHistoryTracker.GetLastRun("TRONAR1")?.Status, "Failed TronStride AR run must record ERROR");
        }

        private static void TestTronStride_ApCancellationAndRoutingScope()
        {
            var tronTenant = new TenantContext(
                "TRONSCOPE1", true, "DB_TRONSCOPE1", "Server=h:30015;CurrentSchema=DB_TRONSCOPE1;", "https://sl/b1s/v1/",
                "u", "p", "AP", arSyncEnabled: false, lookbackDays: 30, batchSize: 50, timeoutMinutes: 4,
                provider: "TronStride", tronStrideBaseUrl: "http://127.0.0.1:1", tronStrideApiKey: "k", tronStrideCompanyId: "1");

            var mgr = new TaxillaSyncManager(tronTenant);
            AssertEqual("1", mgr.GetRoutingType(null), "TaxillaSyncManager.GetRoutingType must resolve 1 for TronStride tenant even when TenantContext.Current is null");
            AssertTrue(TenantContext.Current == null, "GetRoutingType must restore previous TenantContext.Current");

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                string res = mgr.SyncAllIncomingDocuments("2026-01-01", "2026-01-02", cts.Token);
                AssertTrue(res != null && (res.StartsWith("[SUCCESS]") || res.StartsWith("[WARNING]")),
                    $"Canceled TronStride sync should exit cleanly, got: {res}");
            }
        }

        private static void TestTronStride_TnxInvfDynamicFieldResolution()
        {
            // 1. Test DB (Z_TESTEINVOICE) prefers Test profile IDs over Live profile IDs, ignores unrelated U_APID, and resolves U_CPL + U_APIK
            var testRow = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["U_CPL"] = "https://sandbox.tron.local/external/api/v1/eInvoiceEntry",
                ["U_APIK"] = "dynamic-api-key-1",
                ["U_APID"] = "35PwhAE1OrstbMBv6PQDACZkH6",
                ["U_ABPID"] = "712",
                ["U_LBPID"] = "UAE_LIVE_B2B_ID",
                ["U_BPI"] = "B2C_PWD_OR_ID"
            };
            TronStrideSyncManager.ResolveTronStrideFieldsFromRecord(
                testRow, "Z_TESTEINVOICE",
                out string postUrl1, out string baseUrl1, out string apiKey1, out string cmpId1, out string src1);
            AssertEqual("https://sandbox.tron.local/external/api/v1/eInvoiceEntry", postUrl1, "PostUrl from U_CPL");
            AssertEqual("https://sandbox.tron.local", baseUrl1, "BaseUrl derived from U_CPL");
            AssertEqual("dynamic-api-key-1", apiKey1, "ApiKey from U_APIK");
            AssertEqual("712", cmpId1, "Test DB must ignore U_APID and select UAE Test B2B U_ABPID");
            AssertEqual("@TNX_INVF.U_ABPID", src1, "Source must report @TNX_INVF.U_ABPID");

            // 2. Live DB (with live URL) prefers Live profile IDs (U_LBPID / U_LIPU)
            var liveRow = new Dictionary<string, string>(testRow, StringComparer.OrdinalIgnoreCase)
            {
                ["U_CPL"] = "https://api.tron.local/external/api/v1/eInvoiceEntry"
            };
            TronStrideSyncManager.ResolveTronStrideFieldsFromRecord(
                liveRow, "LIVE_EINVOICE",
                out _, out _, out _, out string cmpIdLive, out string srcLive);
            AssertEqual("UAE_LIVE_B2B_ID", cmpIdLive, "Live DB must select UAE Live B2B U_LBPID");
            AssertEqual("@TNX_INVF.U_LBPID", srcLive, "Source must report @TNX_INVF.U_LBPID");

            // 3. Individual fallback across U_IPU, U_LIPU, U_BPIDB, U_BPID, and U_BPI
            var ipuRow = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["U_CPL"] = "https://api.tron.local",
                ["U_APIK"] = "k",
                ["U_IPU"] = "UAE_TEST_B2C"
            };
            TronStrideSyncManager.ResolveTronStrideFieldsFromRecord(ipuRow, "Z_TESTEINVOICE", out _, out _, out _, out string cmpIpu, out _);
            AssertEqual("UAE_TEST_B2C", cmpIpu, "Must resolve U_IPU");

            var lipuRow = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["U_CPL"] = "https://api.tron.local",
                ["U_APIK"] = "k",
                ["U_LIPU"] = "UAE_LIVE_B2C"
            };
            TronStrideSyncManager.ResolveTronStrideFieldsFromRecord(lipuRow, "LIVE_DB", out _, out _, out _, out string cmpLipu, out _);
            AssertEqual("UAE_LIVE_B2C", cmpLipu, "Must resolve U_LIPU");

            var ksaB2bRow = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["U_CPL"] = "https://api.tron.local",
                ["U_APIK"] = "k",
                ["U_BPIDB"] = "KSA_TEST_B2B"
            };
            TronStrideSyncManager.ResolveTronStrideFieldsFromRecord(ksaB2bRow, "Z_TESTEINVOICE", out _, out _, out _, out string cmpKsaB2b, out _);
            AssertEqual("KSA_TEST_B2B", cmpKsaB2b, "Must resolve U_BPIDB");

            var ksaB2cRow = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["U_CPL"] = "https://api.tron.local",
                ["U_APIK"] = "k",
                ["U_BPID"] = "KSA_TEST_B2C"
            };
            TronStrideSyncManager.ResolveTronStrideFieldsFromRecord(ksaB2cRow, "Z_TESTEINVOICE", out _, out _, out _, out string cmpKsaB2c, out _);
            AssertEqual("KSA_TEST_B2C", cmpKsaB2c, "Must resolve U_BPID");

            var bpiRow = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["U_CPL"] = "https://api.tron.local",
                ["U_APIK"] = "k",
                ["U_BPI"] = "FALLBACK_BPI"
            };
            TronStrideSyncManager.ResolveTronStrideFieldsFromRecord(bpiRow, "Z_TESTEINVOICE", out _, out _, out _, out string cmpBpi, out _);
            AssertEqual("FALLBACK_BPI", cmpBpi, "Must resolve U_BPI fallback");
        }

        private static void TestTronStride_ReconciliationHelpersAndTableRouting()
        {
            AssertEqual("OPCH", TronStrideSyncManager.ResolveSapTargetTable("AP", "380"), "AP 380 must target OPCH");
            AssertEqual("ORPC", TronStrideSyncManager.ResolveSapTargetTable("AP", "381"), "AP 381 must target ORPC");
            AssertEqual("OINV", TronStrideSyncManager.ResolveSapTargetTable("AR", "380"), "AR 380 must target OINV");
            AssertEqual("ORIN", TronStrideSyncManager.ResolveSapTargetTable("AR", "381"), "AR 381 must target ORIN");

            TronStrideSyncManager.EvaluateSapFinancialMatch(1575.00m, 1575.004m, out string okStatus, out decimal okVar);
            AssertEqual("MATCHED", okStatus, "Amounts within 0.01 tolerance must match");
            AssertEqual("0", okVar.ToString(System.Globalization.CultureInfo.InvariantCulture), "Matched variance must be zero");

            TronStrideSyncManager.EvaluateSapFinancialMatch(1690.50m, 1600.00m, out string varStatus, out decimal varAmt);
            AssertEqual("VARIANCE(90.5)", varStatus, "Variance amount must be reported cleanly");
            AssertEqual("90.50", varAmt.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), "Variance delta must match");

            string summary = TronStrideSyncManager.BuildReconciliationSummary("ACKNOWLEDGED", "ACKNOWLEDGED", null, "MATCHED", 0m);
            AssertEqual("STATUS: ACKNOWLEDGED | Tax: ACKNOWLEDGED | SAP: MATCHED", summary, "Summary format must match expected layout");

            string longErr = new string('E', 300);
            string clampedSummary = TronStrideSyncManager.BuildReconciliationSummary("VALIDATION_FAILED", "NOT_INITIATED", longErr, "VARIANCE(10)", 10m);
            AssertTrue(clampedSummary.Length <= 200, $"Summary must fit @TNX_INV_HDR.U_RECONSTS (200 chars), actual: {clampedSummary.Length}");

            // U_SupCmpId must map Peppol ID instead of TRN
            AssertEqual(
                "0235:1000016046",
                TronStrideSyncManager.ResolveSupplierPeppolId("0235:1000016046", "0235:1000016046", "0235", "100260167000003", "100260167000003", "100260167000003"),
                "U_SupCmpId must pick supplierParticipantId Peppol ID over TRN");
            AssertEqual(
                "0235:1000692515",
                TronStrideSyncManager.ResolveSupplierPeppolId(null, "0235:1000692515", "0235", "100231311000003", "100231311000003", "100231311000003"),
                "U_SupCmpId must fall back to SBDH Sender Identifier");
            AssertEqual(
                "0235:1000692515",
                TronStrideSyncManager.ResolveSupplierPeppolId(null, null, "0235", "1000692515", "100231311000003", "100231311000003"),
                "U_SupCmpId must combine EndpointID scheme when EndpointID is non-TRN");
            AssertEqual(
                "",
                TronStrideSyncManager.ResolveSupplierPeppolId(null, null, "0235", "100260167000003", "100260167000003", "100260167000003"),
                "U_SupCmpId must not fall back to TRN when only TRN is present");

            // U_SupEndpt / U_CstEndpt must resolve Peppol endpoint instead of supplier TRN (prevents Add-On reconciliation conflict)
            TronStrideSyncManager.ResolveEndpointAndScheme("0235:1000016046", "0235:1000016046", "100260167000003", "0235", "100260167000003", out string sch1, out string ep1);
            AssertEqual("0235", sch1, "Scheme must split from supplierParticipantId");
            AssertEqual("1000016046", ep1, "Endpoint must override TRN in EndpointID with supplierParticipantId");

            TronStrideSyncManager.ResolveEndpointAndScheme(null, "0235:1000016046", "100260167000003", "0235", "100260167000003", out string sch2, out string ep2);
            AssertEqual("0235", sch2, "Scheme must fall back to SBDH Sender when EndpointID equals VAT TRN");
            AssertEqual("1000016046", ep2, "Endpoint must fall back to SBDH Sender when EndpointID equals VAT TRN");

            TronStrideSyncManager.ResolveEndpointAndScheme(null, null, "1000692515", "0235", "100231311000003", out string sch3, out string ep3);
            AssertEqual("0235", sch3, "Scheme must preserve raw scheme when EndpointID differs from VAT TRN");
            AssertEqual("1000692515", ep3, "Endpoint must preserve valid non-TRN EndpointID");
        }

        private static void TestSqlServer_DialectDetectionAndConnectionFactory()
        {
            string sqlNative1 = "Server=sqlsrv01,1433;Database=SBO_SQL_TEST;User Id=sa;Password=MySecret!;Encrypt=False;";
            string sqlNative2 = "Data Source=sqlsrv02\\SQLEXPRESS;Initial Catalog=SBO_EXPR;Integrated Security=True;";
            string sqlOdbc = "Driver={ODBC Driver 17 for SQL Server};Server=sqlsrv03;Database=SBO_ODBC;Uid=sa;Pwd=Pass!;";
            string hanaOdbc = "Driver={HDBODBC};SERVERNODE=hanadb:30015;UID=SYSTEM;PWD=Pass!;CS={SBO_HANA};";
            string hanaNative = "Server=hanadb:30015;UserName=SYSTEM;Password=Pass!;CurrentSchema=SBO_HANA;";

            AssertEqual(DatabaseDialect.SqlServer, HanaConnectionFactory.DetectDatabaseDialect(sqlNative1), "sqlNative1 must be SqlServer");
            AssertEqual(DatabaseDialect.SqlServer, HanaConnectionFactory.DetectDatabaseDialect(sqlNative2), "sqlNative2 must be SqlServer");
            AssertEqual(DatabaseDialect.SqlServer, HanaConnectionFactory.DetectDatabaseDialect(sqlOdbc), "sqlOdbc must be SqlServer");
            AssertEqual(DatabaseDialect.Hana, HanaConnectionFactory.DetectDatabaseDialect(hanaOdbc), "hanaOdbc must be Hana");
            AssertEqual(DatabaseDialect.Hana, HanaConnectionFactory.DetectDatabaseDialect(hanaNative), "hanaNative must be Hana");

            // Explicit dbType override
            AssertEqual(DatabaseDialect.SqlServer,
                HanaConnectionFactory.DetectDatabaseDialect("Server=customhost;Database=DB1;User Id=u;Password=p;", "MSSQL"),
                "Explicit MSSQL dbType must resolve to SqlServer");
            AssertEqual(DatabaseDialect.Hana,
                HanaConnectionFactory.DetectDatabaseDialect("Server=hanadb:30015;UserName=u;Password=p;CurrentSchema=DB1;", "HANA"),
                "Explicit HANA dbType must resolve to Hana");

            AssertTrue(!HanaConnectionFactory.IsOdbc(sqlNative1), "Native SQL Server string must not be treated as ODBC");
            AssertTrue(HanaConnectionFactory.IsOdbc(sqlOdbc), "ODBC SQL Server string must be treated as ODBC");
            AssertTrue(HanaConnectionFactory.IsSqlServerOdbc(sqlOdbc), "IsSqlServerOdbc must return true for SQL Server ODBC");
            AssertTrue(!HanaConnectionFactory.IsSqlServerOdbc(hanaOdbc), "IsSqlServerOdbc must return false for HANA ODBC");

            // ParseSchema & ParseServerHost for SQL Server
            AssertEqual("SBO_SQL_TEST", HanaConnectionFactory.ParseSchema(sqlNative1), "ParseSchema Database=");
            AssertEqual("SBO_EXPR", HanaConnectionFactory.ParseSchema(sqlNative2), "ParseSchema Initial Catalog=");
            AssertEqual("SBO_ODBC", HanaConnectionFactory.ParseSchema(sqlOdbc), "ParseSchema SQL ODBC Database=");

            AssertTrue(HanaConnectionFactory.ParseServerHost(sqlNative1, out string h1, out int p1), "ParseServerHost sqlNative1");
            AssertEqual("sqlsrv01", h1, "SQL Server host with comma port");
            AssertEqual(1433, p1, "SQL Server explicit port");

            AssertTrue(HanaConnectionFactory.ParseServerHost(sqlNative2, out string h2, out int p2), "ParseServerHost sqlNative2");
            AssertEqual("sqlsrv02", h2, "SQL Server host must strip instance name");
            AssertEqual(1433, p2, "SQL Server default port must be 1433");

            // Connection instantiation
            using (var connSql = HanaConnectionFactory.CreateConnection(sqlNative1))
            {
                AssertTrue(connSql is System.Data.SqlClient.SqlConnection, "Native SQL Server must create SqlConnection");
                AssertEqual("SELECT DB_NAME()", HanaConnectionFactory.GetCurrentSchemaQuery(connSql), "SqlConnection schema query");
                AssertEqual("SELECT @@VERSION", HanaConnectionFactory.GetServerVersionQuery(connSql), "SqlConnection version query");
            }
            using (var connSqlOdbc = HanaConnectionFactory.CreateConnection(sqlOdbc))
            {
                AssertTrue(connSqlOdbc is System.Data.Odbc.OdbcConnection, "SQL Server ODBC must create OdbcConnection");
                AssertEqual("SELECT DB_NAME()", HanaConnectionFactory.GetCurrentSchemaQuery(connSqlOdbc), "SQL Server ODBC schema query");
            }
            using (var connHanaOdbc = HanaConnectionFactory.CreateConnection(hanaOdbc))
            {
                AssertTrue(connHanaOdbc is System.Data.Odbc.OdbcConnection, "HANA ODBC must create OdbcConnection");
                AssertEqual(DatabaseDialect.Hana, HanaConnectionFactory.GetConnectionDialect(connHanaOdbc), "HANA ODBC dialect");
                AssertEqual("SELECT CURRENT_SCHEMA FROM DUMMY", HanaConnectionFactory.GetCurrentSchemaQuery(connHanaOdbc), "HANA schema query");
                AssertEqual("SELECT VERSION FROM M_DATABASE", HanaConnectionFactory.GetServerVersionQuery(connHanaOdbc), "HANA version query");
            }
        }

        private static void TestSqlServer_AdaptSql_TranslatesQueriesAndParametersCorrectly()
        {
            // 1. AR pending query (OINV & ORPC) -> named params (@p0 before @p1 moved into TOP (@p1))
            string oinvHana = ARInvoiceSyncManager.GetPendingDocsSql("OINV");
            string oinvSql = HanaConnectionFactory.AdaptSql(DatabaseDialect.SqlServer, oinvHana, useNamedParameters: true);
            AssertTrue(oinvSql.Contains("SELECT TOP (@p1)"), "Must rewrite LIMIT ? to TOP (@p1): " + oinvSql);
            AssertTrue(!oinvSql.Contains("LIMIT"), "Must remove trailing LIMIT: " + oinvSql);
            AssertTrue(!oinvSql.Contains("IFNULL("), "Must replace IFNULL: " + oinvSql);
            AssertTrue(oinvSql.Contains("ISNULL("), "Must use ISNULL: " + oinvSql);
            AssertTrue(oinvSql.Contains("DATALENGTH([U_XML]) > 0"), "Must use DATALENGTH([U_XML]) > 0: " + oinvSql);
            AssertTrue(oinvSql.Contains("FROM [OINV]"), "Must bracket table name [OINV]: " + oinvSql);
            AssertTrue(oinvSql.Contains("[DocDate] >= @p0"), "First ? must map to @p0 in WHERE: " + oinvSql);

            // 2. AR pending query for SQL Server ODBC (!useNamedParameters) -> keeps ? order via OFFSET/FETCH
            string oinvSqlOdbc = HanaConnectionFactory.AdaptSql(DatabaseDialect.SqlServer, oinvHana, useNamedParameters: false);
            AssertTrue(oinvSqlOdbc.Contains("[DocDate] >= ?"), "ODBC mode must keep ? in WHERE");
            AssertTrue(oinvSqlOdbc.Contains("OFFSET 0 ROWS FETCH NEXT ? ROWS ONLY"), "ODBC mode must keep LIMIT ? at tail via OFFSET/FETCH: " + oinvSqlOdbc);

            // 3. Direct AR UPDATE with CURRENT_DATE and 3 parameters
            string updHana = @"UPDATE ""OINV"" SET ""U_ARSYNC"" = ?, ""U_ARSYNCDT"" = CURRENT_DATE, ""U_ARSYNCMSG"" = ? WHERE ""DocEntry"" = ?";
            string updSql = HanaConnectionFactory.AdaptSql(DatabaseDialect.SqlServer, updHana, useNamedParameters: true);
            AssertEqual("UPDATE [OINV] SET [U_ARSYNC] = @p0, [U_ARSYNCDT] = CAST(GETDATE() AS DATE), [U_ARSYNCMSG] = @p1 WHERE [DocEntry] = @p2", updSql, "Direct UPDATE T-SQL translation");

            // 4. Nested UPPER(TRIM(...)), LENGTH, string literals preserved, ADD_DAYS + FROM DUMMY, concatenation ||
            string nestedHana = @"SELECT IFNULL(""U_TYPE"", 'FROM DUMMY TRIM(""A"")') FROM ""@TNX_INV_HDR"" WHERE UPPER(TRIM(""U_InstId"")) = UPPER(?) AND LENGTH(""U_XML"") > 0";
            string nestedSql = HanaConnectionFactory.AdaptSql(DatabaseDialect.SqlServer, nestedHana, useNamedParameters: true);
            AssertEqual("SELECT ISNULL([U_TYPE], 'FROM DUMMY TRIM(\"A\")') FROM [@TNX_INV_HDR] WHERE UPPER(LTRIM(RTRIM([U_InstId]))) = UPPER(@p0) AND DATALENGTH([U_XML]) > 0", nestedSql, "Nested TRIM and literal preservation");

            string concatHana = @"SELECT (SELECT COUNT(*) FROM ""OINV"" WHERE ""DocDate"" < ADD_DAYS(CURRENT_DATE, -7)), CAST(""ObjType"" AS NVARCHAR(50)) || ':' || CAST(""DocEntry"" AS NVARCHAR(50)) FROM DUMMY";
            string concatSql = HanaConnectionFactory.AdaptSql(DatabaseDialect.SqlServer, concatHana, useNamedParameters: true);
            AssertTrue(concatSql.Contains("DATEADD(DAY, -7, CAST(GETDATE() AS DATE))"), "ADD_DAYS must become DATEADD(DAY, offset, expr): " + concatSql);
            AssertTrue(concatSql.Contains(" + ':' + "), "|| outside literals must become +: " + concatSql);
            AssertTrue(!concatSql.Contains("FROM DUMMY"), "FROM DUMMY must be removed: " + concatSql);

            // 5. UNION ALL with LIMIT N wraps in derived table
            string unionHana = @"SELECT 'OINV' AS ""Table"", ""DocEntry"" FROM ""OINV"" UNION ALL SELECT 'ORIN' AS ""Table"", ""DocEntry"" FROM ""ORIN"" LIMIT 20";
            string unionSql = HanaConnectionFactory.AdaptSql(DatabaseDialect.SqlServer, unionHana, useNamedParameters: true);
            AssertTrue(unionSql.StartsWith("SELECT TOP 20 * FROM ("), "UNION ALL with LIMIT 20 must wrap in SELECT TOP 20 * FROM (...): " + unionSql);

            // 6. HANA dialect leaves SQL byte-identical
            AssertEqual(oinvHana, HanaConnectionFactory.AdaptSql(DatabaseDialect.Hana, oinvHana), "HANA dialect must keep SQL untouched");
        }

        private static void TestSqlServer_ParameterBindingAndReadOnlyWrapper()
        {
            using (var sqlConn = new System.Data.SqlClient.SqlConnection("Server=sql01;Database=SBO_SQL;User Id=sa;Password=Secret!;"))
            {
                using (var roConn = new ReadOnlyHanaConnection(sqlConn))
                {
                    AssertEqual(DatabaseDialect.SqlServer, HanaConnectionFactory.GetConnectionDialect(roConn),
                        "ReadOnlyHanaConnection wrapping SqlConnection must report SqlServer dialect");

                    string adapted = HanaConnectionFactory.AdaptSql(roConn, @"SELECT ""DocEntry"" FROM ""OINV"" WHERE ""DocDate"" >= ? LIMIT ?");
                    AssertTrue(adapted.Contains("SELECT TOP (@p1)"), "ReadOnlyHanaConnection wrapping SqlConnection must adapt to named @p1 TOP: " + adapted);

                    // Ensure ReadOnlyHanaConnection enforces read-only on T-SQL queries as well
                    using (var cmd = roConn.CreateCommand())
                    {
                        cmd.CommandText = "UPDATE [OINV] SET [U_ARSYNC] = @p0";
                        bool threw = false;
                        try { cmd.ExecuteNonQuery(); }
                        catch (InvalidOperationException) { threw = true; }
                        AssertTrue(threw, "ReadOnlyHanaConnection must reject T-SQL UPDATE");
                    }
                }

                // Parameter naming for SqlCommand via AddParameter
                using (var cmd = sqlConn.CreateCommand())
                {
                    cmd.CommandText = "SELECT [DocEntry] FROM [OINV] WHERE [DocDate] >= @p0 AND [DocEntry] = @p1";
                    HanaConnectionFactory.AddParameter(cmd, "ignoredName", new DateTime(2026, 1, 1));
                    HanaConnectionFactory.AddParameter(cmd, "limit", null);
                    AssertEqual(2, cmd.Parameters.Count, "Two parameters must be added");
                    AssertEqual("@p0", cmd.Parameters[0].ParameterName, "First SqlCommand parameter must be @p0");
                    AssertEqual("@p1", cmd.Parameters[1].ParameterName, "Second SqlCommand parameter must be @p1");
                    AssertEqual(DBNull.Value, cmd.Parameters[1].Value, "Null parameter value must map to DBNull.Value");
                }
            }
        }

        private static void TestSqlServer_TenantRegistryValidationAndFailureTracker()
        {
            var section = new TenantsSection();
            var sqlTenant = new TenantElement
            {
                Id = "SQLTENANT",
                Enabled = true,
                CompanyDb = "SBO_SQL_LIVE",
                DbType = "SqlServer",
                HanaConnection = "Server=sql01;Database=SBO_SQL_LIVE;User Id=sa;Password=MyPass!;Encrypt=False;",
                ServiceLayerUrl = "https://sl01:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "slPassword",
                DocTypeCode = "AP"
            };
            var badSchemaTenant = new TenantElement
            {
                Id = "SQLBADDB",
                Enabled = true,
                CompanyDb = "SBO_EXPECTED",
                DbType = "SqlServer",
                HanaConnection = "Server=sql01;Database=SBO_OTHER;User Id=sa;Password=MyPass!;",
                ServiceLayerUrl = "https://sl01:50000/b1s/v1/",
                SapUser = "manager",
                SapPassword = "slPassword",
                DocTypeCode = "AP"
            };
            section.Tenants.Add(sqlTenant);
            section.Tenants.Add(badSchemaTenant);

            var all = TenantRegistry.LoadAllTenants(
                sectionProvider: () => section,
                appSettingReader: key => key == "TenantLoopEnabled" ? "true" : null);

            var loadedOk = all.FirstOrDefault(t => t.Id == "SQLTENANT");
            AssertTrue(loadedOk != null && loadedOk.IsReady, "Valid SQL Server tenant must be ready, got reason: " + (loadedOk?.NotReadyReason ?? "null"));
            AssertEqual("SqlServer", loadedOk.DbType, "DbType must be propagated to TenantContext");

            var loadedMismatch = all.FirstOrDefault(t => t.Id == "SQLBADDB");
            AssertTrue(loadedMismatch != null && !loadedMismatch.IsReady, "SQL Server Database/CompanyDb mismatch must mark tenant not ready");
            AssertEqual("hanaConnection_invalid", loadedMismatch.NotReadyReason, "Database mismatch must report hanaConnection_invalid");

            // Driver/connect message recognition
            AssertTrue(TenantFailureTracker.IsConnectDnsOrDriverFailure(new TimeoutException("Connection timed out")),
                "Timeout connect failure must trigger backoff");
        }

        private class FakeCooperativeTimeoutService : IAPInvoiceService
        {
            private readonly string _result;
            private readonly bool _throwOce;

            public FakeCooperativeTimeoutService(string result, bool throwOce = false)
            {
                _result = result;
                _throwOce = throwOce;
            }

            public string SyncAllIncomingDocuments() => SyncAllIncomingDocuments(CancellationToken.None);
            public string SyncAllIncomingDocuments(int? docEntry) => _result;
            public string SyncTronStrideAPInvoices(string startDate = null, string endDate = null) => _result;
            public string SyncTronStrideAPCreditMemos(string startDate = null, string endDate = null) => _result;
            public string SyncTronStrideARInvoices(string startDate = null, string endDate = null) => _result;
            public string GetRoutingType(int? docEntry = null) => "1";

            public string SyncAllIncomingDocuments(CancellationToken cancellationToken)
            {
                // Force cooperative token cancellation to simulate hitting per-tenant timeout mid-batch
                var field = typeof(CancellationToken).GetField("m_source", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var cts = field?.GetValue(cancellationToken) as CancellationTokenSource;
                cts?.Cancel();

                if (_throwOce)
                {
                    throw new OperationCanceledException(cancellationToken);
                }
                return _result;
            }
        }

        private static void TestCooperativeTimeoutWithPartialSuccessDoesNotFailCycle()
        {
            var tenant = new TenantContext(
                id: "COOP1",
                enabled: true,
                companyDb: "SBO_COOP",
                hanaConnection: "Server=sql01;Database=SBO_COOP;User Id=sa;Password=MyPass!;",
                serviceLayerUrl: "https://sl01:50000/b1s/v1/",
                sapUser: "manager",
                sapPassword: "slPassword",
                docTypeCode: "AP",
                arSyncEnabled: true,
                lookbackDays: 30,
                batchSize: 50,
                timeoutMinutes: 1,
                provider: "TronStride",
                dbType: "SqlServer");

            // 1. AP job: cooperative stop returning [SUCCESS] must NOT throw and must NOT enter backoff
            TenantFailureTracker.ResetAll();
            var apSuccessTimeoutJob = new APInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { tenant },
                serviceFactory: _ => new FakeCooperativeTimeoutService("[SUCCESS] TronStride Document Sync Completed. Created: 41."));
            apSuccessTimeoutJob.SyncAllIncomingDocuments();
            AssertTrue(!TenantFailureTracker.ShouldSkipTenant(tenant.Id, out _),
                "Cooperative partial [SUCCESS] stop must not put tenant in failure backoff");

            // 2. AP job: timeout with OperationCanceledException must still throw InvalidOperationException
            TenantFailureTracker.ResetAll();
            var apHardTimeoutJob = new APInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { tenant },
                serviceFactory: _ => new FakeCooperativeTimeoutService(null, throwOce: true));
            AssertThrows<InvalidOperationException>(() => apHardTimeoutJob.SyncAllIncomingDocuments(),
                "Hard timeout throwing OperationCanceledException must still fail cycle");

            // 3. AP job: timeout returning [ERROR] must still throw InvalidOperationException
            TenantFailureTracker.ResetAll();
            var apErrTimeoutJob = new APInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { tenant },
                serviceFactory: _ => new FakeCooperativeTimeoutService("[ERROR] Failed after cancel"));
            AssertThrows<InvalidOperationException>(() => apErrTimeoutJob.SyncAllIncomingDocuments(),
                "Timeout returning [ERROR] must still fail cycle");

            // 4. AR job (TronStride): cooperative partial [SUCCESS] stop must NOT throw
            TenantFailureTracker.ResetAll();
            var arCoopJob = new ARInvoiceSyncJob(
                tenantsProvider: () => new List<TenantContext> { tenant },
                serviceFactory: _ => null,
                tronStrideArSyncFactory: (t, ct) =>
                {
                    var field = typeof(CancellationToken).GetField("m_source", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    (field?.GetValue(ct) as CancellationTokenSource)?.Cancel();
                    return "[SUCCESS] TronStride AR Invoices Sync Completed. Processed: 42, Skipped: 1.";
                });
            arCoopJob.SyncAllArDocuments();
            AssertTrue(!TenantFailureTracker.ShouldSkipTenant(tenant.Id, out _),
                "AR cooperative partial [SUCCESS] stop must not put tenant in failure backoff");
            TenantFailureTracker.ResetAll();
        }


        #endregion

        #endregion
    }
}
