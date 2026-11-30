using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace HangfireTemplate.Services
{
    public interface IAPInvoiceService
    {
        string SyncAllIncomingDocuments();
        string SyncAllIncomingDocuments(CancellationToken cancellationToken);
        string SyncAllIncomingDocuments(int? docEntry);
        string SyncTronStrideAPInvoices(string startDate = null, string endDate = null);
        string SyncTronStrideAPCreditMemos(string startDate = null, string endDate = null);
        string SyncTronStrideARInvoices(string startDate = null, string endDate = null);
        string GetRoutingType(int? docEntry = null);
    }

    /// <summary>
    /// Extended diagnostic interface providing structured access to the root exception
    /// and failure stage from the underlying tenant sync execution.
    /// </summary>
    public interface IDiagnosticAPInvoiceService : IAPInvoiceService
    {
        Exception LastException { get; }
        string LastFailureStage { get; }
    }
}
