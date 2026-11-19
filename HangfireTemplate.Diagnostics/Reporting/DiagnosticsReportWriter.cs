using System;
using System.IO;
using Newtonsoft.Json;

namespace HangfireTemplate.Diagnostics.Reporting
{
    public class DiagnosticsReportWriter
    {
        public string OutputDirectory { get; }

        public DiagnosticsReportWriter(string baseDir = null)
        {
            string root = baseDir ?? AppDomain.CurrentDomain.BaseDirectory;
            string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            OutputDirectory = Path.Combine(root, "DiagnosticsOutput", timestamp);
            if (!Directory.Exists(OutputDirectory))
            {
                Directory.CreateDirectory(OutputDirectory);
            }
        }

        public (string jsonPath, string mdPath) SaveReport(string commandName, object data, string markdown)
        {
            string safeName = commandName.Replace(" ", "_").ToLowerInvariant();
            string jsonPath = Path.Combine(OutputDirectory, $"{safeName}_report.json");
            string mdPath = Path.Combine(OutputDirectory, $"{safeName}_report.md");

            var settings = new JsonSerializerSettings
            {
                Formatting = Formatting.Indented,
                NullValueHandling = NullValueHandling.Include
            };

            string jsonStr = JsonConvert.SerializeObject(data, settings);
            File.WriteAllText(jsonPath, jsonStr);
            File.WriteAllText(mdPath, markdown ?? string.Empty);

            return (jsonPath, mdPath);
        }
    }
}
