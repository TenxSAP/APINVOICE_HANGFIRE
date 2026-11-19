using System;
using System.Collections.Generic;

namespace HangfireTemplate.Models
{
    public class CurrencyConversionData
    {
        public double OriginalDocTotal { get; set; }
        public double OriginalVatSum { get; set; }
        public double OriginalTaxableAmount { get; set; }
        public double ConvertedDocTotal { get; set; }
        public double ConvertedVatSum { get; set; }
        public double ConvertedTaxableAmount { get; set; }
        public string DocumentCurrency { get; set; }
        public string SystemCurrency { get; set; }
        public double ExchangeRate { get; set; }
        public List<LineItemData> LineItems { get; set; } = new List<LineItemData>();
    }

    public class LineItemData
    {
        public int LineNum { get; set; }
        public string ItemCode { get; set; }
        public string Description { get; set; }
        public double Quantity { get; set; }
        public double UnitPrice { get; set; }
        public double LineTotal { get; set; }
        public double VatAmount { get; set; }
        public double VatPercent { get; set; }
        public string TaxCategory { get; set; }
        public string UnitCode { get; set; }
        public double DiscountPercent { get; set; }
        public string CommodityCode { get; set; }
        public string HSCode { get; set; }
        public double ConvertedLineTotal { get; set; }
        public double ConvertedVatAmount { get; set; }
        public double ConvertedUnitPrice { get; set; }
    }

    public class LineTaxData
    {
        public int LineNum { get; set; }
        public string VatCategoryCode { get; set; }
        public double VatPercent { get; set; }
        public double TaxableAmount { get; set; }
        public double TaxAmount { get; set; }
    }

    public class TaxCalculationData
    {
        public string VatCategoryCode { get; set; }
        public double VatPercent { get; set; }
        public string VatScheme { get; set; }
        public double TaxableAmount { get; set; }
        public double TaxAmount { get; set; }
        public double TaxInclusiveAmount { get; set; }
        public double TaxExclusiveAmount { get; set; }
        public string TaxCurrencyCode { get; set; }
        public bool IsConverted { get; set; }
        public List<LineTaxData> LineTaxData { get; set; } = new List<LineTaxData>();
        public List<TaxSubtotalAccumulator> Subtotals { get; set; } = new List<TaxSubtotalAccumulator>();
    }

    public class TaxSubtotalAccumulator
    {
        public string VatCategoryCode { get; set; }
        public double VatPercent { get; set; }
        public double DocumentTaxableAmount { get; set; } = 0.0;
        public double DocumentTaxAmount { get; set; } = 0.0;
    }

    public class InvoiceData
    {
        public int DocEntry { get; set; }
        public string DocumentCurrency { get; set; }
        public string SystemCurrency { get; set; }
        public double ExchangeRate { get; set; }
        public double VatPercent { get; set; }
        public double VatSum { get; set; }
        public double DocTotal { get; set; }
        public bool IsSelfBilled { get; set; }
        public bool IsZeroRated { get; set; }
        public string InvoiceTypeCode { get; set; }
        public string CustomizationID { get; set; }
        public string ProfileID { get; set; }
        public double LineExtensionTotal { get; set; }
        public double AllowanceTotal { get; set; }
        public double ChargeTotal { get; set; }
        public double PrepaidAmount { get; set; }
        public double PayableAmount { get; set; }
        public double PayableRounding { get; set; }
        public string BuyerReference { get; set; }
        public string PaymentTermsNote { get; set; }
        public string PayableAmountAEDText { get; set; }
        public string InvoicePeriodStart { get; set; }
        public string InvoicePeriodEnd { get; set; }
        public string SupplierEndpointScheme { get; set; }
        public string CustomerEndpointScheme { get; set; }

        public bool IsCrossCurrency => DocumentCurrency != SystemCurrency;
        public bool IsMultiCurrency => ExchangeRate != 1.0;
    }

    public class AttachmentData
    {
        public string DocumentID { get; set; }
        public string Description { get; set; }
        public string MimeCode { get; set; }
        public string FileName { get; set; }
        public string Base64Binary { get; set; }
    }

    public class AdditionalDocRefData
    {
        public string ID { get; set; }
        public string SchemeID { get; set; }
        public string DocumentTypeCode { get; set; }
        public string DocumentDescription { get; set; }
        public string ExternalReferenceURI { get; set; }
    }

    public class IncomingDocumentData
    {
        public string DocumentId { get; set; }
        public string UUID { get; set; }
        public string MessageId { get; set; }
        public string DocumentType { get; set; }
        public string Status { get; set; }
        public string SupplierVat { get; set; }
        public string SupplierName { get; set; }
        public string CustomerVat { get; set; }
        public string InvoiceNumber { get; set; }
        public DateTime? IssueDate { get; set; }
        public DateTime? DueDate { get; set; }
        public string Currency { get; set; }
        public double TotalTaxInclusive { get; set; }
        public double TotalTaxExclusive { get; set; }
        public double TotalTaxAmount { get; set; }
        public string RawXml { get; set; }
        public string RawJson { get; set; }
        public List<LineItemData> Lines { get; set; } = new List<LineItemData>();
    }

    public class IncomingDocumentSyncResult
    {
        public bool Success { get; set; }
        public int TotalFetched { get; set; }
        public int SuccessCount { get; set; }
        public int SkippedCount { get; set; }
        public int FailedCount { get; set; }
        public string Message { get; set; }
        public List<string> Details { get; set; } = new List<string>();
    }

    public class APInvoiceDashboardViewModel
    {
        public string APSyncLogFileContent { get; set; }
        public string APSyncLogFilePath { get; set; }

        public bool IsStopped { get; set; }
        public string ServiceStatus => IsStopped ? "STOPPED" : "RUNNING";
        public string ChangedBy { get; set; }
        public DateTime? ChangedAtUtc { get; set; }
        public bool IsLocalRequest { get; set; }
        public bool TenantLimitExceeded { get; set; }
        public int ConfiguredEnabledTenantCount { get; set; }
        public int MaxTenants { get; set; } = 20;

        public List<TenantStatusRowViewModel> Tenants { get; set; } = new List<TenantStatusRowViewModel>();
    }
}
