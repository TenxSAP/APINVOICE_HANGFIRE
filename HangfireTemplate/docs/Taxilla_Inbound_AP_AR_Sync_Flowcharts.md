# Taxilla Inbound AP/AR Document Sync — Detailed Flowcharts & Diagrams

> **Note:** Mermaid diagrams in this document are verified against `Services\APINVOICE_SYNC.cs`, `Services\APInvoiceSyncJob.cs`, and `Startup.cs`, and have not been render-checked via `mmdc` (not installed in this environment).

---

## A. Overall Integration Flow

```mermaid
flowchart TD
    Startup["Startup.Configuration (Startup.cs:20)"] --> RegJob["RecurringJob.AddOrUpdate('sync-all-incoming-ap-documents', '*/5 * * * *')"]
    RegJob --> JobExec["APInvoiceSyncJob.SyncAllIncomingDocuments()"]
    JobExec --> SyncParam["TaxillaSyncManager.SyncAllIncomingDocuments()"]
    SyncParam --> Sem{"_syncSemaphore.Wait(0)"}
    Sem -- False --> Busy["Log RUN_LOCK_BUSY"] --> RetWarn(["Return [WARNING]"])
    Sem -- True --> CfgLoad["RUN_LOCK_ACQUIRED -> LoadConfig()"]

    CfgLoad -- Exception --> CfgFail["Log CONFIG_LOAD Error -> RUN_END"] --> SemRel["finally: _syncSemaphore.Release()"]
    CfgLoad -- OK --> RunStart["Log CONFIG_LOAD & RUN_START"] --> Auth["GetTaxillaAuthToken()"]

    Auth -- Empty --> AuthFail["Log TAXILLA_AUTH_FAIL -> RUN_END"] --> SemRel
    Auth -- Token --> FetchPage["LIST_PAGE (fetchSize=100)"]

    FetchPage --> EmptyPage{"items == null or Count == 0?"}
    EmptyPage -- Yes --> Summary["FormatSyncSummary -> Log RUN_END"] --> SemRel
    EmptyPage -- No --> DocLoop{"Next item in items?"}

    DocLoop -- No --> PageEnd["Log PAGE_END"] --> More{"items.Count < 100?"}
    More -- Yes --> Summary
    More -- No --> NextPage["pagingState++"] --> FetchPage

    DocLoop -- Yes --> DupMem1{"In processedIdentifiers?"}
    DupMem1 -- Yes --> DocLoop
    DupMem1 -- No --> DupDb1{"IsDocumentDuplicate(transactionId)"}

    DupDb1 -- True --> Skip1["ClearRetryState, totalSkipped++<br/>DOC_RESULT: SKIPPED_DUPLICATE"] --> DocLoop
    DupDb1 -- False --> RetryChk["CheckRetryEligibility()"]

    RetryChk -- Exhausted --> ExOut["totalExhausted++, DOC_RESULT: EXHAUSTED"] --> DocLoop
    RetryChk -- InBackoff --> DefOut["totalDeferred++, DOC_RESULT: DEFERRED"] --> DocLoop
    RetryChk -- Eligible --> Status["GetDocumentStatus()"]

    Status -- "FlowTransactionId empty" --> Fail1["RecordRetryFailure, totalFailed++<br/>DOC_RESULT: FAILED"] --> DocLoop
    Status -- OK --> Dup2{"In processedIdentifiers or<br/>IsDocumentDuplicate(FlowTransactionId)"}

    Dup2 -- True --> Skip2["ClearRetryState, totalSkipped++<br/>DOC_RESULT: SKIPPED_DUPLICATE"] --> DocLoop
    Dup2 -- False --> Xml["GetDocumentXmlStream()"]

    Xml -- Empty --> Fail2["RecordRetryFailure, totalFailed++<br/>DOC_RESULT: FAILED"] --> DocLoop
    Xml -- OK --> Map["ParseAndSaveComprehensiveDataToUDO()<br/>DOC_KIND_DETECTED & DOC_MAP"]

    Map --> SlLogin["Service Layer Login -> SL_DUPLICATE_RECHECK -> POST UDO -> Logout"]
    SlLogin -- Exception --> CatchDoc["RecordRetryFailure, totalFailed++<br/>DOC_RESULT: FAILED"] --> DocLoop
    SlLogin -- "saved == false" --> Skip3["ClearRetryState, totalSkipped++<br/>DOC_RESULT: SKIPPED_DUPLICATE"] --> DocLoop
    SlLogin -- "saved == true" --> ProcOk["ClearRetryState, totalProcessed++<br/>DOC_RESULT: PROCESSED"] --> DocLoop
```

