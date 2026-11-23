import os
import subprocess

repo = r"C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH"
apps_dir = os.path.join(repo, "docs", "Screenshots", "apps")
os.makedirs(apps_dir, exist_ok=True)

chrome = r"C:\Program Files\Google\Chrome\Application\chrome.exe"
if not os.path.exists(chrome):
    chrome = r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"

# 1. index_mockup.html
index_html = """<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<title>AP Invoice Synchronization & Hangfire Manager</title>
<style>
  body { font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif; background: #f8f9fa; margin: 0; padding: 24px; color: #212529; }
  .container { max-width: 1200px; margin: 0 auto; }
  .mockup-banner { background: #fff3cd; border: 2px dashed #ffeeba; color: #856404; padding: 10px 16px; border-radius: 6px; font-weight: bold; margin-bottom: 20px; text-align: center; font-size: 14px; }
  .card { background: #fff; border-radius: 8px; box-shadow: 0 1px 3px rgba(0,0,0,0.1); margin-bottom: 24px; border: 1px solid #e9ecef; }
  .card-body { padding: 24px; }
  .card-header { padding: 16px 24px; border-bottom: 1px solid #e9ecef; font-weight: 600; font-size: 18px; display: flex; justify-content: space-between; align-items: center; background: #fafbfc; }
  .badge { display: inline-block; padding: 6px 12px; font-size: 13px; font-weight: 600; border-radius: 4px; }
  .badge-success { background: #d1e7dd; color: #0f5132; }
  .badge-danger { background: #f8d7da; color: #842029; }
  .badge-warning { background: #fff3cd; color: #664d03; }
  .badge-primary { background: #cfe2ff; color: #084298; }
  .btn { display: inline-block; padding: 8px 16px; font-size: 14px; font-weight: 600; border-radius: 6px; cursor: pointer; border: none; text-decoration: none; }
  .btn-primary { background: #0d6efd; color: #fff; }
  .btn-outline { background: #fff; border: 1px solid #6c757d; color: #212529; }
  .stats-grid { display: grid; grid-template-columns: repeat(4, 1fr); gap: 16px; margin-bottom: 24px; }
  .stat-card { background: #fff; padding: 20px; border-radius: 8px; border: 1px solid #e9ecef; box-shadow: 0 1px 3px rgba(0,0,0,0.05); }
  .stat-val { font-size: 28px; font-weight: 700; color: #0d6efd; margin-top: 8px; }
  .stat-label { font-size: 13px; color: #6c757d; text-transform: uppercase; font-weight: 600; }
  table { width: 100%; border-collapse: collapse; margin-top: 12px; }
  th, td { padding: 10px 14px; text-align: left; border-bottom: 1px solid #dee2e6; font-size: 13px; }
  th { background: #f8f9fa; font-weight: 600; color: #495057; }
  code { background: #e9ecef; padding: 2px 6px; border-radius: 4px; font-family: monospace; font-size: 12px; }
</style>
</head>
<body>
<div class="container">
  <div class="mockup-banner">ILLUSTRATIVE MOCKUP - fake data, not a live screen (Razor View: Views/Home/Index.cshtml)</div>
  <div class="card">
    <div class="card-body" style="display:flex; justify-content:space-between; align-items:center;">
      <div>
        <h2 style="margin:0 0 6px 0;">Taxilla AP Invoice Synchronization</h2>
        <p style="margin:0; color:#6c757d;">Automated background synchronization into SAP Business One Service Layer (@TNX_INV_HDR / @TNX_INV_DTL)</p>
      </div>
      <div>
        <a href="#" class="btn btn-primary">Sync AP Invoices Now</a>
        <a href="#" class="btn btn-outline">Hangfire Dashboard &raquo;</a>
      </div>
    </div>
  </div>

  <div class="card" style="border-left: 6px solid #198754;">
    <div class="card-body" style="display:flex; justify-content:space-between; align-items:center;">
      <div>
        <span class="badge badge-success">RUNNING</span>
        <span style="margin-left: 12px; font-weight: 600;">Service State: RUNNING (10-min recurring cycle)</span>
        <span style="color:#6c757d; margin-left: 12px; font-size:13px;">Last changed: 2026-11-20 08:00:00 UTC by Operator</span>
      </div>
      <div>
        <button class="btn btn-outline" style="color:#dc3545; border-color:#dc3545;">Stop Service</button>
      </div>
    </div>
  </div>

  <div class="stats-grid">
    <div class="stat-card"><div class="stat-label">Configured Tenants</div><div class="stat-val">20</div></div>
    <div class="stat-card"><div class="stat-label">Ready Tenants</div><div class="stat-val" style="color:#198754;">1</div></div>
    <div class="stat-card"><div class="stat-label">Not Ready (Pending Setup)</div><div class="stat-val" style="color:#ffc107;">19</div></div>
    <div class="stat-card"><div class="stat-label">Cycle Budget</div><div class="stat-val">540s</div></div>
  </div>

  <div class="card">
    <div class="card-header">Tenant Inbound Processing Summary (20 Tenants Configured)</div>
    <div class="card-body" style="padding:0;">
      <table>
        <thead>
          <tr><th>ID</th><th>Company Name</th><th>Company DB</th><th>HANA User</th><th>Status</th><th>Last Run</th><th>Outcome</th></tr>
        </thead>
        <tbody>
          <tr><td><strong>MOBH_RE</strong></td><td>Company A LLC</td><td><code>TEST_MOBH_RE_EINV</code></td><td><code>SYSTEM_SYNC</code></td><td><span class="badge badge-success">Ready</span></td><td>Today 11:40</td><td><span class="badge badge-success">Success (12 msgs)</span></td></tr>
          <tr><td><strong>SAMPLE1</strong></td><td>Company B LLC</td><td><code>SAMPLE_DB1</code></td><td><code>SAPB1_USER</code></td><td><span class="badge badge-warning">Not Ready</span></td><td>-</td><td>CUFD missing U_ARSYNC</td></tr>
          <tr><td><strong>SAMPLE2</strong></td><td>Company C LLC</td><td><code>SAMPLE_DB2</code></td><td><code>SAPB1_USER</code></td><td><span class="badge badge-warning">Not Ready</span></td><td>-</td><td>CUFD missing U_ARSYNC</td></tr>
          <tr><td><strong>SAMPLE3..20</strong></td><td>Sample Enterprise 3..20</td><td><code>SAMPLE_DB3..20</code></td><td><code>SAPB1_USER</code></td><td><span class="badge badge-warning">Not Ready</span></td><td>-</td><td>Database offline / Unreachable</td></tr>
        </tbody>
      </table>
    </div>
  </div>
</div>
</body>
</html>"""

