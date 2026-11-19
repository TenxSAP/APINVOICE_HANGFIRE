<#
.SYNOPSIS
    Generates standard <tenant> XML configuration elements for tenants.config from a CSV file.

.DESCRIPTION
    Reads a CSV file defining tenant parameters (TenantId, CompanyDb, HanaServer, HanaPort, ServiceLayerUrl, DocTypeCode, ArSyncEnabled)
    and generates compliant XML blocks ready for insertion into tenants.config.
    All credentials are generated with placeholder values ('CHANGE_ME') to adhere to credential masking standards.

.PARAMETER CsvPath
    Path to the tenant definition CSV file.

.PARAMETER OutFile
    Optional file path to output the generated XML snippet.

.EXAMPLE
    .\New-TenantEntries.ps1 -CsvPath ".\tenants_input.csv"
#>

[CmdletBinding()]
param(
    [string]$CsvPath = "",
    [string]$OutFile = ""
)

$sb = [System.Text.StringBuilder]::new()
$sb.AppendLine("    <!-- Generated Tenant Entries -->")

if (-not [string]::IsNullOrWhiteSpace($CsvPath) -and (Test-Path $CsvPath)) {
    $rows = Import-Csv -Path $CsvPath
    foreach ($r in $rows) {
        $tId = $r.TenantId.Trim()
        $cDb = $r.CompanyDb.Trim()
        $server = if ($r.HanaServer) { $r.HanaServer.Trim() } else { "sapdb" }
        $port = if ($r.HanaPort) { $r.HanaPort.Trim() } else { "30015" }
        $slUrl = if ($r.ServiceLayerUrl) { $r.ServiceLayerUrl.Trim() } else { "https://sapb1sl:50000/b1s/v1/" }
        if (-not $slUrl.EndsWith("/b1s/v1/")) { $slUrl = $slUrl.TrimEnd('/') + "/b1s/v1/" }
        $docType = if ($r.DocTypeCode) { $r.DocTypeCode.Trim().ToUpper() } else { "AP" }
        $arSync = if ($r.ArSyncEnabled) { $r.ArSyncEnabled.Trim().ToLower() } else { "false" }
        $timeout = if ($r.TimeoutMinutes) { $r.TimeoutMinutes.Trim() } else { "4" }

        $hanaConn = "Driver={HDBODBC32};UID=SYSTEM;PWD=CHANGE_ME;SERVERNODE=$server`:$port;CS={$cDb}"

        $xml = "    <tenant id=`"$tId`" companyDb=`"$cDb`" enabled=`"false`"" +
               " hanaConnection=`"$hanaConn`"" +
               " serviceLayerUrl=`"$slUrl`" sapUser=`"manager`" sapPassword=`"CHANGE_ME`"" +
               " docTypeCode=`"$docType`" arSyncEnabled=`"$arSync`" timeoutMinutes=`"$timeout`" />"

        $sb.AppendLine($xml) | Out-Null
    }
} else {
    Write-Host "No CSV supplied or file not found. Generating sample 15-tenant template snippet..." -ForegroundColor Cyan
    for ($i = 1; $i -le 15; $i++) {
        $tId = "TENANT$("{0:D2}" -f $i)"
        $cDb = "COMPANY_DB_$("{0:D2}" -f $i)"
        $hanaConn = "Driver={HDBODBC32};UID=SYSTEM;PWD=CHANGE_ME;SERVERNODE=sapdb:30015;CS={$cDb}"

        $xml = "    <tenant id=`"$tId`" companyDb=`"$cDb`" enabled=`"false`"" +
               " hanaConnection=`"$hanaConn`"" +
               " serviceLayerUrl=`"https://sapb1sl:50000/b1s/v1/`" sapUser=`"manager`" sapPassword=`"CHANGE_ME`"" +
               " docTypeCode=`"AP`" arSyncEnabled=`"false`" timeoutMinutes=`"4`" />"

        $sb.AppendLine($xml) | Out-Null
    }
}

$output = $sb.ToString()
if (-not [string]::IsNullOrWhiteSpace($OutFile)) {
    Set-Content -Path $OutFile -Value $output -Force
    Write-Host "Generated tenant XML written to: $OutFile" -ForegroundColor Green
} else {
    Write-Host $output
}
