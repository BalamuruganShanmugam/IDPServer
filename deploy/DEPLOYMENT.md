# Deploying Bold IDP Server with Docker

Windows without Docker: see `windows/INSTALL.md`. The settings below are the same.

```bash
docker build -t boldidp-api .
```

All settings come from environment variables. Use `__` in place of `:` (`Database:Provider` becomes `Database__Provider`).
The image ships `appsettings.json` defaults; `appsettings.Development.json` is not included.

## Build the images for a client (internal)
Clients get finished images, never the source. Their installation guide is the user guide page "Deploy on an Azure Linux VM"
(`bold-idp-docs`, `admin-guide/deployment/azure-linux-vm.md`). It expects exactly these image and file names.

Use the same version for both images, and build both from the commit that is released. On a computer with Docker that can reach the internal
package registry:

```bash
VERSION=1.0.0

# In bold-idp-server
docker build --platform linux/amd64 -t bold-idp-server:$VERSION .
docker save -o bold-idp-server.tar bold-idp-server:$VERSION

# In bold-idp. The image build needs package-lock.json, which is not in source control: run "npm install" first if it is missing.
docker build --platform linux/amd64 -t bold-idp-client:$VERSION .
docker save -o bold-idp-client.tar bold-idp-client:$VERSION
```

Before you send them, follow the guide once on a new VM with these two files.
Send the client: both `.tar` files, the version number and the Syncfusion licence key.

## Database
| Variable | Notes |
|---|---|
| `Database__Provider` | `InMemory` (default, data lost on restart), `SqlServer` or `PostgreSql` |
| `Database__ConnectionString` | Required for `SqlServer` and `PostgreSql` |

## Storage
| Variable | Notes |
|---|---|
| `Storage__Provider` | `Local` (default), `S3`, `AzureBlob`, `GoogleCloudStorage` |
| `Storage__RootPath` | Local only. Defaults to `/var/lib/boldidp/files`; mount a volume there |
| `Storage__S3__*`, `Storage__AzureBlob__*`, `Storage__GoogleCloudStorage__*` | Provider settings, see `appsettings.json` |

## Secret encryption
| Variable | Notes |
|---|---|
| `Integrations__SecretEncryptionKey` | **Required.** 32-byte key, base64 (`openssl rand -base64 32`). The API does not start without it (only in `Development` a fixed key is used). Back it up: if it changes or is lost, every secret it encrypts must be entered again, and audit entries signed with the key derived from it (see "Licence and audit key") no longer verify. |

It encrypts Environment Variables and the AI API key.

The passwords and keys of SFTP sources, mailbox tokens, IMAP passwords and API source signing secrets are encrypted with a **separate key ring**: files
in the folder `ApiIntake__DataProtectionKeysPath` (see "Document sources"). Backing up only `Integrations__SecretEncryptionKey` does not save these.

Neither key encrypts a password, key or token typed into a **destination**, or into a source created through `/integrations/sources`: these are
stored in plain text in the database. Restrict access to the database and to its backups. To keep such a secret encrypted, save it as an
Environment Variable and choose that variable in the destination.

AI settings (provider, model, API key) are set only in the app, under Admin > AI. There are no environment variables for them.

## Licence and audit key
| Variable | Notes |
|---|---|
| `Syncfusion__LicenseKey` | Your Syncfusion licence key. Without it, extracted text carries trial banners. |

**A new installation needs no audit key setting.** The key that signs audit entries is derived from `Integrations__SecretEncryptionKey`, which must
then be a base64 key of at least 32 bytes, as made by `openssl rand -base64 32`.

**An installation that already sets the two variables below must keep them.** Without them the server still starts, but signs with the derived key;
older entries no longer verify and exporting their audit trail fails.

| Variable | Notes |
|---|---|
| `Audit__Integrity__ActiveKeyId` | Optional, only together with the next one. Name of the key that signs new audit entries, for example `key1`. |
| `Audit__Integrity__Keys__<id>` | The key itself, base64, at least 32 bytes. Keep old keys listed so older entries still verify. Do not add one to an installation that already signs with the derived key: its older entries would no longer verify. |

## First administrator
| Variable | Notes |
|---|---|
| `Identity__BootstrapAdmin__Name` | Display name of the first administrator. |
| `Identity__BootstrapAdmin__Email` | Sign-in email. |
| `Identity__BootstrapAdmin__Password` | Initial password. Change it after the first sign-in. |

On start, the server creates this Tenant Admin if no user with that email exists. If any of the three is empty, it does nothing.
A new installation has no other way to sign in, so set all three for the first start. After the administrator exists, you can remove them.

## Web app address and email
| Variable | Notes |
|---|---|
| `App__PublicUrl` | The address people use to open Bold IDP, for example `https://idp.company.com`. Used for invitation and password-reset links, for Microsoft or Google mailbox sign-in and for the addresses shown for API sources. The server starts without it and logs a warning, but those links then point to `http://localhost:5173` and mailbox sign-in is refused. **Set it.** |
| `Email__Host`, `Email__Port` (587) | SMTP server for invitation and password-reset emails. The connection always uses TLS (STARTTLS); port 465 is not supported. If `Email__Host` or `Email__Username` is empty, no email is sent and the links are written to the log. |
| `Email__Username`, `Email__Password` | Sign-in to the mail server. The user name must be an email address: emails are also **sent from it**. Gmail and Microsoft 365 need an app password. Leave the password empty for an internal server without sign-in. |

## Cross-origin access
| Variable | Notes |
|---|---|
| `Cors__AllowedOrigins__0` | Only when people open the web app at more than one address: a further address, next `__1`, and so on. Needed for Microsoft or Google mailbox sign-in from there. `App__PublicUrl` is always allowed. Invitation and reset links always use `App__PublicUrl`. |

