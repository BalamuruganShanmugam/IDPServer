<#
Turns on "Require manual review" for every schema, so that no document is approved automatically.
Needed once after an upgrade: stored schemas keep their setting. New, duplicated, imported and reset schemas start with it on.

  .\Set-ManualReview.ps1 -Server https://idp.example.com              turn it on where it is off, then check
  .\Set-ManualReview.ps1 -Server https://idp.example.com -CheckOnly   change nothing, only list

Sign in with a Tenant Admin or Schema Designer. The password is asked for and is not stored.
Exit code 0: on for every schema. Exit code 1: at least one schema is still off.
#>
param([Parameter(Mandatory)][string]$Server, [switch]$CheckOnly, [pscredential]$Credential)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
if (-not $Credential) { $Credential = Get-Credential -Message 'Bold IDP sign-in (email and password)' }
$api = $Server.TrimEnd('/') + '/api/v1'
$utf8 = [Text.Encoding]::UTF8

function Read-Json($response) { $utf8.GetString($response.RawContentStream.ToArray()) | ConvertFrom-Json }

$login = @{ email = $Credential.UserName; password = $Credential.GetNetworkCredential().Password } | ConvertTo-Json
$session = Read-Json (Invoke-WebRequest "$api/auth/login" -Method Post -Body $utf8.GetBytes($login) -ContentType 'application/json' -UseBasicParsing)
if ($session.data) { $session = $session.data }
$auth = @{ Authorization = "Bearer $($session.accessToken)" }

$schemas = @(); $page = 1
do {
    $list = Read-Json (Invoke-WebRequest "$api/schema-packages?page=$page&pageSize=100" -Headers $auth -UseBasicParsing)
    if ($list.data) { $list = $list.data }
    $items = @($list.items); $schemas += $items; $page++
} while ($items.Count -eq 100)

$off = 0
foreach ($schema in $schemas) {
    $id = $schema.id
    $url = "$api/schema-packages/$([uri]::EscapeDataString($id))/designer"
    $state = 'already on'
    try {
        $answer = Invoke-WebRequest $url -Headers $auth -UseBasicParsing
        $text = $utf8.GetString($answer.RawContentStream.ToArray())
        $on = ($text | ConvertFrom-Json).validation.reviewSettings.requireManualReview -eq $true
        if (-not $on -and -not $CheckOnly) {
            # Only this one value is changed in the text, so everything else goes back exactly as it was read.
            $changed = [regex]::Replace($text, '("requireManualReview"\s*:\s*)false', '${1}true')
            $headers = $auth.Clone(); $headers['If-Match'] = "$($answer.Headers['ETag'])"
            $null = Invoke-WebRequest $url -Method Put -Headers $headers -Body $utf8.GetBytes($changed) -ContentType 'application/json' -UseBasicParsing
            $on = (Read-Json (Invoke-WebRequest $url -Headers $auth -UseBasicParsing)).validation.reviewSettings.requireManualReview -eq $true
            $state = 'turned on'
        }
        if (-not $on) { $state = 'OFF'; $off++ }
    } catch { $state = "OFF - $($_.Exception.Message) $($_.ErrorDetails.Message)"; $off++ }
    [pscustomobject]@{ Schema = $schema.schemaName; Id = $id; Status = $schema.status; ManualReview = $state }
}
Write-Host "$($schemas.Count) schemas, $off without manual review."
exit [int]($off -gt 0)
