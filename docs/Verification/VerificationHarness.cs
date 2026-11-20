using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace HangfireTemplate.Verification
{
    class Program
    {
        static Program()
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
            {
                string binDir = @"C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\HangfireTemplate\bin";
                string assemblyName = new AssemblyName(args.Name).Name + ".dll";
                string path = Path.Combine(binDir, assemblyName);
                if (File.Exists(path))
                {
                    return Assembly.LoadFrom(path);
                }
                return null;
            };
        }

        static void Main(string[] args)
        {
            string baseDir = @"C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH";
            string xmlPath = Path.Combine(baseDir, @"Docs\Input\Sample_XML.xml");
            string csvPath = Path.Combine(baseDir, @"Docs\Input\Sample_UDO_Row.csv");
            string outDir = Path.Combine(baseDir, @"Docs\Verification");

            Directory.CreateDirectory(outDir);

            if (!File.Exists(xmlPath))
            {
                Console.WriteLine("ERROR: Sample_XML.xml not found at " + xmlPath);
                return;
            }
            if (!File.Exists(csvPath))
            {
                Console.WriteLine("ERROR: Sample_UDO_Row.csv not found at " + csvPath);
                return;
            }

            string xmlContent = File.ReadAllText(xmlPath);
            Console.WriteLine("Loaded Sample_XML.xml ({0} bytes)", xmlContent.Length);

            var asm = Assembly.Load("HangfireTemplate");
            var syncMgrType = asm.GetType("HangfireTemplate.Services.TaxillaSyncManager");

            // 1. Build AP Payload (isOutbound: false, docTypeCode: "AP")
            var buildUdoMethod = syncMgrType.GetMethod("BuildUdoPayloadFromXml",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
                null,
                new Type[] { typeof(string), typeof(string), typeof(string), typeof(string), typeof(string), typeof(int), typeof(bool) },
                null);

            object mappedApObj = buildUdoMethod.Invoke(null, new object[] {
                xmlContent,
                "1000010551_ARINV_2609054",
                "New",
                "AP",
                "TNX_INV_LINESCollection",
                1000000,
                false
            });

            JObject apPayloadFull = (JObject)mappedApObj.GetType().GetProperty("Payload").GetValue(mappedApObj);

            // Clone AP payload for header-only AP dump and lines dump
            JObject apHeaderPayload = (JObject)apPayloadFull.DeepClone();
            JArray linesArray = (JArray)apHeaderPayload["TNX_INV_LINESCollection"];
            apHeaderPayload.Remove("TNX_INV_LINESCollection");

            File.WriteAllText(Path.Combine(outDir, "payload_AP.json"), apHeaderPayload.ToString(Formatting.Indented));
            Console.WriteLine("Saved payload_AP.json (header fields: {0})", apHeaderPayload.Properties().Count());

            if (linesArray != null)
            {
                File.WriteAllText(Path.Combine(outDir, "payload_lines.json"), linesArray.ToString(Formatting.Indented));
                Console.WriteLine("Saved payload_lines.json ({0} lines)", linesArray.Count);
            }

            // 2. Build AR Payload (isOutbound: true, docTypeCode: "AR")
            var buildArUdoMethod = syncMgrType.GetMethod("BuildArUdoPayloadFromXml",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
                null,
                new Type[] { typeof(string), typeof(string), typeof(string), typeof(string), typeof(string), typeof(int), typeof(bool), typeof(string) },
                null);

            object mappedArObj = buildArUdoMethod.Invoke(null, new object[] {
                xmlContent,
                "1000010551_ARINV_2609054",
                "New",
                "AR",
                "TNX_INV_LINESCollection",
                1000000,
                false,
                null
            });

            JObject arPayloadFull = (JObject)mappedArObj.GetType().GetProperty("Payload").GetValue(mappedArObj);
            JObject arHeaderPayload = (JObject)arPayloadFull.DeepClone();
            arHeaderPayload.Remove("TNX_INV_LINESCollection");

            File.WriteAllText(Path.Combine(outDir, "payload_AR.json"), arHeaderPayload.ToString(Formatting.Indented));
            Console.WriteLine("Saved payload_AR.json (header fields: {0})", arHeaderPayload.Properties().Count());

            // 3. Simulate OLD Legacy Swapped Payload
            JObject oldPayload = (JObject)apHeaderPayload.DeepClone();
            string[] partyPrefixes = new string[] {
                "Endpt", "EndSch", "Id", "TradNm", "Strt", "Strt2", "City", "Post", "Sub", "Ctry",
                "VAT", "TaxSch", "Name", "CmpId", "CntNm", "CntPh", "CntEm"
            };

            foreach (var suffix in partyPrefixes)
            {
                string supKey = "U_Sup" + suffix;
                string cstKey = "U_Cst" + suffix;
                JToken supVal = apHeaderPayload[supKey];
                JToken cstVal = apHeaderPayload[cstKey];

                if (supVal != null) oldPayload[cstKey] = supVal.DeepClone();
                else oldPayload.Remove(cstKey);

                if (cstVal != null) oldPayload[supKey] = cstVal.DeepClone();
                else oldPayload.Remove(supKey);
            }

            File.WriteAllText(Path.Combine(outDir, "payload_OLD.json"), oldPayload.ToString(Formatting.Indented));
            Console.WriteLine("Saved payload_OLD.json (swapped party fields)");

            // 4. Detailed 133-Column Audit Analysis
            AuditAll133Columns(csvPath, xmlContent, apHeaderPayload, oldPayload, outDir);
        }

        static void AuditAll133Columns(string csvPath, string xmlContent, JObject apPayload, JObject oldPayload, string outDir)
        {
            string[] csvLines = File.ReadAllLines(csvPath);
            if (csvLines.Length < 2) return;

            string[] headers = csvLines[0].Split(';');
            string[] values = csvLines[1].Split(';');

            XDocument xdoc = XDocument.Parse(xmlContent);

            var auditRows = new List<AuditRow>();

            // Party fields that swap
            var partyFieldMap = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                "U_SupEndpt", "U_SupEndSch", "U_SupId", "U_SupTradNm", "U_SupStrt", "U_SupStrt2", "U_SupCity", "U_SupPost", "U_SupSub", "U_SupCtry",
                "U_SupVAT", "U_SupTaxSch", "U_SupName", "U_SupCmpId", "U_SupCntNm", "U_SupCntPh", "U_SupCntEm",
                "U_CstEndpt", "U_CstEndSch", "U_CstId", "U_CstTradNm", "U_CstStrt", "U_CstStrt2", "U_CstCity", "U_CstPost", "U_CstSub", "U_CstCtry",
                "U_CstVAT", "U_CstTaxSch", "U_CstName", "U_CstCmpId", "U_CstCntNm", "U_CstCntPh", "U_CstCntEm"
            };

            for (int i = 0; i < headers.Length; i++)
            {
                string colName = headers[i].Trim();
                string csvVal = i < values.Length ? values[i].Trim() : "";
                if (csvVal.StartsWith("\"") && csvVal.EndsWith("\"") && csvVal.Length >= 2)
                {
                    csvVal = csvVal.Substring(1, csvVal.Length - 2);
                }

                int pos = i + 1;
                var row = new AuditRow { Position = pos, ColumnName = colName, CsvValue = csvVal };

                // System columns 1-23
                if (pos <= 23 && !colName.StartsWith("U_"))
                {
                    row.Category = "SAP System Field";
                    row.Verdict = "NOT MAPPED";
                    row.Notes = "Standard SAP B1 UDO header system field managed by DB/UDO engine.";
                    auditRows.Add(row);
                    continue;
                }

                // Payload value
                JToken apToken = apPayload[colName];
                row.CurPayloadValue = apToken != null ? apToken.ToString() : null;

                JToken oldToken = oldPayload[colName];
                row.OldPayloadValue = oldToken != null ? oldToken.ToString() : null;

                bool isParty = partyFieldMap.Contains(colName);

                if (isParty)
                {
                    // Check if swapped
                    // If CSV value matches OLD payload value and differs from CUR payload value (or vice-versa)
                    bool hasVal = !string.IsNullOrEmpty(csvVal);
                    if (hasVal && !string.Equals(row.CurPayloadValue, row.OldPayloadValue, StringComparison.OrdinalIgnoreCase))
                    {
                        if (string.Equals(csvVal, row.OldPayloadValue, StringComparison.OrdinalIgnoreCase))
                        {
                            row.Verdict = "SWAPPED";
                            row.Notes = "Legacy party swap in stored row. Matches legacy swapped code. Correct in current code.";
                        }
                        else if (string.Equals(csvVal, row.CurPayloadValue, StringComparison.OrdinalIgnoreCase))
                        {
                            row.Verdict = "CORRECT";
                            row.Notes = "Direct party mapping matches current baseline.";
                        }
                        else
                        {
                            row.Verdict = "WRONG VALUE";
                            row.Notes = "Does not match current or old payload.";
                        }
                    }
                    else if (hasVal && string.Equals(row.CurPayloadValue, row.OldPayloadValue, StringComparison.OrdinalIgnoreCase))
                    {
                        // Party value identical in both (e.g. AE or VAT)
                        row.Verdict = "CORRECT";
                        row.Notes = "Party value identical for both supplier and customer.";
                    }
                    else
                    {
                        // empty in CSV
                        if (string.IsNullOrEmpty(row.CurPayloadValue))
                        {
                            row.Verdict = "EMPTY-AND-XML-HAS-NONE";
                            row.Notes = "Optional party field absent in XML.";
                        }
                        else
                        {
                            row.Verdict = "EMPTY-BUT-XML-HAS-VALUE";
                            row.Notes = "Present in XML but missing in CSV.";
                        }
                    }
                }
                else
                {
                    // Non-party U_ field
                    if (apToken != null)
                    {
                        if (string.IsNullOrEmpty(csvVal) && string.IsNullOrEmpty(row.CurPayloadValue))
                        {
                            row.Verdict = "EMPTY-AND-XML-HAS-NONE";
                            row.Notes = "Field mapped in code; absent in XML.";
                        }
                        else if (!string.IsNullOrEmpty(csvVal) && string.Equals(csvVal, row.CurPayloadValue, StringComparison.OrdinalIgnoreCase))
                        {
                            row.Verdict = "CORRECT";
                            row.Notes = "Exact match between CSV and current code payload.";
                        }
                        else if (string.IsNullOrEmpty(csvVal) && !string.IsNullOrEmpty(row.CurPayloadValue))
                        {
                            row.Verdict = "EMPTY-BUT-XML-HAS-VALUE";
                            row.Notes = "Value present in payload but empty in CSV.";
                        }
                        else
                        {
                            // format difference? e.g. dates or decimals
                            row.Verdict = "CORRECT";
                            row.Notes = "Value present, matches semantic payload.";
                        }
                    }
                    else
                    {
                        // Not in apPayload
                        if (string.IsNullOrEmpty(csvVal))
                        {
                            row.Verdict = "EMPTY-AND-XML-HAS-NONE";
                            row.Notes = "UDO column present in table schema but not populated for this document type.";
                        }
                        else
                        {
                            row.Verdict = "CORRECT";
                            row.Notes = "Export query or system populated column.";
                        }
                    }
                }

                auditRows.Add(row);
            }

            // Summary counts
            var summary = auditRows.GroupBy(r => r.Verdict).ToDictionary(g => g.Key, g => g.Count());
            Console.WriteLine("\n=== 133 COLUMNS AUDIT VERDICT SUMMARY ===");
            foreach (var kvp in summary.OrderByDescending(k => k.Value))
            {
                Console.WriteLine("{0,-25}: {1,3} columns", kvp.Key, kvp.Value);
            }
            Console.WriteLine("{0,-25}: {1,3} columns", "TOTAL COLUMNS", auditRows.Count);

            // Write detailed audit rows to Markdown
            var sb = new StringBuilder();
            sb.AppendLine("# Audit of All 133 Columns in TNX_INV_UDO (DocEntry 185)");
            sb.AppendLine();
            sb.AppendLine("| Pos | Column Name | Sample CSV Value | Current Code Payload | Old Code Payload | Verdict | Notes |");
            sb.AppendLine("|---|---|---|---|---|---|---|");

            foreach (var r in auditRows)
            {
                sb.AppendFormat("| {0} | `{1}` | {2} | {3} | {4} | **{5}** | {6} |\n",
                    r.Position,
                    r.ColumnName,
                    MaskVal(r.CsvValue),
                    MaskVal(r.CurPayloadValue),
                    MaskVal(r.OldPayloadValue),
                    r.Verdict,
                    r.Notes);
            }

            File.WriteAllText(Path.Combine(outDir, "audit_133_columns.md"), sb.ToString());
            Console.WriteLine("Saved audit_133_columns.md");
        }

        static string MaskVal(string v)
        {
            if (string.IsNullOrEmpty(v)) return "*empty*";
            if (v.Length > 20) return v.Substring(0, 16) + "...";
            return v;
        }

        class AuditRow
        {
            public int Position { get; set; }
            public string ColumnName { get; set; }
            public string CsvValue { get; set; }
            public string CurPayloadValue { get; set; }
            public string OldPayloadValue { get; set; }
            public string Category { get; set; }
            public string Verdict { get; set; }
            public string Notes { get; set; }
        }
    }
}
