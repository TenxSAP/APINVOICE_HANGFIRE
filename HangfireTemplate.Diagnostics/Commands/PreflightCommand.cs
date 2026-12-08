using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using Sap.Data.Hana;
using HangfireTemplate.Config;
using HangfireTemplate.Diagnostics.Reporting;
using HangfireTemplate.Diagnostics.Safety;
using HangfireTemplate.Services;
using HanaConnectionFactory = HangfireTemplate.Services.HanaConnectionFactory;

namespace HangfireTemplate.Diagnostics.Commands
{
    public class PreflightCommand
    {
        public class CufdFieldMetadata
        {
            public string TableId { get; set; }
            public string AliasId { get; set; }
            public string TypeId { get; set; }
            public int EditSize { get; set; }
        }

        public class PreflightResult
        {
            public string TenantId { get; set; }
            public string CompanyDb { get; set; }
            public bool HanaConnected { get; set; }
            public string HanaError { get; set; }

            // CUFD Schema dictionary
            public Dictionary<string, CufdFieldMetadata> HeaderCufd { get; set; } = new Dictionary<string, CufdFieldMetadata>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, CufdFieldMetadata> DetailCufd { get; set; } = new Dictionary<string, CufdFieldMetadata>(StringComparer.OrdinalIgnoreCase);

            // UDO & Header checks
            public bool OudoFound { get; set; } = true;
            public string OudoError { get; set; }
            public long UntypedHeaderCount { get; set; }

            // AP Preflight
            public int ApEvaluatedCount { get; set; }
            public int ApWouldPost { get; set; }
            public int ApWouldSkipDuplicate { get; set; }
            public int ApWouldFail { get; set; }
            public List<DocPreflightEvaluation> ApEvaluations { get; set; } = new List<DocPreflightEvaluation>();

            // AR Preflight
            public int ArEvaluatedCount { get; set; }
            public int ArWouldPost { get; set; }
            public int ArWouldSkipDuplicate { get; set; }
            public int ArWouldFail { get; set; }
            public List<DocPreflightEvaluation> ArEvaluations { get; set; } = new List<DocPreflightEvaluation>();
        }

        public class DocPreflightEvaluation
        {
            public string DocId { get; set; }
            public string DocType { get; set; } // AP or AR
            public string Outcome { get; set; } // WOULD_POST, WOULD_SKIP_DUPLICATE, WOULD_FAIL
            public string DuplicateMatchedKey { get; set; }
            public List<string> ValidationErrors { get; set; } = new List<string>();
            public List<string> LengthWarnings { get; set; } = new List<string>();
            public string Details { get; set; }
        }

