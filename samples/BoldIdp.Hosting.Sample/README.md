# Sample: Bold IDP inside another app

A small web app with its own page. It installs one package, `BoldIdp.Hosting`, and needs no Bold IDP server. New to the library? Read the [guide](../../docs/guides/Hosting-Library-Guide.md) first.

## Run it

You need the .NET 10 SDK. In the folder `IDPServer`:

1. Make the package. Skip this if you got the package file: put it into `artifacts/packages`.

   ```powershell
   dotnet pack src/BoldIdp.Hosting -c Release -o artifacts/packages
   ```

2. Start the app:

   ```powershell
   dotnet run --project samples/BoldIdp.Hosting.Sample
   ```

3. Open http://localhost:5080 and try it:
   - Sign in as **Ravi** and upload `sample-files/invoice.pdf`. Sign out.
   - Sign in as **Priya** and press Refresh. Open the review and fill in the two red fields.
   - Approve it and download the data.

## Let Bold IDP sign users in

Start it with this command instead, with your own email and password:

```powershell
dotnet run --project samples/BoldIdp.Hosting.Sample -- --SignIn BoldIdp --FirstAdmin:Name Admin --FirstAdmin:Email admin@example.com --FirstAdmin:Password "your password"
```

## Use a database

Without a database nothing is kept after a restart. In the folder of the sample, save these three values outside the code. The guide shows how to make the key.

```powershell
dotnet user-secrets set "BoldIdp:DatabaseProvider" "PostgreSql"
```

```powershell
dotnet user-secrets set "BoldIdp:ConnectionString" "Host=localhost;Database=my_app_bold_idp;Username=<user>;Password=<password>"
```

```powershell
dotnet user-secrets set "BoldIdp:Key" "..."
```

For SQL Server, use `SqlServer` and a SQL Server connection string.

## Where to look in the code

| In `Program.cs` | Shows |
|---|---|
| `AddBoldIdp(...)` | All settings |
| `BoldIdpException` | Turning errors into answers for your page |
| `Caller(...)` | The one place that differs between the two sign-in ways |
| `/api/documents`, `/api/reviews` | Upload, status, review, approve, download |

## Good to know

- Choosing a user without a password is for the demo only. A real app uses its own sign-in there.
- Without a Syncfusion license key (`Syncfusion:LicenseKey`), read text can carry trial banners.
