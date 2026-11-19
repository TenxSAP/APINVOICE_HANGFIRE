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
    }
}