## Document sources
SFTP and Email sources, mailbox sign-ins and the lists of imported files are saved in the database. With `Database__Provider=InMemory` they are lost on
every restart, like all other data. When you use SFTP, Email or REST API sources, set `ApiIntake__DataProtectionKeysPath` to a folder on a mounted volume.

| Variable | Notes |
|---|---|
| `ApiIntake__DataProtectionKeysPath` | Folder of the key ring that encrypts SFTP passwords and keys, mailbox tokens, IMAP passwords and API source signing secrets, for example `/var/lib/boldidp/keys`. Without it a recreated container can no longer read them and they must be entered again. All instances must use the same folder. |
| `ApiIntake__TrustedProxies__0` | Address or range of a reverse proxy whose `X-Forwarded-For` header the server trusts, for example the web app's network. Set it when the API source checks caller addresses behind a proxy. |
| `ApiIntake__Quota__MonthlyPageLimit` | Pages allowed per month. `0` (default) means no limit. |
| `ApiIntake__Quota__AllowOverage` | `true` lets uploads continue after the limit is reached. |
| `Sftp__AllowedPrivateServers__0` | An SFTP server on a private network that sources and destinations may use, as `name:port`. The name must match what the source uses. Loopback and cloud-metadata addresses stay blocked. |
| `Rest__AllowedPrivateServers__0` | The same, for REST destinations. |

## Mailbox sources
Sign-in with Microsoft or Google needs `App__PublicUrl`, and both the client ID **and** the client secret of that provider. IMAP needs no variable.

In Microsoft Entra or Google Cloud, register `<App__PublicUrl>/api/v1/email-sources/oauth/<provider>/callback` (provider: `microsoft` or `google`) as
the redirect address. The web app must forward `/api` to the server, as its image does.

| Variable | Notes |
|---|---|
| `EmailIntake__OAuth__Microsoft__ClientId` | Application (client) ID from Microsoft Entra. |
| `EmailIntake__OAuth__Microsoft__ClientSecret` | Client secret (its value, not its ID) of that application. |
| `EmailIntake__OAuth__Microsoft__Tenant` | `organizations` (default), or your tenant ID. |
| `EmailIntake__OAuth__Google__ClientId` | OAuth client ID from Google Cloud. |
| `EmailIntake__OAuth__Google__ClientSecret` | Client secret of that OAuth client. |

## Processing capacity
| Variable | Notes |
|---|---|
| `Processing__Workers` | Documents processed at the same time, up to 16. `0` (default) uses half the CPU cores, between 1 and 4. |

## Example
```bash
docker run -d --name api -p 8080:8080 \
  -e Database__Provider=PostgreSql \
  -e "Database__ConnectionString=Host=db;Database=boldidp;Username=<user>;Password=<password>" \
  -e Storage__Provider=Local \
  -e "Integrations__SecretEncryptionKey=<key>" \
  -e ApiIntake__DataProtectionKeysPath=/var/lib/boldidp/keys \
  -e "App__PublicUrl=https://<web app address>" \
  -e "Identity__BootstrapAdmin__Name=Administrator" \
  -e "Identity__BootstrapAdmin__Email=<your email>" \
  -e "Identity__BootstrapAdmin__Password=<first password>" \
  -e "Syncfusion__LicenseKey=<Syncfusion licence key>" \
  -v boldidp-data:/var/lib/boldidp \
  -v boldidp-files:/var/lib/boldidp/files \
  boldidp-api
```

Health endpoints: `/health/live`, `/health/ready`, `/health/details`.

## Pilot: every document is reviewed by a person
"Require manual review" is a setting of each schema. There is no setting for the whole server.

1. It starts **on** for every schema of a new installation and for each new, imported, duplicated or reset schema, whatever the imported file or
   the original says. Nothing has to be done.
2. **A server upgraded from an earlier version keeps the settings of its stored schemas**, which can be off. Run once, as Tenant Admin or Schema
   Designer: `./deploy/Set-ManualReview.ps1 -Server https://<server>`. It turns the setting on for every schema, reads each one back, and ends
   with exit code 0 only when all are on.
3. The web app does not show this setting; it can be changed only with the script or through the API
   (`PUT /api/v1/schema-packages/{id}/validation/client`). Check at any time, without changing anything:
   `./deploy/Set-ManualReview.ps1 -Server https://<server> -CheckOnly`.

## Backup and restore
Back up these together, with the API stopped (or from snapshots taken at the same moment):

- the database (it also holds the SFTP and Email sources and the mailbox sign-ins);
- the document files (`Storage__RootPath`, or the bucket or container);
- the keys: `Integrations__SecretEncryptionKey`, `Audit__Integrity__Keys__*` when they are set, and the folder in `ApiIntake__DataProtectionKeysPath`.
  Keep them apart from the database backup: together they reveal every saved secret. Destination passwords can be read from the database backup
  alone, so protect it like a password.

PostgreSQL:

```bash
pg_dump -Fc -f boldidp.dump boldidp
createdb boldidp_restored && pg_restore --exit-on-error -d boldidp_restored boldidp.dump
```

On Windows the key ring is also protected by the Windows account of that computer. After a restore on **another**
computer, enter the SFTP passwords and keys and the API source signing secrets again, and sign in to the mailboxes again.

Start the API on the restored database, files and the **same** keys. Then sign in, open a document, and test a destination that has a password.

## Restart during processing
A document that was being processed when the server stopped shows "Processing" and is started again by itself **10 minutes** after its last
activity, also when only one server is used. Documents still waiting start at once. Nothing has to be uploaded again.
