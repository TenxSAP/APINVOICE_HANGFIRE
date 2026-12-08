using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;
using Sap.Data.Hana;
using HangfireTemplate.Config;
using HangfireTemplate.Diagnostics.Reporting;
using HangfireTemplate.Diagnostics.Safety;
using HangfireTemplate.Services;
using HanaConnectionFactory = HangfireTemplate.Services.HanaConnectionFactory;

namespace HangfireTemplate.Diagnostics.Commands
{
    public class ReconcileCommand
    {
        public class ReconcileResult
        {
            public string TenantId { get; set; }
            public string CompanyDb { get; set; }
            public bool HanaConnected { get; set; }
            public string HanaError { get; set; }

            // AR Reconcile
            public int ArFlaggedYMissingInUdo { get; set; }
            public int ArInUdoFlagNotY { get; set; }
            public int ArFlaggedFCount { get; set; }
            public int ArFlaggedDCount { get; set; }
            public int ArCancelledCount { get; set; }
            public int ArHasXmlNotSuccessCount { get; set; }
            public int ArStuckPendingCount { get; set; }
            public List<ReconcileSampleItem> ArFlagFSamples { get; set; } = new List<ReconcileSampleItem>();
            public List<ReconcileSampleItem> ArStuckPendingSamples { get; set; } = new List<ReconcileSampleItem>();

            // AP Reconcile
            public int ApMissingChildLinesCount { get; set; }
            public int ApMissingXmlCount { get; set; }
            public int ApDuplicateKeysCount { get; set; }
            public int ApEmptyKeyFieldsCount { get; set; }
            public List<ReconcileSampleItem> ApDiscrepancySamples { get; set; } = new List<ReconcileSampleItem>();
        }

        public class ReconcileSampleItem
        {
            public string Table { get; set; }
            public int DocEntry { get; set; }
            public int DocNum { get; set; }
            public string Status { get; set; }
            public string Message { get; set; }
            public string Date { get; set; }
        }