# 2. sync_control_mockup.html
sync_control_html = """<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<title>AP & AR Invoice Sync Control</title>
<style>
  body { font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif; background: #f8f9fa; margin: 0; padding: 24px; color: #212529; }
  .container { max-width: 1200px; margin: 0 auto; }
  .mockup-banner { background: #fff3cd; border: 2px dashed #ffeeba; color: #856404; padding: 10px 16px; border-radius: 6px; font-weight: bold; margin-bottom: 20px; text-align: center; font-size: 14px; }
  .panel { background: #fff; border-radius: 8px; border: 1px solid #dcdcdc; box-shadow: 0 1px 3px rgba(0,0,0,0.08); margin-bottom: 24px; }
  .panel-heading { padding: 16px 20px; background: #e8f5e9; border-bottom: 1px solid #c8e6c9; border-top-left-radius: 8px; border-top-right-radius: 8px; display: flex; justify-content: space-between; align-items: center; }
  .panel-title { font-size: 18px; font-weight: 700; margin: 0; color: #2e7d32; }
  .panel-body { padding: 20px; }
  .badge { display: inline-block; padding: 5px 10px; font-size: 12px; font-weight: 600; border-radius: 4px; }
  .badge-success { background: #4caf50; color: #fff; }
  .badge-warning { background: #ff9800; color: #fff; }
  .badge-danger { background: #f44336; color: #fff; }
  table { width: 100%; border-collapse: collapse; margin-top: 15px; }
  th, td { padding: 10px 12px; text-align: left; border: 1px solid #e0e0e0; font-size: 13px; }
  th { background: #f5f5f5; font-weight: 600; }
  code { background: #eeeeee; padding: 2px 6px; border-radius: 4px; font-family: monospace; font-size: 12px; }
  .btn-sm { padding: 4px 8px; font-size: 12px; border-radius: 4px; border: 1px solid #ccc; background: #fff; cursor: pointer; }
</style>
</head>
<body>
<div class="container">
  <div class="mockup-banner">ILLUSTRATIVE MOCKUP - fake data, not a live screen (Razor View: Views/Home/SyncControl.cshtml)</div>
  <div class="panel">
    <div class="panel-heading">
      <h3 class="panel-title">Sync Control &mdash; Database: <code>TEST_MOBH_RE_EINV</code></h3>
      <span class="badge badge-success">GLOBAL: RUNNING</span>
    </div>
    <div class="panel-body">
      <table style="margin-bottom: 20px;">
        <tr><th style="width:250px;">Hangfire Database Tag</th><td><code>TEST_MOBH_RE_EINV</code></td></tr>
        <tr><th>Hangfire Server Identity</th><td><code>IIS-PROD-SERVER:w3wp:1</code></td></tr>
        <tr><th>Effective Cron Schedules</th><td><strong>AP Inbound:</strong> <code>*/10 * * * *</code> &nbsp;|&nbsp; <strong>AR Outbound:</strong> <code>5-59/10 * * * *</code></td></tr>
        <tr><th>Cycle Budget</th><td><code>540 seconds</code> (Cooperative deadline stops loop before overrun)</td></tr>
        <tr><th>Live Synchronization State</th><td><strong style="color:#2e7d32;">RUNNING &mdash; Active recurring background jobs enabled.</strong></td></tr>
      </table>

      <h4>Configured Tenants (Total: 20 | Maximum Allowed: 20)</h4>
      <table>
        <thead>
          <tr><th>ID</th><th>Company Name</th><th>Company DB</th><th>HANA Schema</th><th>AP Sync</th><th>AR Sync</th><th>Tenant State</th><th>Action</th></tr>
        </thead>
        <tbody>
          <tr><td><strong>MOBH_RE</strong></td><td>Company A LLC</td><td><code>TEST_MOBH_RE_EINV</code></td><td><code>TEST_MOBH_RE_EINV</code></td><td><span class="badge badge-success">Enabled</span></td><td><span class="badge badge-success">Enabled</span></td><td><span class="badge badge-success">Active</span></td><td><button class="btn-sm">Pause Tenant</button></td></tr>
          <tr><td><strong>SAMPLE1</strong></td><td>Company B LLC</td><td><code>SAMPLE_DB1</code></td><td><code>SAMPLE_DB1</code></td><td><span class="badge badge-success">Enabled</span></td><td><span class="badge badge-success">Enabled</span></td><td><span class="badge badge-warning">Not Ready</span></td><td><button class="btn-sm">Pause Tenant</button></td></tr>
          <tr><td><strong>SAMPLE2</strong></td><td>Company C LLC</td><td><code>SAMPLE_DB2</code></td><td><code>SAMPLE_DB2</code></td><td><span class="badge badge-success">Enabled</span></td><td><span class="badge badge-warning">Disabled</span></td><td><span class="badge badge-warning">Not Ready</span></td><td><button class="btn-sm">Pause Tenant</button></td></tr>
          <tr><td><strong>SAMPLE3..20</strong></td><td>Sample Enterprise 3..20</td><td><code>SAMPLE_DB3..20</code></td><td><code>SAMPLE_DB3..20</code></td><td><span class="badge badge-success">Enabled</span></td><td><span class="badge badge-warning">Disabled</span></td><td><span class="badge badge-danger">Unreachable</span></td><td><button class="btn-sm">Pause Tenant</button></td></tr>
        </tbody>
      </table>
    </div>
  </div>
</div>
</body>
</html>"""