        public PreflightResult Execute(
            TenantContext tenant,
            bool runAp,
            bool runAr,
            int maxDocs,
            DiagnosticsReportWriter writer,
            Dictionary<string, CufdFieldMetadata> mockHeaderCufd = null,
            Dictionary<string, CufdFieldMetadata> mockDetailCufd = null)
        {
            var result = new PreflightResult
            {
                TenantId = tenant.Id,
                CompanyDb = tenant.CompanyDb
            };

            var sb = new StringBuilder();
            sb.AppendLine($"# Preflight Dry-Run Diagnostic Report: `{tenant.Id}`");
            sb.AppendLine($"Company DB: `{tenant.CompanyDb}` | Mode: Read-Only Simulation | Max Docs: {maxDocs}");
            sb.AppendLine($"Executed: {DateTime.Now:yyyy-MM-dd HH:mm:ss} (Local)");
            sb.AppendLine();

            // 1. Fetch CUFD metadata from tenant DB or mocks
            if (mockHeaderCufd != null && mockDetailCufd != null)
            {
                result.HeaderCufd = mockHeaderCufd;
                result.DetailCufd = mockDetailCufd;
                result.HanaConnected = true;
            }
            else
            {
                LoadCufdFromHana(tenant, result);
                CheckOudoAndUntypedHeaders(tenant, result, sb);
            }

            sb.AppendLine("## 1. CUFD Table Schema Check");
            sb.AppendLine($"- @TNX_INV_HDR defined UDF count: {result.HeaderCufd.Count}");
            sb.AppendLine($"- @TNX_INV_DTL defined UDF count: {result.DetailCufd.Count}");
            sb.AppendLine();

            // Create no-write decorator to guarantee zero writes
            var noWriteDecorator = new NoWriteTransportDecorator(null, throwOnWrite: true);

            // 2. Run AP Preflight if requested
            if (runAp)
            {
                sb.AppendLine("## 2. AP Inbound Preflight Evaluation");
                ExecuteApPreflight(tenant, maxDocs, result, noWriteDecorator);

                sb.AppendLine($"- Total AP documents evaluated: {result.ApEvaluatedCount}");
                sb.AppendLine($"- Would Post: **{result.ApWouldPost}**");
                sb.AppendLine($"- Would Skip (Duplicate): **{result.ApWouldSkipDuplicate}**");
                sb.AppendLine($"- Would Fail: **{result.ApWouldFail}**");
                sb.AppendLine();

                if (result.ApEvaluations.Count > 0)
                {
                    sb.AppendLine("| Document Identifier | Outcome | Matched Key | Validation Issues | Details |");
                    sb.AppendLine("|---|---|---|---|---|");
                    foreach (var eval in result.ApEvaluations)
                    {
                        string issues = eval.ValidationErrors.Count > 0 ? string.Join("; ", eval.ValidationErrors) : (eval.LengthWarnings.Count > 0 ? string.Join("; ", eval.LengthWarnings) : "None");
                        sb.AppendLine($"| `{eval.DocId}` | **{eval.Outcome}** | `{eval.DuplicateMatchedKey ?? "-"}` | {issues} | {eval.Details ?? "-"} |");
                    }
                    sb.AppendLine();
                }
            }

            // 3. Run AR Preflight if requested
            if (runAr)
            {
                sb.AppendLine("## 3. AR Outbound Preflight Evaluation");
                ExecuteArPreflight(tenant, maxDocs, result);

                sb.AppendLine($"- Total AR documents evaluated: {result.ArEvaluatedCount}");
                sb.AppendLine($"- Would Post: **{result.ArWouldPost}**");
                sb.AppendLine($"- Would Skip (Duplicate): **{result.ArWouldSkipDuplicate}**");
                sb.AppendLine($"- Would Fail: **{result.ArWouldFail}**");
                sb.AppendLine();

                if (result.ArEvaluations.Count > 0)
                {
                    sb.AppendLine("| Document Key | Outcome | Matched Key | Validation Issues | Details |");
                    sb.AppendLine("|---|---|---|---|---|");
                    foreach (var eval in result.ArEvaluations)
                    {
                        string issues = eval.ValidationErrors.Count > 0 ? string.Join("; ", eval.ValidationErrors) : (eval.LengthWarnings.Count > 0 ? string.Join("; ", eval.LengthWarnings) : "None");
                        sb.AppendLine($"| `{eval.DocId}` | **{eval.Outcome}** | `{eval.DuplicateMatchedKey ?? "-"}` | {issues} | {eval.Details ?? "-"} |");
                    }
                    sb.AppendLine();
                }
            }

            writer.SaveReport($"preflight_{tenant.Id}", result, sb.ToString());
            return result;
        }