---

## B. Configuration Loading Flow

```mermaid
flowchart TD
    StartCfg["DefaultTaxillaConfigProvider.LoadConfig()"] --> ReadHana["ReadHanaTnxInvfRow()<br/>SELECT U_UTA,U_CPL,U_USM,U_BPI,U_ACMQRC FROM @TNX_INVF"]
    ReadHana -- Exception --> CaptureErr["Capture rowSourceNote; continue to fallbacks"]
    ReadHana -- "0 or 1 row" --> ResolveTaxilla

    CaptureErr --> ResolveTaxilla["ResolveWithFallback:<br/>TokenUrl (@TNX_INVF.U_UTA -> appSettings:TaxillaTokenUrl)<br/>ClientId (@TNX_INVF.U_USM -> appSettings:TaxillaClientId)<br/>ClientSecret (@TNX_INVF.U_BPI -> appSettings:TaxillaClientSecret)<br/>PostUrl (@TNX_INVF.U_CPL -> appSettings:TaxillaPostUrl)"]

    ResolveTaxilla --> BaseChk{"appSettings:TaxillaBaseUrl<br/>non-empty?"}
    BaseChk -- Yes --> UseBase["Trim & TrimEnd('/')"]
    BaseChk -- No --> DeriveBase["DeriveBaseUrlFromTokenUrl(tokenUrl)"]

    UseBase --> ReadSl["Read appSettings:<br/>TaxillaServiceLayerUrl, TaxillaSapCompanyDb,<br/>TaxillaSapUser, TaxillaSapPassword"]
    DeriveBase --> ReadSl

    ReadSl --> OptDefaults["Apply optional defaults:<br/>UdoEndpoint = 'TNX_INV_UDO'<br/>ChildCollection = 'TNX_INV_DTLCollection'<br/>DocTypeCode = 'AP' (warn if not AR/AP)<br/>SetProcStatus = false (warn if invalid bool)"]

    OptDefaults --> ValidateReq{"Any required field missing?<br/>(TokenUrl, ClientId, ClientSecret, BaseUrl,<br/>ServiceLayerUrl, CompanyDb, SapUser, SapPassword)"}
    ValidateReq -- Yes --> ThrowMissing["Throw InvalidOperationException<br/>(CONFIG_LOAD error)"]
    ValidateReq -- No --> ValidateUri["ValidateAbsoluteHttpUri:<br/>TokenUrl, BaseUrl, ServiceLayerUrl"]

    ValidateUri -- Invalid --> ThrowUri["Throw InvalidOperationException"]
    ValidateUri -- Valid --> ReturnCfg(["Return TaxillaConfig + Sources"])
```

---

## C. Taxilla Authentication and API Flow

