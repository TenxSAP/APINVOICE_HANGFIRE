using System;
using System.Data;
using System.Data.Odbc;
using System.Text.RegularExpressions;
using HangfireTemplate.Config;

namespace HangfireTemplate.Services
{
    public class TenantGuardException : Exception
    {
        public string TenantId { get; }
        public string ExpectedDb { get; }
        public string ActualDb { get; }

        public TenantGuardException(string message) : base(message) { }

        public TenantGuardException(string tenantId, string expectedDb, string actualDb, string message)
            : base(message)
        {
            TenantId = tenantId;
            ExpectedDb = expectedDb;
            ActualDb = actualDb;
        }
    }

    public static class TenantGuard
    {
        public static void ValidateHanaConnection(TenantContext tenant, IDbConnection connection)
        {
            if (tenant == null) throw new ArgumentNullException(nameof(tenant));
            if (connection == null) throw new ArgumentNullException(nameof(connection));

            if (connection.State != ConnectionState.Open)
            {
                try
                {
                    connection.Open();
                }
                catch (Exception ex)
                {
                    string diag = HanaConnectionFactory.BuildConnectionDiagnostics(
                        tenant.Id, tenant.CompanyDb, tenant.HanaConnection, ex, "hana_connection_open_failed");
                    if (HanaConnectionFactory.ShouldLogTenantNotReady(tenant.Id))
                    {
                        TenXLogger.Error("TenantGuard", tenant.Id, "-", "-", "TENANT_NOT_READY",
                            $"TENANT_NOT_READY tenant={tenant.Id} reason=hanaConnection_invalid detail={diag}");
                    }
                    throw;
                }
            }

            string currentSchema = null;
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = HanaConnectionFactory.GetCurrentSchemaQuery(connection);
                object result = cmd.ExecuteScalar();
                currentSchema = result?.ToString()?.Trim();
            }

            if (!string.Equals(currentSchema, tenant.CompanyDb, StringComparison.OrdinalIgnoreCase))
            {
                string msg = $"TENANT_GUARD_FAIL: Schema mismatch for tenant '{tenant.Id}'. Expected DB: '{tenant.CompanyDb}', Actual CURRENT_SCHEMA: '{currentSchema}'";
                string diag = HanaConnectionFactory.BuildConnectionDiagnostics(
                    tenant.Id, tenant.CompanyDb, tenant.HanaConnection, null, msg);
                if (HanaConnectionFactory.ShouldLogTenantNotReady(tenant.Id))
                {
                    TenXLogger.Error("TenantGuard", tenant.Id, "-", "-", "TENANT_NOT_READY",
                        $"TENANT_NOT_READY tenant={tenant.Id} reason=hanaConnection_invalid detail={diag}");
                }
                TenXLogger.Fatal("TenantGuard", "-", "-", "-", "TENANT_GUARD_FAIL", msg);
                throw new TenantGuardException(tenant.Id, tenant.CompanyDb, currentSchema, msg);
            }

            string loggerTenant = TenXLogger.CurrentTenantId;
            if (!string.IsNullOrEmpty(loggerTenant) && loggerTenant != "-" && !string.Equals(loggerTenant, tenant.Id, StringComparison.OrdinalIgnoreCase))
            {
                string msg = $"TENANT_GUARD_FAIL: Logging tenant scope mismatch. Expected tenant: '{tenant.Id}', Current logger tenant: '{loggerTenant}'";
                TenXLogger.Fatal("TenantGuard", "-", "-", "-", "TENANT_GUARD_FAIL", msg);
                throw new TenantGuardException(tenant.Id, tenant.CompanyDb, currentSchema, msg);
            }
        }