        public ReconcileResult Execute(TenantContext tenant, DiagnosticsReportWriter writer, int stuckDays = 7)
        {
            var result = new ReconcileResult
            {
                TenantId = tenant.Id,
                CompanyDb = tenant.CompanyDb
            };

            var sb = new StringBuilder();
            sb.AppendLine($"# Document Reconciliation Diagnostic Report: `{tenant.Id}`");
            sb.AppendLine($"Company DB: `{tenant.CompanyDb}` | Stuck Threshold: {stuckDays} days");
            sb.AppendLine($"Executed: {DateTime.Now:yyyy-MM-dd HH:mm:ss} (Local)");
            sb.AppendLine();

            string connStr = tenant.HanaConnection;
            if (string.IsNullOrWhiteSpace(connStr))
            {
                result.HanaError = "HANA connection string is empty.";
                sb.AppendLine($"> [!CAUTION] {result.HanaError}");
                writer.SaveReport($"reconcile_{tenant.Id}", result, sb.ToString());
                return result;
            }

            try
            {
                using (var rawConn = HanaConnectionFactory.CreateConnection(connStr))
                using (var roConn = new ReadOnlyHanaConnection(rawConn))
                {
                    roConn.Open();
                    result.HanaConnected = true;

                    // 1. AR Reconciliation (OINV & ORIN vs @TNX_INV_HDR)
                    ReconcileAr(roConn, result, stuckDays);

                    // 2. AP Reconciliation (@TNX_INV_HDR and @TNX_INV_DTL)
                    ReconcileAp(roConn, result);
                }
            }
            catch (Exception ex)
            {
                result.HanaConnected = false;
                result.HanaError = $"HANA connection failed: {ex.Message}";
                sb.AppendLine($"> [!CAUTION] HANA query error: {ex.Message}");
            }

            // Build Markdown
            sb.AppendLine("## 1. AR Outbound Document Reconciliation");
            sb.AppendLine($"- Flagged `Y` in OINV/ORIN but missing in `@TNX_INV_HDR`: **{result.ArFlaggedYMissingInUdo}**");
            sb.AppendLine($"- In `@TNX_INV_HDR` (U_TYPE='AR') but flag on OINV/ORIN not `Y`: **{result.ArInUdoFlagNotY}**");
            sb.AppendLine($"- Flagged `F` (Failed sync) on OINV/ORIN: **{result.ArFlaggedFCount}**");
            sb.AppendLine($"- Flagged `D` (Duplicate detected) on OINV/ORIN: **{result.ArFlaggedDCount}**");
            sb.AppendLine($"- Cancelled documents with sync flags: **{result.ArCancelledCount}**");
            sb.AppendLine($"- Has U_XML but status is not SUCCESS: **{result.ArHasXmlNotSuccessCount}**");
            sb.AppendLine($"- Stuck pending (un-synced > {stuckDays} days): **{result.ArStuckPendingCount}**");
            sb.AppendLine();

            if (result.ArFlagFSamples.Count > 0)
            {
                sb.AppendLine("### AR Failed Documents Sample (Flag 'F')");
                sb.AppendLine("| Table | DocEntry | DocNum | Message | Date |");
                sb.AppendLine("|---|---|---|---|---|");
                foreach (var s in result.ArFlagFSamples)
                {
                    sb.AppendLine($"| {s.Table} | {s.DocEntry} | {s.DocNum} | {s.Message ?? "-"} | {s.Date ?? "-"} |");
                }
                sb.AppendLine();
            }

            sb.AppendLine("## 2. AP Inbound Document Reconciliation");
            sb.AppendLine($"- @TNX_INV_HDR rows (U_TYPE='AP') with 0 child lines: **{result.ApMissingChildLinesCount}**");
            sb.AppendLine($"- @TNX_INV_HDR rows (U_TYPE='AP') with empty U_XML: **{result.ApMissingXmlCount}**");
            sb.AppendLine($"- Duplicate U_InstId or U_TransID occurrences: **{result.ApDuplicateKeysCount}**");
            sb.AppendLine($"- Headers missing required keys (InstId/InvNo/InvDate): **{result.ApEmptyKeyFieldsCount}**");
            sb.AppendLine();

            if (result.ApDiscrepancySamples.Count > 0)
            {
                sb.AppendLine("### AP Discrepancies Sample");
                sb.AppendLine("| Issue | DocEntry | Status | Details |");
                sb.AppendLine("|---|---|---|---|");
                foreach (var s in result.ApDiscrepancySamples)
                {
                    sb.AppendLine($"| {s.Table} | {s.DocEntry} | {s.Status ?? "-"} | {s.Message ?? "-"} |");
                }
                sb.AppendLine();
            }

            writer.SaveReport($"reconcile_{tenant.Id}", result, sb.ToString());
            return result;
        }

        private void ReconcileAr(IDbConnection roConn, ReconcileResult result, int stuckDays)
        {
            // Combined OINV + ORIN query vs @TNX_INV_HDR
            // Join condition: H."U_SAPID" = CAST(T0."ObjType" AS NVARCHAR) || ':' || CAST(T0."DocEntry" AS NVARCHAR) AND H."U_TYPE" = 'AR'
            try
            {
                // 1. Flagged Y but missing in UDO
                string qYMissing = @"
                    SELECT COUNT(*)
                    FROM (
                        SELECT ""ObjType"", ""DocEntry"", ""U_ARSYNC"" FROM ""OINV"" WHERE ""U_ARSYNC"" = 'Y'
                        UNION ALL
                        SELECT ""ObjType"", ""DocEntry"", ""U_ARSYNC"" FROM ""ORIN"" WHERE ""U_ARSYNC"" = 'Y'
                    ) T0
                    LEFT JOIN ""@TNX_INV_HDR"" H 
                        ON H.""U_TYPE"" = 'AR' 
                       AND H.""U_SAPID"" = CAST(T0.""ObjType"" AS NVARCHAR(50)) || ':' || CAST(T0.""DocEntry"" AS NVARCHAR(50))
                    WHERE H.""DocEntry"" IS NULL";

                using (var cmd = roConn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, qYMissing);
                    result.ArFlaggedYMissingInUdo = Convert.ToInt32(cmd.ExecuteScalar());
                }

                // 2. In UDO but flag on OINV/ORIN not Y
                string qInUdoNotY = @"
                    SELECT COUNT(*)
                    FROM ""@TNX_INV_HDR"" H
                    LEFT JOIN (
                        SELECT ""ObjType"", ""DocEntry"", ""U_ARSYNC"" FROM ""OINV""
                        UNION ALL
                        SELECT ""ObjType"", ""DocEntry"", ""U_ARSYNC"" FROM ""ORIN""
                    ) T0
                        ON H.""U_SAPID"" = CAST(T0.""ObjType"" AS NVARCHAR(50)) || ':' || CAST(T0.""DocEntry"" AS NVARCHAR(50))
                    WHERE H.""U_TYPE"" = 'AR'
                      AND (T0.""DocEntry"" IS NULL OR IFNULL(T0.""U_ARSYNC"", 'N') <> 'Y')";

                using (var cmd = roConn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, qInUdoNotY);
                    result.ArInUdoFlagNotY = Convert.ToInt32(cmd.ExecuteScalar());
                }

