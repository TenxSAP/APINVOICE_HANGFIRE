# -*- coding: utf-8 -*-
import os
import sys
import datetime
from docx import Document
from docx.shared import Inches, Pt, RGBColor
from docx.enum.text import WD_ALIGN_PARAGRAPH
from docx.enum.table import WD_TABLE_ALIGNMENT, WD_ALIGN_VERTICAL
from docx.oxml import OxmlElement, parse_xml
from docx.oxml.ns import nsdecls, qn

DOCX_PATH = r"C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\TechnicalDocumentation\Word\HangfireTemplate_Technical_and_Operations_Guide.docx"
DIAG_DIR = r"C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\TechnicalDocumentation\Word\diagrams"

def set_cell_background(cell, fill_hex):
    tcPr = cell._tc.get_or_add_tcPr()
    shd = parse_xml(f'<w:shd {nsdecls("w")} w:fill="{fill_hex}"/>')
    tcPr.append(shd)

def set_cell_margins(cell, top=100, bottom=100, left=140, right=140):
    tcPr = cell._tc.get_or_add_tcPr()
    tcMar = parse_xml(f'<w:tcMar {nsdecls("w")}><w:top w:w="{top}" w:type="dxa"/><w:bottom w:w="{bottom}" w:type="dxa"/><w:left w:w="{left}" w:type="dxa"/><w:right w:w="{right}" w:type="dxa"/></w:tcMar>')
    tcPr.append(tcMar)

def style_table(table, col_widths=None):
    table.alignment = WD_TABLE_ALIGNMENT.CENTER
    header_tr = table.rows[0]._tr.get_or_add_trPr()
    header_tr.append(parse_xml(f'<w:tblHeader {nsdecls("w")}/>'))
    
    for i, row in enumerate(table.rows):
        trPr = row._tr.get_or_add_trPr()
        trPr.append(parse_xml(f'<w:cantSplit {nsdecls("w")}/>'))
        
        for j, cell in enumerate(row.cells):
            set_cell_margins(cell, top=100, bottom=100, left=130, right=130)
            if i == 0:
                set_cell_background(cell, "1B365D")
                for p in cell.paragraphs:
                    p.alignment = WD_ALIGN_PARAGRAPH.LEFT
                    for run in p.runs:
                        run.font.name = "Calibri"
                        run.font.size = Pt(9.5)
                        run.font.bold = True
                        run.font.color.rgb = RGBColor(255, 255, 255)
            else:
                bg = "F9FAFB" if i % 2 == 1 else "FFFFFF"
                set_cell_background(cell, bg)
                for p in cell.paragraphs:
                    for run in p.runs:
                        run.font.name = "Calibri"
                        run.font.size = Pt(9)
                        run.font.color.rgb = RGBColor(44, 62, 80)
            if col_widths and j < len(col_widths):
                cell.width = col_widths[j]

def add_code_block(doc, text):
    table = doc.add_table(rows=1, cols=1)
    table.alignment = WD_TABLE_ALIGNMENT.CENTER
    cell = table.cell(0, 0)
    set_cell_background(cell, "F4F6F9")
    set_cell_margins(cell, top=120, bottom=120, left=160, right=160)
    p = cell.paragraphs[0]
    p.paragraph_format.space_before = Pt(2)
    p.paragraph_format.space_after = Pt(2)
    p.paragraph_format.line_spacing = 1.15
    run = p.add_run(text)
    run.font.name = "Consolas"
    run.font.size = Pt(8.5)
    run.font.color.rgb = RGBColor(33, 47, 61)
    doc.add_paragraph().paragraph_format.space_after = Pt(4)

def add_figure(doc, figure_num, title, filename):
    img_path = os.path.join(DIAG_DIR, filename)
    if os.path.exists(img_path):
        p_img = doc.add_paragraph()
        p_img.alignment = WD_ALIGN_PARAGRAPH.CENTER
        p_img.paragraph_format.space_before = Pt(8)
        p_img.paragraph_format.space_after = Pt(4)
        run_img = p_img.add_run()
        run_img.add_picture(img_path, width=Inches(6.2))
        
        p_cap = doc.add_paragraph()
        p_cap.alignment = WD_ALIGN_PARAGRAPH.CENTER
        p_cap.paragraph_format.space_before = Pt(2)
        p_cap.paragraph_format.space_after = Pt(12)
        run_cap = p_cap.add_run(f"Figure {figure_num}: {title}")
        run_cap.font.name = "Calibri"
        run_cap.font.size = Pt(9.5)
        run_cap.font.bold = True
        run_cap.font.italic = True
        run_cap.font.color.rgb = RGBColor(100, 110, 120)
    else:
        p_err = doc.add_paragraph(f"[FIGURE {figure_num}: {title} - Image file {filename} not found]")
        p_err.paragraph_format.space_after = Pt(12)

def set_para_font(p, name="Calibri", size_pt=11, color_rgb=(44, 62, 80), bold=False, italic=False, space_before=0, space_after=6, line_spacing=1.15):
    p.paragraph_format.space_before = Pt(space_before)
    p.paragraph_format.space_after = Pt(space_after)
    p.paragraph_format.line_spacing = line_spacing
    for run in p.runs:
        run.font.name = name
        run.font.size = Pt(size_pt)
        run.font.color.rgb = RGBColor(*color_rgb)
        run.font.bold = bold
        run.font.italic = italic

def add_heading_1(doc, text):
    p = doc.add_paragraph(style='Heading 1')
    set_para_font(p, name="Calibri", size_pt=16, color_rgb=(27, 54, 93), bold=True, space_before=16, space_after=6)
    p.text = text
    return p

def add_heading_2(doc, text):
    p = doc.add_paragraph(style='Heading 2')
    set_para_font(p, name="Calibri", size_pt=13, color_rgb=(46, 91, 136), bold=True, space_before=12, space_after=4)
    p.text = text
    return p

def add_heading_3(doc, text):
    p = doc.add_paragraph(style='Heading 3')
    set_para_font(p, name="Calibri", size_pt=11.5, color_rgb=(65, 114, 159), bold=True, space_before=8, space_after=2)
    p.text = text
    return p

def add_body_p(doc, text, bold_prefix=None):
    p = doc.add_paragraph()
    p.paragraph_format.space_before = Pt(0)
    p.paragraph_format.space_after = Pt(6)
    p.paragraph_format.line_spacing = 1.15
    if bold_prefix:
        r_pre = p.add_run(bold_prefix)
        r_pre.font.name = "Calibri"
        r_pre.font.size = Pt(11)
        r_pre.font.bold = True
        r_pre.font.color.rgb = RGBColor(33, 47, 61)
    run = p.add_run(text)
    run.font.name = "Calibri"
    run.font.size = Pt(11)
    run.font.color.rgb = RGBColor(44, 62, 80)
    return p

def add_bullet_p(doc, text, bold_prefix=None):
    p = doc.add_paragraph(style='List Bullet')
    p.paragraph_format.space_before = Pt(1)
    p.paragraph_format.space_after = Pt(4)
    p.paragraph_format.line_spacing = 1.15
    if bold_prefix:
        r_pre = p.add_run(bold_prefix)
        r_pre.font.name = "Calibri"
        r_pre.font.size = Pt(10.5)
        r_pre.font.bold = True
        r_pre.font.color.rgb = RGBColor(33, 47, 61)
    run = p.add_run(text)
    run.font.name = "Calibri"
    run.font.size = Pt(10.5)
    run.font.color.rgb = RGBColor(44, 62, 80)
    return p

