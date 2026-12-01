# CI Configuration Guide - Bold IDP Server (.NET)

## Overview

This document describes the Continuous Integration (CI) setup for the **Bold IDP Server**, a .NET-based backend service for Intelligent Document Processing.

## Project Information

- **Project Name**: Bold IDP Server
- **Technology Stack**: .NET 10, C#, ASP.NET Core
- **Repository**: https://gitea.syncfusion.com/bold/bold-idp-server
- **Solution File**: `BoldIdp.Server.sln`
- **Target Framework**: `net10.0`

## Architecture

### Project Structure

```
src/
├── BoldIdp.Api/              # ASP.NET Core API layer
├── BoldIdp.Application/      # Application services & CQRS
├── BoldIdp.BackgroundJobs/   # Async background job processing
├── BoldIdp.Contracts/        # Shared contracts & interfaces
├── BoldIdp.Domain/           # Domain models & entities
├── BoldIdp.Infrastructure/   # Data access & external services
└── BoldIdp.SharedKernel/     # Shared utilities & helpers

tests/
├── BoldIdp.Api.Tests/        # API integration tests
├── BoldIdp.Application.Tests/ # Application logic tests
└── BoldIdp.Infrastructure.Tests/ # Infrastructure tests
```

## CI Pipeline Stages

The Jenkins pipeline (`Jenkinsfile`) executes the following stages:

### 1. **Checkout**
   - Clones the repository and checks out the relevant branch
   - Uses Windows agent for .NET compilation

### 2. **Restore**
   - Restores NuGet dependencies
   - Command: `dotnet restore BoldIdp.Server.sln`
   - Downloads all required packages and dependencies

### 3. **Build**
   - Compiles the entire solution in Release mode
   - Command: `dotnet build BoldIdp.Server.sln --configuration Release --no-restore`
   - Produces:
     - IL assemblies (.dll files)
     - Package assemblies (NuGet packages if configured)
     - Debug symbols (.pdb files)

### 4. **Test**
   - Runs all unit and integration tests
   - Command: `dotnet test BoldIdp.Server.sln --configuration Release --no-build --logger "trx;LogFileName=test-results.trx"`
   - Generates:
     - TRX test results file for Jenkins integration
     - Coverage reports (if configured)
     - Failure details for debugging