        private void LoadCufdFromHana(TenantContext tenant, PreflightResult result)
        {
            string connStr = tenant.HanaConnection;
            if (string.IsNullOrWhiteSpace(connStr))
            {
                result.HanaError = "HANA connection string is empty.";
                return;
            }

            try
            {
                using (var rawConn = HanaConnectionFactory.CreateConnection(connStr))
                using (var roConn = new ReadOnlyHanaConnection(rawConn))
                {
                    roConn.Open();
                    result.HanaConnected = true;

                    using (var cmd = roConn.CreateCommand())
                    {
                        cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, @"SELECT ""TableID"", ""AliasID"", ""TypeID"", ""EditSize"" FROM CUFD WHERE ""TableID"" IN ('@TNX_INV_HDR', '@TNX_INV_DTL')");
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                string table = reader.GetString(0)?.Trim();
                                string alias = reader.GetString(1)?.Trim();
                                string typeId = reader.IsDBNull(2) ? "" : reader.GetString(2)?.Trim();
                                int editSize = reader.IsDBNull(3) ? 0 : Convert.ToInt32(reader.GetValue(3));

                                var meta = new CufdFieldMetadata
                                {
                                    TableId = table,
                                    AliasId = alias,
                                    TypeId = typeId,
                                    EditSize = editSize
                                };

                                if (string.Equals(table, "@TNX_INV_HDR", StringComparison.OrdinalIgnoreCase))
                                {
                                    result.HeaderCufd[alias] = meta;
                                }
                                else if (string.Equals(table, "@TNX_INV_DTL", StringComparison.OrdinalIgnoreCase))
                                {
                                    result.DetailCufd[alias] = meta;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                result.HanaConnected = false;
                result.HanaError = $"CUFD query failed: {ex.Message}";
            }
        }

        private void CheckOudoAndUntypedHeaders(TenantContext tenant, PreflightResult result, StringBuilder sb)
        {
            string connStr = tenant.HanaConnection;
            if (string.IsNullOrWhiteSpace(connStr) || !result.HanaConnected)
            {
                return;
            }

            try
            {
                using (var rawConn = HanaConnectionFactory.CreateConnection(connStr))
                using (var roConn = new ReadOnlyHanaConnection(rawConn))
                {
                    roConn.Open();

                    // Check OUDO
                    string udoCode = (!string.IsNullOrWhiteSpace(tenant.UdoEndpoint) ? tenant.UdoEndpoint : TaxillaSyncManager.DefaultUdoEndpoint).Trim().TrimStart('/');
                    using (var cmd = roConn.CreateCommand())
                    {
                        cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, "SELECT COUNT(*) FROM \"OUDO\" WHERE \"Code\" = ?");
                        HanaConnectionFactory.AddParameter(cmd, "pCode", udoCode);
                        int count = Convert.ToInt32(cmd.ExecuteScalar());
                        result.OudoFound = count > 0;
                        if (!result.OudoFound)
                        {
                            result.OudoError = $"UDO registration '{udoCode}' not found in OUDO table.";
                            sb.AppendLine($"> [!WARNING] UDO '{udoCode}' was NOT found in OUDO table!");
                        }
                        else
                        {
                            sb.AppendLine($"- OUDO UDO '{udoCode}' verified in DB.");
                        }
                    }

                    // Check Untyped Headers in @TNX_INV_HDR
                    using (var cmd = roConn.CreateCommand())
                    {
                        cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, "SELECT COUNT(*) FROM \"@TNX_INV_HDR\" WHERE \"U_TYPE\" IS NULL OR TRIM(\"U_TYPE\") = ''");
                        object untypedObj = cmd.ExecuteScalar();
                        long untypedCount = untypedObj != null && long.TryParse(untypedObj.ToString(), out long cnt) ? cnt : 0;
                        result.UntypedHeaderCount = untypedCount;
                        if (untypedCount > 0)
                        {
                            sb.AppendLine($"> [!WARNING] Found {untypedCount} rows in @TNX_INV_HDR with null or empty U_TYPE. These will not match AP duplicate checks!");
                        }
                        else
                        {
                            sb.AppendLine("- All @TNX_INV_HDR rows have non-empty U_TYPE.");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                result.OudoError = $"OUDO/Header check failed: {ex.Message}";
                sb.AppendLine($"> [!WARNING] OUDO/Header check failed: {ex.Message}");
            }
        }

        private void ExecuteApPreflight(TenantContext tenant, int maxDocs, PreflightResult result, NoWriteTransportDecorator transport)
        {
            var configProvider = new TenantTaxillaConfigProvider(tenant);
            TaxillaConfig config;
            try
            {
                config = configProvider.LoadConfig();
            }
            catch (Exception ex)
            {
                result.ApEvaluations.Add(new DocPreflightEvaluation
                {
                    DocId = "CONFIG_ERROR",
                    DocType = "AP",
                    Outcome = "WOULD_FAIL",
                    Details = $"Configuration failed to load: {ex.Message}"
                });
                result.ApWouldFail++;
                result.ApEvaluatedCount++;
                return;
            }

            var mgr = new TaxillaSyncManager(configProvider, transport, tenant);
            string token = mgr.GetTaxillaAuthToken(config, "PREFLIGHT");

            if (string.IsNullOrWhiteSpace(token))
            {
                result.ApEvaluations.Add(new DocPreflightEvaluation
                {
                    DocId = "TAXILLA_AUTH",
                    DocType = "AP",
                    Outcome = "WOULD_FAIL",
                    Details = "Could not obtain Taxilla bearer token."
                });
                result.ApWouldFail++;
                result.ApEvaluatedCount++;
                return;
            }

            string startDate = DateTime.Today.AddDays(-tenant.LookbackDays).ToString("yyyy-MM-dd");
            string endDate = DateTime.Today.ToString("yyyy-MM-dd");
            string listUrl = $"{config.BaseUrl}/accesspoint/v1/instance-identifiers?startDate={startDate}&endDate={endDate}&fetchSize={Math.Min(maxDocs, 100)}&pagingState=1&status=SUCCESS";

            string listJson;
            try
            {
                listJson = transport.CallGetApi(listUrl, token, "PREFLIGHT", "-", "LIST");
            }
            catch (Exception ex)
            {
                result.ApEvaluations.Add(new DocPreflightEvaluation
                {
                    DocId = "TAXILLA_LIST_FETCH",
                    DocType = "AP",
                    Outcome = "WOULD_FAIL",
                    Details = $"List endpoint call failed: {ex.Message}"
                });
                result.ApWouldFail++;
                result.ApEvaluatedCount++;
                return;
            }

            if (string.IsNullOrWhiteSpace(listJson)) return;

            JObject parsed = JObject.Parse(listJson);
            JArray items = (JArray)parsed["response"];
            if (items == null) return;

            int evaluated = 0;
            foreach (JObject item in items)
            {
                if (evaluated >= maxDocs) break;
                evaluated++;
                result.ApEvaluatedCount++;

                string instanceId = item["instanceIdentifier"]?.ToString();
                var eval = new DocPreflightEvaluation
                {
                    DocId = instanceId,
                    DocType = "AP"
                };

                // Duplicate check
                bool isDup = false;
                string matchedKey = "none";
                try
                {
                    isDup = mgr.IsDocumentDuplicateInternal(instanceId, "PREFLIGHT", out matchedKey);
                }
                catch (Exception dupEx)
                {
                    eval.ValidationErrors.Add($"Duplicate check failed: {dupEx.Message}");
                }

                if (isDup && matchedKey != "error-failsafe")
                {
                    eval.Outcome = "WOULD_SKIP_DUPLICATE";
                    eval.DuplicateMatchedKey = matchedKey;
                    result.ApWouldSkipDuplicate++;
                    result.ApEvaluations.Add(eval);
                    continue;
                }

                // Retrieve XML and evaluate payload
                try
                {
                    string streamUrl = $"{config.BaseUrl}/accesspoint/v1/transactions/INBOUND/{instanceId}/stream";
                    string xml = transport.CallGetApi(streamUrl, token, "PREFLIGHT", instanceId, instanceId);

                    if (string.IsNullOrWhiteSpace(xml))
                    {
                        eval.Outcome = "WOULD_FAIL";
                        eval.ValidationErrors.Add("Taxilla stream returned empty XML.");
                        result.ApWouldFail++;
                        result.ApEvaluations.Add(eval);
                        continue;
                    }

                    var payload = TaxillaSyncManager.BuildUdoPayloadFromXml(
                        xml,
                        instanceId,
                        "SUCCESS",
                        tenant.DocTypeCode ?? "AP",
                        tenant.ChildCollection ?? "TNX_INV_DTLCollection",
                        0,
                        tenant.SetProcStatus);

                    ValidatePayloadAgainstCufd(payload.Payload, tenant.ChildCollection ?? "TNX_INV_DTLCollection", result.HeaderCufd, result.DetailCufd, eval);

                    if (eval.ValidationErrors.Count > 0)
                    {
                        eval.Outcome = "WOULD_FAIL";
                        result.ApWouldFail++;
                    }
                    else
                    {
                        eval.Outcome = "WOULD_POST";
                        result.ApWouldPost++;
                    }
                }
                catch (Exception ex)
                {
                    eval.Outcome = "WOULD_FAIL";
                    eval.ValidationErrors.Add($"XML parsing/mapping error: {ex.Message}");
                    result.ApWouldFail++;
                }

                result.ApEvaluations.Add(eval);
            }
        }

        private void ExecuteArPreflight(TenantContext tenant, int maxDocs, PreflightResult result)
        {
            if (!result.HanaConnected)
            {
                result.ArEvaluations.Add(new DocPreflightEvaluation
                {
                    DocId = "HANA_DISCONNECTED",
                    DocType = "AR",
                    Outcome = "WOULD_FAIL",
                    Details = "Cannot run AR preflight without active HANA connection."
                });
                result.ArWouldFail++;
                result.ArEvaluatedCount++;
                return;
            }

            var arMgr = new ARInvoiceSyncManager(tenant);
            DateTime fromDate = DateTime.Today.AddDays(-tenant.LookbackDays);

            List<ARInvoiceSyncManager.ArPendingDoc> pending;
            try
            {
                pending = arMgr.ReadPendingArDocuments(fromDate, maxDocs, "PREFLIGHT");
            }
            catch (Exception ex)
            {
                result.ArEvaluations.Add(new DocPreflightEvaluation
                {
                    DocId = "HANA_QUERY_FAIL",
                    DocType = "AR",
                    Outcome = "WOULD_FAIL",
                    Details = $"Failed querying pending AR documents: {ex.Message}"
                });
                result.ArWouldFail++;
                result.ArEvaluatedCount++;
                return;
            }

            var taxillaMgr = new TaxillaSyncManager(tenant);

            foreach (var doc in pending)
            {
                result.ArEvaluatedCount++;
                string sapKey = $"{doc.ObjType}:{doc.DocEntry}";
                var eval = new DocPreflightEvaluation
                {
                    DocId = $"{doc.TableName}#{doc.DocNum} ({sapKey})",
                    DocType = "AR"
                };

                // Parse XML and build payload
                try
                {
                    if (string.IsNullOrWhiteSpace(doc.XmlContent))
                    {
                        eval.Outcome = "WOULD_FAIL";
                        eval.ValidationErrors.Add("U_XML is empty or null");
                        result.ArWouldFail++;
                        result.ArEvaluations.Add(eval);
                        continue;
                    }

                    var mapped = TaxillaSyncManager.BuildArUdoPayloadFromXml(
                        doc.XmlContent,
                        sapKey,
                        "SUCCESS",
                        "AR",
                        tenant.ChildCollection ?? "TNX_INV_DTLCollection",
                        0,
                        tenant.SetProcStatus,
                        sapKey);

                    string finalInstId = !string.IsNullOrWhiteSpace(mapped.InstanceId) ? mapped.InstanceId : sapKey;
                    string finalTransId = !string.IsNullOrWhiteSpace(mapped.Payload?["U_TransID"]?.ToString()) ? mapped.Payload["U_TransID"].ToString() : sapKey;

                    // Duplicate check
                    string matchedKey;
                    bool isDup = taxillaMgr.IsArDocumentDuplicateInternal(sapKey, finalInstId, finalTransId, "PREFLIGHT", out matchedKey);

                    if (isDup && matchedKey != "error-failsafe")
                    {
                        eval.Outcome = "WOULD_SKIP_DUPLICATE";
                        eval.DuplicateMatchedKey = matchedKey;
                        result.ArWouldSkipDuplicate++;
                        result.ArEvaluations.Add(eval);
                        continue;
                    }

                    ValidatePayloadAgainstCufd(mapped.Payload, tenant.ChildCollection ?? "TNX_INV_DTLCollection", result.HeaderCufd, result.DetailCufd, eval);

                    if (eval.ValidationErrors.Count > 0)
                    {
                        eval.Outcome = "WOULD_FAIL";
                        result.ArWouldFail++;
                    }
                    else
                    {
                        eval.Outcome = "WOULD_POST";
                        result.ArWouldPost++;
                    }
                }
                catch (Exception ex)
                {
                    eval.Outcome = "WOULD_FAIL";
                    eval.ValidationErrors.Add($"AR mapping/validation failed: {ex.Message}");
                    result.ArWouldFail++;
                }

                result.ArEvaluations.Add(eval);
            }
        }

        public static void ValidatePayloadAgainstCufd(
            JObject payload,
            string childCollectionName,
            Dictionary<string, CufdFieldMetadata> headerCufd,
            Dictionary<string, CufdFieldMetadata> detailCufd,
            DocPreflightEvaluation eval)
        {
            if (payload == null)
            {
                eval.ValidationErrors.Add("Payload JObject is null");
                return;
            }

            // Check header fields
            foreach (var prop in payload.Properties())
            {
                string key = prop.Name;
                if (key.Equals(childCollectionName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!key.StartsWith("U_")) continue;

                string alias = key.Substring(2);
                if (headerCufd.Count > 0 && !headerCufd.ContainsKey(alias))
                {
                    eval.ValidationErrors.Add($"Header property '{key}' (Alias: '{alias}') does not exist in CUFD for @TNX_INV_HDR. Will trigger SAP -1000 invalid property error.");
                }
                else if (headerCufd.TryGetValue(alias, out var meta) && meta.EditSize > 0)
                {
                    string strVal = prop.Value?.ToString() ?? "";
                    if (strVal.Length > meta.EditSize)
                    {
                        eval.LengthWarnings.Add($"Header property '{key}' length ({strVal.Length}) exceeds CUFD EditSize ({meta.EditSize})");
                    }
                }
            }

            // Check detail rows
            JArray lines = payload[childCollectionName] as JArray;
            if (lines != null)
            {
                int lineIndex = 0;
                foreach (JObject line in lines)
                {
                    lineIndex++;
                    foreach (var prop in line.Properties())
                    {
                        string key = prop.Name;
                        if (!key.StartsWith("U_")) continue;
                        string alias = key.Substring(2);

                        if (detailCufd.Count > 0 && !detailCufd.ContainsKey(alias))
                        {
                            eval.ValidationErrors.Add($"Line {lineIndex} property '{key}' (Alias: '{alias}') does not exist in CUFD for @TNX_INV_DTL. Will trigger SAP -1000 invalid property error.");
                        }
                        else if (detailCufd.TryGetValue(alias, out var meta) && meta.EditSize > 0)
                        {
                            string strVal = prop.Value?.ToString() ?? "";
                            if (strVal.Length > meta.EditSize)
                            {
                                eval.LengthWarnings.Add($"Line {lineIndex} property '{key}' length ({strVal.Length}) exceeds CUFD EditSize ({meta.EditSize})");
                            }
                        }
                    }
                }
            }
        }
    }
}
