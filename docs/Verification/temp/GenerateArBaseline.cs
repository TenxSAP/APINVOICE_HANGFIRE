using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace HangfireTemplate.Verification
{
    class GenerateArBaseline
    {
        static GenerateArBaseline()
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
            {
                string binDir = @"C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\HangfireTemplate\bin";
                string assemblyName = new AssemblyName(args.Name).Name + ".dll";
                string path = Path.Combine(binDir, assemblyName);
                if (File.Exists(path))
                {
                    return Assembly.LoadFrom(path);
                }
                return null;
            };
        }

        static void Main(string[] args)
        {
            string baseDir = @"C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH";
            string xml = @"<?xml version=""1.0"" encoding=""UTF-8"" standalone=""yes""?>
<StandardBusinessDocument xmlns=""http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader"">
  <StandardBusinessDocumentHeader>
    <HeaderVersion>1.0</HeaderVersion>
    <Sender><Identifier Authority=""iso6523-actorid-upis"">0235:000000000000001</Identifier></Sender>
    <Receiver><Identifier Authority=""iso6523-actorid-upis"">0235:000000000000002</Identifier></Receiver>
    <DocumentIdentification>
      <Standard>urn:oasis:names:specification:ubl:schema:xsd:Invoice-2</Standard>
      <TypeVersion>2.1</TypeVersion>
      <InstanceIdentifier>AR_INV_BASELINE_001</InstanceIdentifier>
      <Type>Invoice</Type>
      <CreationDateAndTime>2026-11-19T10:00:00</CreationDateAndTime>
    </DocumentIdentification>
  </StandardBusinessDocumentHeader>
  <Invoice xmlns=""urn:oasis:names:specification:ubl:schema:xsd:Invoice-2""
           xmlns:cac=""urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2""
           xmlns:cbc=""urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"">
    <cbc:ID>INV-BASELINE-001</cbc:ID>
    <cbc:IssueDate>2026-11-19</cbc:IssueDate>
    <cac:AccountingSupplierParty>
      <cac:Party>
        <cbc:EndpointID schemeID=""0235"">SUP-ENDPT-AR-001</cbc:EndpointID>
        <cac:PartyIdentification><cbc:ID>SUP-ID-001</cbc:ID></cac:PartyIdentification>
        <cac:PartyName><cbc:Name>Company A Supplier</cbc:Name></cac:PartyName>
        <cac:PostalAddress>
          <cbc:StreetName>Supplier Street 1</cbc:StreetName>
          <cbc:AdditionalStreetName>Suite 100</cbc:AdditionalStreetName>
          <cbc:CityName>Dubai</cbc:CityName>
          <cbc:PostalZone>12345</cbc:PostalZone>
          <cbc:CountrySubentity>Dubai</cbc:CountrySubentity>
          <cac:Country><cbc:IdentificationCode>AE</cbc:IdentificationCode></cac:Country>
        </cac:PostalAddress>
        <cac:PartyTaxScheme>
          <cbc:CompanyID>000000000000001</cbc:CompanyID>
          <cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme>
        </cac:PartyTaxScheme>
        <cac:PartyLegalEntity>
          <cbc:RegistrationName>Company A Supplier LLC</cbc:RegistrationName>
          <cbc:CompanyID>000000000000001</cbc:CompanyID>
        </cac:PartyLegalEntity>
        <cac:Contact>
          <cbc:Name>John Supplier</cbc:Name>
          <cbc:Telephone>+97140000001</cbc:Telephone>
          <cbc:ElectronicMail>supplier@example.invalid</cbc:ElectronicMail>
        </cac:Contact>
      </cac:Party>
    </cac:AccountingSupplierParty>
    <cac:AccountingCustomerParty>
      <cac:Party>
        <cbc:EndpointID schemeID=""0235"">CST-ENDPT-AR-002</cbc:EndpointID>
        <cac:PartyIdentification><cbc:ID>CST-ID-002</cbc:ID></cac:PartyIdentification>
        <cac:PartyName><cbc:Name>Company B Customer</cbc:Name></cac:PartyName>
        <cac:PostalAddress>
          <cbc:StreetName>Customer Avenue 2</cbc:StreetName>
          <cbc:AdditionalStreetName>Floor 2</cbc:AdditionalStreetName>
          <cbc:CityName>Abu Dhabi</cbc:CityName>
          <cbc:PostalZone>54321</cbc:PostalZone>
          <cbc:CountrySubentity>Abu Dhabi</cbc:CountrySubentity>
          <cac:Country><cbc:IdentificationCode>AE</cbc:IdentificationCode></cac:Country>
        </cac:PostalAddress>
        <cac:PartyTaxScheme>
          <cbc:CompanyID>000000000000002</cbc:CompanyID>
          <cac:TaxScheme><cbc:ID>VAT</cbc:ID></cac:TaxScheme>
        </cac:PartyTaxScheme>
        <cac:PartyLegalEntity>
          <cbc:RegistrationName>Company B Customer FZ-LLC</cbc:RegistrationName>
          <cbc:CompanyID>000000000000002</cbc:CompanyID>
        </cac:PartyLegalEntity>
        <cac:Contact>
          <cbc:Name>Jane Customer</cbc:Name>
          <cbc:Telephone>+97120000002</cbc:Telephone>
          <cbc:ElectronicMail>customer@example.invalid</cbc:ElectronicMail>
        </cac:Contact>
      </cac:Party>
    </cac:AccountingCustomerParty>
    <cac:LegalMonetaryTotal>
      <cbc:PayableAmount currencyID=""AED"">1000.00</cbc:PayableAmount>
    </cac:LegalMonetaryTotal>
    <cac:InvoiceLine>
      <cbc:ID>1</cbc:ID>
      <cbc:InvoicedQuantity unitCode=""EA"">1.00</cbc:InvoicedQuantity>
      <cbc:LineExtensionAmount currencyID=""AED"">1000.00</cbc:LineExtensionAmount>
    </cac:InvoiceLine>
  </Invoice>
</StandardBusinessDocument>";

            var asm = Assembly.Load("HangfireTemplate");
            var syncMgrType = asm.GetType("HangfireTemplate.Services.TaxillaSyncManager");

            var buildArUdoMethod = syncMgrType.GetMethod("BuildArUdoPayloadFromXml",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
                null,
                new Type[] { typeof(string), typeof(string), typeof(string), typeof(string), typeof(string), typeof(int), typeof(bool), typeof(string) },
                null);

            object mappedArObj = buildArUdoMethod.Invoke(null, new object[] {
                xml,
                "13:9999",
                "SUCCESS",
                "AR",
                "TNX_INV_LINESCollection",
                1000000,
                false,
                "13:9999"
            });

            JObject arPayloadFull = (JObject)mappedArObj.GetType().GetProperty("Payload").GetValue(mappedArObj);
            
            // Extract all party fields and core fields
            var partyObj = new JObject();
            foreach (var prop in arPayloadFull.Properties())
            {
                if (prop.Name.StartsWith("U_Sup") || prop.Name.StartsWith("U_Cst") || prop.Name == "U_TYPE" || prop.Name == "U_SAPID" || prop.Name == "U_DocType")
                {
                    partyObj[prop.Name] = prop.Value;
                }
            }

            string targetPath = Path.Combine(baseDir, @"Docs\ar_baseline.json");
            File.WriteAllText(targetPath, partyObj.ToString(Formatting.Indented));
            Console.WriteLine("Saved AR baseline to: " + targetPath);
            Console.WriteLine(partyObj.ToString(Formatting.Indented));
        }
    }
}
