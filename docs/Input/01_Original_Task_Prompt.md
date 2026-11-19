<USER_REQUEST>
Solution folder: C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH
Work only inside the folder. One pass, ONE final report. Do not ask questions; state assumptions and continue.
Mask secrets as [REDACTED]. Never write real passwords, full TRNs, hosts, or connection strings. Use fake
example values only (example.invalid, CHANGE_ME, 000000).

GOAL
Produce a complete, accurate operator + developer guide that explains how the system works today, based on the
CURRENT code, with flow charts, tables and worked examples. Also answer: "Why does tenants.config still show
5 tenants when the code supports 20?"

RULES (READ-ONLY EXCEPT NEW DOC FILES)
- Do NOT edit any existing file (code, tenants.config, Web.config, scripts, tests). Do not build, deploy,
  commit, trigger jobs, run SQL, or touch IIS/servers.
- Create only NEW files under a new folder: Docs\
- Every statement must come from reading the code or config as it is now. If something is unclear or not
  found, write "NOT FOUND IN CODE" instead of guessing. Cite file and line for every important claim.

STEP 1 - FACT FINDING
Read: Web.config, tenants.config, TenantsSection/TenantElement, TenantRegistry, TenantContext,
TenantRotationManager, TenantRunHistoryTracker, ServiceStateManager, Startup.cs, APInvoiceSyncJob,
ARInvoiceSyncJob, APINVOICE_SYNC.cs, ARInvoiceSyncManager.cs, HomeController, the views, Deploy\*.
Count the <tenant> entries in tenants.config: how many total, how many enabled, how many with placeholder
values, how many ready. Search the whole repo for any remaining limit of 5 (constants, arrays, loops, docs,
comments, view text, scripts). Report each hit with file:line and whether it is a real limit or only text.

STEP 2 - WRITE Docs\System_Guide.md (Mermaid flowcharts + plain-text fallback for each)
Sections, in this order:
 1. Overview: what the app does in 10 lines; component map diagram (IIS -> OWIN Startup -> Hangfire server
    -> recurring job -> tenant loop -> HANA -> Service Layer -> SAP; dashboard; App_Data files).
<truncated 3346 bytes>
_MODE, SERVICE_STARTED, SERVICE_START_SKIPPED, SERVICE_STOPPED_BY_OPERATOR,
    SERVICE_STARTED_BY_OPERATOR, CONFIG_DEFAULT_USED, TENANT_LIMIT_EXCEEDED, and all others found): level,
    meaning, example line (fake), what the operator should do.
15. Troubleshooting table: symptom -> likely cause -> where to look -> fix (e.g. tenant not running, tenant
    never shows on dashboard, job not starting after reboot, STOP button gives 403, cycle skipped, only 5
    tenants visible, duplicate documents, AP names look wrong).
16. Global static / shared-state review: list every static mutable field in the code, which are per-tenant
    safe and which are shared, and any risk when running 20 tenants (and with TenantParallelism > 1).
17. Known limits and risks, and a "what to verify before production" checklist.

STEP 3 - WRITE Docs\tenants.config.EXAMPLE_20.txt
A NEW example file (not the real tenants.config) with 20 <tenant> entries using only fake placeholder values,
in the exact attribute format the code expects, with comments marking required vs optional. State that the
operator copies entries into the real tenants.config and replaces every placeholder with real values.

STEP 4 - WRITE Docs\Tenant_Status_Today.md
Table of every tenant currently in tenants.config: id, enabled, ready/not ready, reason code(s), which
settings are placeholders (names only, never values). Then a short section "Why only 5 tenants appear" with the
exact answer and the list of steps to reach 15-20.

FINAL REPORT (one report)
 1. Number of tenants in tenants.config now (total / enabled / ready / not ready).
 2. Every remaining "5 tenants" or 5-minute reference found (file:line, real limit or text only).
 3. Files created (path, SHA256).
 4. Anything marked NOT FOUND IN CODE, and any place where code and earlier report disagree.
 5. Confirmation that no existing file was changed (compare SHA256 of all source files before and after).
</USER_REQUEST>
<ADDITIONAL_METADATA>
The current local time is: 2026-11-19T16:36:07+04:00.
</ADDITIONAL_METADATA>