```mermaid
flowchart TD
    AuthStart["GetTaxillaAuthToken(config, runId)<br/>Log TAXILLA_AUTH_START"] --> PostToken["POST TokenUrl<br/>Basic Auth (ClientId:ClientSecret)<br/>grant_type=client_credentials"]
    PostToken -- "WebException / Exception" --> LogAuthFail["Log TAXILLA_AUTH_FAIL<br/>Return empty string"] --> AbortRun(["SyncAllIncomingDocuments returns [ERROR]"])
    PostToken -- "200 OK" --> ParseTok["Parse access_token<br/>Log TAXILLA_AUTH_OK"]

    ParseTok --> ListApi["CallGetApi: GET {BaseUrl}/accesspoint/v1/instance-identifiers<br/>Bearer token"]
    ListApi -- "HTTP error / empty" --> StopPages["Log TAXILLA_HTTP_GET Error<br/>Break pagination loop"]
    ListApi -- "200 OK" --> ParseList["Parse response array (LIST_PAGE)"]

    ParseList --> StatusApi["GetDocumentStatus: GET {BaseUrl}/accesspoint/v1/transactions/INBOUND/{instanceId}"]
    StatusApi -- "HTTP error / no inbound flow" --> FailStatus["FlowTransactionId empty -> RecordRetryFailure"]
    StatusApi -- "Inbound flow found" --> XmlApi["GetDocumentXmlStream:<br/>GET {BaseUrl}/accesspoint/v1/artifacts/transaction-stream?transactionId={FlowTxId}"]
    XmlApi -- "HTTP error / empty" --> FailXml["xmlData empty -> RecordRetryFailure"]
    XmlApi -- "XML returned" --> ToMapper["Pass XML to BuildUdoPayloadFromXml()"]
```

---

## D. Document Processing Flow (Invoice vs. CreditNote)

```mermaid
flowchart TD
    InXml["BuildUdoPayloadFromXml(xmlContent, transactionId, ...)"] --> ParseXml["XDocument.Parse(xmlContent)"]
    ParseXml --> Detect["DetectDocumentKind(xdoc)"]

    Detect -- CreditNote --> CNRoot["Locate CreditNote element &<br/>cbc:CreditNoteTypeCode"]
    CNRoot --> CNLines["Extract cac:CreditNoteLine<br/>(fallback to cac:InvoiceLine if empty)"]
    CNLines --> CNQty["Quantity selector:<br/>cbc:CreditedQuantity ?? cbc:InvoicedQuantity"]

    Detect -- Invoice --> InvRoot["Locate Invoice element &<br/>cbc:InvoiceTypeCode"]
    InvRoot --> InvLines["Extract cac:InvoiceLine<br/>(fallback to cac:CreditNoteLine if empty)"]
    InvLines --> InvQty["Quantity selector:<br/>cbc:InvoicedQuantity ?? cbc:CreditedQuantity"]

    CNQty --> Common["BuildCommonDocumentPayload()"]
    InvQty --> Common

    Common --> HeaderMap["Map SBDH, Document IDs/Dates,<br/>AccountingCustomerParty -> Sup*,<br/>AccountingSupplierParty -> Cst*,<br/>Delivery, PaymentMeans, MonetaryTotals, U_XML"]
    HeaderMap --> LineMap["Loop lines -> map U_LineID, U_Quantity,<br/>U_UnitCode, U_LineTotal, U_LineTax, Item & Price fields"]
    LineMap --> OutPayload(["Return MappedUdoPayload"])
```

---

## E. Duplicate Prevention Flow

```mermaid
flowchart TD
    Item["Discovered transactionId (instanceIdentifier)"] --> Mem1{"processedIdentifiers.Contains(transactionId)?"}
    Mem1 -- Yes --> SkipBatch1["Skip in current batch"]
    Mem1 -- No --> AddMem1["Add transactionId to processedIdentifiers"] --> Db1{"HANA @TNX_INV_HDR<br/>U_InstId or U_TransID == transactionId?"}

    Db1 -- "Query Exception" --> FailSafe1["Failsafe returns true (matchedKey='error-failsafe')"] --> SkipDup1["ClearRetryState, totalSkipped++<br/>DOC_RESULT: SKIPPED_DUPLICATE"]
    Db1 -- Found --> SkipDup1
    Db1 -- Not Found --> FetchStatus["GetDocumentStatus -> FlowTransactionId"]

    FetchStatus --> Mem2{"processedIdentifiers.Contains(FlowTransactionId)?"}
    Mem2 -- Yes --> SkipBatch2["Skip in current batch"]
    Mem2 -- No --> AddMem2["Add FlowTransactionId to processedIdentifiers"] --> Db2{"HANA @TNX_INV_HDR<br/>U_InstId or U_TransID == FlowTransactionId?"}

    Db2 -- Found / Error --> SkipDup2["ClearRetryState, totalSkipped++<br/>DOC_RESULT: SKIPPED_DUPLICATE"]
    Db2 -- Not Found --> BeforePost["Inside PostMappedUdoLiveAsync:<br/>SL_DUPLICATE_RECHECK(instId || transactionId)"]

    BeforePost -- Duplicate --> RetNull["Return null -> ClearRetryState, totalSkipped++<br/>DOC_RESULT: SKIPPED_DUPLICATE"]
    BeforePost -- Clear --> DoPost["Proceed with POST /TNX_INV_UDO"]
```

