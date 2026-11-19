# Taxilla Inbound AP/AR Document Sync — Documentation Index

This directory contains the complete, source-code-verified technical documentation for the **Taxilla Inbound AP/AR Document Sync** integration (`Services\APINVOICE_SYNC.cs`, `Services\APINVOICE.cs`, `Services\APInvoiceSyncJob.cs`, `Startup.cs`, and `Web.config`).

## Deliverable Documents

1. **[Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md](Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md)**
   - Overview, architecture summary, end-to-end execution table (with exact file/line references), configuration reference, database reference, and operational runbook.
2. **[Taxilla_Inbound_AP_AR_Sync_Architecture.md](Taxilla_Inbound_AP_AR_Sync_Architecture.md)**
   - Component responsibilities and system architecture Mermaid diagram.
3. **[Taxilla_Inbound_AP_AR_Sync_Flowcharts.md](Taxilla_Inbound_AP_AR_Sync_Flowcharts.md)**
   - Detailed Mermaid flowcharts (Overall Integration, Configuration Loading, Taxilla Auth & API, Document Processing, Duplicate Prevention, Retry & Backoff, SAP Service Layer Posting, Error Diagnosis), Sequence Diagram, Retry State Diagram, Document Type Decision Diagram, and Pagination Diagram.
4. **[Taxilla_Inbound_AP_AR_Sync_Data_Mapping.md](Taxilla_Inbound_AP_AR_Sync_Data_Mapping.md)**
   - Document detection rules, complete XML-to-UDO header & child field mapping tables, and sanitized Invoice / CreditNote sample JSON payloads.
5. **[Taxilla_Inbound_AP_AR_Sync_Troubleshooting.md](Taxilla_Inbound_AP_AR_Sync_Troubleshooting.md)**
   - Complete `TenXLogger` / Hangfire logging reference, troubleshooting matrix, and SAP HANA diagnostic SQL queries.