# 3. hangfire_dashboard_mockup.html
hangfire_html = """<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<title>Hangfire Dashboard Mockup</title>
<style>
  body { font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif; background: #f8f9fa; margin: 0; padding: 24px; color: #212529; }
  .container { max-width: 1200px; margin: 0 auto; }
  .mockup-banner { background: #fff3cd; border: 2px dashed #ffeeba; color: #856404; padding: 10px 16px; border-radius: 6px; font-weight: bold; margin-bottom: 20px; text-align: center; font-size: 14px; }
  .navbar { background: #2c3e50; color: #fff; padding: 12px 20px; border-radius: 6px; margin-bottom: 20px; display: flex; justify-content: space-between; align-items: center; }
  .navbar h1 { font-size: 20px; margin: 0; }
  .nav-links a { color: #ecf0f1; text-decoration: none; margin-left: 20px; font-weight: 500; font-size: 14px; }
  .nav-links a.active { color: #3498db; font-weight: 700; }
  .card { background: #fff; border-radius: 6px; border: 1px solid #dee2e6; margin-bottom: 20px; box-shadow: 0 1px 2px rgba(0,0,0,0.05); }
  .card-header { padding: 12px 20px; background: #f8f9fa; border-bottom: 1px solid #dee2e6; font-weight: 600; }
  .card-body { padding: 20px; }
  table { width: 100%; border-collapse: collapse; }
  th, td { padding: 10px 14px; text-align: left; border-bottom: 1px solid #dee2e6; font-size: 13px; }
  th { background: #f1f3f5; font-weight: 600; color: #495057; }
  .badge { display: inline-block; padding: 4px 8px; font-size: 12px; font-weight: 600; border-radius: 4px; background: #28a745; color: #fff; }
  code { background: #e9ecef; padding: 2px 6px; border-radius: 4px; font-family: monospace; font-size: 12px; }
</style>
</head>
<body>
<div class="container">
  <div class="mockup-banner">ILLUSTRATIVE MOCKUP - fake data, not a live screen (Hangfire Dashboard at /hangfire)</div>
  <div class="navbar">
    <h1>Hangfire Dashboard &mdash; E-Invoicing Engine</h1>
    <div class="nav-links">
      <a href="#">Jobs</a>
      <a href="#">Retries (0)</a>
      <a href="#" class="active">Recurring Jobs (2)</a>
      <a href="#">Servers (1)</a>
    </div>
  </div>

  <div class="card">
    <div class="card-header">Active Recurring Jobs</div>
    <div class="card-body" style="padding:0;">
      <table>
        <thead>
          <tr><th>Id</th><th>Cron Schedule</th><th>Queue</th><th>Next Execution</th><th>Last Execution</th><th>Job State</th></tr>
        </thead>
        <tbody>
          <tr>
            <td><strong>sync-all-incoming-ap-documents</strong></td>
            <td><code>*/10 * * * *</code> (Every 10 min)</td>
            <td><code>default</code></td>
            <td>in 4 minutes (12:10:00)</td>
            <td>6 minutes ago (12:00:00)</td>
            <td><span class="badge">Succeeded</span></td>
          </tr>
          <tr>
            <td><strong>sync-all-ar-documents</strong></td>
            <td><code>5-59/10 * * * *</code> (Every 10 min, offset 5m)</td>
            <td><code>default</code></td>
            <td>in 9 minutes (12:15:00)</td>
            <td>1 minute ago (12:05:00)</td>
            <td><span class="badge">Succeeded</span></td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>

  <div class="card">
    <div class="card-header">Registered Hangfire Background Server</div>
    <div class="card-body" style="padding:0;">
      <table>
        <thead>
          <tr><th>Name</th><th>Workers</th><th>Queues</th><th>Started</th><th>Heartbeat</th></tr>
        </thead>
        <tbody>
          <tr>
            <td><code>IIS-PROD-SERVER:w3wp:1</code></td>
            <td>10</td>
            <td><code>default</code></td>
            <td>2 hours ago</td>
            <td><span class="badge">Active</span> (5 seconds ago)</td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>
</div>
</body>
</html>"""