        public static void ValidateServiceLayerSession(TenantContext tenant, string sessionCompanyDb)
        {
            if (tenant == null) throw new ArgumentNullException(nameof(tenant));

            if (!string.Equals(sessionCompanyDb?.Trim(), tenant.CompanyDb?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                string msg = $"TENANT_GUARD_FAIL: Service Layer session DB mismatch for tenant '{tenant.Id}'. Expected DB: '{tenant.CompanyDb}', Session CompanyDB: '{sessionCompanyDb}'";
                TenXLogger.Fatal("TenantGuard", "-", "-", "-", "TENANT_GUARD_FAIL", msg);
                throw new TenantGuardException(tenant.Id, tenant.CompanyDb, sessionCompanyDb, msg);
            }
        }

        public static bool CheckTenantReadiness(TenantContext tenant, IDbConnection connection, bool checkAr, out string missingDetails)
        {
            missingDetails = null;
            if (tenant == null)
            {
                missingDetails = "TenantContext is null";
                return false;
            }
            if (connection == null)
            {
                missingDetails = "IDbConnection is null";
                return false;
            }

            try
            {
                if (connection.State != ConnectionState.Open)
                {
                    connection.Open();
                }

                // Check @TNX_INV_HDR columns TYPE and SAPID
                using (var cmd = connection.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(connection, "SELECT COUNT(*) FROM CUFD WHERE \"TableID\" = '@TNX_INV_HDR' AND \"AliasID\" IN ('TYPE', 'SAPID')");
                    int count = Convert.ToInt32(cmd.ExecuteScalar());
                    if (count < 2)
                    {
                        missingDetails = $"@TNX_INV_HDR missing required UDFs (expected 2 [TYPE, SAPID], found {count})";
                        TenXLogger.Warn("TenantGuard", "-", "-", "-", "TENANT_NOT_READY",
                            $"Tenant '{tenant.Id}' not ready: {missingDetails}. Skipping tenant.");
                        return false;
                    }
                }

                // Check OUDO table for UDO registration
                string udoCode = (!string.IsNullOrWhiteSpace(tenant.UdoEndpoint) ? tenant.UdoEndpoint : TaxillaSyncManager.DefaultUdoEndpoint).Trim().TrimStart('/');
                using (var cmd = connection.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(connection, "SELECT COUNT(*) FROM \"OUDO\" WHERE \"Code\" = ?");
                    HanaConnectionFactory.AddParameter(cmd, "pCode", udoCode);
                    int udoCount = Convert.ToInt32(cmd.ExecuteScalar());
                    if (udoCount == 0)
                    {
                        missingDetails = $"udo_not_found:{udoCode}";
                        if (HanaConnectionFactory.ShouldLogTenantNotReady(tenant.Id))
                        {
                            TenXLogger.Warn("TenantGuard", tenant.Id, "-", "-", "TENANT_NOT_READY",
                                $"Tenant '{tenant.Id}' not ready: reason=udo_not_found:{udoCode}. Skipping tenant.");
                        }
                        return false;
                    }
                }

                // Check AR fields on OINV and ORIN if AR sync is enabled
                if (checkAr)
                {
                    using (var cmd = connection.CreateCommand())
                    {
                        cmd.CommandText = HanaConnectionFactory.AdaptSql(connection, "SELECT COUNT(*) FROM CUFD WHERE \"TableID\" = 'OINV' AND \"AliasID\" IN ('ARSYNC', 'ARSYNCDT', 'ARSYNCMSG')");
                        int countOinv = Convert.ToInt32(cmd.ExecuteScalar());
                        if (countOinv < 3)
                        {
                            missingDetails = $"OINV missing required AR UDFs (expected 3 [ARSYNC, ARSYNCDT, ARSYNCMSG], found {countOinv})";
                            TenXLogger.Warn("TenantGuard", "-", "-", "-", "TENANT_NOT_READY",
                                $"Tenant '{tenant.Id}' not ready: {missingDetails}. Skipping tenant AR sync.");
                            return false;
                        }
                    }

                    using (var cmd = connection.CreateCommand())
                    {
                        cmd.CommandText = HanaConnectionFactory.AdaptSql(connection, "SELECT COUNT(*) FROM CUFD WHERE \"TableID\" = 'ORIN' AND \"AliasID\" IN ('ARSYNC', 'ARSYNCDT', 'ARSYNCMSG')");
                        int countOrin = Convert.ToInt32(cmd.ExecuteScalar());
                        if (countOrin < 3)
                        {
                            missingDetails = $"ORIN missing required AR UDFs (expected 3 [ARSYNC, ARSYNCDT, ARSYNCMSG], found {countOrin})";
                            TenXLogger.Warn("TenantGuard", "-", "-", "-", "TENANT_NOT_READY",
                                $"Tenant '{tenant.Id}' not ready: {missingDetails}. Skipping tenant AR sync.");
                            return false;
                        }
                    }

                    using (var cmd = connection.CreateCommand())
                    {
                        cmd.CommandText = HanaConnectionFactory.AdaptSql(connection, "SELECT COUNT(*) FROM CUFD WHERE \"TableID\" = 'ORPC' AND \"AliasID\" IN ('ARSYNC', 'ARSYNCDT', 'ARSYNCMSG')");
                        int countOrpc = Convert.ToInt32(cmd.ExecuteScalar());
                        if (countOrpc < 3)
                        {
                            TenXLogger.Warn("TenantGuard", "-", "-", "-", "TENANT_ORPC_UDF_MISSING",
                                $"Tenant '{tenant.Id}': ORPC missing AR UDFs (expected 3, found {countOrpc}). AP Credit Memos from ORPC will be skipped until UDFs are created.");
                        }
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                missingDetails = $"Database query failed during readiness check: {ex.Message}";
                string diag = HanaConnectionFactory.BuildConnectionDiagnostics(
                    tenant.Id, tenant.CompanyDb, tenant.HanaConnection, ex, missingDetails);
                if (HanaConnectionFactory.ShouldLogTenantNotReady(tenant.Id))
                {
                    TenXLogger.Error("TenantGuard", tenant.Id, "-", "-", "TENANT_NOT_READY",
                        $"TENANT_NOT_READY tenant={tenant.Id} reason=hanaConnection_invalid detail={diag}", ex);
                }
                return false;
            }
        }
    }
}