def build_document():
    doc = Document()

    for section in doc.sections:
        section.page_width = Inches(8.27)
        section.page_height = Inches(11.69)
        section.top_margin = Inches(1.0)
        section.bottom_margin = Inches(1.0)
        section.left_margin = Inches(1.0)
        section.right_margin = Inches(1.0)

        # Header setup
        header = section.header
        hp = header.paragraphs[0]
        hp.alignment = WD_ALIGN_PARAGRAPH.RIGHT
        hrun = hp.add_run("HangfireTemplate – Technical & Operations Architecture Guide")
        hrun.font.name = "Calibri"
        hrun.font.size = Pt(8.5)
        hrun.font.color.rgb = RGBColor(120, 140, 160)

        # Footer setup
        footer = section.footer
        fp = footer.paragraphs[0]
        fp.alignment = WD_ALIGN_PARAGRAPH.RIGHT
        frun1 = fp.add_run("CONFIDENTIAL – INTERNAL OPERATIONS USE ONLY        ")
        frun1.font.name = "Calibri"
        frun1.font.size = Pt(8.5)
        frun1.font.color.rgb = RGBColor(160, 170, 180)
        frun1.font.bold = True
        
        fld_xml = parse_xml(r'<w:fldSimple %s w:instr="PAGE"/>' % nsdecls('w'))
        fp._p.append(fld_xml)

    # =========================================================================
    # 1. COVER PAGE
    # =========================================================================
    p_cov_top = doc.add_paragraph()
    p_cov_top.paragraph_format.space_before = Pt(40)
    p_cov_top.paragraph_format.space_after = Pt(10)
    
    p_sub = doc.add_paragraph()
    set_para_font(p_sub, name="Calibri", size_pt=12, color_rgb=(46, 91, 136), bold=True, space_before=0, space_after=8)
    p_sub.add_run("ENTERPRISE INTEGRATION ARCHITECTURE MANUAL")

    p_title = doc.add_paragraph()
    set_para_font(p_title, name="Calibri", size_pt=26, color_rgb=(27, 54, 93), bold=True, space_before=4, space_after=12)
    p_title.add_run("HangfireTemplate -MOBH")

    p_sub2 = doc.add_paragraph()
    set_para_font(p_sub2, name="Calibri", size_pt=15, color_rgb=(100, 115, 130), bold=False, space_before=0, space_after=24)
    p_sub2.add_run("Multi-Tenant SAP Business One E-Invoicing Engine\nTechnical & Operations Reference Guide")

    # Divider line
    p_div = doc.add_paragraph()
    p_div.paragraph_format.space_before = Pt(10)
    p_div.paragraph_format.space_after = Pt(30)
    p_div_run = p_div.add_run("―" * 55)
    p_div_run.font.color.rgb = RGBColor(27, 54, 93)
    p_div_run.font.bold = True

    cov_meta = doc.add_table(rows=5, cols=2)
    cov_meta.alignment = WD_TABLE_ALIGNMENT.LEFT
    meta_rows = [
        ("Solution Name:", r"C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\HangfireTemplate.slnx"),
        ("Document Version:", "1.0"),
        ("Date Prepared:", "November 14, 2026"),
        ("Author / Role:", "Senior .NET Architect & Technical Writer"),
        ("Document Source:", "Prepared from source analysis of production code and configurations")
    ]
    for r_idx, (lbl, val) in enumerate(meta_rows):
        c0 = cov_meta.cell(r_idx, 0)
        c1 = cov_meta.cell(r_idx, 1)
        set_cell_background(c0, "FFFFFF")
        set_cell_background(c1, "FFFFFF")
        set_cell_margins(c0, top=60, bottom=60, left=0, right=100)
        set_cell_margins(c1, top=60, bottom=60, left=100, right=0)
        
        p0 = c0.paragraphs[0]
        p0.paragraph_format.space_after = Pt(2)
        r0 = p0.add_run(lbl)
        r0.font.name = "Calibri"
        r0.font.size = Pt(10)
        r0.font.bold = True
        r0.font.color.rgb = RGBColor(27, 54, 93)
        
        p1 = c1.paragraphs[0]
        p1.paragraph_format.space_after = Pt(2)
        r1 = p1.add_run(val)
        r1.font.name = "Calibri"
        r1.font.size = Pt(10)
        r1.font.color.rgb = RGBColor(44, 62, 80)
    
    cov_meta.columns[0].width = Inches(2.0)
    cov_meta.columns[1].width = Inches(4.2)

    doc.add_page_break()

    # =========================================================================
    # 2. DOCUMENT CONTROL
    # =========================================================================
    add_heading_1(doc, "1. Document Control")
    
    add_heading_2(doc, "1.1 Revision History")
    rev_table = doc.add_table(rows=3, cols=4)
    rev_headers = ["Version", "Release Date", "Author / Role", "Summary of Changes"]
    for j, h in enumerate(rev_headers):
        rev_table.cell(0, j).paragraphs[0].text = h
    
    rev_data = [
        ("0.9", "2026-11-13", "Systems Architecture Team", "Initial technical draft based on legacy markdown documentation."),
        ("1.0", "2026-11-14", "Senior .NET Architect", "Authoritative release based on 100% verified source code and configuration files. Resolved all documentation discrepancies.")
    ]
    for i, row in enumerate(rev_data):
        for j, val in enumerate(row):
            rev_table.cell(i+1, j).paragraphs[0].text = val
    style_table(rev_table, [Inches(0.8), Inches(1.1), Inches(1.6), Inches(2.7)])

    add_heading_2(doc, "1.2 How to Read This Document")
    add_body_p(doc, "This technical and operations guide is designed to serve two primary audiences with distinct technical responsibilities:")
    add_bullet_p(doc, "Focus on Sections 4 (Solution Overview), 5 (Application Startup & Lifecycle), 6 (Multi-Tenant Design), 8 (Hangfire Architecture), 9 (AP/AR Synchronization Engines), and 13 (Database Schema). Pay close attention to cooperative cancellation tokens, parameterization, and failsafe duplicate detection rules.", bold_prefix="For Software Developers: ")
    add_bullet_p(doc, "Focus on Sections 3 (Executive Summary), 7 (Database Connections), 10 (Sync Control), 11 (Central Logging), 12 (Configuration Reference), 14 (Deployment & IIS Setup), 15 (Operations Runbook), and 16 (Troubleshooting Guide). These sections provide actionable procedures for deployment, monitoring, log analysis, health verification, and incident mitigation.", bold_prefix="For Operations Engineers: ")
    add_bullet_p(doc, "Reference Appendix A (Documentation vs Code Discrepancies) for verified corrections to legacy assumptions, Appendix B for unverified external environment items, and Appendix D for the complete inventory of source files audited.", bold_prefix="For Technical Auditors: ")

    # Table of Contents placeholder
    add_heading_2(doc, "1.3 Table of Contents")
    p_toc = doc.add_paragraph()
    set_para_font(p_toc, name="Calibri", size_pt=10, italic=True, color_rgb=(100, 110, 120))
    p_toc.add_run("(Word Automatic Table of Contents Field - Updated upon opening)")
    p_toc_fld = doc.add_paragraph()
    p_toc_fld._p.append(parse_xml(r'<w:fldSimple %s w:instr="TOC \o &quot;1-3&quot; \h \z \u"/>' % nsdecls('w')))

    doc.add_page_break()

    # =========================================================================
    # 3. EXECUTIVE SUMMARY
    # =========================================================================
    add_heading_1(doc, "2. Executive Summary")
    add_body_p(doc, "The HangfireTemplate -MOBH solution is an enterprise background integration platform engineered to automate bi-directional electronic tax invoice (e-invoice) synchronization between external tax authorities/cloud service providers (Taxilla) and multiple SAP Business One ERP company databases hosted on SAP HANA.")
    add_body_p(doc, "The system operates as an ASP.NET 4.7.2 web application hosting an embedded Hangfire 1.8.24 background server. Unlike standard single-database integrations, this engine features a multi-tenant sequential processing loop capable of servicing an arbitrary number of distinct SAP company databases from a single running instance. Background workers run on a 5-minute recurrence schedule, ingesting vendor Peppol/e-invoices into SAP Business One user-defined objects (@TNX_INV_HDR / @TNX_INV_DTL) and transmitting approved sales invoices/credit memos (OINV / ORIN) out to the e-invoicing pipeline.")
    
    add_heading_2(doc, "2.1 Primary Stakeholders and Users")
    add_bullet_p(doc, "Operates autonomously in the background without requiring user intervention during standard billing cycles.", bold_prefix="Finance & Accounting Operations: ")
    add_bullet_p(doc, "Utilize web-based operational control dashboards (/Home/SyncControl) to pause and resume synchronization loops during database maintenance windows, and inspect real-time processing logs (/Home/Index).", bold_prefix="System Administrators & IT Operations: ")
    add_bullet_p(doc, "Ensure compliance with national tax authority mandates through automated payload mapping, digital signature tracking, and fail-safe audit logs.", bold_prefix="Corporate Compliance & Tax Auditors: ")

    add_heading_2(doc, "2.2 Top 5 Operational & Architectural Risks")
    add_bullet_p(doc, "The master concurrency limiter (TenantCycleLock) relies on an in-memory SemaphoreSlim keyed by database tag. If the application is scaled out across multiple web servers in an IIS Web Farm sharing the same SQL Server, instances on different nodes cannot coordinate via in-memory semaphores, risking duplicate processing unless SQL-level distributed locks are strictly maintained.", bold_prefix="Risk 1 - In-Memory Locking in Multi-Node Web Farms: ")
    add_bullet_p(doc, "The primary duplicate detection mechanism executes against SAP HANA table @TNX_INV_HDR. If HANA connectivity drops mid-check, the failsafe returns true with key 'error-failsafe'. Production code safely halts document posting without flagging 'D', but temporary connectivity dropouts will cause processing backoff.", bold_prefix="Risk 2 - Dependency on HANA Availability for Duplicate Failsafe: ")
    add_bullet_p(doc, "AR document synchronization uses local JSON files (e.g., TaxillaArSync_RetryState.json or per-tenant App_Data files) to maintain exponential backoff state across runs. In ephemeral environments or load-balanced clusters, these files are not synchronized across servers.", bold_prefix="Risk 3 - Ephemeral File-Based Retry State Storage: ")
    add_bullet_p(doc, "While AR synchronization attempts to update document status flags (U_ARSYNC) via HTTP PATCH to the Service Layer first, it automatically falls back to direct ADO.NET SQL updates on OINV/ORIN if the Service Layer call fails. Direct SQL updates bypass SAP Business One business logic triggers.", bold_prefix="Risk 4 - Direct Database Flag Updating Fallback: ")
    add_bullet_p(doc, "When tenants.config contains placeholder credentials (e.g., 'CHANGE_ME' or 'saphana:30015'), the tenant loop detects them via TenantGuard and safely skips the tenant with an error. However, operations teams must rigorously verify configuration files prior to go-live.", bold_prefix="Risk 5 - Placeholder Credential Sensitivity: ")

    # =========================================================================
    # 4. SOLUTION OVERVIEW
    # =========================================================================
    add_heading_1(doc, "3. Solution Overview")
    add_body_p(doc, "The Visual Studio solution HangfireTemplate.slnx contains three primary projects and a dedicated native driver library directory:")

    sol_table = doc.add_table(rows=5, cols=4)
    sol_headers = ["Project / Component", "Technology / Framework", "Output Type", "Architectural Role & Scope"]
    for j, h in enumerate(sol_headers):
        sol_table.cell(0, j).paragraphs[0].text = h
    sol_data = [
        ("HangfireTemplate", ".NET Framework 4.7.2, ASP.NET MVC 5, OWIN, Hangfire 1.8.24", "Web Application (w3wp.exe)", "Core integration engine hosting OWIN pipeline, Hangfire BackgroundJobServer, tenant routing, Service Layer client, and operational web UI."),
        ("HangfireTemplate.Tests", "MSTest Framework, C# 7.3, .NET Framework 4.7.2", "Class Library (53 Passing Tests)", "Comprehensive regression test suite covering tenant parsing, duplicate logic, exponential backoff, retry JSON serialization, and OWIN resilience."),
        ("HangfireTemplate.Diagnostics", "C# Console Executable, .NET Framework 4.7.2", "Console Application (CLI Tool)", "Read-only diagnostic utility providing non-destructive schema validation, connection testing, and live tenant configuration inspection."),
        ("lib\\Sap.Data.Hana.v4.5.dll", "SAP HANA Client ADO.NET Data Provider (v4.5)", "Native 64-bit Assembly Reference", "Bundled driver referenced directly by web and diagnostic projects for high-performance direct SQL execution on SAP HANA 2.0+.")
    ]
    for i, row in enumerate(sol_data):
        for j, val in enumerate(row):
            sol_table.cell(i+1, j).paragraphs[0].text = val
    style_table(sol_table, [Inches(1.5), Inches(1.5), Inches(1.3), Inches(1.9)])

    add_heading_2(doc, "3.1 Component Responsibility Matrix")
    add_body_p(doc, "The table below details the exact folder layout, namespaces, and verified technical responsibilities of every major component in the production web project:")

    comp_table = doc.add_table(rows=11, cols=3)
    comp_headers = ["Component File Path", "Class / Type Name", "Primary Technical Responsibility"]
    for j, h in enumerate(comp_headers):
        comp_table.cell(0, j).paragraphs[0].text = h
    comp_data = [
        ("Startup.cs", "HangfireTemplate.Startup", "OWIN entry point. Configures SQL storage, derives DatabaseTag, initializes Hangfire server, registers 5-minute recurring jobs, and logs shutdown reasons."),
        ("Controllers\\HomeController.cs", "HomeController", "Serves administrative dashboard (/Home/Index), health endpoint (/Home/Health), sync control UI (/Home/SyncControl), and manual trigger actions."),
        ("Services\\APInvoiceSyncJob.cs", "APInvoiceSyncJob", "Master background runner for AP inbound sync. Enforces [DisableConcurrentExecution(1800)], [AutomaticRetry(0)], and TenantCycleLock; loops tenants sequentially."),
        ("Services\\ARInvoiceSyncJob.cs", "ARInvoiceSyncJob", "Master background runner for AR outbound sync. Identical locking semantics; loops all tenants having arSyncEnabled=true."),
        ("Services\\APINVOICE_SYNC.cs", "TaxillaSyncManager", "Core AP engine. Ingests Taxilla invoices, swaps buyer/seller party fields, executes duplicate checking on @TNX_INV_HDR, and posts to TNX_INV_UDO."),
        ("Services\\ARInvoiceSyncManager.cs", "ARInvoiceSyncManager", "Core AR engine. Reads OINV/ORIN, checks AR duplicates (U_TYPE='AR'), posts to TNX_INV_UDO, patches Service Layer, and updates HANA status flags."),
        ("Services\\SyncControlService.cs", "SyncControlService", "Auto-provisions and queries [Hangfire].[TNX_SyncControl] in SQL Server, providing atomic pause/resume state management across the cluster."),
        ("Services\\TenantCycleLock.cs", "TenantCycleLock", "Calculates cycle timeout based on active tenant count and provides in-memory SemaphoreSlim acquisition preventing overlapping job runs."),
        ("Services\\TenantGuard.cs", "TenantGuard", "Pre-flight validation service verifying HANA connection validity, schema matching, and required UDF existence prior to tenant execution."),
        ("Services\\TenXLogger.cs", "TenXLogger", "Central high-performance rolling file logger. Provides automatic regex secret redaction, database-tagged file naming, and AsyncLocal contextual scoping.")
    ]
    for i, row in enumerate(comp_data):
        for j, val in enumerate(row):
            comp_table.cell(i+1, j).paragraphs[0].text = val
    style_table(comp_table, [Inches(1.8), Inches(1.6), Inches(2.8)])

    # =========================================================================
    # 5. APPLICATION STARTUP AND LIFECYCLE
    # =========================================================================
    add_heading_1(doc, "4. Application Startup and Lifecycle")
    add_body_p(doc, "The application initializes within Internet Information Services (IIS) via the OWIN startup pipeline defined in Startup.cs. The lifecycle coordinates background server instantiation, database tag derivation, schema verification, job registration, and cold-start keep-alive monitoring.")

    add_figure(doc, 1, "Application Startup and Execution Lifecycle Sequence", "figure1_application_startup.png")

    add_heading_2(doc, "4.1 Step-by-Step OWIN Startup Sequence")
    add_body_p(doc, "When the IIS Application Pool boots the worker process (w3wp.exe), Startup.Configuration(IAppBuilder app) executes the following deterministic sequence:")
    add_bullet_p(doc, "Reads the DBEntities connection string from Web.config. Derives DatabaseTag by parsing InitialCatalog via SqlConnectionStringBuilder (falling back to 'UNKNOWN' if missing). Assigns TenXLogger.DatabaseTag before any logs are emitted.", bold_prefix="Step 1 - Connection & Tag Resolution: ")
    add_bullet_p(doc, "Registers TenXHangfireLogProvider and TenXHangfireJobFilter to capture Hangfire framework events, redirecting internal engine logging to C:\\10XLogs\\Hangfire\\.", bold_prefix="Step 2 - Logging & Telemetry Initialization: ")
    add_bullet_p(doc, "Calls GlobalConfiguration.Configuration.UseSqlServerStorage(connectionString) pointing Hangfire to the dedicated SQL Server database.", bold_prefix="Step 3 - SQL Storage Configuration: ")
    add_bullet_p(doc, "Constructs a deterministic server identifier: string serverName = $\"{machineName}:{dbTag}:{pid}\". Instantiates BackgroundJobServerOptions with ServerName and a 15-second ShutdownTimeout. Launches new BackgroundJobServer(serverOptions).", bold_prefix="Step 4 - Background Server Instantiation: ")
    add_bullet_p(doc, "Calls SyncControlService.EnsureSchema(connectionString) to verify the existence of table [Hangfire].[TNX_SyncControl]. Reads the current pause state via SyncControlService.IsPaused(connectionString).", bold_prefix="Step 5 - Sync Control Schema & Pause Evaluation: ")
    add_bullet_p(doc, "If unpaused, registers recurring job 'sync-all-incoming-ap-documents' using hardcoded constant CronExpression = '*/5 * * * *'. If any tenant in tenants.config has arSyncEnabled='true', registers recurring job 'sync-all-ar-documents' with the same 5-minute schedule. If paused, removes both jobs from storage.", bold_prefix="Step 6 - Recurring Job Registration: ")
    add_bullet_p(doc, "Passes the BackgroundJobServer instance to HangfireAppLifecycleManager.Register(bgServer), which implements IRegisteredObject and initiates a 4-minute recurring HTTP keep-alive ping.", bold_prefix="Step 7 - Keep-Alive & Preload Registration: ")

    add_heading_2(doc, "4.2 IIS Preload, Health Endpoint, and Keep-Alive")
    add_body_p(doc, "ASP.NET applications hosted in IIS naturally idle out and recycle worker processes after periods of inactivity, which would terminate Hangfire background processing. The application counters this behavior via a two-tier defense:")
    add_body_p(doc, "1. Application Initialization: Configured in Web.config under <system.webServer>/<applicationInitialization>, which instructs IIS to warm up the application by requesting /Home/Health upon pool restart.")
    add_code_block(doc, '<!-- Web.config Application Initialization Section -->\n<system.webServer>\n  <applicationInitialization>\n    <add initializationPage="/Home/Health" />\n  </applicationInitialization>\n</system.webServer>')
    add_body_p(doc, "2. Internal Keep-Alive Timer: HangfireAppLifecycleManager maintains a System.Threading.Timer firing every 4 minutes. On tick, it executes an HTTP GET to http://localhost:{port}{vpath}Home/Health. If the system is paused via SyncControl, the ping is skipped.")
    add_body_p(doc, "The /Home/Health endpoint in HomeController.cs verifies live JobStorage connectivity and returns a clean, plain-text response format:")
    add_code_block(doc, '// HomeController.cs - Verified Health Endpoint Implementation\n[HttpGet]\npublic ActionResult Health()\n{\n    int serverCount = 0;\n    try {\n        var monitoring = JobStorage.Current?.GetMonitoringApi();\n        serverCount = monitoring?.Servers()?.Count ?? 0;\n    } catch { }\n\n    string dbTag = Services.TenXLogger.DatabaseTag;\n    return Content($"OK | db={dbTag} | servers={serverCount} | timeUtc={DateTime.UtcNow:O}", "text/plain");\n}')

    add_heading_2(doc, "4.3 Graceful Shutdown & Shutdown Reason Logging")
    add_body_p(doc, "When an IIS Application Pool recycles or shuts down, two complementary hooks ensure a clean termination:")
    add_bullet_p(doc, "HangfireAppLifecycleManager.Stop(bool immediate) is invoked by the ASP.NET runtime. If immediate is false, it executes _server.SendStop() followed by _server.Dispose(), granting active sync jobs up to 15 seconds to finish their current document.", bold_prefix="IRegisteredObject Hook: ")
    add_bullet_p(doc, "Startup.cs subscribes to host.OnAppDisposing token. Upon trigger, it captures HostingEnvironment.ShutdownReason and logs an audit notice to TenXLogger:", bold_prefix="OWIN Disposing Token: ")
    add_code_block(doc, '// Startup.cs Shutdown Reason Capture\nct.Register(() => {\n    string reason = "OWIN host.OnAppDisposing";\n    try { reason += $" ({HostingEnvironment.ShutdownReason})"; } catch { }\n    TenXLogger.Warn("Hangfire", "-", "-", "-", "SHUTDOWN", \n        $"Application stopping: {reason} | serverName={serverName} | dbTag={dbTag} | {siteInfo}");\n});')

    doc.add_page_break()

    # =========================================================================
    # 6. MULTI-TENANT AND MULTI-DATABASE DESIGN
    # =========================================================================
    add_heading_1(doc, "5. Multi-Tenant and Multi-Database Design")
    add_body_p(doc, "The integration engine decouples infrastructure settings from tenant-specific ERP connection parameters by bifurcating configuration across two distinct files: Web.config and tenants.config.")

    add_heading_2(doc, "5.1 Web.config vs. tenants.config Division of Responsibility")
    add_body_p(doc, "Web.config defines global host-level parameters including the Hangfire SQL Server storage connection (DBEntities), the master multi-tenant switch (TenantLoopEnabled), global log paths (TenXLogRoot), and TLS options. In contrast, tenants.config manages the catalog of individual SAP company databases.")

    add_heading_2(doc, "5.2 Real XML Configuration Syntax in tenants.config")
    add_body_p(doc, "Tenant records in tenants.config are mapped to TenantElement instances declared inside TenantsSection.cs. All configuration parameters are defined as attributes directly on the <tenant> element:")
    add_code_block(doc, '<!-- Verified tenants.config Attribute-Based Structure -->\n<tenants>\n  <tenant id="SAMPLE1"\n          enabled="true"\n          companyDb="SAMPLE_DB1"\n          hanaConnection="Server=hanahost1:30015;UserName=SYSTEM;Password=[REDACTED];CurrentSchema=SAMPLE_DB1;"\n          serviceLayerUrl="https://hanahost1:50000/b1s/v1/"\n          sapUser="manager"\n          sapPassword=[REDACTED]\n          docTypeCode="AP"\n          arSyncEnabled="false"\n          lookbackDays="30"\n          batchSize="50"\n          timeoutMinutes="4"\n          udoEndpoint="TNX_INV_UDO"\n          childCollection="TNX_INV_DTLCollection"\n          setProcStatus="false" />\n</tenants>')

    add_heading_2(doc, "5.3 Multi-Database Routing & Tenant Loop Mechanics")
    add_body_p(doc, "Tenant loading is orchestrated by TenantRegistry.LoadTenants(). If TenantLoopEnabled is false, the registry falls back to constructing a single legacy TenantContext using Web.config appSettings and the legacy HanaConnection connection string.")
    add_body_p(doc, "When TenantLoopEnabled is true, the job runners (APInvoiceSyncJob and ARInvoiceSyncJob) iterate over the tenant collection sequentially. Each tenant executes within its own isolated TenantContext. Context switching updates AsyncLocal scopes in TenXLogger, ensuring that all log entries, performance metrics, and exceptions are tagged with the active tenant ID and company database name.")

    # =========================================================================
    # 7. DATABASE CONNECTIONS
    # =========================================================================
    add_heading_1(doc, "6. Database Connections")
    add_body_p(doc, "The system interacts with three separate categories of database and API services across distinct network protocols:")

    add_figure(doc, 2, "Multi-Database Routing and Network Protocol Architecture", "figure5_database_architecture.png")

    db_table = doc.add_table(rows=5, cols=5)
    db_headers = ["Connection Name", "Provider / Protocol", "Config File & Key", "Purpose & Architectural Role", "Calling Class & Method"]
    for j, h in enumerate(db_headers):
        db_table.cell(0, j).paragraphs[0].text = h
    db_data = [
        ("Hangfire SQL Server", "System.Data.SqlClient (ADO.NET)", "Web.config: connectionStrings -> DBEntities", "Stores Hangfire job states, queues, distributed locks, and cluster-wide sync pause control table [Hangfire].[TNX_SyncControl].", "Startup.Configuration(), SyncControlService.GetStatus(), SyncControlService.SetState()"),
        ("SAP HANA Multitenant DB", "Sap.Data.Hana (Native ADO.NET Client)", "tenants.config: <tenant hanaConnection=\"...\">", "High-performance querying of marketing documents (OINV/ORIN), duplicate detection on @TNX_INV_HDR, and fallback status flag updates.", "APINVOICE_SYNC.IsDocumentDuplicateInternal(), ARInvoiceSyncManager.ReadPendingArDocuments()"),
        ("SAP B1 Service Layer", "HTTPS REST API (Default Port 50000)", "tenants.config: <tenant serviceLayerUrl=\"...\" sapUser=\"...\">", "Primary integration API for SAP B1. Authenticates (/Login), posts e-invoicing objects (POST /TNX_INV_UDO), and patches status flags.", "TaxillaSyncManager.PostMappedUdoLiveAsync(), ARInvoiceSyncManager.TryPatchServiceLayerDocFlag()"),
        ("Taxilla Inbound API", "HTTPS REST API (JSON / XML Streams)", "tenants.config & Web.config fallback appSettings", "Authenticates via OAuth2 token endpoint and supplies inbound vendor e-invoice streams for AP sync processing.", "TaxillaSyncManager.GetAuthToken(), TaxillaSyncManager.CallGetApi()")
    ]
    for i, row in enumerate(db_data):
        for j, val in enumerate(row):
            db_table.cell(i+1, j).paragraphs[0].text = val
    style_table(db_table, [Inches(1.2), Inches(1.2), Inches(1.4), Inches(1.5), Inches(1.2)])

    add_heading_2(doc, "6.1 Connection String Formatting Rules")
    add_body_p(doc, "SAP HANA ADO.NET connection strings must strictly adhere to native driver key-value conventions. Drivers using ODBC syntax (e.g., DRIVER={B1CRHPROXY}) are strictly rejected during startup validation. The required format is:")
    add_code_block(doc, "Server={hostname}:30015;UserName={user};Password=[REDACTED];CurrentSchema={companyDb};")
    add_body_p(doc, "Validation Rule: CurrentSchema must match companyDb (case-insensitive) to prevent accidental cross-schema query execution.")

    doc.add_page_break()

    # =========================================================================
    # 8. HANGFIRE ARCHITECTURE
    # =========================================================================
    add_heading_1(doc, "7. Hangfire Architecture")
    add_body_p(doc, "The background engine executes within the IIS application domain, utilizing SQL Server storage for job persistence, state tracking, and distributed coordination.")

    add_figure(doc, 3, "Hangfire Recurring Job Execution & Concurrency Flow", "figure2_hangfire_job_execution.png")

    add_heading_2(doc, "7.1 Storage, Server Naming, and Queue Allocation")
    add_bullet_p(doc, "Configured via GlobalConfiguration.Configuration.UseSqlServerStorage(connectionString). All framework tables are isolated within the dedicated [Hangfire] database schema.", bold_prefix="Storage Architecture: ")
    add_bullet_p(doc, "Constructed dynamically as string serverName = $\"{machineName}:{dbTag}:{pid}\". This allows operators to immediately determine which machine, SQL database catalog, and IIS OS process owns an active worker instance.", bold_prefix="Deterministic Server Identity: ")
    add_bullet_p(doc, "Startup.cs instantiates BackgroundJobServerOptions without overriding WorkerCount, utilizing Hangfire's built-in default allocation (processorCount * 5). All background sync tasks execute on the 'default' queue.", bold_prefix="Worker Threads & Queues: ")

    add_heading_2(doc, "7.2 Recurring Jobs & 5-Minute Cron Schedule")
    add_body_p(doc, "Job scheduling is governed by hardcoded constants defined directly in Startup.cs:")
    add_code_block(doc, '// Startup.cs Verified Scheduling Constants\npublic const string RecurringJobId = "sync-all-incoming-ap-documents";\npublic const string ArRecurringJobId = "sync-all-ar-documents";\npublic const string CronExpression = "*/5 * * * *"; // Every 5 minutes')

    add_heading_2(doc, "7.3 Two-Tier Concurrency Protection & Synchronization Locks")
    add_body_p(doc, "To prevent overlapping job executions from stacking up if a tenant cycle takes longer than 5 minutes, the application enforces two complementary layers of locking:")
    add_bullet_p(doc, "Applied directly to APInvoiceSyncJob.SyncAllIncomingDocuments() and ARInvoiceSyncJob.SyncAllArDocuments(). Hangfire acquires a distributed SQL application lock on the storage database. If a job is already executing, the second job is deferred.", bold_prefix="Tier 1: Hangfire Distributed Lock: ")
    add_bullet_p(doc, "Inside the job method, execution enters TenantCycleLock.TryAcquire(). TenantCycleLock derives an exclusive SemaphoreSlim keyed by 'ap-invoice-sync:' + dbTag or 'ar-invoice-sync:' + dbTag. Timeout is calculated dynamically as Sum(tenant.TimeoutMinutes) + 5 minutes (minimum 1800 seconds). If already acquired, it exits immediately with a RUN_LOCK_BUSY log warning.", bold_prefix="Tier 2: In-Memory TenantCycleLock: ")
    add_bullet_p(doc, "Both job classes specify [AutomaticRetry(Attempts = 0)]. Failed Hangfire jobs are never automatically retried by the Hangfire server; retry mechanics are governed entirely by the internal exponential backoff engine.", bold_prefix="Zero Unmanaged Retries: ")

    # =========================================================================
    # 9. AP INBOUND & AR OUTBOUND SYNCHRONIZATION
    # =========================================================================
    add_heading_1(doc, "8. AP Inbound and AR Outbound Synchronization")
    add_body_p(doc, "The integration engine provides two independent synchronization pathways designed for Accounts Payable (vendor invoices) and Accounts Receivable (customer invoices).")

    add_figure(doc, 4, "Inbound AP E-Invoice Synchronization Workflow", "figure3_ap_sync_flow.png")
    add_figure(doc, 5, "Outbound AR E-Invoice Synchronization Workflow", "figure4_ar_sync_flow.png")

    add_heading_2(doc, "8.1 AP Inbound Workflow (Taxilla to SAP Business One)")
    add_body_p(doc, "AP synchronization is managed by TaxillaSyncManager. The flow executes as follows:")
    add_body_p(doc, "1. Authentication: Obtains an OAuth2 bearer token from Taxilla using client credentials.")
    add_body_p(doc, "2. Query Lookback: Calls Taxilla's inbound invoice API to retrieve documents within the configured lookback window (default 30 days).")
    add_body_p(doc, "3. Duplicate Check: Executes IsDocumentDuplicate(transId) querying SAP HANA table @TNX_INV_HDR. If U_InstId or U_TransID matches, the document is skipped as duplicate.")
    add_body_p(doc, "4. Retry Check: Evaluates CheckRetryEligibility. If the document is currently in an exponential backoff period or has reached 5 maximum failures, it is skipped.")
    add_body_p(doc, "5. Download & Payload Transformation: Downloads full XML from Taxilla. Swaps Buyer and Seller party elements so the external vendor maps to the SAP B1 Supplier party. Sets U_TYPE='AP'.")
    add_body_p(doc, "6. Post to Service Layer: Issues an HTTP POST to /b1s/v1/TNX_INV_UDO. Upon HTTP 201 Created, ClearRetryState is invoked.")

    add_heading_2(doc, "8.2 AR Outbound Workflow (SAP Business One to E-Invoice UDO)")
    add_body_p(doc, "AR synchronization is managed by ARInvoiceSyncManager for tenants with arSyncEnabled='true':")
    add_body_p(doc, "1. Query Pending Documents: Executes direct SQL against SAP HANA tables OINV (Invoices) and ORIN (Credit Memos) for records where U_ARSYNC in ('N', 'F') and U_STATUS='SUCCESS', ordered by DocEntry ascending.")
    add_body_p(doc, "2. Retry Check: Checks retry state using key 'AR:{ObjType}:{DocEntry}'.")
    add_body_p(doc, "3. Scoped Duplicate Check: Calls IsArDocumentDuplicateInternal with query: SELECT U_SAPID, U_InstId, U_TransID FROM \"@TNX_INV_HDR\" WHERE UPPER(TRIM(\"U_TYPE\")) = 'AR' AND (UPPER(TRIM(\"U_SAPID\")) = UPPER(?) OR ...). Primary key is U_SAPID = '{ObjType}:{DocEntry}'.")
    add_body_p(doc, "4. Post to UDO: Posts to /b1s/v1/TNX_INV_UDO with U_TYPE='AR'. Party fields are NOT swapped; native B1 party relationships are preserved.")
    add_body_p(doc, "5. Status Flag Updating: Upon successful posting, TryPatchServiceLayerDocFlag issues an HTTP PATCH to /Invoices({DocEntry}) setting U_ARSYNC='Y'. If Service Layer patching fails, it executes direct SQL update against HANA table OINV/ORIN.")

    add_heading_2(doc, "8.3 AP vs. AR Synchronization Comparison")
    sync_comp_table = doc.add_table(rows=9, cols=3)
    sync_comp_headers = ["Architectural Dimension", "AP Inbound Engine (TaxillaSyncManager)", "AR Outbound Engine (ARInvoiceSyncManager)"]
    for j, h in enumerate(sync_comp_headers):
        sync_comp_table.cell(0, j).paragraphs[0].text = h
    sync_comp_data = [
        ("Source System / Data Origin", "Taxilla Cloud Inbound API (REST / JSON)", "SAP HANA Tables OINV (ObjType 13) and ORIN (ObjType 14)"),
        ("Target Storage Destination", "SAP B1 Service Layer UDO: TNX_INV_UDO", "SAP B1 Service Layer UDO: TNX_INV_UDO"),
        ("Party Swapping Rules", "APPLIED: Swaps Buyer & Seller tax party information", "NOT APPLIED: Native SAP B1 party roles strictly retained"),
        ("Primary Unique Identifier", "U_TransID = Taxilla Transaction ID", "U_SAPID = '{ObjType}:{DocEntry}'"),
        ("Duplicate Query Scope", "Global match on U_InstId or U_TransID (No U_TYPE check)", "Strictly scoped: U_TYPE='AR' AND (U_SAPID=? OR U_InstId=? OR U_TransID=?)"),
        ("Failsafe DB Error Behavior", "Returns true, matchedKey='error-failsafe'. Skips doc, preserves retry.", "Returns true, matchedKey='error-failsafe'. NEVER sets U_ARSYNC='D'. Records retry failure."),
        ("Retry State Storage Key", "Taxilla Transaction ID string", "Prefixed Key: 'AR:{ObjType}:{DocEntry}'"),
        ("Document Flag Updating", "Acknowledged to Taxilla Cloud API endpoint", "HTTP PATCH to Service Layer Invoices(DocEntry); fallback direct SQL UPDATE")
    ]
    for i, row in enumerate(sync_comp_data):
        for j, val in enumerate(row):
            sync_comp_table.cell(i+1, j).paragraphs[0].text = val
    style_table(sync_comp_table, [Inches(1.8), Inches(2.3), Inches(2.4)])

    add_figure(doc, 6, "Multi-Tiered Error Handling & Exponential Backoff Flow", "figure6_error_handling_retry.png")

    doc.add_page_break()

    # =========================================================================
    # 10. SYNC CONTROL
    # =========================================================================
    add_heading_1(doc, "9. Sync Control")
    add_body_p(doc, "The application provides an administrative dashboard endpoint (/Home/SyncControl) allowing operations engineers to pause and resume synchronization across all tenants instantly without restarting IIS.")

    add_figure(doc, 7, "Administrative Sync Control & State Propagation Workflow", "figure8_sync_control_flow.png")

    add_heading_2(doc, "9.1 Storage of Sync State: [Hangfire].[TNX_SyncControl]")
    add_body_p(doc, "The master pause state is persisted to the Hangfire SQL Server database in table [Hangfire].[TNX_SyncControl]. Schema provisioning is handled automatically by SyncControlService.EnsureSchema():")
    add_code_block(doc, '-- Verified DDL: [Hangfire].[TNX_SyncControl] Table Structure\nCREATE TABLE [Hangfire].[TNX_SyncControl] (\n    [Id] INT NOT NULL PRIMARY KEY,\n    [IsPaused] BIT NOT NULL CONSTRAINT [DF_TNX_SyncControl_IsPaused] DEFAULT (0),\n    [ChangedBy] NVARCHAR(100) NULL,\n    [ChangedAtUtc] DATETIME2(7) NOT NULL CONSTRAINT [DF_TNX_SyncControl_ChangedAtUtc] DEFAULT (SYSUTCDATETIME()),\n    [Note] NVARCHAR(254) NULL\n);\n-- Row Id = 1 maintains cluster-wide state')

    add_heading_2(doc, "9.2 Administrative Dashboard & State Propagation")
    add_body_p(doc, "When an administrator navigates to /Home/SyncControl and clicks 'Pause Sync' or 'Resume Sync', the action posts to /Home/ToggleSyncState with anti-forgery protection:")
    add_bullet_p(doc, "Calls SyncControlService.SetState(connStr, pause=true, user, note). Updates row Id=1 in SQL. Immediately removes 'sync-all-incoming-ap-documents' and 'sync-all-ar-documents' from Hangfire's RecurringJobManager.", bold_prefix="On Pause (pause=true): ")
    add_bullet_p(doc, "Calls SyncControlService.SetState(connStr, pause=false, user, note). Re-registers recurring jobs with CronExpression '*/5 * * * *'.", bold_prefix="On Resume (pause=false): ")
    add_bullet_p(doc, "Even if a job trigger was already queued in Hangfire memory, APInvoiceSyncJob and ARInvoiceSyncJob re-evaluate SyncControlService.IsPaused(connStr) at the very start of execution, safely exiting if paused.", bold_prefix="Runtime Guard: ")

    # =========================================================================
    # 11. LOGGING
    # =========================================================================
    add_heading_1(doc, "10. Logging")
    add_body_p(doc, "All logging is centralized through TenXLogger.cs, an enterprise-grade thread-safe rolling file logger designed for multi-tenant high-throughput execution.")

    add_figure(doc, 8, "TenXLogger Contextual Scoping & Rolling Storage Architecture", "figure7_logging_architecture.png")

    add_heading_2(doc, "10.1 File Naming Pattern & Database Separation")
    add_body_p(doc, "Log files are written to subdirectories under TenXLogRoot (default C:\\10XLogs). File names are strictly prefixed with the database tag derived from the Hangfire SQL Server InitialCatalog:")
    add_code_block(doc, '// TenXLogger.cs File Naming Construction\nstring tag = DatabaseTag; // Derived from SqlConnectionStringBuilder.InitialCatalog\nstring basePrefix = $"{tag}_{areaFolder}_{timestamp:yyyyMMdd}";\nstring targetFile = ResolveWritableRollFile(dir, basePrefix, GetMaxFileBytes());')
    
    add_body_p(doc, "Verified Example File Names for Database 'HangfireEInvoice' on November 14, 2026:")
    add_bullet_p(doc, "C:\\10XLogs\\Hangfire\\HangfireEInvoice_Hangfire_20261114.log (and rolled files ..._001.log)", bold_prefix="Hangfire Engine Area: ")
    add_bullet_p(doc, "C:\\10XLogs\\TaxillaSync\\HangfireEInvoice_TaxillaSync_20261114.log", bold_prefix="Taxilla & AR Sync Area: ")
    add_bullet_p(doc, "C:\\10XLogs\\Errors\\HangfireEInvoice_Errors_20261114.log (receives duplicates of all WARNING, ERROR, and FATAL logs)", bold_prefix="Errors Area: ")

    add_heading_2(doc, "10.2 Contextual Tenant Injection & Log Line Format")
    add_body_p(doc, "Every log line follows a strict pipe-delimited standard (Timestamp | Level | Area | RunId | DocRef | TxId | Step | Message). When executing within a tenant or database scope, TenXLogger automatically prepends contextual metadata into the message body:")
    add_code_block(doc, '// Verified Log Line Output Format\n2026-11-14 10:05:02.124 | INFO | TaxillaSync | 8a1f4c2e | OINV#1002 | 1002 | DOC_BEGIN | [TENANT: SAMPLE1] [DATABASE: SAMPLE_DB1] Processing document...')

    add_heading_2(doc, "10.3 Cross-Database Isolation & Concurrency Safety")
    add_body_p(doc, "Thread safety across worker threads is guaranteed in-memory via lock(_writeLock). Cross-process synchronization (e.g. across multiple worker processes or test harnesses) is enforced via a named global mutex: Global\\TenXLog_{SHA256(FullPath)}. Log files from different database tags never mix because DatabaseTag is an immutable prefix on the file name.")

    doc.add_page_break()

    # =========================================================================
    # 12. CONFIGURATION REFERENCE
    # =========================================================================
    add_heading_1(doc, "11. Configuration Reference")
    add_body_p(doc, "The tables below catalog every verified configuration setting across all configuration files, indicating key names, default values, purposes, and consuming classes.")

    add_heading_2(doc, "11.1 Infrastructure & Hangfire Settings (Web.config)")
    cfg_hf_table = doc.add_table(rows=6, cols=5)
    cfg_hf_headers = ["Configuration Key", "Location", "Purpose & Architectural Role", "Example Value (Masked)", "Consuming Component"]
    for j, h in enumerate(cfg_hf_headers):
        cfg_hf_table.cell(0, j).paragraphs[0].text = h
    cfg_hf_data = [
        ("DBEntities", "Web.config <connectionStrings>", "SQL Server connection string for Hangfire storage, distributed locks, and sync control table.", "Server=tcp:sqlhost,1433;Database=HangfireDB;User Id=usr;Password=[REDACTED];", "Startup, SyncControlService, HomeController"),
        ("HanaConnection", "Web.config <connectionStrings>", "Legacy SAP HANA connection string used ONLY when TenantLoopEnabled=false.", "Server=hanahost:30015;UserName=SYSTEM;Password=[REDACTED];Current Schema=DB1;", "TenantRegistry (Legacy single-tenant mode)"),
        ("TenantLoopEnabled", "Web.config <appSettings>", "Master switch enabling multi-tenant loop from tenants.config ('true' or 'false').", "true", "TenantRegistry.LoadTenants()"),
        ("TenXLogRoot", "Web.config <appSettings>", "Primary root directory for central rolling log files.", "C:\\10XLogs", "TenXLogger.GetConfiguredLogRoot()"),
        ("KeepAlivePort", "Web.config <appSettings>", "Local HTTP port used by keep-alive self-ping timer (defaults to '80' if omitted).", "80", "HangfireAppLifecycleManager.GetLocalHealthUrl()")
    ]
    for i, row in enumerate(cfg_hf_data):
        for j, val in enumerate(row):
            cfg_hf_table.cell(i+1, j).paragraphs[0].text = val
    style_table(cfg_hf_table, [Inches(1.4), Inches(1.3), Inches(1.7), Inches(1.3), Inches(1.3)])

    add_heading_2(doc, "11.2 Tenant-Specific Settings (tenants.config)")
    cfg_ten_table = doc.add_table(rows=9, cols=5)
    cfg_ten_headers = ["Attribute Name", "Required?", "Purpose & Semantics", "Example Value", "Consuming Class"]
    for j, h in enumerate(cfg_ten_headers):
        cfg_ten_table.cell(0, j).paragraphs[0].text = h
    cfg_ten_data = [
        ("id", "Yes", "Unique alphanumeric identifier for the tenant.", "SAMPLE1", "TenantElement, TenantContext"),
        ("enabled", "Yes", "Master toggle for tenant. When false, skipped by both AP and AR jobs.", "true", "APInvoiceSyncJob, ARInvoiceSyncJob"),
        ("companyDb", "Yes", "Target SAP Business One company database schema.", "SAMPLE_DB1", "TenantGuard, TenantContext"),
        ("hanaConnection", "Yes", "Native SAP HANA ADO.NET connection string (CurrentSchema must match companyDb).", "Server=host:30015;...CurrentSchema=DB1;", "TaxillaSyncManager, ARInvoiceSyncManager"),
        ("serviceLayerUrl", "Yes", "SAP B1 Service Layer HTTPS base URL (must end with /b1s/v1/).", "https://host:50000/b1s/v1/", "TaxillaSyncManager, ARInvoiceSyncManager"),
        ("sapUser / sapPassword", "Yes", "Credentials for Service Layer authentication.", "manager / [REDACTED]", "TaxillaSyncManager.GetSlAuthPayload()"),
        ("docTypeCode", "Yes", "Document type classification for inbound AP invoices (written to U_TYPE in UDO).", "AP", "TaxillaSyncManager.BuildUdoPayloadFromXml()"),
        ("arSyncEnabled", "No", "Outbound AR toggle. When true, scans OINV/ORIN and posts to UDO with U_TYPE='AR'.", "true", "ARInvoiceSyncJob, ARInvoiceSyncManager")
    ]
    for i, row in enumerate(cfg_ten_data):
        for j, val in enumerate(row):
            cfg_ten_table.cell(i+1, j).paragraphs[0].text = val
    style_table(cfg_ten_table, [Inches(1.2), Inches(0.8), Inches(2.2), Inches(1.3), Inches(1.5)])

    # =========================================================================
    # 13. DATABASE SCHEMA
    # =========================================================================
    add_heading_1(doc, "12. Database Schema")
    add_body_p(doc, "The integration platform interacts with tables across both Microsoft SQL Server and SAP HANA databases.")

    add_heading_2(doc, "12.1 SAP HANA Business One & E-Invoicing Schema")
    add_body_p(doc, "1. User-Defined Object (UDO) Tables: Created via the TenXFrameWork SAP B1 add-on:")
    add_bullet_p(doc, "Stores canonical e-invoice headers. Key fields include DocEntry (PK), U_SAPID ('{ObjType}:{DocEntry}'), U_InstId (Peppol Instance ID), U_TransID (Taxilla Transaction ID), U_TYPE ('AP' or 'AR'), U_TOTAL_AMT, U_SUPP_TIN, and U_CUST_TIN.", bold_prefix="@TNX_INV_HDR: ")
    add_bullet_p(doc, "Child table storing invoice line items. Key fields include DocEntry (FK), LineId (PK), U_ItemCode, U_ItemDesc, U_Qty, U_UnitPrice, and U_TaxAmt.", bold_prefix="@TNX_INV_DTL: ")
    add_body_p(doc, "2. SAP B1 Core Marketing Tables: OINV (A/R Invoices) and ORIN (A/R Credit Memos):")
    add_bullet_p(doc, "Contains standard B1 sales invoice data. Outbound sync requires U_XML (holds signed invoice XML payload), U_STATUS/U_STATUS1 (must be 'SUCCESS'), U_ARSYNC (sync flag: 'N'=New, 'Y'=Synced, 'F'=Failed, 'D'=Duplicate), U_ARSYNCDT (sync date), and U_ARSYNCMSG (audit message).", bold_prefix="OINV / ORIN: ")

    add_heading_2(doc, "12.2 Schema Object Provisioning Matrix")
    sch_table = doc.add_table(rows=6, cols=4)
    sch_headers = ["Database Platform", "Schema Object Name", "Provisioning Method", "Administrative Responsibility"]
    for j, h in enumerate(sch_headers):
        sch_table.cell(0, j).paragraphs[0].text = h
    sch_data = [
        ("SQL Server", "[Hangfire].[*] (11 Tables)", "Automatic (Hangfire Engine)", "Auto-created on OWIN startup if SQL user has CREATE TABLE/SCHEMA rights."),
        ("SQL Server", "[Hangfire].[TNX_SyncControl]", "Automatic (SyncControlService)", "Auto-created on startup via SyncControlService.EnsureSchema()."),
        ("SAP HANA", "UDO Tables (@TNX_INV_HDR, @TNX_INV_DTL)", "Manual / Add-On (TenXFrameWork)", "Must be provisioned by running the TenXFrameWork SAP B1 Add-on once per company DB."),
        ("SAP HANA", "UDFs on OINV/ORIN (U_ARSYNC, U_XML, etc.)", "Manual / Add-On (TenXFrameWork)", "Must be provisioned via SAP B1 Add-On or EnsureTaxillaSyncFields script."),
        ("SAP HANA", "UDO Registration (TNX_INV_UDO)", "Manual / Add-On (SAP Service Layer)", "UDO object definition must be registered in SAP B1 so Service Layer exposes endpoint.")
    ]
    for i, row in enumerate(sch_data):
        for j, val in enumerate(row):
            sch_table.cell(i+1, j).paragraphs[0].text = val
    style_table(sch_table, [Inches(1.1), Inches(1.8), Inches(1.8), Inches(2.3)])

    doc.add_page_break()

    # =========================================================================
    # 14. DEPLOYMENT AND ENVIRONMENT SETUP
    # =========================================================================
    add_heading_1(doc, "13. Deployment and Environment Setup")
    add_body_p(doc, "To host HangfireTemplate in a high-availability production environment, configure Internet Information Services (IIS) 10.0+ on Windows Server 2016, 2019, or 2022.")

    add_heading_2(doc, "13.1 Hosting & Infrastructure Prerequisites")
    add_bullet_p(doc, "Microsoft .NET Framework 4.7.2 Runtime.", bold_prefix="Runtime: ")
    add_bullet_p(doc, "IIS 10+ with ASP.NET 4.7, .NET Extensibility 4.7, and Application Initialization feature enabled.", bold_prefix="Web Server Features: ")
    add_bullet_p(doc, "64-bit SAP HANA Client 2.0 (HDBClient) installed on host. Ensure libhdbcli.dll is in system PATH.", bold_prefix="Native Drivers: ")
    add_bullet_p(doc, "C:\\10XLogs must be pre-created with Full Control permissions granted to IIS_IUSRS and the application pool identity.", bold_prefix="Filesystem: ")

    add_heading_2(doc, "13.2 Mandatory IIS Application Pool Configuration")
    add_body_p(doc, "Standard IIS application pool defaults will cause Hangfire to terminate when requests cease. You must apply the following settings:")
    add_bullet_p(doc, "AlwaysRunning (Crucial: prevents IIS from terminating background workers).", bold_prefix="General -> Start Mode: ")
    add_bullet_p(doc, "0 (Disabled: default is 20 minutes, which kills Hangfire when no HTTP traffic arrives).", bold_prefix="Process Model -> Idle Time-out (minutes): ")
    add_bullet_p(doc, "Set to 0 (disabled) or configure a single fixed scheduled recycle off-peak (e.g. 03:00).", bold_prefix="Recycling -> Regular Time Interval (minutes): ")
    add_bullet_p(doc, "Dedicated Application Pool: Never share an application pool across multiple sync instances. Run exactly one application pool per target database tag.", bold_prefix="Isolation Rule: ")

    add_heading_2(doc, "13.3 Step-by-Step Deployment Procedure")
    add_bullet_p(doc, "Publish HangfireTemplate from Visual Studio in Release|Any CPU configuration to a local staging folder.", bold_prefix="Step 1 - Publish Solution: ")
    add_bullet_p(doc, "Verify that lib\\Sap.Data.Hana.v4.5.dll is present in the published bin\\ directory.", bold_prefix="Step 2 - Verify Assemblies: ")
    add_bullet_p(doc, "Copy published files to target directory (e.g., C:\\inetpub\\wwwroot\\HangfireSync).", bold_prefix="Step 3 - Deploy Files: ")
    add_bullet_p(doc, "Update DBEntities in Web.config. Configure active company databases and Service Layer credentials in tenants.config.", bold_prefix="Step 4 - Configure Settings: ")
    add_bullet_p(doc, "Create IIS Application Pool with Start Mode = AlwaysRunning and Idle Time-out = 0. Map application to the folder.", bold_prefix="Step 5 - Configure IIS: ")
    add_bullet_p(doc, "Request http://localhost/HangfireSync/Home/Health. Confirm HTTP 200 response with 'OK | db=... | servers=1'.", bold_prefix="Step 6 - Smoke Test: ")

    # =========================================================================
    # 15. OPERATIONS RUNBOOK
    # =========================================================================
    add_heading_1(doc, "14. Operations Runbook")
    add_body_p(doc, "This runbook provides standard operating procedures for daily system monitoring, operational maintenance, and incident management.")

    add_heading_2(doc, "14.1 Daily Operational Health Checks")
    add_bullet_p(doc, "Execute: curl -i http://localhost/HangfireSync/Home/Health. Confirm response contains 'OK' and servers count is >= 1.", bold_prefix="1. Verify Service Health: ")
    add_bullet_p(doc, "Open http://localhost/HangfireSync/hangfire in a browser. Under Recurring Jobs, confirm 'sync-all-incoming-ap-documents' shows Last Execution within 5 minutes and Next Execution scheduled.", bold_prefix="2. Confirm 5-Minute Execution: ")
    add_bullet_p(doc, "Navigate to C:\\10XLogs\\Errors\\. Open today's file ({DatabaseTag}_Errors_{yyyyMMdd}.log). Verify that no unhandled FATAL or TENANT_EXEC_FAIL events have been logged.", bold_prefix="3. Check Error Logs: ")

    add_heading_2(doc, "14.2 Procedures to Stop and Resume Synchronization")
    add_body_p(doc, "During ERP database backups or SAP HANA maintenance windows, pause background processing:")
    add_bullet_p(doc, "Navigate to http://localhost/HangfireSync/Home/SyncControl. Click 'Pause Sync'. The system updates SQL Server and removes recurring jobs immediately.", bold_prefix="To Pause: ")
    add_bullet_p(doc, "Return to /Home/SyncControl and click 'Resume Sync'. The recurring jobs are re-registered with schedule '*/5 * * * *'.", bold_prefix="To Resume: ")

    # =========================================================================
    # 16. TROUBLESHOOTING GUIDE
    # =========================================================================
    add_heading_1(doc, "15. Troubleshooting Guide")
    add_body_p(doc, "The table below provides root cause analysis and resolution steps for the most common operational incidents:")

    tb_table = doc.add_table(rows=8, cols=4)
    tb_headers = ["Symptom / Incident Observed", "Likely Root Cause", "Diagnostic Verification Method", "Operational Remediation Fix"]
    for j, h in enumerate(tb_headers):
        tb_table.cell(0, j).paragraphs[0].text = h
    tb_data = [
        ("Background sync stops running after ~20 minutes of inactivity.", "IIS AppPool Idle Time-out reached (default 20 min shuts down w3wp.exe).", "Check Windows Event Log for WAS Event 5074 (Worker process shutting down due to inactivity).", "Open IIS Manager -> App Pool Advanced Settings. Set 'Idle Time-out (minutes)' to 0. Set 'Start Mode' to AlwaysRunning."),
        ("Jobs do not execute every 5 minutes.", "Sync is paused via SyncControl, or Hangfire recurring job was deleted.", "Open /Home/SyncControl. Check if 'IsPaused: True'. Inspect Recurring Jobs in /hangfire.", "Click 'Resume Sync' in /Home/SyncControl. Verify CronExpression is '*/5 * * * *'."),
        ("Multiple server instances appear in /hangfire for one machine.", "AppPool recycled without immediate process exit, or multiple AppPools point to same DB.", "Inspect /hangfire/servers. Check server names: {Machine}:{DbTag}:{PID}.", "Verify each web app uses a dedicated AppPool. On recycle, previous server disappears after 5 min heartbeat timeout."),
        ("Duplicate document rejected by Service Layer (HTTP 500 / 400).", "Document was already posted previously, but duplicate check was bypassed or failed.", "Inspect C:\\10XLogs\\TaxillaSync\\ for DOC_DUPLICATE_CHECK steps. Check @TNX_INV_HDR in HANA.", "Verify IsDocumentDuplicateInternal query. Ensure @TNX_INV_HDR contains U_InstId / U_SAPID index."),
        ("Service Layer login fails with HTTP 401 Unauthorized.", "Invalid SAP user/password, expired license, or locked B1 user account in company database.", "Check C:\\10XLogs\\TaxillaSync\\ for SL_LOGIN_FAIL. Inspect Service Layer logs.", "Verify sapUser and sapPassword in tenants.config. Confirm user is not locked in SAP B1."),
        ("HANA Connection Fails: 'Cannot connect to host:30015'.", "SAP HANA database instance stopped, port blocked by firewall, or wrong port.", "Test port via PowerShell: Test-NetConnection -ComputerName host -Port 30015.", "Ensure port 30015 (or 3{inst}15) is open through network firewalls. Verify HANA DB status in SAP HANA Studio."),
        ("Log files missing or writing to AppDomain folder.", "IIS AppPool user lacks write permissions to C:\\10XLogs, triggering fallback.", "Check C:\\inetpub\\wwwroot\\HangfireSync\\Logs\\10XLogs\\. Check Application Event Log for TenXLogger warnings.", "Grant Full Control permissions on C:\\10XLogs to IIS_IUSRS and AppPool identity.")
    ]
    for i, row in enumerate(tb_data):
        for j, val in enumerate(row):
            tb_table.cell(i+1, j).paragraphs[0].text = val
    style_table(tb_table, [Inches(1.5), Inches(1.5), Inches(1.7), Inches(2.3)])

    doc.add_page_break()

    # =========================================================================
    # 17. TECHNICAL RISKS AND RECOMMENDATIONS
    # =========================================================================
    add_heading_1(doc, "16. Technical Risks and Recommendations")
    add_body_p(doc, "This section separates verified concrete problems found in the source code from forward-looking architectural recommendations. (In compliance with audit rules, no source files were modified).")

    add_heading_2(doc, "16.1 Actual Problems Found in Source Code")
    add_bullet_p(doc, "Evidence: Services\\TenantCycleLock.cs lines 16-17. The lock uses a static ConcurrentDictionary<string, SemaphoreSlim>. While this guarantees single-thread execution within one IIS worker process, it provides zero protection across multiple web servers in an IIS Web Farm sharing the same SQL Server database.", bold_prefix="Problem 1 - In-Memory Semaphore in Multi-Server Web Farms (Severity: HIGH): ")
    add_bullet_p(doc, "Evidence: Services\\ARInvoiceSyncManager.cs lines 663-666. If the Service Layer PATCH fails, the code executes direct SQL updates (UPDATE OINV SET U_ARSYNC=...) via ADO.NET. While fast, direct SQL updates on core marketing tables bypass SAP B1 business logic triggers.", bold_prefix="Problem 2 - Direct HANA SQL Flag Update Fallback (Severity: MEDIUM-HIGH): ")
    add_bullet_p(doc, "Evidence: Services\\ARInvoiceSyncManager.cs lines 365-379. Retry attempts and exponential backoff timestamps are persisted to local JSON files in App_Data. Local disk storage is ephemeral and cannot be shared across multiple server nodes.", bold_prefix="Problem 3 - Ephemeral File-Based Retry State (Severity: MEDIUM): ")
    add_bullet_p(doc, "Evidence: Models\\AppDbContext.cs, Models\\Customer.cs, Models\\Order.cs, Services\\OrderLoggingJob.cs. Residual Entity Framework 6 template scaffolding remains compiled into the web project, creating unused database dependencies.", bold_prefix="Problem 4 - Residual Scaffolding Code (Severity: LOW): ")
    add_bullet_p(doc, "Evidence: Web.config connectionStrings. Legacy connection string HanaConnection remains configured but is completely ignored when TenantLoopEnabled=true, causing confusion.", bold_prefix="Problem 5 - Unused Legacy Connection String (Severity: LOW): ")

    add_heading_2(doc, "16.2 Strategic Architectural Recommendations")
    add_bullet_p(doc, "Replace TenantCycleLock's in-memory SemaphoreSlim with a distributed SQL Server application lock (sp_getapplock / sp_releaseapplock) or Hangfire's JobStorage.Current.GetConnection().AcquireDistributedLock(). This enables safe scale-out across web farms.", bold_prefix="Recommendation 1 - Distributed SQL Lock Migration: ")
    add_bullet_p(doc, "Migrate document retry counters and exponential backoff timestamps from App_Data JSON files into a dedicated SQL Server table (e.g., [Hangfire].[TNX_RetryState]).", bold_prefix="Recommendation 2 - SQL-Backed Retry State: ")
    add_bullet_p(doc, "Safely delete OrderLoggingJob.cs, AppDbContext.cs, Customer.cs, and Order.cs to clean up technical debt and eliminate legacy EF6 dependencies.", bold_prefix="Recommendation 3 - Remove Orphaned Scaffolding: ")

    doc.add_page_break()

    # =========================================================================
    # 18. APPENDICES
    # =========================================================================
    add_heading_1(doc, "Appendix A: Documentation vs. Code Discrepancies")
    add_body_p(doc, "The following table records every verified contradiction between the legacy technical markdown documentation (files 01 through 07) and the actual production C# source code. In all instances, the real source code represents the authoritative truth.")

    disc_table = doc.add_table(rows=9, cols=4)
    disc_headers = ["Area / Item", "Legacy Markdown Documentation Claim", "Actual Source Code Truth", "Verified Evidence (File & Line)"]
    for j, h in enumerate(disc_headers):
        disc_table.cell(0, j).paragraphs[0].text = h
    disc_data = [
        ("Cron Schedule", "Claimed Cron is */2 * * * * (every 2 min) configured via APInvoiceSyncSchedule appSettings in Web.config.", "Hardcoded constant public const string CronExpression = '*/5 * * * *' (every 5 minutes). No schedule key exists in Web.config.", "Startup.cs:34"),
        ("Worker Count", "Claimed WorkerCount=5 configured via Hangfire:WorkerCount appSettings key in Web.config.", "WorkerCount is NOT specified in BackgroundJobServerOptions; defaults to Hangfire default (ProcessorCount * 5). No key in Web.config.", "Startup.cs:79-84"),
        ("Log File Naming", "Claimed generic rolling logs without documenting database tag prefixing.", "Log file names are strictly prefixed with DatabaseTag derived from SQL Server InitialCatalog: {tag}_{areaFolder}_{date}.log.", "TenXLogger.cs:423-425"),
        ("Sync Control Storage", "Some markdown files claimed a standalone SyncControlController.cs or HangfireStorageInitializer.cs.", "Managed entirely by SyncControlService.cs creating table [Hangfire].[TNX_SyncControl]. UI endpoints live in HomeController.cs.", "SyncControlService.cs:38-48, HomeController.cs:78-140"),
        ("Health Endpoint", "Claimed /Home/Health returns a complex JSON payload (status, storageHealthy, activeJobCount, etc.).", "Returns plain text: 'OK | db={dbTag} | servers={serverCount} | timeUtc={time}'.", "HomeController.cs:34-45"),
        ("File Locations", "Claimed paths: Jobs\\APInvoiceSyncJob.cs, Models\\APINVOICE_SYNC.cs.", "Real files reside in: Services\\APInvoiceSyncJob.cs, Services\\APINVOICE_SYNC.cs. (No Jobs\\ folder exists).", "Project filesystem"),
        ("Service Layer AR Flag", "Claimed AR sync only updates flags via direct SQL UPDATE and recommended implementing Service Layer PATCH.", "ARInvoiceSyncManager already implements TryPatchServiceLayerDocFlag via HTTP PATCH, falling back to SQL only on error.", "ARInvoiceSyncManager.cs:649-705"),
        ("tenants.config Syntax", "Fabricated nested XML tags (<hanaConnection>, <serviceLayer>, <taxilla>) inside <tenant>.", "Real configuration uses XML attributes directly on <tenant id=\"...\" companyDb=\"...\" hanaConnection=\"...\" />.", "tenants.config:40-100, TenantsSection.cs:46-130")
    ]
    for i, row in enumerate(disc_data):
        for j, val in enumerate(row):
            disc_table.cell(i+1, j).paragraphs[0].text = val
    style_table(disc_table, [Inches(1.2), Inches(1.8), Inches(2.2), Inches(1.8)])

    add_heading_1(doc, "Appendix B: Items Marked NOT VERIFIED")
    add_body_p(doc, "The following items could not be verified from offline source code analysis alone and must be verified in the target production environment by operations personnel:")
    add_bullet_p(doc, "Web.config has empty strings for TaxillaTokenUrl, TaxillaClientId, and TaxillaClientSecret. Sample tenants in tenants.config contain dummy values. Real credentials must be verified in production.", bold_prefix="Item 1 - Live Taxilla Cloud API Credentials: ")
    add_bullet_p(doc, "Sample tenants in tenants.config specify sapPassword='CHANGE_ME'. Real SAP HANA database users and Service Layer credentials must be configured prior to activation.", bold_prefix="Item 2 - Live SAP HANA and Service Layer Passwords: ")
    add_bullet_p(doc, "Requires live query on the production company database: SELECT TOP 1 * FROM \"@TNX_INV_HDR\".", bold_prefix="Item 3 - Existence of UDO @TNX_INV_HDR on Target Company DBs: ")
    add_bullet_p(doc, "Must be confirmed via Server Manager on the production IIS host prior to go-live.", bold_prefix="Item 4 - IIS Application Initialization Module Installed: ")

    add_heading_1(doc, "Appendix C: Technical Glossary")
    glo_table = doc.add_table(rows=7, cols=2)
    glo_headers = ["Technical Term", "Definition & Context in HangfireTemplate"]
    for j, h in enumerate(glo_headers):
        glo_table.cell(0, j).paragraphs[0].text = h
    glo_data = [
        ("UDO (User-Defined Object)", "An SAP Business One metadata construct binding header (@TNX_INV_HDR) and detail (@TNX_INV_DTL) user-defined tables into an addressable business entity exposed via the Service Layer."),
        ("UDF (User-Defined Field)", "Custom fields added to standard SAP tables (e.g., U_ARSYNC on OINV/ORIN) prefixed with 'U_'."),
        ("Service Layer", "SAP Business One's high-performance HTTPS RESTful interface for HANA environments, operating on port 50000."),
        ("Taxilla", "Cloud-based e-invoicing and tax compliance integration platform supplying vendor invoice streams."),
        ("Peppol", "Pan-European Public Procurement On-Line standard for electronic invoicing protocols and XML structures."),
        ("DatabaseTag", "Normalized database name derived from SQL Server InitialCatalog, used as an immutable prefix on log files and server identities.")
    ]
    for i, row in enumerate(glo_data):
        for j, val in enumerate(row):
            glo_table.cell(i+1, j).paragraphs[0].text = val
    style_table(glo_table, [Inches(1.8), Inches(5.2)])

    add_heading_1(doc, "Appendix D: Complete Inventory of Audited Source Files")
    add_body_p(doc, "The analysis and specifications presented in this document were compiled through a rigorous, read-only audit of the following solution files:")
    add_bullet_p(doc, "C:\\MANOHAR\\HangfireTemplate duplicate fix\\HangfireTemplate -MOBH\\HangfireTemplate.slnx")
    add_bullet_p(doc, "HangfireTemplate\\Startup.cs")
    add_bullet_p(doc, "HangfireTemplate\\Web.config")
    add_bullet_p(doc, "HangfireTemplate\\tenants.config")
    add_bullet_p(doc, "HangfireTemplate\\Services\\APInvoiceSyncJob.cs")
    add_bullet_p(doc, "HangfireTemplate\\Services\\ARInvoiceSyncJob.cs")
    add_bullet_p(doc, "HangfireTemplate\\Services\\APINVOICE_SYNC.cs")
    add_bullet_p(doc, "HangfireTemplate\\Services\\ARInvoiceSyncManager.cs")
    add_bullet_p(doc, "HangfireTemplate\\Services\\TenantCycleLock.cs")
    add_bullet_p(doc, "HangfireTemplate\\Services\\TenantGuard.cs")
    add_bullet_p(doc, "HangfireTemplate\\Services\\SyncControlService.cs")
    add_bullet_p(doc, "HangfireTemplate\\Services\\TenXLogger.cs")
    add_bullet_p(doc, "HangfireTemplate\\Services\\TenXHangfireLogging.cs")
    add_bullet_p(doc, "HangfireTemplate\\Services\\HangfireAppLifecycleManager.cs")
    add_bullet_p(doc, "HangfireTemplate\\Controllers\\HomeController.cs")
    add_bullet_p(doc, "HangfireTemplate\\Config\\TenantRegistry.cs")
    add_bullet_p(doc, "HangfireTemplate\\Config\\TenantContext.cs")
    add_bullet_p(doc, "HangfireTemplate\\Config\\TenantsSection.cs")
    add_bullet_p(doc, "HangfireTemplate.Tests\\Program.cs (53 passing automated tests)")
    add_bullet_p(doc, "HangfireTemplate.Diagnostics\\Program.cs and command modules")

    doc.save(DOCX_PATH)
    print(f"Document successfully built and saved to: {DOCX_PATH}")

if __name__ == "__main__":
    build_document()
