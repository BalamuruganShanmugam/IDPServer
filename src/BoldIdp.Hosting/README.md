# BoldIdp.Hosting

Bold IDP inside your own .NET 10 app: upload, read, review, approve and export documents with C# methods. No Bold IDP server is needed. You build the pages.

**Preview, for internal teams only.** Tested on Windows with PostgreSQL and SQL Server. Not tested on Linux yet, and not usable together with MediatR 12 or newer.

## Start

```csharp
using BoldIdp.Hosting;

builder.Services.AddBoldIdp(o =>
{
    o.SignIn = BoldIdpSignIn.App;              // your app signs users in; or BoldIdp
    o.DatabaseProvider = "PostgreSql";         // or "SqlServer"; "InMemory" only for trying, in Development
    o.ConnectionString = builder.Configuration["BoldIdp:ConnectionString"];
    o.StorageRootPath = builder.Configuration["BoldIdp:Files"];
    o.SecretEncryptionKey = builder.Configuration["BoldIdp:Key"]; // 32 random bytes as base64; keep it, never change it
});
```

## Use

```csharp
app.MapGet("/documents/{id:guid}", async (Guid id, IBoldIdpClient idp) =>
{
    // Take the ID, name and role from your own sign-in.
    var caller = BoldIdpCaller.FromApp(userId, userName, [BoldIdpRole.DocumentProcessor()]);
    return await idp.Documents.GetFieldsAsync(caller, id);
});
```

Every method has a description in your editor. The full guide, `Hosting-Library-Guide.md`, and a sample app come from the Bold IDP team.