# 4. health_mockup.html
health_html = """<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<title>/Home/Health Endpoint Mockup</title>
<style>
  body { font-family: monospace; background: #1e1e1e; color: #d4d4d4; padding: 24px; font-size: 14px; margin: 0; }
  .mockup-banner { font-family: sans-serif; background: #fff3cd; color: #856404; padding: 8px 12px; border-radius: 4px; font-weight: bold; margin-bottom: 20px; text-align: center; }
  .box { background: #252526; padding: 20px; border-radius: 6px; border: 1px solid #3c3c3c; line-height: 1.6; }
  .token-ok { color: #4ec9b0; font-weight: bold; }
  .token-db { color: #9cdcfe; }
  .token-val { color: #ce9178; }
</style>
</head>
<body>
<div class="mockup-banner">ILLUSTRATIVE MOCKUP - fake data, not a live screen (Endpoint: GET /Home/Health)</div>
<div class="box">
  HTTP/1.1 200 OK<br>
  Content-Type: text/plain; charset=utf-8<br><br>
  <span class="token-ok">OK</span> | <span class="token-db">db</span>=<span class="token-val">TEST_MOBH_RE_EINV</span> | <span class="token-db">uptime</span>=<span class="token-val">142.5m</span> | <span class="token-db">timeUtc</span>=<span class="token-val">2026-11-20T12:00:00.0000000Z</span>
</div>
</body>
</html>"""

