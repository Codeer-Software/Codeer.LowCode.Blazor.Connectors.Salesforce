using Codeer.LowCode.Blazor.Connectors.Salesforce.Server;
using Codeer.LowCode.Blazor.SystemSettings;

namespace Codeer.LowCode.Blazor.Connectors.Salesforce.Test.Harness
{
    /// <summary>単体テスト用の設定・接続・メタ情報。値は架空のもの。</summary>
    public static class TestConnections
    {
        public const string DataSourceName = "SF";

        public static DataSource DataSource(string connectionString) => new() { Name = DataSourceName, DataSourceType = DataSourceType.Connector, ConnectionString = connectionString };

        internal static SalesforceConnectionSettings CreateSettings(Action<SalesforceConnectionSettings>? edit = null)
        {
            var settings = new SalesforceConnectionSettings
            {
                Name = DataSourceName,
                Url = FakeSalesforce.Url,
                ClientId = "test-client-id",
                ClientSecret = "test-client-secret",
            };
            edit?.Invoke(settings);
            return settings;
        }

        /// <summary>待ち時間を記録だけして待たない接続。</summary>
        internal static SalesforceConnection Create(FakeSalesforce fake, List<TimeSpan>? delays = null, Action<SalesforceConnectionSettings>? edit = null)
            => new(CreateSettings(edit), fake)
            {
                Delay = e =>
                {
                    delays?.Add(e);
                    return Task.CompletedTask;
                },
            };

        internal static SalesforceConnector CreateConnector(FakeSalesforce fake, List<TimeSpan>? delays = null, Action<SalesforceConnectionSettings>? edit = null)
            => new(Create(fake, delays, edit), SalesforceMetadataFile.FromContent(TestMetadata.Json));
    }