---

## F. Retry and Backoff Flow

```mermaid
flowchart TD
    Check["CheckRetryEligibility(TaxillaRetryState.json, transactionId, utcNow, maxRetryAttempts)"] --> HasEntry{"Entry exists?"}
    HasEntry -- No --> Eligible(["NextAttemptNumber = 1 -> Process Document"])
    HasEntry -- Yes --> Perm{"PermanentlyFailed ||<br/>AttemptCount >= maxRetryAttempts?"}

    Perm -- Yes --> Exhaust["totalExhausted++<br/>DOC_RESULT: EXHAUSTED"]
    Perm -- No --> Backoff{"NextRetryUtc > utcNow?"}
    Backoff -- Yes --> Defer["totalDeferred++<br/>DOC_RESULT: DEFERRED"]
    Backoff -- No --> EligibleRetry(["NextAttemptNumber = AttemptCount + 1 -> Process Document"])

    Eligible --> Outcome{"Processing Outcome?"}
    EligibleRetry --> Outcome

    Outcome -- "Saved or Duplicate" --> Clear["ClearRetryState()"]
    Outcome -- "Failed (Missing FlowTx, Empty XML, or Exception)" --> Record["RecordRetryFailure():<br/>AttemptCount += 1"]
    Record --> ReachMax{"AttemptCount >= maxRetryAttempts?"}
    ReachMax -- Yes --> MarkPerm["PermanentlyFailed = true<br/>NextRetryUtc = DateTime.MaxValue"]
    ReachMax -- No --> CalcExp["delay = Min(maxBackoffMinutes, baseMinutes * 2^(AttemptCount-1))<br/>NextRetryUtc = utcNow + delay"]
```

---

## G. SAP Service Layer Posting Flow

```mermaid
flowchart TD
    StartPost["PostMappedUdoLiveAsync()"] --> Login["POST {ServiceLayerUrl}Login<br/>(SL_LOGIN_START)"]
    Login -- WebException --> LoginFail["Log SL_LOGIN_FAIL -> throw Exception"]
    Login -- 200 OK --> Cookies["Capture B1SESSION & ROUTEID cookies<br/>Log SL_LOGIN_OK"]

    Cookies --> Recheck["SL_DUPLICATE_RECHECK in @TNX_INV_HDR"]
    Recheck -- Duplicate --> RetNull["Return null (skip POST)"] --> Logout["finally: TryLogoutServiceLayer (SL_LOGOUT)"]
    Recheck -- Clear --> PostUdo["POST {ServiceLayerUrl}{UdoEndpoint}<br/>(SL_POST_START)"]

    PostUdo -- WebException --> ParseSap["TryParseSapError(errRespBody) -> SAPCode, SAPMessage<br/>SanitizePayloadForLog"] --> PostFail["Log SL_POST_FAIL -> throw Exception"] --> Logout
    PostUdo -- "200/201 OK" --> ParseCode["Extract DocEntry ?? Code ?? DocNum"] --> PostOk["Log SL_POST_OK<br/>UpdateTransactionStatusInDbAsync"] --> Logout
```

---

## H. Error Diagnosis Flowchart

