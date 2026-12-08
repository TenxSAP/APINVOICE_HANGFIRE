using System;
using System.Collections.Generic;
using System.Data;
using HangfireTemplate.Config;
using HangfireTemplate.Diagnostics.Safety;
using HangfireTemplate.Services;

namespace HangfireTemplate.Diagnostics.Commands
{
    public class ArQueryResult
    {
        public string TenantId { get; set; }
        public string CompanyDb { get; set; }
        public bool OinvSuccess { get; set; }
        public string OinvMessage { get; set; }
        public bool OrinSuccess { get; set; }
        public string OrinMessage { get; set; }
        public bool OverallSuccess => OinvSuccess && OrinSuccess;
    }

    public class ArQueryCheckCommand
    {
        public const string OinvQuery = @"
            SELECT ""DocEntry"", ""DocNum"", ""DocDate"", ""ObjType"", IFNULL(""U_STATUS1"", IFNULL(""U_STATUS"", '')) AS ""STATUS1"", ""U_XML""
            FROM ""OINV""
            WHERE (""U_XML"" IS NOT NULL AND LENGTH(""U_XML"") > 0)
              AND IFNULL(""U_ARSYNC"", 'N') IN ('N', 'F')
              AND IFNULL(""CANCELED"", 'N') = 'N'
              AND (UPPER(IFNULL(""U_STATUS1"", '')) = 'SUCCESS' OR UPPER(IFNULL(""U_STATUS"", '')) = 'SUCCESS')
              AND ""DocDate"" >= ?
            ORDER BY ""DocEntry"" ASC
            LIMIT ?";

        public const string OrinQuery = @"
            SELECT ""DocEntry"", ""DocNum"", ""DocDate"", ""ObjType"", IFNULL(""U_STATUS1"", IFNULL(""U_STATUS"", '')) AS ""STATUS1"", ""U_XML""
            FROM ""ORIN""
            WHERE (""U_XML"" IS NOT NULL AND LENGTH(""U_XML"") > 0)
              AND IFNULL(""U_ARSYNC"", 'N') IN ('N', 'F')
              AND IFNULL(""CANCELED"", 'N') = 'N'
              AND (UPPER(IFNULL(""U_STATUS1"", '')) = 'SUCCESS' OR UPPER(IFNULL(""U_STATUS"", '')) = 'SUCCESS')
              AND ""DocDate"" >= ?
            ORDER BY ""DocEntry"" ASC
            LIMIT ?";

        public List<ArQueryResult> Execute(IEnumerable<TenantContext> tenants, string tenantFilter = null)
        {
            var results = new List<ArQueryResult>();
            var filtered = tenants;
            if (!string.IsNullOrWhiteSpace(tenantFilter))
            {
                var target = new List<TenantContext>();
                foreach (var t in tenants)
                {
                    if (string.Equals(t.Id, tenantFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        target.Add(t);
                    }
                }
                filtered = target;
            }

            foreach (var tenant in filtered)
            {
                var res = new ArQueryResult
                {
                    TenantId = tenant.Id,
                    CompanyDb = tenant.CompanyDb
                };

                if (string.IsNullOrWhiteSpace(tenant.HanaConnection))
                {
                    res.OinvSuccess = false;
                    res.OinvMessage = "HanaConnection string is not configured";
                    res.OrinSuccess = false;
                    res.OrinMessage = "HanaConnection string is not configured";
                    results.Add(res);
                    continue;
                }

                if (tenant.HasPlaceholderCredentials)
                {
                    res.OinvSuccess = false;
                    res.OinvMessage = "Tenant has placeholder credentials ('CHANGE_ME')";
                    res.OrinSuccess = false;
                    res.OrinMessage = "Tenant has placeholder credentials ('CHANGE_ME')";
                    results.Add(res);
                    continue;
                }

                // Check using ReadOnlyHanaConnection
                try
                {
                    using (var roConn = new ReadOnlyHanaConnection(tenant.HanaConnection))
                    {
                        roConn.Open();

                        // 1. Check OINV
                        try
                        {
                            using (var cmd = roConn.CreateCommand())
                            {
                                cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, OinvQuery);
                                HanaConnectionFactory.AddParameter(cmd, "p1", DateTime.Today.AddDays(-30));
                                HanaConnectionFactory.AddParameter(cmd, "p2", 1);
                                using (var reader = cmd.ExecuteReader())
                                {
                                    int count = 0;
                                    while (reader.Read()) count++;
                                    res.OinvSuccess = true;
                                    res.OinvMessage = $"OK (rows read: {count})";
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            res.OinvSuccess = false;
                            string masked = HanaConnectionFactory.Mask(ex.Message);
                            res.OinvMessage = masked.Length > 200 ? masked.Substring(0, 200) : masked;
                        }

                        // 2. Check ORIN
                        try
                        {
                            using (var cmd = roConn.CreateCommand())
                            {
                                cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, OrinQuery);
                                HanaConnectionFactory.AddParameter(cmd, "p1", DateTime.Today.AddDays(-30));
                                HanaConnectionFactory.AddParameter(cmd, "p2", 1);
                                using (var reader = cmd.ExecuteReader())
                                {
                                    int count = 0;
                                    while (reader.Read()) count++;
                                    res.OrinSuccess = true;
                                    res.OrinMessage = $"OK (rows read: {count})";
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            res.OrinSuccess = false;
                            string masked = HanaConnectionFactory.Mask(ex.Message);
                            res.OrinMessage = masked.Length > 200 ? masked.Substring(0, 200) : masked;
                        }
                    }
                }
                catch (Exception ex)
                {
                    string maskedConnErr = HanaConnectionFactory.Mask(ex.Message);
                    if (maskedConnErr.Length > 200) maskedConnErr = maskedConnErr.Substring(0, 200);
                    res.OinvSuccess = false;
                    res.OinvMessage = $"Connection failed: {maskedConnErr}";
                    res.OrinSuccess = false;
                    res.OrinMessage = $"Connection failed: {maskedConnErr}";
                }

                results.Add(res);
            }

            return results;
        }
    }
}
