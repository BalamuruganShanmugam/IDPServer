# Installing Bold IDP on Windows without Docker

One Windows computer runs three programs: PostgreSQL, the Bold IDP server (port 8080, reachable only from this computer) and nginx (port 443),
which serves the web app and forwards `/api` to the server. Windows Task Scheduler starts the last two. IIS is not used: it would need two extra
add-ons (URL Rewrite and Application Request Routing).

Everything is in `C:\BoldIDP`:

| Folder | Content | Replaced by an update? |
|---|---|---|
| `server` | the server | yes, except `appsettings.Production.json` |
| `web` | the web app | yes |
| `nginx` | nginx | no |
| `config` | start script, certificate and web app settings (`config.js`) | no |
| `data` | documents, keys, SFTP and Email sources | **never: back it up** |
| `logs` | server log | no |

## 1. Build the packages (on a build computer, once per version)
Needs the .NET 10 SDK, Node.js 22 and both repositories at the pilot commits. In PowerShell:

```powershell
$out = 'C:\BoldIDP-package'
cd <bold-idp-server>
dotnet publish src\BoldIdp.Api -c Release -r win-x64 --self-contained -o $out\server
Remove-Item $out\server\appsettings.Development.json
Copy-Item deploy\windows $out\config -Recurse
Copy-Item deploy\Set-ManualReview.ps1 $out\config

cd <bold-idp>
npm ci
npx vite build --outDir $out\web --emptyOutDir
```

The server package contains .NET, so the pilot computer does not need it.

## 2. Prepare the pilot computer
1. Install PostgreSQL and the Microsoft Visual C++ Redistributable (x64).
2. Create the database. In `psql` as `postgres` (choose a password):
   ```sql
   CREATE ROLE boldidp LOGIN PASSWORD '<database password>';
   CREATE DATABASE boldidp OWNER boldidp;
   ```
3. Copy the content of the package folder to `C:\BoldIDP`.
4. Download the stable "nginx/Windows" zip from https://nginx.org/en/download.html and unpack it as `C:\BoldIDP\nginx`
   (so that `C:\BoldIDP\nginx\nginx.exe` exists). Copy `config\nginx.conf` over `nginx\conf\nginx.conf`.
5. Create the folders: `mkdir C:\BoldIDP\data\files, C:\BoldIDP\data\keys, C:\BoldIDP\data\email, C:\BoldIDP\logs`
6. Put the certificate for the server name into `config\server.crt` and its private key into `config\server.key` (PEM format).
   Passwords and documents travel over this connection, so do not use the pilot without a certificate.

7. Ports 443 and 8080 must be free: `Get-NetTCPConnection -State Listen -LocalPort 443,8080` must find nothing. If 8080 is used, choose another
   port in `appsettings.Production.json` (`Urls`) and in both `proxy_pass` lines of `nginx.conf`.

## 3. Settings
Copy `config\appsettings.Production.template.json` to `server\appsettings.Production.json` and replace every `<...>`. Run this once for the key:

```powershell
$b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b)
```

Keep a copy of the key in a safe place, apart from the backups. Without it the server does not start; if it changes, saved secrets must be
entered again and older audit entries no longer verify. An `appsettings.Production.json` that already has an `Audit` section must keep it.

**The Syncfusion licence key is required, in two places:** `Syncfusion.LicenseKey` in `appsettings.Production.json` for the server, and
`config\config.js` for the web app. Browsers can read `config.js`, so put nothing else in it. Without the web app's key the pages can show a licence
message. Without the server's key the words "Created with a trial version of Syncfusion ..." are written into the values read
from documents, for example `+25,000.00 Syncfusion`.

## 4. Start
In PowerShell **as administrator**. The programs run as "Local Service", an account with few rights:

