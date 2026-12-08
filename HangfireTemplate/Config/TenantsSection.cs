using System;
using System.Configuration;

namespace HangfireTemplate.Config
{
    public class TenantsSection : ConfigurationSection
    {
        [ConfigurationProperty("", IsDefaultCollection = true)]
        public TenantsCollection Tenants => (TenantsCollection)base[""];
    }

    [ConfigurationCollection(typeof(TenantElement), AddItemName = "tenant", CollectionType = ConfigurationElementCollectionType.BasicMap)]
    public class TenantsCollection : ConfigurationElementCollection
    {
        protected override ConfigurationElement CreateNewElement()
        {
            return new TenantElement();
        }

        protected override object GetElementKey(ConfigurationElement element)
        {
            return ((TenantElement)element).Id;
        }

        public TenantElement this[int index] => (TenantElement)BaseGet(index);

        public new TenantElement this[string id] => (TenantElement)BaseGet(id);

        public void Add(TenantElement element)
        {
            BaseAdd(element);
        }

        public void Clear()
        {
            BaseClear();
        }
    }

    public class TenantElement : ConfigurationElement
    {
        [ConfigurationProperty("id", IsRequired = true, IsKey = true)]
        public string Id
        {
            get => (string)this["id"];
            set => this["id"] = value;
        }

        [ConfigurationProperty("enabled", IsRequired = true)]
        public bool Enabled
        {
            get => (bool)this["enabled"];
            set => this["enabled"] = value;
        }

        [ConfigurationProperty("companyDb", IsRequired = true)]
        public string CompanyDb
        {
            get => (string)this["companyDb"];
            set => this["companyDb"] = value;
        }

        [ConfigurationProperty("hanaConnection", IsRequired = false, DefaultValue = "")]
        public string HanaConnection
        {
            get => (string)this["hanaConnection"];
            set => this["hanaConnection"] = value;
        }

        [ConfigurationProperty("serviceLayerUrl", IsRequired = true)]
        public string ServiceLayerUrl
        {
            get => (string)this["serviceLayerUrl"];
            set => this["serviceLayerUrl"] = value;
        }

        [ConfigurationProperty("sapUser", IsRequired = true)]
        public string SapUser
        {
            get => (string)this["sapUser"];
            set => this["sapUser"] = value;
        }

        [ConfigurationProperty("sapPassword", IsRequired = true)]
        public string SapPassword
        {
            get => (string)this["sapPassword"];
            set => this["sapPassword"] = value;
        }

        [ConfigurationProperty("docTypeCode", IsRequired = true)]
        public string DocTypeCode
        {
            get => (string)this["docTypeCode"];
            set => this["docTypeCode"] = value;
        }

        [ConfigurationProperty("arSyncEnabled", IsRequired = false, DefaultValue = false)]
        public bool ArSyncEnabled
        {
            get => (bool)this["arSyncEnabled"];
            set => this["arSyncEnabled"] = value;
        }

        [ConfigurationProperty("lookbackDays", IsRequired = false, DefaultValue = null)]
        public int? LookbackDays
        {
            get => (int?)this["lookbackDays"];
            set => this["lookbackDays"] = value;
        }

        [ConfigurationProperty("batchSize", IsRequired = false, DefaultValue = null)]
        public int? BatchSize
        {
            get => (int?)this["batchSize"];
            set => this["batchSize"] = value;
        }

        [ConfigurationProperty("timeoutMinutes", IsRequired = false, DefaultValue = null)]
        public int? TimeoutMinutes
        {
            get => (int?)this["timeoutMinutes"];
            set => this["timeoutMinutes"] = value;
        }

        [ConfigurationProperty("udoEndpoint", IsRequired = false, DefaultValue = "TNX_INV_UDO")]
        public string UdoEndpoint
        {
            get => (string)this["udoEndpoint"];
            set => this["udoEndpoint"] = value;
        }

        [ConfigurationProperty("childCollection", IsRequired = false, DefaultValue = "TNX_INV_DTLCollection")]
        public string ChildCollection
        {
            get => (string)this["childCollection"];
            set => this["childCollection"] = value;
        }

        [ConfigurationProperty("setProcStatus", IsRequired = false, DefaultValue = false)]
        public bool SetProcStatus
        {
            get => (bool)this["setProcStatus"];
            set => this["setProcStatus"] = value;
        }

        [ConfigurationProperty("provider", IsRequired = false, DefaultValue = null)]
        public string Provider
        {
            get => (string)this["provider"];
            set => this["provider"] = value;
        }

        [ConfigurationProperty("routingType", IsRequired = false, DefaultValue = null)]
        public string RoutingType
        {
            get => (string)this["routingType"];
            set => this["routingType"] = value;
        }

        [ConfigurationProperty("tronStrideCompanyId", IsRequired = false, DefaultValue = null)]
        public string TronStrideCompanyId
        {
            get => (string)this["tronStrideCompanyId"];
            set => this["tronStrideCompanyId"] = value;
        }

        [ConfigurationProperty("tronStrideBaseUrl", IsRequired = false, DefaultValue = null)]
        public string TronStrideBaseUrl
        {
            get => (string)this["tronStrideBaseUrl"];
            set => this["tronStrideBaseUrl"] = value;
        }

        [ConfigurationProperty("tronStrideApiKey", IsRequired = false, DefaultValue = null)]
        public string TronStrideApiKey
        {
            get => (string)this["tronStrideApiKey"];
            set => this["tronStrideApiKey"] = value;
        }

        [ConfigurationProperty("dbType", IsRequired = false, DefaultValue = null)]
        public string DbType
        {
            get => (string)this["dbType"];
            set => this["dbType"] = value;
        }

        protected override bool OnDeserializeUnrecognizedAttribute(string name, string value)
        {
            return true;
        }
    }
}