    /// <summary>
    /// 単体テスト用のメタ情報のファイル (架空のオブジェクト)。メタ情報のファイルと同じ形 (無いキーは false / 0 / null)。
    /// </summary>
    public static class TestMetadata
    {
        public const string Json = """
            {
              "ApiVersion": "68.0",
              "Objects": [
                {
                  "Name": "Account", "Label": "取引先", "Createable": true, "Updateable": true, "Deletable": true,
                  "Fields": [
                    {"Name": "Id", "Type": "id", "Filterable": true, "Sortable": true, "Groupable": true, "Aggregatable": true},
                    {"Name": "Name", "Type": "string", "Length": 255, "Createable": true, "Updateable": true, "Filterable": true, "Sortable": true, "Groupable": true, "Aggregatable": true, "NameField": true},
                    {"Name": "Type", "Type": "picklist", "Nillable": true, "Createable": true, "Updateable": true, "Filterable": true, "Sortable": true, "Groupable": true, "Aggregatable": true,
                      "PicklistValues": [{"Value": "Prospect", "Active": true}, {"Value": "Customer", "Active": true}, {"Value": "Other", "Active": true}]},
                    {"Name": "Tags__c", "Type": "multipicklist", "Nillable": true, "Createable": true, "Updateable": true, "Filterable": true,
                      "PicklistValues": [{"Value": "A", "Active": true}, {"Value": "B", "Active": true}]},
                    {"Name": "AnnualRevenue", "Type": "currency", "Nillable": true, "Createable": true, "Updateable": true, "Filterable": true, "Sortable": true, "Aggregatable": true},
                    {"Name": "NumberOfEmployees", "Type": "int", "Nillable": true, "Createable": true, "Updateable": true, "Filterable": true, "Sortable": true, "Groupable": true, "Aggregatable": true},
                    {"Name": "IsActive__c", "Type": "boolean", "Createable": true, "Updateable": true, "Filterable": true, "Sortable": true, "Groupable": true},
                    {"Name": "Founded__c", "Type": "date", "Nillable": true, "Createable": true, "Updateable": true, "Filterable": true, "Sortable": true, "Groupable": true, "Aggregatable": true},
                    {"Name": "LastSeen__c", "Type": "datetime", "Nillable": true, "Createable": true, "Updateable": true, "Filterable": true, "Sortable": true, "Aggregatable": true},
                    {"Name": "OpenTime__c", "Type": "time", "Nillable": true, "Createable": true, "Updateable": true, "Filterable": true, "Sortable": true},
                    {"Name": "Code__c", "Type": "string", "Nillable": true, "Createable": true, "Updateable": true, "Filterable": true, "Sortable": true, "Groupable": true, "Aggregatable": true, "CaseSensitive": true},
                    {"Name": "Notes__c", "Type": "textarea", "Length": 32768, "Nillable": true, "Createable": true, "Updateable": true},
                    {"Name": "Score__c", "Type": "double", "Nillable": true, "Calculated": true, "Filterable": true, "Sortable": true, "Aggregatable": true},
                    {"Name": "ParentId", "Type": "reference", "Nillable": true, "Createable": true, "Updateable": true, "Filterable": true, "Sortable": true, "Groupable": true, "Aggregatable": true,
                      "ReferenceTo": ["Account"], "RelationshipName": "Parent"},
                    {"Name": "OwnerId", "Type": "reference", "Createable": true, "Updateable": true, "Filterable": true, "Sortable": true, "Groupable": true, "Aggregatable": true,
                      "ReferenceTo": ["User"], "RelationshipName": "Owner"},
                    {"Name": "LastModifiedDate", "Type": "datetime", "Filterable": true, "Sortable": true, "Aggregatable": true},
                    {"Name": "SystemModstamp", "Type": "datetime", "Filterable": true, "Sortable": true, "Aggregatable": true}
                  ]
                },
                {
                  "Name": "User", "Label": "ユーザー",
                  "Fields": [
                    {"Name": "Id", "Type": "id", "Filterable": true, "Sortable": true, "Groupable": true, "Aggregatable": true},
                    {"Name": "Name", "Type": "string", "Filterable": true, "Sortable": true, "Groupable": true, "Aggregatable": true},
                    {"Name": "IsActive", "Type": "boolean", "Filterable": true, "Sortable": true, "Groupable": true},
                    {"Name": "ManagerId", "Type": "reference", "Nillable": true, "Filterable": true, "Sortable": true, "Groupable": true, "ReferenceTo": ["User"], "RelationshipName": "Manager"}
                  ]
                },
                {
                  "Name": "Contact", "Label": "取引先責任者", "Createable": true, "Updateable": true, "Deletable": true,
                  "Fields": [
                    {"Name": "Id", "Type": "id", "Filterable": true, "Sortable": true, "Groupable": true, "Aggregatable": true},
                    {"Name": "LastName", "Type": "string", "Createable": true, "Updateable": true, "Filterable": true, "Sortable": true, "Groupable": true, "Aggregatable": true},
                    {"Name": "AccountId", "Type": "reference", "Nillable": true, "Createable": true, "Updateable": true, "Filterable": true, "Sortable": true, "Groupable": true, "Aggregatable": true,
                      "ReferenceTo": ["Account"], "RelationshipName": "Account"}
                  ]
                },
                {
                  "Name": "Task", "Label": "ToDo", "Createable": true, "Updateable": true, "Deletable": true,
                  "Fields": [
                    {"Name": "Id", "Type": "id", "Filterable": true, "Sortable": true, "Groupable": true, "Aggregatable": true},
                    {"Name": "Subject", "Type": "combobox", "Createable": true, "Updateable": true, "Filterable": true, "Sortable": true, "Groupable": true},
                    {"Name": "WhatId", "Type": "reference", "Nillable": true, "Createable": true, "Updateable": true, "Filterable": true, "Sortable": true, "Groupable": true,
                      "ReferenceTo": ["Account", "Contact"], "RelationshipName": "What"}
                  ]
                }
              ]
            }
            """;
    }
}
