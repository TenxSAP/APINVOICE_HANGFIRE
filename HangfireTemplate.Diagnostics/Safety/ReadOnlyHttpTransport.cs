using System;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace HangfireTemplate.Diagnostics.Safety
{
    public static class ReadOnlyHttpTransport
    {
        public static void ValidateRequestAllowed(string method, string url)
        {
            if (string.IsNullOrWhiteSpace(method)) throw new ArgumentException("HTTP method cannot be null or empty.");
            if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException("HTTP URL cannot be null or empty.");

            string upperMethod = method.Trim().ToUpperInvariant();
            string trimmedUrl = url.Trim();

            // GET is always allowed (read-only operations)
            if (upperMethod == "GET")
            {
                return;
            }

            // POST is permitted ONLY for authentication / session endpoints
            if (upperMethod == "POST")
            {
                if (Regex.IsMatch(trimmedUrl, @"/b1s/v1/Login/?$", RegexOptions.IgnoreCase) ||
                    Regex.IsMatch(trimmedUrl, @"/b1s/v1/Logout/?$", RegexOptions.IgnoreCase) ||
                    Regex.IsMatch(trimmedUrl, @"/accesspoint/v1/token/?$", RegexOptions.IgnoreCase) ||
                    trimmedUrl.EndsWith("/token", StringComparison.OrdinalIgnoreCase) ||
                    trimmedUrl.EndsWith("/Login", StringComparison.OrdinalIgnoreCase) ||
                    trimmedUrl.EndsWith("/Logout", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            // Any other verb (PATCH, DELETE, PUT, data POST) is strictly prohibited
            throw new InvalidOperationException($"SAFETY_VIOLATION: Read-only mode refused {upperMethod} request to data endpoint: {trimmedUrl}");
        }

        public static string ExecuteSafeGet(string url, string token = null, int timeoutSeconds = 60)
        {
            ValidateRequestAllowed("GET", url);

            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "GET";
            request.Timeout = timeoutSeconds * 1000;
            request.ReadWriteTimeout = timeoutSeconds * 1000;
            if (!string.IsNullOrWhiteSpace(token))
            {
                request.Headers["Authorization"] = "Bearer " + token;
            }

            using (var response = (HttpWebResponse)request.GetResponse())
            using (var stream = response.GetResponseStream())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }
    }
}
