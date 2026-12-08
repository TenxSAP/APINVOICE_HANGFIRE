using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Xml.Linq;
using HangfireTemplate.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace HangfireTemplate.Services
{
    public class APINVOICES : IAPInvoiceService
    {
        private readonly dynamic _objMain;

        public APINVOICES()
        {
        }

        public APINVOICES(dynamic objMain)
        {
            _objMain = objMain;
        }

        /// <summary>
        /// Executes incoming AP invoice synchronization from Taxilla / Peppol network.
        /// </summary>
        [Hangfire.DisableConcurrentExecution(timeoutInSeconds: 1800)]
        public string SyncAllIncomingDocuments()
        {
            return SyncAllIncomingDocuments(System.Threading.CancellationToken.None);
        }

        [Hangfire.DisableConcurrentExecution(timeoutInSeconds: 1800)]
        public string SyncAllIncomingDocuments(System.Threading.CancellationToken cancellationToken)
        {
            string routing = GetRoutingType(null);
            if (routing == "1")
            {
                var tronManager = new TronStrideSyncManager();
                return tronManager.SyncAllIncomingDocuments(cancellationToken);
            }

            var sb = new StringBuilder();
            string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            string startDate = DateTime.Today.AddDays(-7).ToString("yyyy-MM-dd");
            string endDate = DateTime.Today.ToString("yyyy-MM-dd");
            string callId = Guid.NewGuid().ToString("N").Substring(0, 8);

            TenXLogger.Info("TaxillaSync", callId, "-", "-", "APINVOICES_ENTRY", $"APINVOICES.SyncAllIncomingDocuments entered (startDate={startDate}, endDate={endDate})");
            sb.AppendLine($"[{timestamp}] [INFO] Starting incoming AP Invoice Peppol sync cycle from Taxilla (Date Range: {startDate} to {endDate})...");

            try
            {
                var syncManager = new TaxillaSyncManager();
                string syncSummary = syncManager.SyncAllIncomingDocuments(startDate, endDate, cancellationToken);
                sb.AppendLine(syncSummary);
                TenXLogger.Info("TaxillaSync", callId, "-", "-", "APINVOICES_EXIT", $"APINVOICES.SyncAllIncomingDocuments completed: {syncSummary}");
            }
            catch (Exception ex)
            {
                TenXLogger.Error("TaxillaSync", callId, "-", "-", "APINVOICES_ERROR", "APINVOICES.SyncAllIncomingDocuments failed", ex);
                sb.AppendLine($"[{timestamp}] [ERROR] Taxilla Sync failed: {ex.Message}");
            }

            return sb.ToString().TrimEnd();
        }

        public string SyncAllIncomingDocuments(int? docEntry)
        {
            if (docEntry.HasValue && docEntry.Value > 0)
            {
                string routing = GetRoutingType(docEntry.Value);
                if (routing == "1")
                {
                    var tronManager = new TronStrideSyncManager();
                    return tronManager.SyncAllIncomingDocuments(docEntry.Value);
                }
            }
            return SyncAllIncomingDocuments();
        }

        public string SyncTronStrideAPInvoices(string startDate = null, string endDate = null)
        {
            var tronManager = new TronStrideSyncManager();
            return tronManager.SyncAPInvoices(startDate, endDate);
        }

        public string SyncTronStrideAPCreditMemos(string startDate = null, string endDate = null)
        {
            var tronManager = new TronStrideSyncManager();
            return tronManager.SyncAPCreditMemos(startDate, endDate);
        }

        public string SyncTronStrideARInvoices(string startDate = null, string endDate = null)
        {
            var tronManager = new TronStrideSyncManager();
            return tronManager.SyncARInvoices(startDate, endDate);
        }

        public string GetRoutingType(int? docEntry = null)
        {
            return TronStrideSyncManager.GetRoutingType(docEntry);
        }

        public string Post_UAE_Peppol_Invoice(int docEntry)
        {
            try
            {
                if (_objMain == null || _objMain.objCompany == null)
                {
                    return "SAP Company connection is not initialized.";
                }

                // TAXILLA CONFIGURATION
                dynamic rsConfig = _objMain.objCompany.GetBusinessObject(8); // BoRecordset = 8
                rsConfig.DoQuery("SELECT TOP 1 \"U_UTA\", \"U_CPL\",\"U_USM\",\"U_BPI\",\"U_ACMQRC\" FROM \"@TNX_INVF\" ORDER BY \"Code\"");

                string tokenUrl = rsConfig.Fields.Item("U_UTA").Value.ToString().Trim();
                string clientId = rsConfig.Fields.Item("U_USM").Value.ToString().Trim();
                string postUrl = rsConfig.Fields.Item("U_CPL").Value.ToString().Trim();
                string clientSecret = rsConfig.Fields.Item("U_BPI").Value.ToString().Trim();

                // GENERATE XML
                string xmlString = Generate_UAE_Peppol_XML_Unified(docEntry);

                if (string.IsNullOrWhiteSpace(xmlString))
                {
                    return "XML Generation Failed";
                }

                // STEP 1 : GET TOKEN
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;

                var tokenRequest = (HttpWebRequest)WebRequest.Create(tokenUrl);
                tokenRequest.Method = "POST";
                tokenRequest.ContentType = "application/x-www-form-urlencoded";

                string authString = clientId + ":" + clientSecret;
                byte[] authBytes = Encoding.UTF8.GetBytes(authString);
                string authBase64 = Convert.ToBase64String(authBytes);

                tokenRequest.Headers.Add("Authorization", "Basic " + authBase64);

                string postData = "grant_type=client_credentials" +
                                  "&client_id=" + Uri.EscapeDataString(clientId) +
                                  "&client_secret=" + Uri.EscapeDataString(clientSecret);

                byte[] dataBytes = Encoding.UTF8.GetBytes(postData);
                tokenRequest.ContentLength = dataBytes.Length;

                using (Stream requestStream = tokenRequest.GetRequestStream())
                {
                    requestStream.Write(dataBytes, 0, dataBytes.Length);
                }

                string tokenResult = "";
                using (var tokenResponse = (HttpWebResponse)tokenRequest.GetResponse())
                using (var reader = new StreamReader(tokenResponse.GetResponseStream()))
                {
                    tokenResult = reader.ReadToEnd();
                }

                JObject tokenJson = JObject.Parse(tokenResult);
                string accessToken = tokenJson["access_token"]?.ToString();

                if (string.IsNullOrWhiteSpace(accessToken))
                {
                    return "TOKEN GENERATION FAILED";
                }

                // STEP 2 : POST XML
                var postRequest = (HttpWebRequest)WebRequest.Create(postUrl);
                postRequest.Method = "POST";
                postRequest.ContentType = "application/xml";
                postRequest.Accept = "application/json";
                postRequest.Headers.Add("Authorization", "Bearer " + accessToken);

                byte[] xmlBytes = Encoding.UTF8.GetBytes(xmlString);
                postRequest.ContentLength = xmlBytes.Length;

                using (Stream requestStream = postRequest.GetRequestStream())
                {
                    requestStream.Write(xmlBytes, 0, xmlBytes.Length);
                }

                string responseString = "";
                using (var postResponse = (HttpWebResponse)postRequest.GetResponse())
                using (var reader = new StreamReader(postResponse.GetResponseStream()))
                {
                    responseString = reader.ReadToEnd();
                }

                // UPDATE SAP INVOICE WITH RESPONSE
                dynamic oInvoice = _objMain.objCompany.GetBusinessObject(13); // BoObjectTypes.oInvoices = 13

                if (oInvoice.GetByKey(docEntry))
                {
                    JObject responseJson = JObject.Parse(responseString);

                    oInvoice.UserFields.Fields.Item("U_RESPONSE").Value = responseJson.ToString(Formatting.Indented);
                    oInvoice.UserFields.Fields.Item("U_MSG").Value = responseJson["message"]?.ToString();

                    var responseObj = responseJson["response"];
                    if (responseObj != null)
                    {
                        oInvoice.UserFields.Fields.Item("U_STATUS1").Value = responseObj["status"]?.ToString();
                        oInvoice.UserFields.Fields.Item("U_UUID").Value = responseObj["id"]?.ToString();
                        oInvoice.UserFields.Fields.Item("U_UUID1").Value = responseObj["messageId"]?.ToString();
                    }

                    int ret = oInvoice.Update();
                    if (ret != 0)
                    {
                        int errCode = 0;
                        string errMsg = "";
                        _objMain.objCompany.GetLastError(out errCode, out errMsg);
                        ErrorLog("SAP Update Error : " + errMsg);
                    }
                }

                return responseString;
            }
            catch (WebException exWeb)
            {
                try
                {
                    if (exWeb.Response != null)
                    {
                        using (var resp = (HttpWebResponse)exWeb.Response)
                        using (var reader = new StreamReader(resp.GetResponseStream()))
                        {
                            return reader.ReadToEnd();
                        }
                    }
                    else
                    {
                        return exWeb.Message;
                    }
                }
                catch (Exception ex2)
                {
                    return ex2.Message;
                }
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        public string Generate_UAE_Peppol_XML_Unified(int docEntry)
        {
            dynamic oRs = null;
            try
            {
                if (_objMain == null || _objMain.objCompany == null)
                {
                    return string.Empty;
                }

                oRs = _objMain.objCompany.GetBusinessObject(8);
                bool isHanaDb = false;
                try
                {
                    isHanaDb = Convert.ToInt32(_objMain.objCompany.DbServerType) == 9; // dst_HANADB = 9
                }
                catch { }
                string sQuery = isHanaDb
                    ? string.Format("CALL \"TNX_PEPPOL_XML_DATA_v2\"({0})", docEntry)
                    : string.Format("EXEC [dbo].[TNX_PEPPOL_XML_DATA_v2] {0}", docEntry);
                oRs.DoQuery(sQuery);

                if (oRs.RecordCount == 0) return "";

                double vatPercent = Convert.ToDouble(oRs.Fields.Item("VatPercent").Value);
                double exchangeRate = Convert.ToDouble(oRs.Fields.Item("ExchangeRate").Value);

                var invoiceData = new InvoiceData
                {
                    DocEntry = docEntry,
                    DocumentCurrency = oRs.Fields.Item("DocumentCurrencyCode").Value.ToString(),
                    SystemCurrency = "AED",
                    ExchangeRate = exchangeRate,
                    VatPercent = vatPercent,
                    IsSelfBilled = ResolveSelfBilled(oRs, docEntry),
                    IsZeroRated = (vatPercent == 0),
                    VatSum = Convert.ToDouble(oRs.Fields.Item("TotalTax").Value),
                    DocTotal = Convert.ToDouble(oRs.Fields.Item("TaxInclusiveAmount").Value),
                    LineExtensionTotal = Convert.ToDouble(oRs.Fields.Item("LineExtensionAmount").Value),
                    AllowanceTotal = Convert.ToDouble(oRs.Fields.Item("AllowanceTotalAmount").Value),
                    ChargeTotal = Convert.ToDouble(oRs.Fields.Item("ChargeTotalAmount").Value),
                    PrepaidAmount = Convert.ToDouble(oRs.Fields.Item("PrepaidAmount").Value),
                    PayableAmount = Convert.ToDouble(oRs.Fields.Item("PayableAmount").Value),
                    PayableRounding = Convert.ToDouble(oRs.Fields.Item("PayableRoundingAmount").Value),
                    BuyerReference = oRs.Fields.Item("BuyerReference").Value.ToString(),
                    PaymentTermsNote = oRs.Fields.Item("PaymentTermsNote").Value.ToString(),
                    PayableAmountAEDText = SafeField(oRs, "PayableAmountAEDText"),
                    InvoicePeriodStart = oRs.Fields.Item("InvoicePeriodStartDate").Value.ToString(),
                    InvoicePeriodEnd = oRs.Fields.Item("InvoicePeriodEndDate").Value.ToString(),
                    SupplierEndpointScheme = SafeField(oRs, "SupplierEndpointScheme", "0235"),
                    CustomerEndpointScheme = SafeField(oRs, "CustomerEndpointScheme", "0235")
                };

                invoiceData.InvoiceTypeCode = invoiceData.IsSelfBilled ? "389" : "380";
                invoiceData.CustomizationID = invoiceData.IsSelfBilled ? "urn:peppol:pint:selfbilling-1@ae-1" : "urn:peppol:pint:billing-1@ae-1";
                invoiceData.ProfileID = invoiceData.IsSelfBilled ? "urn:peppol:bis:selfbilling" : "urn:peppol:bis:billing";

                CurrencyConversionData convertedData = ConvertToSystemCurrency(invoiceData, oRs);
                TaxCalculationData taxData = CalculateTaxes(convertedData, invoiceData);
                return BuildXmlDocument(oRs, invoiceData, convertedData, taxData);
            }
            catch (Exception ex)
            {
                ErrorLog("Generate XML Error: " + ex.Message);
                throw;
            }
            finally
            {
                if (oRs != null)
                {
                    System.Runtime.InteropServices.Marshal.ReleaseComObject(oRs);
                }
            }
        }

        private bool ResolveSelfBilled(dynamic oRs, int docEntry)
        {
            try
            {
                string raw = SafeField(oRs, "SelfBilledFlag", "");
                if (!string.IsNullOrEmpty(raw))
                {
                    return raw.Trim() == "1" || raw.Trim().Equals("Y", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
            }
            return CheckIfSelfBilled(docEntry);
        }

        private string SafeField(dynamic oRs, string fieldName, string fallback = "")
        {
            try
            {
                return oRs.Fields.Item(fieldName).Value.ToString();
            }
            catch
            {
                return fallback;
            }
        }

        private CurrencyConversionData ConvertToSystemCurrency(InvoiceData invoiceData, dynamic oRs)
        {
            var conversionData = new CurrencyConversionData
            {
                DocumentCurrency = invoiceData.DocumentCurrency,
                SystemCurrency = invoiceData.SystemCurrency,
                ExchangeRate = invoiceData.ExchangeRate,
                OriginalDocTotal = invoiceData.DocTotal,
                OriginalVatSum = invoiceData.VatSum,
                OriginalTaxableAmount = invoiceData.DocTotal - invoiceData.VatSum
            };

            if (invoiceData.IsCrossCurrency)
            {
                conversionData.ConvertedVatSum = Math.Round(conversionData.OriginalVatSum * invoiceData.ExchangeRate, 2);
                conversionData.ConvertedDocTotal = Math.Round(conversionData.OriginalDocTotal * invoiceData.ExchangeRate, 2);
                conversionData.ConvertedTaxableAmount = Math.Round(conversionData.OriginalTaxableAmount * invoiceData.ExchangeRate, 2);
            }
            else
            {
                conversionData.ConvertedVatSum = conversionData.OriginalVatSum;
                conversionData.ConvertedDocTotal = conversionData.OriginalDocTotal;
                conversionData.ConvertedTaxableAmount = conversionData.OriginalTaxableAmount;
            }

            string sLines = oRs.Fields.Item("InvoiceLinesJson").Value.ToString();
            if (!string.IsNullOrEmpty(sLines))
            {
                JArray jsonArray = JArray.Parse("[" + sLines + "]");
                foreach (JObject lineObj in jsonArray)
                {
                    var lineItem = new LineItemData
                    {
                        LineNum = Convert.ToInt32(lineObj["LineNum"]),
                        ItemCode = lineObj["ItemCode"]?.ToString(),
                        Description = lineObj["Description"]?.ToString(),
                        Quantity = Convert.ToDouble(lineObj["Quantity"]),
                        UnitPrice = Convert.ToDouble(lineObj["UnitPrice"]),
                        LineTotal = Convert.ToDouble(lineObj["LineTotal"]),
                        VatAmount = Convert.ToDouble(lineObj["VatAmount"]),
                        VatPercent = Convert.ToDouble(lineObj["VatPercent"]),
                        TaxCategory = lineObj["TaxCategory"]?.ToString(),
                        UnitCode = lineObj["UnitCode"]?.ToString(),
                        DiscountPercent = Convert.ToDouble(lineObj["DiscountPercent"]),
                        CommodityCode = JTokenOrDefault(lineObj, "CommodityCode", "G"),
                        HSCode = JTokenOrDefault(lineObj, "HSCode", "")
                    };

                    if (lineItem.UnitCode == "NMB")
                    {
                        lineItem.UnitCode = "PCE";
                    }

                    if (invoiceData.IsCrossCurrency)
                    {
                        lineItem.ConvertedLineTotal = Math.Round(lineItem.LineTotal * invoiceData.ExchangeRate, 2);
                        lineItem.ConvertedVatAmount = Math.Round(lineItem.VatAmount * invoiceData.ExchangeRate, 2);
                        lineItem.ConvertedUnitPrice = Math.Round(lineItem.UnitPrice * invoiceData.ExchangeRate, 2);
                    }
                    else
                    {
                        lineItem.ConvertedLineTotal = lineItem.LineTotal;
                        lineItem.ConvertedVatAmount = lineItem.VatAmount;
                        lineItem.ConvertedUnitPrice = lineItem.UnitPrice;
                    }
                    conversionData.LineItems.Add(lineItem);
                }
            }
            return conversionData;
        }

        private string JTokenOrDefault(JObject lineObj, string key, string fallback)
        {
            if (lineObj[key] == null) return fallback;
            string v = lineObj[key].ToString();
            return string.IsNullOrEmpty(v) ? fallback : v;
        }

        private TaxCalculationData CalculateTaxes(CurrencyConversionData convertedData, InvoiceData invoiceData)
        {
            var taxData = new TaxCalculationData
            {
                TaxCurrencyCode = "AED",
                VatScheme = "VAT",
                IsConverted = invoiceData.IsCrossCurrency
            };

            foreach (LineItemData lineItem in convertedData.LineItems)
            {
                string catCode = lineItem.VatPercent == 0 ? "Z" : lineItem.TaxCategory;
                if (string.IsNullOrEmpty(catCode)) catCode = "S";

                var subTotal = taxData.Subtotals.FirstOrDefault(s => s.VatCategoryCode == catCode && s.VatPercent == lineItem.VatPercent);
                if (subTotal == null)
                {
                    subTotal = new TaxSubtotalAccumulator
                    {
                        VatCategoryCode = catCode,
                        VatPercent = lineItem.VatPercent
                    };
                    taxData.Subtotals.Add(subTotal);
                }

                subTotal.DocumentTaxableAmount += lineItem.LineTotal;
                subTotal.DocumentTaxAmount += lineItem.VatAmount;

                taxData.LineTaxData.Add(new LineTaxData
                {
                    LineNum = lineItem.LineNum,
                    VatPercent = lineItem.VatPercent,
                    VatCategoryCode = catCode,
                    TaxableAmount = lineItem.LineTotal,
                    TaxAmount = lineItem.VatAmount
                });
            }

            taxData.VatCategoryCode = invoiceData.IsZeroRated ? "Z" : "S";
            taxData.VatPercent = invoiceData.VatPercent;
            taxData.TaxAmount = convertedData.OriginalVatSum;
            taxData.TaxableAmount = convertedData.OriginalTaxableAmount;
            taxData.TaxExclusiveAmount = convertedData.OriginalTaxableAmount;
            taxData.TaxInclusiveAmount = convertedData.OriginalDocTotal;
            return taxData;
        }

        private string BuildXmlDocument(dynamic oRs, InvoiceData invoiceData, CurrencyConversionData convertedData, TaxCalculationData taxData)
        {
            XNamespace sbd = "http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader";
            XNamespace nsInv = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
            XNamespace cac = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
            XNamespace cbc = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";
            XNamespace xsi = "http://www.w3.org/2001/XMLSchema-instance";

            var root = new XElement(sbd + "StandardBusinessDocument",
                new XAttribute("xmlns", sbd.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "xsi", xsi.NamespaceName),
                new XAttribute(xsi + "schemaLocation", "http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader https://docs.peppol.eu/poacc/billing/3.0/files/xsd/openpeppol-sbdh-1.3.xsd")
            );

            var header = new XElement(sbd + "StandardBusinessDocumentHeader",
                new XElement(sbd + "HeaderVersion", "1.0"),
                new XElement(sbd + "Sender", new XElement(sbd + "Identifier", new XAttribute("Authority", "iso6523-actorid-upis"), invoiceData.SupplierEndpointScheme + ":" + oRs.Fields.Item("SupplierVAT").Value.ToString())),
                new XElement(sbd + "Receiver", new XElement(sbd + "Identifier", new XAttribute("Authority", "iso6523-actorid-upis"), invoiceData.CustomerEndpointScheme + ":" + oRs.Fields.Item("CustomerVAT").Value.ToString())),
                new XElement(sbd + "DocumentIdentification",
                    new XElement(sbd + "Standard", "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"),
                    new XElement(sbd + "TypeVersion", "2.1"),
                    new XElement(sbd + "InstanceIdentifier", oRs.Fields.Item("InvoiceNumber").Value.ToString()),
                    new XElement(sbd + "Type", "Invoice"),
                    new XElement(sbd + "CreationDateAndTime", DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"))
                ),
                new XElement(sbd + "BusinessScope",
                    new XElement(sbd + "Scope", new XElement(sbd + "Type", "DOCUMENTID"), new XElement(sbd + "InstanceIdentifier", "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2::Invoice##" + invoiceData.CustomizationID + "::2.1"), new XElement(sbd + "Identifier", "peppol-doctype-wildcard")),
                    new XElement(sbd + "Scope", new XElement(sbd + "Type", "PROCESSID"), new XElement(sbd + "InstanceIdentifier", invoiceData.ProfileID), new XElement(sbd + "Identifier", "cenbii-procid-ubl")),
                    new XElement(sbd + "Scope", new XElement(sbd + "Type", "COUNTRY_C1"), new XElement(sbd + "InstanceIdentifier", "AE")),
                    new XElement(sbd + "Scope", new XElement(sbd + "Type", "MLS_TO"), new XElement(sbd + "InstanceIdentifier", "0242:000539-MLS"), new XElement(sbd + "Identifier", "iso6523-actorid-upis")),
                    new XElement(sbd + "Scope", new XElement(sbd + "Type", "MLS_TYPE"), new XElement(sbd + "InstanceIdentifier", "ALWAYS_SEND"))
                )
            );
            root.Add(header);

            var invoice = new XElement(nsInv + "Invoice",
                new XAttribute(XNamespace.Xmlns + "cac", cac.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "cbc", cbc.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "doc", nsInv.NamespaceName),
                new XAttribute(xsi + "schemaLocation", "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2 http://docs.oasis-open.org/ubl/os-UBL-2.1/xsd/maindoc/UBL-Invoice-2.1.xsd")
            );

            invoice.Add(new XElement(cbc + "CustomizationID", invoiceData.CustomizationID));
            invoice.Add(new XElement(cbc + "ProfileID", invoiceData.ProfileID));
            invoice.Add(new XElement(cbc + "ProfileExecutionID", "00000000"));
            invoice.Add(new XElement(cbc + "ID", oRs.Fields.Item("InvoiceNumber").Value.ToString()));
            invoice.Add(new XElement(cbc + "UUID", oRs.Fields.Item("UUID").Value.ToString()));
            invoice.Add(new XElement(cbc + "IssueDate", oRs.Fields.Item("IssueDate").Value.ToString()));
            invoice.Add(new XElement(cbc + "IssueTime", DateTime.Now.ToString("HH:mm:ss")));
            invoice.Add(new XElement(cbc + "DueDate", oRs.Fields.Item("DueDate").Value.ToString()));
            invoice.Add(new XElement(cbc + "InvoiceTypeCode", invoiceData.InvoiceTypeCode));
            invoice.Add(new XElement(cbc + "Note", invoiceData.IsSelfBilled ? "This is Self Billed Invoice" : (invoiceData.IsZeroRated ? "This is Zero Rated Invoice" : "This is Tax Invoice")));
            invoice.Add(new XElement(cbc + "DocumentCurrencyCode", convertedData.DocumentCurrency));

            if (invoiceData.IsCrossCurrency)
            {
                invoice.Add(new XElement(cbc + "TaxCurrencyCode", "AED"));
            }

            invoice.Add(new XElement(cbc + "BuyerReference", invoiceData.BuyerReference));

            invoice.Add(new XElement(cac + "InvoicePeriod",
                new XElement(cbc + "StartDate", invoiceData.InvoicePeriodStart),
                new XElement(cbc + "EndDate", invoiceData.InvoicePeriodEnd)
            ));

            invoice.Add(BuildSupplierParty(cac, cbc, oRs, invoiceData));
            invoice.Add(BuildCustomerParty(cac, cbc, oRs, invoiceData));

            root.Add(invoice);

            var doc = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), root);
            return doc.ToString();
        }

        private XElement BuildSupplierParty(XNamespace cac, XNamespace cbc, dynamic oRs, InvoiceData invoiceData)
        {
            return new XElement(cac + "AccountingSupplierParty",
                new XElement(cac + "Party",
                    new XElement(cbc + "EndpointID", new XAttribute("schemeID", invoiceData.SupplierEndpointScheme), oRs.Fields.Item("SupplierVAT").Value.ToString()),
                    new XElement(cac + "PostalAddress",
                        new XElement(cbc + "StreetName", oRs.Fields.Item("SupplierStreet").Value.ToString()),
                        new XElement(cbc + "CityName", oRs.Fields.Item("SupplierCity").Value.ToString()),
                        new XElement(cac + "Country", new XElement(cbc + "IdentificationCode", oRs.Fields.Item("SupplierCountry").Value.ToString()))
                    )
                )
            );
        }

        private XElement BuildCustomerParty(XNamespace cac, XNamespace cbc, dynamic oRs, InvoiceData invoiceData)
        {
            return new XElement(cac + "AccountingCustomerParty",
                new XElement(cac + "Party",
                    new XElement(cbc + "EndpointID", new XAttribute("schemeID", invoiceData.CustomerEndpointScheme), oRs.Fields.Item("CustomerVAT").Value.ToString()),
                    new XElement(cac + "PostalAddress",
                        new XElement(cbc + "StreetName", oRs.Fields.Item("CustomerStreet").Value.ToString()),
                        new XElement(cbc + "CityName", oRs.Fields.Item("CustomerCity").Value.ToString()),
                        new XElement(cac + "Country", new XElement(cbc + "IdentificationCode", oRs.Fields.Item("CustomerCountry").Value.ToString()))
                    )
                )
            );
        }

        private bool CheckIfSelfBilled(int docEntry)
        {
            try
            {
                if (_objMain == null || _objMain.objCompany == null) return false;
                dynamic oInvoice = _objMain.objCompany.GetBusinessObject(13);
                if (oInvoice.GetByKey(docEntry))
                {
                    var isSelfBilled = oInvoice.UserFields.Fields.Item("U_SelfBilled").Value;
                    return isSelfBilled?.ToString() == "1";
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        public virtual void ErrorLog(string message)
        {
            System.Diagnostics.Debug.WriteLine("[APINVOICE ERROR] " + message);
        }
    }
}