# 5. heartbeat_mockup.html
heartbeat_html = """<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<title>/Home/Heartbeat Endpoint Mockup</title>
<style>
  body { font-family: monospace; background: #1e1e1e; color: #d4d4d4; padding: 24px; font-size: 13px; margin: 0; }
  .mockup-banner { font-family: sans-serif; background: #fff3cd; color: #856404; padding: 8px 12px; border-radius: 4px; font-weight: bold; margin-bottom: 20px; text-align: center; }
  .box { background: #252526; padding: 20px; border-radius: 6px; border: 1px solid #3c3c3c; line-height: 1.5; white-space: pre; }
  .key { color: #9cdcfe; }
  .str { color: #ce9178; }
  .num { color: #b5cea8; }
  .bool { color: #569cd6; }
</style>
</head>
<body>
<div class="mockup-banner">ILLUSTRATIVE MOCKUP - fake data, not a live screen (Endpoint: GET /Home/Heartbeat)</div>
<div class="box">
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8

{
  <span class="key">"StatusCode"</span>: <span class="num">200</span>,
  <span class="key">"Status"</span>: <span class="str">"HEALTHY"</span>,
  <span class="key">"IsPaused"</span>: <span class="bool">false</span>,
  <span class="key">"TenantsLoaded"</span>: <span class="num">20</span>,
  <span class="key">"UptimeMinutes"</span>: <span class="num">142.5</span>,
  <span class="key">"EffectiveApSchedule"</span>: <span class="str">"*/10 * * * *"</span>,
  <span class="key">"EffectiveArSchedule"</span>: <span class="str">"5-59/10 * * * *"</span>,
  <span class="key">"LastApCycleResult"</span>: <span class="str">"SUCCESS"</span>,
  <span class="key">"LastApCycleEndUtc"</span>: <span class="str">"2026-11-20T12:00:00Z"</span>,
  <span class="key">"LastArCycleResult"</span>: <span class="str">"SUCCESS"</span>,
  <span class="key">"LastArCycleEndUtc"</span>: <span class="str">"2026-11-20T12:05:00Z"</span>
}
</div>
</body>
</html>"""

files = [
    ("index_mockup.html", index_html),
    ("sync_control_mockup.html", sync_control_html),
    ("hangfire_dashboard_mockup.html", hangfire_html),
    ("health_mockup.html", health_html),
    ("heartbeat_mockup.html", heartbeat_html),
]

for name, content in files:
    fp = os.path.join(apps_dir, name)
    with open(fp, "w", encoding="utf-8") as f:
        f.write(content)
    png_fp = os.path.join(apps_dir, name.replace(".html", ".png"))
    file_url = "file:///" + fp.replace("\\", "/")
    cmd = [
        chrome,
        "--headless=new",
        "--disable-gpu",
        "--window-size=1400,900",
        "--hide-scrollbars",
        "--screenshot=" + png_fp,
        file_url
    ]
    subprocess.run(cmd, capture_output=True, text=True, timeout=15)
    sz = os.path.getsize(png_fp) if os.path.exists(png_fp) else 0
    print(f"Rendered {name} -> {png_fp} ({sz} bytes)")
