# Requirements: Bold IDP as a .NET Library

**Document ID:** REQ-HOSTING-001
**Status:** Approved 2026-12-31 (D8 open)
**Date:** 2026-12-31
**Specification:** [SV-HOSTING](../../openspec/specs/platform/hosting-library/spec.md)

## 1. Need

The Syncfusion AI SDK team wants to build its own screens and use Bold IDP inside its own .NET application, without running the Docker server.

Today Bold IDP can only be used by running the server and calling its web API.

## 2. Words used here

| Word | Meaning |
|---|---|
| Shared core | The existing Bold IDP code that does the work: reading documents, reviews, exports, database, storage |
| Library | The new NuGet package, `BoldIdp.Hosting`. The team installs it and calls C# methods |
| Server | Today's Docker application. It stays |
| Team's app | The application the AI SDK team builds with the library |
| Caller | The user on whose behalf a call is made |

```
Docker server  ──►  Shared core  ◄──  BoldIdp.Hosting  ◄──  Team's app
   (web API)        (one copy)        (C# methods)
```

## 3. Requirements

### The package

- **R1** Only one NuGet package is published: `BoldIdp.Hosting`. It needs .NET 10 or later.
- **R2** Every server feature is available as a C# method. Nothing is left out because it is hard to convert. Items that only make sense in a browser are listed in the specification, with what replaces them.
- **R3** The server and the library use the same core code. No business rule is written twice.
- **R4** The library does not change the team's app. It adds no web pages, web addresses or sign-in rules to it.
- **R5** The package installs in an app that uses other versions of common libraries, such as MediatR.

### Users and login

- **R6** The library supports two ways to know the user. Each app picks one at start-up.

| | A. The app signs users in | B. Bold IDP signs users in |
|---|---|---|
| Users and passwords are kept in | the team's system | Bold IDP |
| The role is chosen by | the team's app | a Bold IDP administrator |
| Login page | the team's own | the team builds the page; the library checks the password |
| Good for | apps that already have users | apps with no login of their own |

- **R7** Every call that a user makes carries the caller. A call without one is refused; it is never treated as "allow everything".
- **R8** Permissions are the same as in the server, whichever way is chosen. A Manual Review Operator cannot change a schema in either.
- **R9** The history shows the real user who did each action.

### The Docker server stays the same

- **R10** The web API, permissions, database, storage, settings, Docker image and Bold IDP Client work as before. No change is needed in the client or in an existing deployment.

### Quality

- **R11** The library works on Windows and Linux, with PostgreSQL and SQL Server.
- **R12** The app does not start when a required setting is missing, and the message names the setting.
- **R13** Every public class and method has a description, and a sample app shows both login ways.

## 4. Scope

**Included:** all features in R2, both login ways, the server moved onto the same structure, tests, a sample app and a guide.

**Not included:**

- ready-made screens
- login with Microsoft or Google inside Bold IDP (way A covers this through the team's app)
- several organisations in one app
- fixing existing server defects, except those in section 6
- publishing to customers on nuget.org

## 5. Acceptance criteria

1. A new .NET 10 app installs one package, uploads an invoice, reviews it, approves it and exports it, without a running Bold IDP server.
2. The same invoice gives the same fields and values through the server and through the library.
3. Both login ways work, and each role can do exactly what it can do in the server.
4. The existing server tests pass, and the web API description is the same before and after.
5. The Docker image builds, starts and works with the current Bold IDP Client without changes.

The specification has the detailed checks.

## 6. Risks

| Risk | What we do |
|---|---|
| Permissions are checked in the web layer today. The library does not pass through it, so a method could be left open | One permission is set for every library method, and a test compares it with the server's list |
| Way A trusts the user and role the app sends. A mistake in the app gives wrong access | The guide says so clearly, and the sample shows the correct way |
| A user limited to some schemas could open other documents by ID in some calls (gap SG-06) | Fixed on 2026-12-31. A test calls every method with a document ID |
| Any signed-in user could read passwords typed into a destination (gap SG-20) | Was already fixed in the product. Tests confirm it |
| Moving the server onto the new structure could change its behaviour | Compare the API and answers before and after each step |
| Syncfusion licence terms for use inside another app are not confirmed | Product owner confirms before release |

## 7. Decisions

| # | Decision | Status |
|---|---|---|
| D1 | .NET 10 or later | Decided |
| D2 | The whole server is converted | Decided |
| D3 | One published package, `BoldIdp.Hosting` | Decided |
| D4 | Both login ways | Decided |
| D5 | The package is for internal teams first | Decided |
| D6 | MediatR is replaced by a small internal part, because version 11 crashed beside versions 12 and 14 in a test | Decided |
| D7 | Fix SG-06 and SG-20 before the first release. This changes server answers in those cases, which is an exception to R10 | Decided, done on 2026-12-31 |
| D8 | Syncfusion licence terms | **Open, product owner. Needed before release** |

## 8. Traceability

| Requirement | Specification section |
|---|---|
| R1, R5 | 1, 2 |
| R2 | 5, 6 |
| R3, R10 | 1, 8 |
| R4 | 2 |
| R6, R7, R8, R9 | 3, 4 |
| R11, R12 | 2, 7 |
| R13 | API Documentation Requirements |
