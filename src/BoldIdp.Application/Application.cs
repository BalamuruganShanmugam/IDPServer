using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using BoldIdp.Application.Documents;
using BoldIdp.Application.Processing;

namespace BoldIdp.Application;

public sealed class AssemblyReference
{
}

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddMediatR(typeof(AssemblyReference).Assembly);
        services.AddValidatorsFromAssemblyContaining<AssemblyReference>();
        services.AddOptions<BoldIdp.Application.SchemaPackages.SchemaPackageValidationOptions>().BindConfiguration(BoldIdp.Application.SchemaPackages.SchemaPackageValidationOptions.SectionName);
        services.AddSingleton<BoldIdp.Application.SchemaPackages.SystemSchemaPackageLibrary>();
        // The built-in library: what the package registry seeds itself from.
        services.AddSingleton<BoldIdp.Application.SchemaPackages.ISchemaPackageSource>(sp => sp.GetRequiredService<BoldIdp.Application.SchemaPackages.SystemSchemaPackageLibrary>());
        // FR-7D.10: classification and schema resolution use every enabled package in the registry, custom ones included.
        services.AddSingleton<BoldIdp.Application.SchemaPackages.ActiveSchemaPackageSource>(sp => new BoldIdp.Application.SchemaPackages.ActiveSchemaPackageSource(
            sp.GetRequiredService<BoldIdp.Application.SchemaPackages.SystemSchemaPackageLibrary>(), sp.GetService<BoldIdp.Application.SchemaPackages.ISchemaPackageRepository>()));
        services.AddSingleton<BoldIdp.Application.SchemaPackages.ISchemaPackageValidator, BoldIdp.Application.SchemaPackages.SchemaPackageValidator>();
        services.AddSingleton(TimeProvider.System);
        services.AddOptions<BoldIdp.Application.Monitoring.MonitoringOptions>().BindConfiguration(BoldIdp.Application.Monitoring.MonitoringOptions.SectionName);
        services.TryAddSingleton<BoldIdp.Application.Monitoring.IMonitoringReadStore, BoldIdp.Application.Monitoring.RepositoryMonitoringReadStore>();
        services.AddOptions<BoldIdp.Application.Processing.ClassificationOptions>().BindConfiguration(BoldIdp.Application.Processing.ClassificationOptions.SectionName).ValidateOnStart();
        services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<BoldIdp.Application.Processing.ClassificationOptions>, BoldIdp.Application.Processing.ClassificationOptionsValidator>();
        services.AddSingleton<BoldIdp.Application.Processing.IClassificationEngine>(sp => Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<BoldIdp.Application.Processing.RuleBasedClassificationEngine>(sp, sp.GetRequiredService<BoldIdp.Application.SchemaPackages.ActiveSchemaPackageSource>()));
        services.AddSingleton<BoldIdp.Application.Processing.SmartTypeFallbackClassifier>(sp => new BoldIdp.Application.Processing.SmartTypeFallbackClassifier(sp.GetRequiredService<BoldIdp.Application.SchemaPackages.ActiveSchemaPackageSource>(), sp.GetRequiredService<BoldIdp.Application.Processing.ISmartDocumentTypeDetector>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<BoldIdp.Application.Processing.ISchemaMatchEngine>(sp => new BoldIdp.Application.Processing.StaticSchemaMatchEngine(sp.GetRequiredService<BoldIdp.Application.SchemaPackages.ActiveSchemaPackageSource>()));
        services.AddSingleton<BoldIdp.Application.Processing.ISchemaResolver, BoldIdp.Application.Processing.DocumentSchemaResolver>();
        services.AddSingleton<BoldIdp.Application.SchemaPackages.IPackageIdGenerator, BoldIdp.Application.SchemaPackages.GuidPackageIdGenerator>();
        services.TryAddSingleton<BoldIdp.Application.SchemaPackages.Catalog.ISchemaAdministrationState, BoldIdp.Application.SchemaPackages.Catalog.SchemaAdministrationState>();
        services.AddSingleton<BoldIdp.Application.SchemaPackages.ISchemaPackageFactory, BoldIdp.Application.SchemaPackages.SchemaPackageFactory>();
        services.AddSingleton<BoldIdp.Application.ITenantProvider, BoldIdp.Application.DefaultTenantProvider>();
        services.AddScoped<BoldIdp.Application.Reviews.Authorization.ReviewTenantGuard>();
        services.AddSingleton(sp =>
        {
            var options = new BoldIdp.Application.Reviews.Locking.ReviewLockOptions();
            var config = sp.GetService<Microsoft.Extensions.Configuration.IConfiguration>();
            if (config is not null)
            {
                Microsoft.Extensions.Configuration.ConfigurationBinder.Bind(config.GetSection("Review:Lock"), options);
                if (config.GetSection("Review:Lock:DurationMinutes").Value is not null && sp.GetService<Microsoft.Extensions.Logging.ILoggerFactory>() is { } loggers)
                {
                    Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(loggers.CreateLogger("ReviewLockOptions"),
                        "Review:Lock:DurationMinutes is retired and ignored. Use Review:Lock:LeaseSeconds (default 90) and the heartbeat settings instead.");
                }
            }
            var problems = options.Validate();
            if (problems.Count > 0)
            {
                throw new InvalidOperationException("Invalid Review:Lock settings: " + string.Join(" ", problems));
            }

            return options;
        });
        services.AddHostedService<BoldIdp.Application.Reviews.Locking.ReviewLockExpiryService>();
        services.AddOptions<BoldIdp.Application.Reviews.Audit.AuditRetentionOptions>().BindConfiguration(BoldIdp.Application.Reviews.Audit.AuditRetentionOptions.SectionName).ValidateOnStart();
        services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<BoldIdp.Application.Reviews.Audit.AuditRetentionOptions>, BoldIdp.Application.Reviews.Audit.AuditRetentionOptionsValidator>();
        services.AddOptions<BoldIdp.Application.Reviews.Audit.AuditIntegrityOptions>().BindConfiguration(BoldIdp.Application.Reviews.Audit.AuditIntegrityOptions.SectionName).ValidateOnStart();
        services.AddSingleton<Microsoft.Extensions.Options.IPostConfigureOptions<BoldIdp.Application.Reviews.Audit.AuditIntegrityOptions>, BoldIdp.Application.Reviews.Audit.AuditIntegrityDerivedKey>();
        services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<BoldIdp.Application.Reviews.Audit.AuditIntegrityOptions>, BoldIdp.Application.Reviews.Audit.AuditIntegrityOptionsValidator>();
        services.AddOptions<BoldIdp.Application.MetadataBackfillOptions>().BindConfiguration(BoldIdp.Application.MetadataBackfillOptions.SectionName).ValidateOnStart();
        services.AddSingleton<BoldIdp.Application.Reviews.Audit.IAuditRetentionPolicy, BoldIdp.Application.Reviews.Audit.AuditRetentionPolicy>();
        services.AddSingleton<BoldIdp.Application.Reviews.Audit.IAuditIntegrityService, BoldIdp.Application.Reviews.Audit.AuditIntegrityService>();
        services.AddScoped<BoldIdp.Application.Reviews.Audit.ReviewEventDrain>();
        services.AddScoped<BoldIdp.Application.Reviews.Locking.ReviewLockService>();
        services.AddSingleton<BoldIdp.Application.Reviews.Authorization.IReviewPrincipalResolver, BoldIdp.Application.Reviews.Authorization.ReviewPrincipalResolver>();
        services.AddTransient<IReviewWorkspaceService, ReviewWorkspaceService>();
        services.AddScoped<BoldIdp.Application.Exports.IExportMappingResolver, BoldIdp.Application.Exports.ExportMappingResolver>();
        services.AddSingleton<BoldIdp.Application.Exports.IPayloadBuilder, BoldIdp.Application.Exports.PayloadBuilder>();
        services.AddScoped<BoldIdp.Application.Exports.CreateExportJobHandler>();
        services.AddScoped<BoldIdp.Application.Exports.DocumentDataExport>();
        services.AddScoped<BoldIdp.Application.Documents.DocumentHistoryExport>();
        services.AddScoped<BoldIdp.Application.SchemaPackages.SchemaChangeService>();
        services.AddScoped<BoldIdp.Application.SchemaPackages.Catalog.SchemaPackageEditor>();
        services.AddScoped<BoldIdp.Application.Processing.DocumentReprocessService>();
        services.AddScoped<BoldIdp.Application.Processing.DocumentDeleteService>();
        services.AddOptions<BoldIdp.Application.Exports.ExportSchedulerOptions>().BindConfiguration(BoldIdp.Application.Exports.ExportSchedulerOptions.SectionName);
        services.AddScoped<BoldIdp.Application.Exports.ExportExecutor>();
        services.AddScoped<BoldIdp.Application.Exports.ExportScheduler>();
        services.AddScoped<BoldIdp.Application.Exports.ManualRetryService>();
        services.AddScoped<BoldIdp.Application.Exports.ExportQueryService>();
        services.AddScoped<BoldIdp.Application.Exports.DestinationRemovalService>();
        services.AddScoped<BoldIdp.Application.Exports.DocumentExportStatuses>();
        services.AddScoped<BoldIdp.Application.Exports.ApprovedDocuments>();
        services.AddScoped<BoldIdp.Application.Exports.ExportMonitor>();
        services.AddHostedService<BoldIdp.Application.Exports.ExportSchedulerHostedService>();
        services.AddScoped<BoldIdp.Application.Reviews.Audit.ReviewEventProcessor>();
        services.AddSingleton<BoldIdp.Application.Reviews.Audit.IReviewEventRetryPolicy, BoldIdp.Application.Reviews.Audit.DefaultReviewEventRetryPolicy>();
        services.AddSingleton<BoldIdp.Application.Reviews.Audit.ReviewEventRetryOptions>();
        services.AddScoped<BoldIdp.Application.Reviews.Audit.ReviewFailedEventRetrier>();
        services.AddHostedService<BoldIdp.Application.Reviews.Audit.ReviewFailedEventRetryHostedService>();
        services.AddHostedService<BoldIdp.Application.Reviews.Audit.ReviewEventConsumerHostedService>();
        services.AddSingleton<BoldIdp.Application.Reviews.Creation.IReviewRecordService, BoldIdp.Application.Reviews.Creation.ReviewRecordService>();
        services.AddScoped<BoldIdp.Application.Reviews.Creation.ReviewBackfillService>();
        services.AddHostedService<BoldIdp.Application.Reviews.Creation.ReviewBackfillHostedService>();
        services.AddScoped<BoldIdp.Application.MetadataBackfillService>();
        services.AddHostedService<BoldIdp.Application.MetadataBackfillHostedService>();
        services.AddSingleton<BoldIdp.Application.Processing.ProcessingWorkerState>();
        services.AddOptions<BoldIdp.Application.Processing.ProcessingOptions>().BindConfiguration(BoldIdp.Application.Processing.ProcessingOptions.SectionName);
        services.AddSingleton<BackgroundDocumentProcessor>();
        services.AddHostedService(sp => sp.GetRequiredService<BackgroundDocumentProcessor>());
        services.AddOptions<BoldIdp.Application.Processing.RematchOptions>().BindConfiguration(BoldIdp.Application.Processing.RematchOptions.SectionName);
        services.AddHostedService<BoldIdp.Application.Processing.RematchWorker>();
        services.AddOptions<BoldIdp.Application.EmailIntake.EmailIntakeOptions>().BindConfiguration(BoldIdp.Application.EmailIntake.EmailIntakeOptions.SectionName);
        services.AddScoped<BoldIdp.Application.EmailIntake.IEmailAttachmentImporter, BoldIdp.Application.EmailIntake.MediatorEmailAttachmentImporter>();
        services.AddScoped<BoldIdp.Application.EmailIntake.IEmailIntakeService, BoldIdp.Application.EmailIntake.EmailIntakeService>();
        services.AddHostedService<BoldIdp.Application.EmailIntake.EmailIntakeHostedService>();
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(BoldIdp.Application.Reviews.Authorization.ReviewScopeBehavior<,>));
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(BoldIdp.Application.Reviews.Authorization.DocumentScopeBehavior<,>));
        BoldIdp.Application.Identity.IdentityApplicationRegistration.AddIdentityApplication(services);
        BoldIdp.Application.EmailIntake.EmailIntakeApplicationRegistration.AddEmailIntakeApplication(services);
        BoldIdp.Application.ApiIntake.ApiIntakeApplicationRegistration.AddApiIntakeApplication(services);
        BoldIdp.Application.Ai.AiApplicationRegistration.AddAiApplication(services);
        return services;
    }
}

public sealed class ValidationBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly IEnumerable<IValidator<TRequest>> _validators;

    public ValidationBehavior(IEnumerable<IValidator<TRequest>> validators)
    {
        _validators = validators;
    }

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        if (!_validators.Any())
        {
            return await next();
        }

        var context = new ValidationContext<TRequest>(request);
        var validationResults = _validators.Select(x => x.Validate(context)).ToArray();
        var failures = validationResults.SelectMany(x => x.Errors).Where(x => x is not null).ToArray();

        if (failures.Length > 0)
        {
            throw new ValidationException(failures);
        }

        return await next();
    }
}
