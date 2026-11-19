using System;
using System.IO;
using System.Web.Hosting;
using Newtonsoft.Json;

namespace HangfireTemplate.Services
{
    public class ServiceStateInfo
    {
        [JsonProperty("desiredState")]
        public string DesiredState { get; set; } = "running";

        [JsonProperty("changedBy")]
        public string ChangedBy { get; set; } = "system";

        [JsonProperty("changedAtUtc")]
        public DateTime ChangedAtUtc { get; set; } = DateTime.UtcNow;

        [JsonProperty("note", NullValueHandling = NullValueHandling.Ignore)]
        public string Note { get; set; }
    }

    public static class ServiceStateManager
    {
        private static readonly object _stateLock = new object();

        public static string ResolveStateFilePath()
        {
            string appData = HostingEnvironment.MapPath("~/App_Data")
                ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "App_Data");
            if (!Directory.Exists(appData))
            {
                try { Directory.CreateDirectory(appData); } catch { }
            }
            return Path.Combine(appData, "service_state.json");
        }

        public static ServiceStateInfo GetState(string customFilePath = null)
        {
            lock (_stateLock)
            {
                string path = customFilePath ?? ResolveStateFilePath();
                if (!File.Exists(path))
                {
                    return new ServiceStateInfo
                    {
                        DesiredState = "running",
                        ChangedBy = "system",
                        ChangedAtUtc = DateTime.UtcNow,
                        Note = "Default state (no state file present)"
                    };
                }

                try
                {
                    string json = File.ReadAllText(path);
                    var state = JsonConvert.DeserializeObject<ServiceStateInfo>(json);
                    if (state == null || string.IsNullOrWhiteSpace(state.DesiredState))
                    {
                        return new ServiceStateInfo
                        {
                            DesiredState = "running",
                            ChangedBy = "system",
                            ChangedAtUtc = DateTime.UtcNow,
                            Note = "Fallback state (corrupt or empty state file)"
                        };
                    }
                    return state;
                }
                catch (Exception ex)
                {
                    TenXLogger.Warn("Hangfire", "-", "-", "-", "SERVICE_STATE_READ_FAIL",
                        $"Failed reading service state file: {ex.Message}; defaulting to 'running'.");
                    return new ServiceStateInfo
                    {
                        DesiredState = "running",
                        ChangedBy = "system",
                        ChangedAtUtc = DateTime.UtcNow,
                        Note = "Fallback state on read error"
                    };
                }
            }
        }

        public static void SetState(string desiredState, string user, string note = null, string customFilePath = null)
        {
            lock (_stateLock)
            {
                string path = customFilePath ?? ResolveStateFilePath();
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string normalizedState = string.Equals(desiredState, "stopped", StringComparison.OrdinalIgnoreCase)
                    ? "stopped"
                    : "running";

                var state = new ServiceStateInfo
                {
                    DesiredState = normalizedState,
                    ChangedBy = string.IsNullOrWhiteSpace(user) ? "operator" : user.Trim(),
                    ChangedAtUtc = DateTime.UtcNow,
                    Note = note
                };

                string json = JsonConvert.SerializeObject(state, Formatting.Indented);
                string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tempPath, json);
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
                File.Move(tempPath, path);
            }
        }

        public static bool IsStopped(string customFilePath = null)
        {
            var s = GetState(customFilePath);
            return string.Equals(s.DesiredState, "stopped", StringComparison.OrdinalIgnoreCase);
        }
    }
}