```powershell
$r = 'C:\BoldIDP'
icacls $r /inheritance:r /grant 'Administrators:(OI)(CI)F' 'SYSTEM:(OI)(CI)F' 'LOCAL SERVICE:(OI)(CI)RX'
icacls $r\data /grant 'LOCAL SERVICE:(OI)(CI)M'; icacls $r\logs /grant 'LOCAL SERVICE:(OI)(CI)M'; icacls $r\nginx /grant 'LOCAL SERVICE:(OI)(CI)M'

$who  = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\LOCAL SERVICE' -LogonType ServiceAccount
$when = New-ScheduledTaskTrigger -AtStartup
$how  = New-ScheduledTaskSettingsSet -ExecutionTimeLimit 0 -RestartCount 10 -RestartInterval (New-TimeSpan -Minutes 1) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
Register-ScheduledTask 'BoldIDP Server' -Principal $who -Trigger $when -Settings $how -Action (New-ScheduledTaskAction -Execute "$r\config\start-server.cmd")
Register-ScheduledTask 'BoldIDP Web' -Principal $who -Trigger $when -Settings $how -Action (New-ScheduledTaskAction -Execute "$r\nginx\nginx.exe" -WorkingDirectory "$r\nginx")
Start-ScheduledTask 'BoldIDP Server'; Start-ScheduledTask 'BoldIDP Web'

New-NetFirewallRule -DisplayName 'Bold IDP' -Direction Inbound -Protocol TCP -LocalPort 443 -Action Allow
```

The first start creates the database tables.

## 5. Check
1. `https://<server name>/health/ready` answers `Degraded` or `Healthy`. `Degraded` is normal: it only says that the built-in review thresholds are
   used. `/health/details` must not name the licence, the database or the storage as a problem.
2. Sign in at `https://<server name>` with the first administrator. Change the password, then delete `BootstrapAdmin` from
   `appsettings.Production.json`.
3. Upload a document. It must end in "Review Required".
4. `C:\BoldIDP\config\Set-ManualReview.ps1 -Server https://<server name> -CheckOnly` must report 0 schemas without manual review.
5. Restart the computer and repeat step 1.

If something fails, read `logs\server.log` and `nginx\logs\error.log`.

## 6. Turn on AI
AI is off after the installation. When it is on, the text of a document that the rules cannot read well is sent to the AI provider. Turn it on only
if the documents may be sent there. The server needs access to the provider's address on port 443.

1. **Integrations > Environment variables > Create variable:** for example the name `AZURE_AI_KEY`, and the key as the value. It is stored encrypted.
2. **Administration > AI:** switch on "Use AI when the rules are unsure". For Azure OpenAI enter the endpoint
   (`https://<resource>.openai.azure.com`), the deployment name, and `env:AZURE_AI_KEY` as the API key.
3. Set **Masking** to On. It replaces email addresses, phone numbers, card and bank numbers, but **not** names, postal addresses and dates of birth.
4. **Test connection** must say "Connection test passed." Then choose **Save**.
5. Upload a document. Values filled by AI carry the mark "AI", and the document cannot be approved until a reviewer has confirmed or changed each one.

To turn AI off, clear "Use AI when the rules are unsure" and save. Documents are then read by the rules only.

The browsers need access to `fonts.googleapis.com` and `fonts.gstatic.com` (fonts). The document viewer also
sends usage data to `*.applicationinsights.azure.com`; this address can be blocked.

## Update, stop and backup
- **Stop** (stopping only the tasks leaves the programs running):
  ```powershell
  Stop-ScheduledTask 'BoldIDP Server'; Stop-ScheduledTask 'BoldIDP Web'
  Get-Process | Where-Object Path -like 'C:\BoldIDP\*' | Stop-Process -Force
  ```
- **Start:** `Start-ScheduledTask 'BoldIDP Server'; Start-ScheduledTask 'BoldIDP Web'`
- **Update:** stop, make a backup, replace `server` (keep `appsettings.Production.json`) and `web`, then start.
- **Backup:** stop the server, then back up the database (`pg_dump -Fc`), `data`, and the key (also the audit key, if the settings have an `Audit` section). See "Backup and restore" in `../DEPLOYMENT.md`.