```mermaid
flowchart TD
    Symptom["Failed or missing inbound document in @TNX_INV_HDR"] --> ChkRun{"RUN_START present in<br/>C:\\10XLogs\\TaxillaSync?"}
    ChkRun -- No --> ChkHF{"Check Hangfire\\ for JOB_START /<br/>RUN_LOCK_BUSY / CONFIG_LOAD"}
    ChkHF -- "No JOB_START" --> FixHF["Verify IIS App Pool & Startup.cs Hangfire cron"]
    ChkHF -- "RUN_LOCK_BUSY" --> FixLock["Wait for active run or inspect stuck HTTP call"]
    ChkHF -- "CONFIG_LOAD fail" --> FixCfg["Check @TNX_INVF, HanaConnection, and Web.config appSettings"]

    ChkRun -- Yes --> ChkAuth{"TAXILLA_AUTH_FAIL logged?"}
    ChkAuth -- Yes --> FixAuth["Verify Taxilla TokenUrl, ClientId, ClientSecret"]
    ChkAuth -- No --> ChkApi{"TAXILLA_HTTP_GET error or<br/>empty XML?"}
    ChkApi -- Yes --> FixApi["Check Taxilla API status, FlowTransactionId, network/TLS"]
    ChkApi -- No --> ChkDup{"DOC_DUPLICATE_CHECK or<br/>DOC_RETRY_CHECK skipped?"}
    ChkDup -- "Duplicate" --> FixDup["Query @TNX_INV_HDR by U_InstId / U_TransID"]
    ChkDup -- "Deferred / Exhausted" --> FixRetry["Read App_Data\\TaxillaRetryState.json LastError"]
    ChkDup -- No --> ChkMap{"DOC_MAP error?"}
    ChkMap -- Yes --> FixMap["Inspect XML structure vs. DetectDocumentKind & payload mapper"]
    ChkMap -- No --> ChkSL{"SL_LOGIN_FAIL or SL_POST_FAIL?"}
    ChkSL -- "SL_LOGIN_FAIL" --> FixSlLogin["Verify ServiceLayerUrl, CompanyDB, UserName, Password"]
    ChkSL -- "SL_POST_FAIL (-1116 / 400)" --> Fix1116["Inspect SL_POST_FAIL ResponseBody & SanitizedPayload;<br/>check OUDO/UDO1, CUFD/UFD1, and SBO_SP_TRANSACTIONNOTIFICATION"]
```

---

## Sequence Diagram

```mermaid
sequenceDiagram
    autonumber
    participant HF as Hangfire Server
    participant Job as APInvoiceSyncJob
    participant Wrap as APINVOICES
    participant Sync as TaxillaSyncManager
    participant Cfg as DefaultTaxillaConfigProvider
    participant HANA as SAP HANA
    participant TaxAuth as Taxilla OAuth API
    participant TaxDoc as Taxilla Document API
    participant Map as XML Mapper
    participant SL as SAP B1 Service Layer
    participant UDO as TNX_INV_UDO

    HF->>Job: Trigger recurring job (*/5 * * * *)
    Job->>Sync: SyncAllIncomingDocuments()
    Note over Wrap,Sync: Manual callers may invoke APINVOICES.SyncAllIncomingDocuments()
    Sync->>Cfg: LoadConfig()
    Cfg->>HANA: SELECT U_UTA,U_CPL,U_USM,U_BPI,U_ACMQRC FROM @TNX_INVF
    HANA-->>Cfg: Config row (or fallback to Web.config)
    Cfg-->>Sync: TaxillaConfig

    Sync->>TaxAuth: POST TokenUrl (client_credentials)
    TaxAuth-->>Sync: access_token

    loop Paginated list (fetchSize=100)
        Sync->>TaxDoc: GET /accesspoint/v1/instance-identifiers
        TaxDoc-->>Sync: JSON instanceIdentifiers
        Sync->>HANA: SELECT U_InstId, U_TransID FROM @TNX_INV_HDR
        HANA-->>Sync: Duplicate check result
        Sync->>TaxDoc: GET /accesspoint/v1/transactions/INBOUND/{instanceId}
        TaxDoc-->>Sync: FlowTransactionId + Status
        Sync->>TaxDoc: GET /accesspoint/v1/artifacts/transaction-stream
        TaxDoc-->>Sync: UBL XML stream
        Sync->>Map: BuildUdoPayloadFromXml()
        Map-->>Sync: MappedUdoPayload
        Sync->>SL: POST /Login
        SL-->>Sync: B1SESSION + ROUTEID
        Sync->>HANA: SL_DUPLICATE_RECHECK (@TNX_INV_HDR)
        Sync->>SL: POST /TNX_INV_UDO
        SL->>UDO: Insert @TNX_INV_HDR + @TNX_INV_DTL
        UDO-->>SL: DocEntry / Code (or SAP Error)
        SL-->>Sync: HTTP 201 or 400/500
        Sync->>SL: POST /Logout
    end
```