### 5. **Code Analysis** (Optional)
   - Performs static code analysis
   - Can include:
     - Code formatting validation
     - StyleCop analyzer rules
     - Security scanning (optional)
   - Non-blocking stage (doesn't fail the build)

### 6. **Cleanup**
   - Cleans up workspace and temporary files
   - Prepares environment for next build

## Build Configuration

### .NET Configuration

From `Directory.Build.props`:

```xml
<Project>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <LangVersion>preview</LangVersion>
  </PropertyGroup>
</Project>
```

**Key Settings:**
- **Target Framework**: .NET 10.0 (latest)
- **Nullable Reference Types**: Enabled (strict null checking)
- **Implicit Usings**: Enabled (cleaner namespaces)
- **Language Version**: Preview (latest C# features)

## Key Technologies

### Backend Framework
- **ASP.NET Core**: Web API framework
- **Entity Framework Core**: ORM for data access
- **MediatR**: CQRS pattern implementation

### Testing
- **xUnit**: Unit testing framework
- **Moq**: Mocking library
- **FluentAssertions**: Assertion library

### Architecture Patterns
- **Domain-Driven Design (DDD)**
- **CQRS (Command Query Responsibility Segregation)**
- **Event-Driven Architecture**
- **Dependency Injection**

## Build Artifacts

### Generated Outputs

```
bin/Release/
├── net10.0/
│   ├── BoldIdp.Api.dll
│   ├── BoldIdp.Application.dll
│   ├── BoldIdp.Domain.dll
│   ├── BoldIdp.Infrastructure.dll
│   ├── BoldIdp.Contracts.dll
│   ├── BoldIdp.SharedKernel.dll
│   └── appsettings.json
└── ...
```

### Test Results
- Location: `test-results.trx`
- Format: Visual Studio Test Results (XML)
- Integration: Displayed in Jenkins test reports

## Development Commands

### Local Build

```bash
# Restore dependencies
dotnet restore

# Build solution
dotnet build BoldIdp.Server.sln

# Release build
dotnet build BoldIdp.Server.sln --configuration Release
```

### Testing

```bash
# Run all tests
dotnet test BoldIdp.Server.sln

# Run specific project tests
dotnet test src/BoldIdp.Application.Tests

# Run with coverage
dotnet test --collect:"XPlat Code Coverage"

# Watch mode (continuous testing)
dotnet watch --project src/BoldIdp.Api test
```

### Running the API

```bash
# Development
dotnet run --project src/BoldIdp.Api

# Release
dotnet run --project src/BoldIdp.Api --configuration Release

# Watch mode
dotnet watch --project src/BoldIdp.Api run
```

## Security & Best Practices

### Security Implementation
- **Tenant Isolation**: Multi-tenant data segregation
- **Authorization**: Role-based access control (RBAC)
- **Authentication**: JWT Bearer tokens
- **Data Validation**: Input validation at API boundaries
- **Audit Trails**: Event logging for sensitive operations

### Code Quality
- **Type Safety**: Full nullable reference type checking
- **CQRS Pattern**: Clear separation of concerns
- **Dependency Injection**: Loose coupling between layers
- **Error Handling**: Centralized exception handling
- **Logging**: Structured logging with Serilog

### Database Patterns
- **Entity Framework Core**: Migrations for schema versioning
- **Unit of Work**: Transaction management
- **Repository Pattern**: Data access abstraction
- **Event Sourcing**: Optional event-driven persistence

## Deployment Considerations

### API Endpoints
- Base URL: Configured via `appsettings.json`
- Health Checks: `/health` endpoint
- Swagger/OpenAPI: `/swagger/ui` (development)

### Configuration
- **appsettings.json**: Default settings
- **appsettings.{Environment}.json**: Environment-specific overrides
- **Environment Variables**: Sensitive data (secrets)
- **Key Vault**: Azure Key Vault for production secrets

### Connection Strings
- Database: Configured via `ConnectionStrings:DefaultConnection`
- Managed via environment variables in CI/CD

## Troubleshooting

### Build Failures

**Issue:** `dotnet restore` fails
- **Cause:** NuGet source unavailable or package not found
- **Solution:** Check NuGet.config, verify internet connectivity

**Issue:** Compilation errors
- **Cause:** Incompatible .NET SDK or version mismatch
- **Solution:** Verify SDK version with `dotnet --version`

**Issue:** Assembly not found errors
- **Cause:** Missing project references or circular dependencies
- **Solution:** Check project file references and rebuild

### Test Failures

**Issue:** Tests fail locally but pass in CI
- **Cause:** Environment differences or data state issues
- **Solution:** Run tests in Release mode, check configuration

**Issue:** Timeout during test execution
- **Cause:** Long-running tests or deadlocks
- **Solution:** Increase timeout, optimize test queries

## Performance Optimization

### Build Optimization
- Use `--no-restore` when dependencies are already restored
- Use `--no-build` for test-only runs after successful build
- Cache NuGet packages between builds

### Runtime Optimization
- Release mode compilation (applied in CI)
- Tiered compilation (enabled by default in .NET 10)
- ReadyToRun (RyJIT) compilation for faster startup

## Monitoring & Observability

### Logging
- Structured logging with correlation IDs
- Separate logs for API, application, and infrastructure
- Levels: Verbose, Debug, Information, Warning, Error, Fatal

### Metrics
- Request processing time
- Database query performance
- Background job execution time
- Error rates and exceptions

### Health Checks
- Liveness probe: Service is running
- Readiness probe: Service is ready to accept requests
- Dependency checks: Database, external services

## Integration with CI/CD Pipeline

### Trigger Points
- Commit to any branch: Runs full pipeline
- Protected branches (main, develop): Triggers downstream jobs
- Pull requests: Runs tests without publishing

### Artifacts Retention
- Build logs: 30 days
- Test results: 90 days
- Code coverage reports: 30 days

## Reference Architecture

This configuration follows patterns from:
- **ej2-pdfviewer-server**: .NET backend reference
- **Bold IDP**: React frontend integration
- **Clean Architecture**: Separation of concerns
- **Domain-Driven Design**: Business logic modeling

## Future Enhancements

Potential improvements:
- [ ] Docker containerization and registry push
- [ ] Code coverage tracking and thresholds
- [ ] Performance benchmarking suite
- [ ] API documentation generation (OpenAPI/Swagger)
- [ ] Security scanning (SAST)
- [ ] Dependency vulnerability scanning
- [ ] Database migration automation
- [ ] Load testing in CI
- [ ] Chaos engineering tests
- [ ] Contract testing with frontend

## Related Documentation

- [.NET 10 Documentation](https://learn.microsoft.com/en-us/dotnet/)
- [ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/)
- [Entity Framework Core](https://learn.microsoft.com/en-us/ef/core/)
- [xUnit.net Testing](https://xunit.net/)
- [MediatR Library](https://github.com/jbogard/MediatR)
- [Clean Architecture](https://blog.cleancoder.com/uncle-bob/2012/08/13/the-clean-architecture.html)

---

**Last Updated:** 2024
**Maintained By:** Bold IDP Server Team
