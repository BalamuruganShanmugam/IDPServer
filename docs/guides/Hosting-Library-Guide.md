# Bold IDP in your own app: a simple guide

This guide is for a team that builds its own .NET app and pages, and wants Bold IDP to read documents behind them.

**In one sentence:** you install one package, `BoldIdp.Hosting`, and call C# methods. You do not need a Bold IDP server.

```
Your page  ->  your app  ->  BoldIdp.Hosting  ->  your Bold IDP database and files
(you build)    (you build)   (this package)       (one database only for this app)
```

| Part | Who makes it |
|---|---|
| Pages, buttons, design | You |
| Your app's web addresses | You |
| Reading documents, review rules, exports, history | The package |

**Contents:** [1 What you need](#1-what-you-need) · [2 Get the package](#2-get-the-package) · [3 Your first document](#3-your-first-document) · [4 Who is calling](#4-who-is-calling) · [5 Everyday work](#5-everyday-work) · [6 When something goes wrong](#6-when-something-goes-wrong) · [7 Real use](#7-from-trying-to-real-use) · [8 Common problems](#8-common-problems) · [9 Not ready yet](#9-not-ready-yet)

## 1. What you need

- The .NET 10 SDK, or a newer one
- The package file `BoldIdp.Hosting.0.2.0-preview.nupkg` from the Bold IDP team
- Internet access to nuget.org the first time, for the other packages it uses
- For real use only: a PostgreSQL or SQL Server database

## 2. Get the package

Make a new web app. The commands are for PowerShell.

```powershell
dotnet new web -n MyApp -f net10.0
```

```powershell
cd MyApp
```

Make a folder `packages` in `MyApp` and put the package file into it. Then add a file `nuget.config` in `MyApp`:

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="bold-idp" value="packages" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <!-- BoldIdp packages may only come from your folder, never from a package with the same name on nuget.org. -->
    <packageSource key="bold-idp"><package pattern="BoldIdp.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
```

Install it:

```powershell
dotnet add package BoldIdp.Hosting --version 0.2.0-preview
```

## 3. Your first document

Copy an invoice into `MyApp` and name it `invoice.pdf`. The sample app has one: `samples/BoldIdp.Hosting.Sample/sample-files/invoice.pdf`.

Replace everything in `Program.cs` with this:

```csharp
using System.Security.Cryptography;
using BoldIdp.Hosting;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddBoldIdp(o =>
{
    o.SignIn = BoldIdpSignIn.App;              // your app knows who the user is
    o.DatabaseProvider = "InMemory";           // only for trying: everything is gone when the app stops
    o.StorageRootPath = "App_Data/files";      // where uploaded files are kept
    o.SecretEncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
});

var app = builder.Build();

app.MapGet("/", async (IBoldIdpClient idp) =>
{
    // Who is calling. Here always the same person; section 4 shows the real way.
    var caller = BoldIdpCaller.FromApp(Guid.Parse("5b0b6a54-7a53-4c0e-9d5a-0d6c3f0e1a01"), "Ravi", [BoldIdpRole.TenantAdmin()]);

    // 1. Upload.
    var content = await File.ReadAllBytesAsync("invoice.pdf");
    var uploaded = await idp.Documents.UploadAsync(caller, "invoice.pdf", "application/pdf", content);

    // 2. Wait until it is read. This happens in the background.
    string status;
    do
    {
        await Task.Delay(500);
        status = (await idp.Documents.GetStatusAsync(caller, uploaded.DocumentId)).DocumentStatus;
    }
    while (status is "Uploaded" or "Queued" or "Processing");

    // 3. Show what was read.
    var result = await idp.Documents.GetFieldsAsync(caller, uploaded.DocumentId);
    return new { status, fields = result.Fields.ToDictionary(f => f.FieldName, f => f.FieldValue) };
});

app.Run();
```

Start it, then open http://localhost:5080 in your browser:

```powershell
dotnet run --urls http://localhost:5080
```

The first time this can take up to a minute. Then you see the values, for example `"InvoiceNumber":"INV-1001"`. The status `ReviewRequired` means that a person must check the document, because two values are missing in this invoice.

Two folders appear in `MyApp`: `App_Data` has the uploaded files, and `storage` has a copy of what was read (only in Development, to help you find problems). Both contain real document data, so keep them out of git.

**Want to see a small app with a page?** Run the [sample app](../../samples/BoldIdp.Hosting.Sample/README.md). It has a sign-in, an upload, a review page and a download.

## 4. Who is calling

Almost every method wants a **caller** first: the person who does it. Bold IDP uses the caller for two things:

- It checks what this person may do.
- It writes the name into the history.

There are two ways. You choose one in `o.SignIn`, for the whole app.

| | Way A: `BoldIdpSignIn.App` | Way B: `BoldIdpSignIn.BoldIdp` |
|---|---|---|
| Who checks the password? | Your app | Bold IDP |
| Where are the users? | In your app | In Bold IDP's database |
| Who gives the roles? | Your app | An administrator, with `idp.Users` |
| Good when | You already have users or a company sign-in | You have no user system yet |

### Way A: your app signs users in

Your app knows the user. You tell Bold IDP the ID, the name and the role:

```csharp
// userId, userName and roleName come from your own sign-in, never from the browser.
var caller = BoldIdpCaller.FromApp(userId, userName, [BoldIdpRole.Parse(roleName)]);
```

- The ID is a GUID and must always be the same for the same person.
- Bold IDP believes what you say here. A user who can change these values can do everything.

### Way B: Bold IDP signs users in

```csharp
// 1. Log in, and keep the token, for example in a secure cookie.
var login = await idp.Auth.LoginAsync(email, password, clientIpAddress);
var token = login.AccessToken;

// 2. On every later request, make the caller from the token.
var caller = BoldIdpCaller.FromSession(token);
```

- The first administrator comes from three settings: `o.Settings["Identity:BootstrapAdmin:Name"]`, `...:Email` and `...:Password`.
- Set `o.Settings["App:PublicUrl"]` to your app's address. Invitation emails point to `/accept-invitation?token=...` and password emails to `/reset-password?token=...` there. **You build these two pages.** They call `idp.Auth.AcceptInvitationAsync` and `idp.Auth.ResetPasswordAsync`.

### The five roles

| Role name | May do |
|---|---|
| `TenantAdmin` | Everything |
| `SchemaDesigner` | Change document types and fields (schemas) and integrations, see analytics |
| `DocumentProcessor` | Upload documents, change the document type |
| `ManualReviewOperator` | Review, approve and reject |
| `ProcessingSupervisor` | The same as the review operator, and also give reviews to people, see review history and analytics |

The last three can be limited to some schemas, for example `BoldIdpRole.ManualReviewOperator("invoice-package-id")`. You find the IDs with `idp.Schemas.ListAsync`. For such a person, a document of another schema does not exist: every method answers "not found". This also happens to a file they uploaded themselves when it turns out to be of another type.

## 5. Everyday work

In your own code, get `IBoldIdpClient idp` as a parameter or in a constructor. It has a group for each area: type `idp.` and your editor shows them all. Every method has a description.

### Review and approve

```csharp
// 1. Show the list.
var waiting = await idp.Reviews.ListAsync(caller, new ReviewFilter { Status = ["NeedsReview"] });
var reviewId = waiting.Items[0].ReviewId;

// 2. A person opens one. From now on, nobody else can change it.
var opened = await idp.Reviews.LockAsync(caller, reviewId);
var review = await idp.Reviews.GetAsync(caller, reviewId);   // review.Fields: show them on your page

// 3. While the page is open, call this about every 30 seconds.
await idp.Reviews.KeepLockAsync(caller, reviewId, opened.SessionId!.Value, opened.LockGeneration!.Value);

// 4. Save what the person typed. "typed" holds the value for each field name.
var saved = await idp.Reviews.SaveDraftAsync(caller, reviewId, new SaveReviewDraft
{
    RowVersion = opened.RowVersion,
    SessionId = opened.SessionId,
    LockGeneration = opened.LockGeneration,
    Fields = [.. review.Fields.Select(f => new ModifiedFieldDto(f.FieldId, typed.GetValueOrDefault(f.FieldName, f.FieldValue)))]
});

// 5. Approve. This works only when all needed fields have a value.
await idp.Reviews.ApproveAsync(caller, reviewId, new ApproveReview
{
    RowVersion = saved.RowVersion,
    SessionId = opened.SessionId,
    LockGeneration = opened.LockGeneration
});
```

`ModifiedFieldDto` needs `using BoldIdp.Application.Reviews.Contracts;`.

If the person closes the page without finishing, call `idp.Reviews.UnlockAsync(caller, reviewId, opened.SessionId)`. To reject, use `RejectAsync` with a `Reason` **and** `Notes`.

### Get the data

```csharp
var file = await idp.Documents.ExportDataAsync(caller, documentId, "json");   // or "csv", "xml", "xlsx"
// file.Content, file.ContentType, file.FileName
```

### Send the data to another system by itself

Make a destination once. After that, every approved document is sent there.

```csharp
// The secret is saved encrypted under a name, so it is not in the destination itself.
await idp.EnvironmentVariables.SaveAsync(admin, "ERP_TOKEN", erpToken);

await idp.Destinations.CreateAsync(admin, new CreateIntegrationDestinationRequest
{
    Name = "Accounting",
    DestinationType = "RESTWebhook",           // or "SqlDatabase", "SFTP"
    AuthMethod = "BearerToken",
    CredentialRef = "EnvironmentVariable",
    CredentialPath = "",
    DeliveryMode = "OnApproval",
    ConfigurationJson = """{"url":"https://erp.example.com/invoices","method":"POST","format":"JSON","authType":"Bearer Token","secret":"env:ERP_TOKEN"}"""
});
```

`CreateIntegrationDestinationRequest` needs `using BoldIdp.Application.Contracts.Integrations;`. Put your own address in `url`: `CreateAsync` calls it once with the token to see that it answers, and refuses it if it does not. Addresses inside your own network, such as `127.0.0.1`, are refused too.

### All groups

| Group | For |
|---|---|
| `Documents`, `Reviews`, `Exports` | The daily work |
| `Destinations`, `EnvironmentVariables` | Where approved data goes, and the secrets for it |
| `EmailSources`, `FolderSources`, `SftpSources`, `ApiSources`, `OtherSources` | Where documents come from without an upload |
| `Schemas` | Document types and their fields |
| `Ai` | An AI service, if you want one |
| `Monitoring`, `AdminAudit`, `Health` | Numbers, administrator actions, is everything running |
| `Auth`, `Users` | Only for way B |

## 6. When something goes wrong

The library throws an error with a clear message. All of them are a `BoldIdpException`.

| Error | Meaning | Good answer of your app |
|---|---|---|
| `BoldIdpSignInRequiredException` | Not signed in, or the session has ended | 401 |
| `BoldIdpForbiddenException` | The role does not allow this | 403 |
| `BoldIdpNotFoundException` | Not there, or not visible for this person | 404 |
| `BoldIdpConflictException` | Someone else changed it first. Load it again | 409 |
| `BoldIdpLockedException` | Another person has the review open | 423 |
| `BoldIdpValidationException` | A value is wrong. `Errors` says which one | 400 |
| `BoldIdpTooManyAttemptsException` | Too many sign-in attempts. Wait a minute | 429 |
| `BoldIdpNotAvailableException` | The method belongs to the other sign-in way | Fix your code |

You need this only once in your app. Copy it from `Program.cs` of the sample app, below the line "Bold IDP's errors as this app's answers".

## 7. From trying to real use

`InMemory` works only in Development. For real use, change the settings:

```csharp
builder.Services.AddBoldIdp(o =>
{
    o.SignIn = BoldIdpSignIn.App;
    o.DatabaseProvider = "PostgreSql";                                     // or "SqlServer"
    o.ConnectionString = builder.Configuration["BoldIdp:ConnectionString"];
    o.StorageRootPath = builder.Configuration["BoldIdp:Files"];            // a folder that is kept and backed up
    o.SecretEncryptionKey = builder.Configuration["BoldIdp:Key"];
    o.Settings["ApiIntake:DataProtectionKeysPath"] = builder.Configuration["BoldIdp:Keys"]; // also kept and backed up
    o.Settings["Syncfusion:LicenseKey"] = builder.Configuration["Syncfusion:LicenseKey"];
});
```

Make the key **once** and keep it:

```powershell
$b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b)
```

**Checklist**

- [ ] The database is only for this app. Do not use the database of a running Bold IDP server. The tables are made at the first start; the database user must be allowed to do that.
- [ ] Passwords and the key are not in the code. Use environment variables or a secret store. On your own computer, use `dotnet user-secrets`.
- [ ] The key is stored in a second safe place. **If it is lost, saved passwords cannot be read and old review history cannot be exported.**
- [ ] The database, the files folder and the keys folder are backed up together.
- [ ] A Syncfusion license key is set. Without it, read text can contain trial text.
- [ ] Only **one** copy of your app runs. Several copies at the same time are not tested.
- [ ] Your app stays running. Documents are read inside it; when it stops, the work goes on after the next start.
- [ ] Your upload limit fits. Bold IDP takes PDF, PNG and JPEG up to 50 MB, but a .NET web app stops a request at about 28.6 MB until you raise its limit.

**Other settings.** `o.Settings["Name"]` takes any setting of the Bold IDP server, with the same name. Useful ones:

| Setting | For |
|---|---|
| `App:PublicUrl` | Your app's address, for links in emails and for mailbox sign-in |
| `Email:Host`, `Email:Port`, `Email:Username`, `Email:Password` | Sending invitation and password emails |
| `Processing:Workers` | How many documents are read at the same time |

Files can also be kept in `S3`, `AzureBlob` or `GoogleCloudStorage`: set `o.StorageProvider`, and the settings below `Storage:`.

**On Linux** (not tested yet, see section 9) install these first: `libfontconfig1 libfreetype6 libgdiplus liblept5 libtesseract5`. The Bold IDP [Dockerfile](../../Dockerfile) shows all steps.

## 8. Common problems

| You see | Do this |
|---|---|
| `Bold IDP cannot start: BoldIdpOptions.… is missing or wrong` | The message names the setting. Set it in `AddBoldIdp` |
| `InMemory loses all data at a restart and is allowed only in the Development environment` | Use a database. Only for trying: set the environment variable `ASPNETCORE_ENVIRONMENT` to `Development` |
| `Unable to find package BoldIdp.Hosting` | The package file is not in the folder that `nuget.config` names |
| `No service for type … IBoldIdpClient` | `AddBoldIdp` is missing in `Program.cs` |
| `Connection failed: The configured REST API endpoint is invalid or unreachable` | The address of the new destination does not answer. Check `url` and the token |
| The status stays `Queued` | The app was stopped, or many documents are waiting |
| A new package with the same version changes nothing | NuGet keeps old copies. Delete the folder `boldidp.hosting` in the place that `dotnet nuget locals global-packages --list` shows |

## 9. Not ready yet

This is a **preview for internal teams**. Please know this before you plan a release:

- **Linux and Docker are not tested.** Windows is, with PostgreSQL and SQL Server.
- **MediatR 12 or newer** cannot be used in the same app. This will be solved later.
- **Method names can still change** until version 1.0.
- **The Syncfusion licence terms** for use inside another app are not decided yet.