---

## Retry State Diagram

```mermaid
stateDiagram-v2
    [*] --> Discovered: Listed in instance-identifiers
    Discovered --> DuplicateSkipped: Found in HashSet or @TNX_INV_HDR
    Discovered --> Processing: Eligible (no entry or NextRetryUtc <= utcNow)
    Discovered --> Deferred: AttemptCount < MaxRetries & NextRetryUtc > utcNow
    Discovered --> Exhausted: PermanentlyFailed or AttemptCount >= MaxRetries

    Processing --> PostedSuccessfully: SL_POST_OK (ClearRetryState)
    Processing --> DuplicateSkipped: SL_DUPLICATE_RECHECK hit (ClearRetryState)
    Processing --> Failed: Missing FlowTx / Empty XML / Exception

    Failed --> Deferred: AttemptCount < MaxRetries (NextRetryUtc = utcNow + backoff)
    Failed --> Exhausted: AttemptCount >= MaxRetries (PermanentlyFailed = true)

    Deferred --> Retrying: Next run when utcNow >= NextRetryUtc
    Retrying --> Processing: Execute attempt

    PostedSuccessfully --> [*]
    DuplicateSkipped --> [*]
    Exhausted --> [*]
```

---

## Document Type Decision Diagram

```mermaid
flowchart TD
    Root["XDocument Root & SBDH Header"] --> NameChk{"Root or child element localName<br/>== CreditNote or Invoice?"}
    NameChk -- CreditNote --> OutCN["CreditNote (detectionMethod: element localName)"]
    NameChk -- Invoice --> OutInv["Invoice (detectionMethod: element localName)"]
    NameChk -- Neither --> NsChk{"Namespace == CreditNote-2<br/>or Invoice-2?"}
    NsChk -- CreditNote-2 --> OutCN
    NsChk -- Invoice-2 --> OutInv
    NsChk -- Neither --> SbdhChk{"SBDH Type/Standard contains<br/>'CreditNote' or 'Invoice'?"}
    SbdhChk -- CreditNote --> OutCN
    SbdhChk -- "Invoice / Default" --> OutInv
```

---

## Pagination Diagram

```mermaid
flowchart TD
    Init["pagingState = 1, fetchSize = 100, hasMorePages = true"] --> Loop{"hasMorePages == true?"}
    Loop -- No --> Done(["Exit Pagination -> FormatSyncSummary"])
    Loop -- Yes --> Call["GET /accesspoint/v1/instance-identifiers?<br/>startDate=...&endDate=...&fetchSize=100&pagingState={pagingState}&status=SUCCESS"]
    Call --> Empty{"Response empty or<br/>items == null or items.Count == 0?"}
    Empty -- Yes --> Break(["break -> Exit Pagination"])
    Empty -- No --> Process["Process each item in items -> Log PAGE_END"]
    Process --> CountChk{"items.Count < 100?"}
    CountChk -- Yes --> SetFalse["hasMorePages = false"] --> Loop
    CountChk -- No --> Inc["pagingState += 1"] --> Loop
```
