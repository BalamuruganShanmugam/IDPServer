# Deploying Bold IDP Server with Docker

```bash
docker build -t boldidp-api .
```

All settings come from environment variables. Use `__` in place of `:` (`Database:Provider` becomes `Database__Provider`).
The image ships `appsettings.json` defaults; `appsettings.Development.json` is not included.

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
| `Integrations__SecretEncryptionKey` | 32-byte key, base64 (`openssl rand -base64 32`). Encrypts saved secrets: integration passwords, Environment Variables and the AI API key. **Set it on every server that stores real secrets, and back it up.** If it is not set, a fixed development key from the source code is used. If it changes or is lost, every saved secret must be entered again. |

AI settings (provider, model, API key) are set only in the app, under Admin > AI. There are no environment variables for them.

## Other settings
- `Syncfusion__LicenseKey`
- `Audit__Integrity__ActiveKeyId` and `Audit__Integrity__Keys__<id>`
- `Cors__AllowedOrigins__0` (only if the web app is on a different origin)

## Example
```bash
docker run -d --name api -p 8080:8080 \
  -e Database__Provider=PostgreSql \
  -e "Database__ConnectionString=Host=db;Database=boldidp;Username=...;Password=..." \
  -e Storage__Provider=Local \
  -v boldidp-files:/var/lib/boldidp/files \
  boldidp-api
```

Health endpoints: `/health/live`, `/health/ready`, `/health/details`.