                // 3. Flag F count & samples
                string qFlagF = @"
                    SELECT 'OINV' AS ""Table"", ""DocEntry"", ""DocNum"", ""U_ARSYNCMSG"", CAST(""DocDate"" AS NVARCHAR(30))
                    FROM ""OINV"" WHERE ""U_ARSYNC"" = 'F'
                    UNION ALL
                    SELECT 'ORIN' AS ""Table"", ""DocEntry"", ""DocNum"", ""U_ARSYNCMSG"", CAST(""DocDate"" AS NVARCHAR(30))
                    FROM ""ORIN"" WHERE ""U_ARSYNC"" = 'F'
                    LIMIT 20";

                using (var cmd = roConn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, qFlagF);
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            result.ArFlaggedFCount++;
                            result.ArFlagFSamples.Add(new ReconcileSampleItem
                            {
                                Table = reader.GetString(0),
                                DocEntry = reader.GetInt32(1),
                                DocNum = reader.GetInt32(2),
                                Message = reader.IsDBNull(3) ? null : reader.GetString(3),
                                Date = reader.IsDBNull(4) ? null : reader.GetString(4)
                            });
                        }
                    }
                }

                // 4. Flag D count
                string qFlagD = @"
                    SELECT (SELECT COUNT(*) FROM ""OINV"" WHERE ""U_ARSYNC"" = 'D') +
                           (SELECT COUNT(*) FROM ""ORIN"" WHERE ""U_ARSYNC"" = 'D') FROM DUMMY";

                using (var cmd = roConn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, qFlagD);
                    result.ArFlaggedDCount = Convert.ToInt32(cmd.ExecuteScalar());
                }

                // 5. Cancelled docs
                string qCancelled = @"
                    SELECT (SELECT COUNT(*) FROM ""OINV"" WHERE IFNULL(""CANCELED"", 'N') = 'Y' AND ""U_ARSYNC"" = 'Y') +
                           (SELECT COUNT(*) FROM ""ORIN"" WHERE IFNULL(""CANCELED"", 'N') = 'Y' AND ""U_ARSYNC"" = 'Y') FROM DUMMY";

                using (var cmd = roConn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, qCancelled);
                    result.ArCancelledCount = Convert.ToInt32(cmd.ExecuteScalar());
                }

                // 6. Has XML but not SUCCESS
                string qXmlNotSuccess = @"
                    SELECT (SELECT COUNT(*) FROM ""OINV"" WHERE (""U_XML"" IS NOT NULL AND LENGTH(""U_XML"") > 0) AND UPPER(IFNULL(""U_STATUS1"", IFNULL(""U_STATUS"", ''))) <> 'SUCCESS') +
                           (SELECT COUNT(*) FROM ""ORIN"" WHERE (""U_XML"" IS NOT NULL AND LENGTH(""U_XML"") > 0) AND UPPER(IFNULL(""U_STATUS1"", IFNULL(""U_STATUS"", ''))) <> 'SUCCESS') FROM DUMMY";

                using (var cmd = roConn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, qXmlNotSuccess);
                    result.ArHasXmlNotSuccessCount = Convert.ToInt32(cmd.ExecuteScalar());
                }

                // 7. Stuck pending older than N days
                string qStuck = $@"
                    SELECT (SELECT COUNT(*) FROM ""OINV"" WHERE (""U_XML"" IS NOT NULL AND LENGTH(""U_XML"") > 0) AND IFNULL(""U_ARSYNC"", 'N') IN ('N', 'F') AND ""DocDate"" < ADD_DAYS(CURRENT_DATE, -{stuckDays})) +
                           (SELECT COUNT(*) FROM ""ORIN"" WHERE (""U_XML"" IS NOT NULL AND LENGTH(""U_XML"") > 0) AND IFNULL(""U_ARSYNC"", 'N') IN ('N', 'F') AND ""DocDate"" < ADD_DAYS(CURRENT_DATE, -{stuckDays})) FROM DUMMY";

                using (var cmd = roConn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, qStuck);
                    result.ArStuckPendingCount = Convert.ToInt32(cmd.ExecuteScalar());
                }
            }
            catch (Exception ex)
            {
                result.HanaError = (result.HanaError ?? "") + $" [AR Reconcile failed: {ex.Message}]";
            }
        }

        private void ReconcileAp(IDbConnection roConn, ReconcileResult result)
        {
            try
            {
                // 1. Missing child lines
                string qMissingChild = @"
                    SELECT COUNT(*)
                    FROM ""@TNX_INV_HDR"" H
                    LEFT JOIN ""@TNX_INV_DTL"" D ON D.""DocEntry"" = H.""DocEntry""
                    WHERE UPPER(IFNULL(H.""U_TYPE"", 'AP')) = 'AP'
                      AND D.""DocEntry"" IS NULL";

                using (var cmd = roConn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, qMissingChild);
                    result.ApMissingChildLinesCount = Convert.ToInt32(cmd.ExecuteScalar());
                }

                // 2. Missing XML
                string qMissingXml = @"
                    SELECT COUNT(*)
                    FROM ""@TNX_INV_HDR""
                    WHERE UPPER(IFNULL(""U_TYPE"", 'AP')) = 'AP'
                      AND (""U_XML"" IS NULL OR LENGTH(""U_XML"") = 0)";

                using (var cmd = roConn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, qMissingXml);
                    result.ApMissingXmlCount = Convert.ToInt32(cmd.ExecuteScalar());
                }

                // 3. Duplicate InstId or TransID
                string qDups = @"
                    SELECT ""U_InstId"", COUNT(*)
                    FROM ""@TNX_INV_HDR""
                    WHERE IFNULL(""U_InstId"", '') <> ''
                    GROUP BY ""U_InstId""
                    HAVING COUNT(*) > 1";

                using (var cmd = roConn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, qDups);
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            result.ApDuplicateKeysCount++;
                            result.ApDiscrepancySamples.Add(new ReconcileSampleItem
                            {
                                Table = "@TNX_INV_HDR",
                                Status = "DUPLICATE_KEY",
                                Message = $"U_InstId '{reader.GetString(0)}' occurs {reader.GetInt32(1)} times"
                            });
                        }
                    }
                }

                // 4. Empty key fields
                string qEmptyKeys = @"
                    SELECT COUNT(*)
                    FROM ""@TNX_INV_HDR""
                    WHERE IFNULL(""U_InstId"", '') = '' OR IFNULL(""U_InvNo"", '') = '' OR ""U_InvDate"" IS NULL";

                using (var cmd = roConn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, qEmptyKeys);
                    result.ApEmptyKeyFieldsCount = Convert.ToInt32(cmd.ExecuteScalar());
                }
            }
            catch (Exception ex)
            {
                result.HanaError = (result.HanaError ?? "") + $" [AP Reconcile failed: {ex.Message}]";
            }
        }
    }
}
