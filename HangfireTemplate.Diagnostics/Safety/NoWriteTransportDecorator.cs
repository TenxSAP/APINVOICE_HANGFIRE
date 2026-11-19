using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using HangfireTemplate.Services;

namespace HangfireTemplate.Diagnostics.Safety
{
    internal class NoWriteTransportDecorator : ITaxillaSyncTransport
    {
        private readonly ITaxillaSyncTransport _inner;
        private readonly bool _throwOnWrite;

        public List<string> AttemptedWrites { get; } = new List<string>();
        public List<string> ReadCalls { get; } = new List<string>();

        public NoWriteTransportDecorator(ITaxillaSyncTransport inner, bool throwOnWrite = true)
        {
            _inner = inner;
            _throwOnWrite = throwOnWrite;
        }

        public string GetAuthToken(TaxillaConfig config, string runId)
        {
            ReadCalls.Add($"GetAuthToken: runId={runId}");
            return _inner?.GetAuthToken(config, runId);
        }

        public string CallGetApi(string url, string token, string runId, string docRef, string txId)
        {
            ReadOnlyHttpTransport.ValidateRequestAllowed("GET", url);
            ReadCalls.Add($"CallGetApi: url={url}, docRef={docRef}, txId={txId}");
            return _inner?.CallGetApi(url, token, runId, docRef, txId);
        }

        public bool IsDocumentDuplicate(string documentId, string runId, out string matchedKey)
        {
            ReadCalls.Add($"IsDocumentDuplicate: docId={documentId}");
            if (_inner != null)
            {
                return _inner.IsDocumentDuplicate(documentId, runId, out matchedKey);
            }
            matchedKey = "none";
            return false;
        }

        public Dictionary<string, string> BatchCheckDuplicates(IEnumerable<string> documentIds, string runId)
        {
            ReadCalls.Add($"BatchCheckDuplicates: runId={runId}");
            if (_inner != null)
            {
                return _inner.BatchCheckDuplicates(documentIds, runId);
            }
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        public bool IsArDocumentDuplicate(string sapKey, string instId, string transId, string runId, out string matchedKey)
        {
            ReadCalls.Add($"IsArDocumentDuplicate: sapKey={sapKey}, instId={instId}");
            if (_inner != null)
            {
                return _inner.IsArDocumentDuplicate(sapKey, instId, transId, runId, out matchedKey);
            }
            matchedKey = "none";
            return false;
        }

        public Task<string> PostUdoAsync(
            TaxillaSyncManager.MappedUdoPayload mapped,
            string instId,
            string transactionId,
            int attemptNumber,
            TaxillaConfig config,
            string runId)
        {
            string writeDesc = $"PostUdoAsync: instId={instId}, txId={transactionId}, attempt={attemptNumber}";
            AttemptedWrites.Add(writeDesc);

            // Refuse writes in read-only / dry-run mode
            if (_throwOnWrite)
            {
                throw new InvalidOperationException($"SAFETY_VIOLATION: NoWriteTransportDecorator refused write attempt during dry run: {writeDesc}");
            }

            // In simulation mode, return mock success code without posting
            return Task.FromResult($"DRY_RUN_WOULD_POST_{instId}");
        }
    }
}
