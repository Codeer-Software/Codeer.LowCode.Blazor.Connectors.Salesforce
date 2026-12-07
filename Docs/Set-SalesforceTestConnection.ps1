$ErrorActionPreference = 'Stop'

$url = Read-Host 'Salesforce My Domain URL (https://xxx.my.salesforce.com)'
$clientId = Read-Host 'Salesforce Consumer Key'
$secret = Read-Host 'Salesforce Consumer Secret' -AsSecureString
if ([string]::IsNullOrWhiteSpace($url) -or [string]::IsNullOrWhiteSpace($clientId) -or $secret.Length -eq 0) {
    throw 'The URL and both Salesforce credentials are required.'
}

$connection = New-Object System.Data.Common.DbConnectionStringBuilder
$connection['Provider'] = 'Salesforce'
$connection['Url'] = $url.Trim()
$connection['ClientId'] = $clientId.Trim()
$connection['ClientSecret'] = [System.Net.NetworkCredential]::new('', $secret).Password.Trim()
$env:ConnectionStrings__Salesforce = $connection.ConnectionString

Write-Host 'Salesforce connection configured for this PowerShell session.'
