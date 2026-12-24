# Email sources: real Microsoft 365 and Gmail sign-in setup

Spec: `openspec/specs/integrations/S-009C/spec.md` (v1.1). This guide turns on the real sign-in popups and the 5-minute background
mailbox checks. Without it the server runs in **Fake** mode: simulated sign-in and simulated mailboxes.

## 1. How it works

1. In Integrations > Email sources, the admin clicks **Sign in with Microsoft** or **Sign in with Google**. A popup opens.
2. The server sends the popup to Microsoft or Google. The admin signs in and approves access there; Bold IDP never sees the password.
3. Microsoft or Google redirects the popup to the server callback. The server exchanges the code for an access token and a
   **refresh token**, reads the account's email address, and stores the refresh token **encrypted**.
4. The background job checks each source every 5, 15 or 60 minutes, using the refresh token. **No browser is needed after sign-in.**
5. If the refresh token is rejected (password changed, access revoked, admin policy), the source shows **Needs attention**.
   An admin clicks **Sign in again**.

## 2. Server URL and redirect URIs

Pick the public base URL of the API server. Development default: `https://localhost:56432` (the client's default API URL).
The redirect URIs are:

| Provider | Redirect URI |
|---|---|
| Microsoft | `{server}/api/v1/email-sources/oauth/microsoft/callback` |
| Google | `{server}/api/v1/email-sources/oauth/google/callback` |

Register **exactly** these (scheme, host, port and path must match). Add one per environment (dev, test, production).

## 3. Microsoft 365 (Microsoft Entra ID)

1. Sign in to the [Microsoft Entra admin center](https://entra.microsoft.com) > **Identity > Applications > App registrations > New registration**.
2. Name: `Bold IDP Email Intake`.
3. Supported account types: **Accounts in any organizational directory (Multitenant)** so customer tenants can sign in.
   For your own tenant only, choose single tenant and set `Tenant` (below) to your tenant id.
4. Redirect URI: platform **Web**, value `https://localhost:56432/api/v1/email-sources/oauth/microsoft/callback`. Register.
5. Copy the **Application (client) ID**.
6. **Certificates & secrets > New client secret**. Copy the secret **value** (shown once). Note the expiry date and plan its rotation.
7. **API permissions > Add a permission > Microsoft Graph > Delegated permissions**, add:
   `openid`, `email`, `profile`, `offline_access`, `User.Read`, `Mail.ReadWrite`, `Mail.ReadWrite.Shared`.
8. Many organisations block user consent. A tenant admin clicks **Grant admin consent for <tenant>** (or approves the
   consent prompt the first time). Each customer tenant needs this once.
9. Shared mailboxes: the account that signs in needs **Full Access** to the shared mailbox (Exchange admin center >
   Recipients > Mailboxes > the shared mailbox > Delegation).

## 4. Gmail / Google Workspace (Google Cloud)

1. [Google Cloud console](https://console.cloud.google.com) > create or choose a project.
2. **APIs & Services > Library > Gmail API > Enable**.
3. **APIs & Services > OAuth consent screen** (Google Auth Platform > Branding / Audience):
   - **Internal**: only users of your own Google Workspace domain. No verification needed. Best for your own use and testing.
   - **External**: any Google account. While in **Testing**, add up to 100 test users, and refresh tokens **expire after 7 days**
     (sources then need **Sign in again** weekly). To publish, Google requires **app verification** and, because
     `gmail.modify` is a restricted scope, a yearly **security assessment (CASA)**. Start this early; it takes weeks.
4. Data access / scopes: add `openid`, `.../auth/userinfo.email` and `https://www.googleapis.com/auth/gmail.modify`.
5. **Credentials > Create credentials > OAuth client ID**, type **Web application**.
   Authorized redirect URI: `https://localhost:56432/api/v1/email-sources/oauth/google/callback`. Create.
6. Copy the **Client ID** and **Client secret**.
7. On the consent screen users must leave the Gmail permission ticked. If they untick it, Bold IDP refuses the sign-in and asks again.

## 5. Configure the server

Secrets never go in `appsettings.json` or source control. In development use user-secrets (the API project already has a `UserSecretsId`):

```powershell
cd D:\Bold-IDP\source\bold-idp-server
dotnet user-secrets --project src/BoldIdp.Api set "EmailIntake:ConnectorMode" "Live"
dotnet user-secrets --project src/BoldIdp.Api set "EmailIntake:OAuth:RedirectBaseUrl" "https://localhost:56432"
dotnet user-secrets --project src/BoldIdp.Api set "EmailIntake:OAuth:Microsoft:ClientId" "<application id>"
dotnet user-secrets --project src/BoldIdp.Api set "EmailIntake:OAuth:Microsoft:ClientSecret" "<secret value>"
dotnet user-secrets --project src/BoldIdp.Api set "EmailIntake:OAuth:Google:ClientId" "<client id>.apps.googleusercontent.com"
dotnet user-secrets --project src/BoldIdp.Api set "EmailIntake:OAuth:Google:ClientSecret" "<client secret>"
```

In other environments set the same keys as environment variables (`EmailIntake__OAuth__Google__ClientSecret`, ...) or from a
key vault. Optional keys:

| Key | Default | Meaning |
|---|---|---|
| `EmailIntake:ConnectorMode` | `Fake` | `Live` turns on real sign-in and mailbox access |
| `EmailIntake:OAuth:Microsoft:Tenant` | `organizations` | `organizations` (work accounts), `common`, or a tenant id |
| `EmailIntake:Storage:Mode` | `File` in Live, `Memory` in Fake | Where sources and sign-ins are kept |
| `EmailIntake:Storage:Path` | `%LOCALAPPDATA%\BoldIdp\email-intake` | Folder for `sources.json`, `connections.json` and the `keys` folder |
| `EmailIntake:TickSeconds` | `30` | How often the scheduler looks for due sources |
| `App:PublicUrl` | `http://localhost:5173` in development | Address of the web app. Sign-in is allowed from it, and it is the redirect address when `EmailIntake:OAuth:RedirectBaseUrl` is empty |
| `Cors:AllowedOrigins` | dev ports | Further client origins that may sign in |

The client needs no secrets. It reads `GET /api/v1/email-sources/settings` and shows real sign-in buttons in Live mode.

## 6. Storage and encryption

- `sources.json`: source settings (no secrets). `connections.json`: signed-in accounts with the refresh token encrypted by
  ASP.NET Core Data Protection. The key ring is in `{Storage:Path}\keys` (protected with DPAPI on Windows).
- Back up the whole folder together. Losing `keys` makes saved sign-ins unreadable: sources show **Needs attention** and need **Sign in again**.
- Give only the app's service account access to the folder.
- Production: move the key ring to a key vault or shared store, and move sources/connections to a database (follow-up task).
- Email activity is still kept in memory and is cleared on restart.

## 7. Keep the background checks running

The checks run inside the API process, not in the browser. The process must stay up:

- **IIS**: application pool **Start Mode = AlwaysRunning**, **Idle Time-out = 0**, and the site's **Preload Enabled = True**
  (Application Initialization feature). Otherwise IIS stops the app after 20 idle minutes and checks stop.
- **Windows service / Docker / Kubernetes**: keep one instance running (restart policy *always*).
- **One instance only** for now: the poll lock and the sign-in state are in memory. Running several instances needs a shared
  lock and state store (follow-up task) or two servers could import the same email.

## 8. Try it

1. Restart the API. `GET /api/v1/email-sources/settings` returns `"connectorMode":"Live"` and `true` for each configured provider.
2. Open the client > Integrations > **Open Email sources** > **Add email source**, choose a type, click **Sign in with ...**.
3. Approve access in the popup. The dialog shows **Connected** with your address and loads your folders or labels.
4. **Test connection**, then **Save and start**. Send yourself an email with a PDF attachment and wait up to the chosen interval.
5. The email appears under **Email activity** and the document in Documents (source "Email").

## 9. Troubleshooting

| Symptom | Cause and fix |
|---|---|
| "Your browser blocked the sign-in window" | Allow pop-ups for the client site |
| `AADSTS50011` / `redirect_uri_mismatch` | The redirect URI in Entra or Google differs from `{RedirectBaseUrl}/api/v1/...`. Match it exactly |
| `AADSTS65001` / "Need admin approval" | A tenant admin must grant consent (section 3, step 8) |
| "did not grant offline access" | Google: remove the app at myaccount.google.com > Security > Third-party access, then sign in again |
| "needs permission to read and change mail" | The Gmail or Mail.ReadWrite permission was unticked; sign in again and allow it |
| Google sources need sign-in every week | Consent screen is External in Testing; use Internal or complete verification |
| "No permission ... Shared mailboxes need Full Access" | Grant the signed-in user Full Access to the shared mailbox |
| "This client origin is not allowed" | Set `App:PublicUrl` to the client URL, or add it to `Cors:AllowedOrigins` |
| Checks stop after a while on IIS | See section 7 |

## 10. IMAP sources (Outlook or Gmail over IMAP)

IMAP sources read the mailbox over IMAP (port 993, SSL/TLS) and sign in with OAuth 2.0 (XOAUTH2). They reuse the Microsoft and
Google app registrations above; **no new client id or secret** is needed. Only the redirect URIs, permissions and mailbox
settings below are added.

| Provider | IMAP server | Redirect URI to add | Permission to add |
|---|---|---|---|
| Outlook | `outlook.office365.com:993` | `{server}/api/v1/email-sources/oauth/imap-microsoft/callback` | Office 365 Exchange Online > Delegated > `IMAP.AccessAsUser.All` |
| Gmail | `imap.gmail.com:993` | `{server}/api/v1/email-sources/oauth/imap-google/callback` | Scope `https://mail.google.com/` |

### Outlook (Microsoft Entra)

1. App registration > **Authentication** > add the IMAP redirect URI (platform **Web**).
2. **API permissions > Add a permission > APIs my organization uses > Office 365 Exchange Online > Delegated permissions** >
   `IMAP.AccessAsUser.All`. Keep `offline_access`, `openid`, `email`, `profile`. Grant admin consent.
3. IMAP must be on for the mailbox: Exchange admin center > Recipients > Mailboxes > the mailbox > **Email apps** > IMAP on.
   With Exchange Online PowerShell:

   ```powershell
   Connect-ExchangeOnline
   Set-CASMailbox -Identity ap@contoso.com -ImapEnabled $true
   Get-CASMailbox -Identity ap@contoso.com | Format-List ImapEnabled
   ```

### Gmail (Google Cloud)

1. OAuth client > **Authorized redirect URIs** > add the IMAP redirect URI.
2. Consent screen > Data access > add `https://mail.google.com/`. It is a **restricted** scope: External apps need verification and a
   yearly security assessment (CASA), as for `gmail.modify`.
3. Google Workspace: Admin console > Apps > Google Workspace > Gmail > **End user access** > allow IMAP access.

### Server configuration

Nothing new: the keys from section 5 are used (`EmailIntake:OAuth:Microsoft:*`, `EmailIntake:OAuth:Google:*`). Check them with:

```powershell
cd D:\Bold-IDP\source\bold-idp-server
dotnet user-secrets --project src/BoldIdp.Api list
```

`GET /api/v1/email-sources/settings` then returns `true` for `ImapOutlook` and `ImapGmail`. The server must be able to open
outbound TCP 993 to `outlook.office365.com` and `imap.gmail.com` (network team), besides HTTPS to the sign-in services.

### After import

| Action | Outlook | Gmail |
|---|---|---|
| Move to a folder (default) | Moved to the folder (default `Processed`) | Label changed from the watched label to the folder |
| Delete | Moved to **Deleted Items** | Moved to **[Gmail]/Trash** |
| Failure (after the retries) | Moved to the failure folder (default `Failed`) | Same |

Emails are never marked as read and never deleted permanently. Missing folders are created by **Test connection** and on first use.

| Symptom | Cause and fix |
|---|---|
| "IMAP sign-in was rejected" (Outlook) | IMAP is off for the mailbox, or `IMAP.AccessAsUser.All` was not consented |
| "IMAP sign-in was rejected" (Gmail) | IMAP access is not allowed in the Workspace admin console, or the Gmail permission was unticked |
| Sources stay "could not be reached" | Port 993 is blocked by a firewall or proxy |

## Watched folders (S-009D)

Watched folders need no sign-in. The administrator only tells the server which local folders it may read:

```json
"FolderIntake": {
  "AllowedRoots": [ "D:\\BoldIdpIntake" ]
}
```

or as an environment variable: `FolderIntake__AllowedRoots__0=D:\BoldIdpIntake`. Restart the server after a change.

1. Create the root folder (for example `D:\BoldIdpIntake`) and the folders scanners save into below it.
2. Give the account the server runs as (IIS app pool identity or service account) **Modify** rights on the root, so imported files can be moved to `Processed` or deleted.
3. In Bold IDP open **Integrations > Open Watched folders > Add watched folder**, click **Browse…**, pick the folder, then **Test folder** and **Save and start**.

Only PDF, JPG and PNG files are imported (up to `FolderIntake:MaxFileSizeMb`, default 100 MB). Network shares are not supported yet.
