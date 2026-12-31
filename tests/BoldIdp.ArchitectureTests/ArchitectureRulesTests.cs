using System.Reflection;
using Xunit;

namespace BoldIdp.ArchitectureTests;

public sealed class ArchitectureRulesTests
{
    [Fact]
    public void Domain_Assembly_Should_Not_Depend_On_Application()
    {
        var references = typeof(BoldIdp.Domain.DocumentContext).Assembly.GetReferencedAssemblies();
        Assert.DoesNotContain(references, reference => reference.Name == "BoldIdp.Application");
    }

    [Fact]
    public void Server_Assembly_Should_Reference_Infrastructure_For_Composition_Root()
    {
        var references = typeof(BoldIdp.Server.ServerApp).Assembly.GetReferencedAssemblies();
        Assert.Contains(references, reference => reference.Name == "BoldIdp.Infrastructure");
    }

    [Fact]
    public void SchemaPackages_Should_Not_Depend_On_Infrastructure_Api_Or_Vendors()
    {
        var banned = new[] { "BoldIdp.Infrastructure", "BoldIdp.Api", "BoldIdp.Server", "Syncfusion", "Azure", "Abbyy", "Google" };
        var asm = typeof(BoldIdp.Domain.SchemaPackages.SchemaPackage).Assembly;
        Assert.DoesNotContain(asm.GetReferencedAssemblies(), r => banned.Any(b => r.Name!.StartsWith(b, StringComparison.OrdinalIgnoreCase)));

        var types = asm.GetTypes().Where(t => t.Namespace == "BoldIdp.Domain.SchemaPackages");
        foreach (var t in types)
        {
            Assert.DoesNotMatch("V[0-9]+$", t.Name);
            var used = t.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .OfType<PropertyInfo>().Select(p => p.PropertyType.Namespace ?? "");
            Assert.DoesNotContain(used, n => banned.Any(b => n.StartsWith(b, StringComparison.OrdinalIgnoreCase)));
        }
    }

    [Fact]
    public void SchemaPackageLibrary_Should_Not_Depend_On_Infrastructure_Api_Or_Vendors()
    {
        var banned = new[] { "BoldIdp.Infrastructure", "BoldIdp.Api", "BoldIdp.Server", "Syncfusion", "Azure", "Abbyy", "Google" };
        var asm = typeof(BoldIdp.Application.SchemaPackages.ISchemaPackageSource).Assembly;
        Assert.DoesNotContain(asm.GetReferencedAssemblies(), r => banned.Any(b => r.Name!.StartsWith(b, StringComparison.OrdinalIgnoreCase)));
        var types = asm.GetTypes().Where(t => t.Namespace == "BoldIdp.Application.SchemaPackages");
        Assert.DoesNotContain(types, t => System.Text.RegularExpressions.Regex.IsMatch(t.Name, "V[0-9]+$"));
    }

    [Fact]
    public void Domain_Should_Not_Reference_Syncfusion_Or_Other_Extraction_Vendors()
    {
        var banned = new[] { "Syncfusion", "Azure", "Abbyy", "Google", "Amazon", "BoldIdp.Infrastructure", "BoldIdp.Application" };
        var asm = typeof(BoldIdp.Domain.DocumentContext).Assembly;
        Assert.DoesNotContain(asm.GetReferencedAssemblies(), r => banned.Any(b => r.Name!.StartsWith(b, StringComparison.OrdinalIgnoreCase)));

        var normalized = asm.GetTypes().Where(t => t.Name.StartsWith("Normalized", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(normalized);
        foreach (var t in normalized)
        {
            var used = t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.PropertyType.FullName ?? "");
            Assert.DoesNotContain(used, n => n.StartsWith("Syncfusion", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void Only_One_Normalized_Extraction_Model_Exists_And_It_Has_No_Versioned_Or_Alternate_Twin()
    {
        var all = new[]
        {
            typeof(BoldIdp.Domain.DocumentContext).Assembly,
            typeof(BoldIdp.Application.AssemblyReference).Assembly,
            typeof(BoldIdp.Infrastructure.SyncfusionDocumentExtractionProvider).Assembly,
            typeof(BoldIdp.Contracts.Common.ApiResponse<>).Assembly
        }.SelectMany(a => a.GetTypes()).ToList();

        Assert.Single(all, t => t.Name == "NormalizedExtractionResult");
        var forbidden = new[] { "CanonicalExtractionResult", "UnifiedExtractionModel", "DocumentExtractionResult", "ProviderIndependentExtractionResult", "AlternateNormalizedExtractionResult", "INormalizedExtractionProvider", "IExtractionPipeline", "IUniversalExtractionProvider" };
        Assert.DoesNotContain(all, t => forbidden.Contains(t.Name));
        Assert.DoesNotContain(all, t => System.Text.RegularExpressions.Regex.IsMatch(t.Name, "^(Normalized\\w*|\\w*ExtractionResult|IExtractionProvider)V[0-9]+$"));
    }

    [Fact]
    public void Application_Should_Not_Reference_Syncfusion_Packages()
    {
        var references = typeof(BoldIdp.Application.AssemblyReference).Assembly.GetReferencedAssemblies();
        Assert.DoesNotContain(references, r => r.Name!.StartsWith("Syncfusion", StringComparison.OrdinalIgnoreCase));
    }

    private static string RepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, relative))) dir = dir.Parent;
        return dir is null ? throw new FileNotFoundException(relative) : Path.Combine(dir.FullName, relative);
    }

    [Fact]
    public void Classification_Engine_Is_Not_Injected_Into_Controllers_Or_Query_Handlers()
    {
        var engine = typeof(BoldIdp.Application.Processing.IClassificationEngine);
        var concrete = typeof(BoldIdp.Application.Processing.RuleBasedClassificationEngine);
        var assemblies = new[]
        {
            typeof(BoldIdp.Application.AssemblyReference).Assembly,
            typeof(BoldIdp.Server.ServerApp).Assembly
        };

        var consumers = assemblies.SelectMany(a => a.GetTypes())
            .Where(t => t.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Any(c => c.GetParameters().Any(p => p.ParameterType == engine || p.ParameterType == concrete)))
            .Select(t => t.FullName)
            .ToList();

        // Only the engine itself and (from WP001) the processor may hold it.
        Assert.DoesNotContain(consumers, n => n!.Contains("Controller", StringComparison.Ordinal) || n.Contains("Quer", StringComparison.Ordinal) || n.Contains("Handler", StringComparison.Ordinal));
    }

    [Fact]
    public void Classification_Logic_Lives_In_Application_Only_And_Has_No_Vendor_Or_File_Metadata_Dependencies()
    {
        var infra = typeof(BoldIdp.Infrastructure.SyncfusionDocumentExtractionProvider).Assembly.GetTypes();
        Assert.DoesNotContain(infra, t => typeof(BoldIdp.Application.Processing.IClassificationEngine).IsAssignableFrom(t));

        var src = File.ReadAllText(RepoFile("src/BoldIdp.Application/Processing/ClassificationEngine.cs"));
        foreach (var banned in new[] { "Syncfusion", "HttpClient", "System.IO", "FileName", "ContentType", "SourceDocumentType", "Path.GetExtension", "DateTime.UtcNow", "Random", "Guid.NewGuid" })
            Assert.DoesNotContain(banned, src);

        var asm = typeof(BoldIdp.Application.AssemblyReference).Assembly;
        Assert.DoesNotContain(asm.GetTypes(), t => System.Text.RegularExpressions.Regex.IsMatch(t.Name, "^(IClassificationEngine|RuleBasedClassificationEngine|ClassificationOptions)V[0-9]+$"));
        Assert.DoesNotContain(typeof(BoldIdp.Domain.DocumentContext).Assembly.GetTypes(), t => t.Name is "ClassificationResultV2" or "ClassificationEngineResult" or "DocumentClassificationResult" or "ExtendedClassificationResult");
    }

    [Fact]
    public void There_Is_Exactly_One_Classification_Engine_Contract_And_Result_Type()
    {
        var all = new[]
        {
            typeof(BoldIdp.Domain.DocumentContext).Assembly,
            typeof(BoldIdp.Application.AssemblyReference).Assembly,
            typeof(BoldIdp.Infrastructure.SyncfusionDocumentExtractionProvider).Assembly
        }.SelectMany(a => a.GetTypes()).ToList();

        Assert.Single(all, t => t.Name == "IClassificationEngine");
        Assert.Single(all, t => t.Name == "ClassificationResult");
    }

    [Fact]
    public void Processor_Owns_Single_Extraction_And_Classification_Call_And_Has_No_Extension_Classifier()
    {
        var src = File.ReadAllText(RepoFile("src/BoldIdp.Application/Processing/BackgroundDocumentProcessor.cs"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(src, @"_extractionProvider\.ProcessAsync\("));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(src, @"_classificationEngine\.Classify\("));
        Assert.DoesNotContain("BuildClassificationResult", src);
        Assert.DoesNotContain("Path.GetExtension", src);

        var asm = typeof(BoldIdp.Application.AssemblyReference).Assembly;
        Assert.Single(asm.GetTypes(), t => t.Name.Contains("DocumentProcessor", StringComparison.Ordinal) && t.Name.StartsWith("Background", StringComparison.Ordinal));
        Assert.DoesNotContain(asm.GetTypes(), t => System.Text.RegularExpressions.Regex.IsMatch(t.Name, "^(BackgroundDocumentProcessorV2|ClassificationPipelineV2|ProcessingPipelineV2|ClassificationService|RuntimeClassificationService|PipelineCoordinator|DocumentProcessingOrchestrator|ClassificationWorkflow|ExtractionWorkflow)$"));

        var holders = asm.GetTypes().Concat(typeof(BoldIdp.Server.ServerApp).Assembly.GetTypes())
            .Where(t => t.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(BoldIdp.Application.Processing.IClassificationEngine))))
            .Select(t => t.Name)
            .OrderBy(n => n)
            .ToList();
        Assert.Equal(new[] { "BackgroundDocumentProcessor", "MetadataBackfillService" }, holders);
    }

    [Fact]
    public void Read_Paths_Never_Classify_Or_Derive_DocumentType_From_File_Metadata()
    {
        var mapping = File.ReadAllText(RepoFile("src/BoldIdp.Application/MappingProfiles.cs"));
        var start = mapping.IndexOf("private static string ResolveDocumentType", StringComparison.Ordinal);
        var body = mapping.Substring(start, mapping.IndexOf(';', mapping.IndexOf("=>", start, StringComparison.Ordinal)) - start);
        Assert.Contains("document.DocumentType", body);
        foreach (var banned in new[] { "Path.GetFileNameWithoutExtension", "Path.GetExtension", "ContentType", "FileName", "SourceDocumentType", "ClassificationResult" })
        {
            Assert.DoesNotContain(banned, body);
        }

        Assert.DoesNotContain("IClassificationEngine", mapping);
        foreach (var file in Directory.GetFiles(RepoFile("src/BoldIdp.Server/ServerApp.cs").Replace("ServerApp.cs", ""), "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(RepoFile("src/BoldIdp.Infrastructure/Infrastructure.cs").Replace("Infrastructure.cs", ""), "*.cs", SearchOption.AllDirectories)))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("IClassificationEngine", text);
            Assert.DoesNotContain("_classificationEngine.Classify(", text);
        }

        var documents = File.ReadAllText(RepoFile("src/BoldIdp.Application/Documents.cs"));
        Assert.DoesNotContain(".Classify(", documents);
    }

    [Fact]
    public void Schema_Resolution_Is_Interface_Based_Io_Free_And_Not_Used_By_Query_Handlers_Or_Controllers()
    {
        Assert.True(typeof(BoldIdp.Application.Processing.ISchemaMatchEngine).IsInterface);
        Assert.True(typeof(BoldIdp.Application.Processing.ISchemaResolver).IsInterface);

        var asm = typeof(BoldIdp.Application.AssemblyReference).Assembly;
        Assert.DoesNotContain(asm.GetTypes(), t => System.Text.RegularExpressions.Regex.IsMatch(t.Name, "^(ISchemaResolver|ISchemaMatchEngine|DocumentSchemaResolver|StaticSchemaMatchEngine|SchemaMetadata)V[0-9]+$"));
        Assert.Single(asm.GetTypes(), t => t.Name == "DocumentSchemaResolver");

        foreach (var file in new[] { "ISchemaMatchEngine.cs", "StaticSchemaMatchEngine.cs", "DocumentSchemaResolver.cs" })
        {
            var src = File.ReadAllText(RepoFile("src/BoldIdp.Application/Processing/" + file));
            foreach (var banned in new[] { "System.IO", "File.", "HttpClient", "DbContext", "IConfiguration", "IOptions", "Directory." })
                Assert.DoesNotContain(banned, src);
        }

        var consumers = asm.GetTypes().Concat(typeof(BoldIdp.Server.ServerApp).Assembly.GetTypes())
            .Where(t => t.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(BoldIdp.Application.Processing.ISchemaResolver)
                    || p.ParameterType == typeof(BoldIdp.Application.Processing.ISchemaMatchEngine))))
            .Select(t => t.Name).OrderBy(n => n).ToList();
        Assert.Equal(new[] { "BackgroundDocumentProcessor", "DocumentSchemaResolver", "MetadataBackfillService", "OverrideDocumentClassificationCommandHandler" }, consumers);
        Assert.DoesNotContain(consumers, n => n.Contains("Controller") || n.Contains("Quer"));

        var infra = typeof(BoldIdp.Infrastructure.SyncfusionDocumentExtractionProvider).Assembly;
        Assert.DoesNotContain(infra.GetTypes(), t => t.Name.Contains("SchemaResolver") || t.Name.Contains("SchemaMatch"));
    }

    [Fact]
    public void Schema_Resolution_Happens_Only_In_Processor_And_Override_Handler_Never_On_Read()
    {
        var app = Path.GetDirectoryName(RepoFile("src/BoldIdp.Application/Application.cs"))!;
        var hits = Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => File.ReadAllText(f).Contains(".Resolve(") && File.ReadAllText(f).Contains("_schemaResolver"))
            .Select(Path.GetFileName).OrderBy(n => n).ToList();
        Assert.Equal(new[] { "BackgroundDocumentProcessor.cs", "Documents.cs", "MetadataBackfill.cs" }, hits);

        var mapping = File.ReadAllText(RepoFile("src/BoldIdp.Application/MappingProfiles.cs"));
        Assert.DoesNotContain("ISchemaResolver", mapping);
        Assert.DoesNotContain("ISchemaMatchEngine", mapping);
        Assert.DoesNotContain("SchemaName = string.IsNullOrWhiteSpace(document.SourceDocumentType)", mapping);

        foreach (var dir in new[] { "src/BoldIdp.Server/ServerApp.cs", "src/BoldIdp.Infrastructure/Infrastructure.cs" })
            foreach (var f in Directory.EnumerateFiles(Path.GetDirectoryName(RepoFile(dir))!, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
                Assert.DoesNotContain("ISchemaResolver", File.ReadAllText(f));
    }

    private static IEnumerable<string> SrcFiles() =>
        Directory.GetFiles(RepoFile("src/BoldIdp.Domain/Domain.cs").Replace("BoldIdp.Domain/Domain.cs", ""), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    [Fact]
    public void Document_Status_Is_Written_Only_By_The_Single_Transition_Method()
    {
        var writer = new System.Text.RegularExpressions.Regex(@"(\.|\s)(Document)?Status\s*=\s*(BoldIdp\.Domain\.)?DocumentStatus\.");
        var offenders = SrcFiles()
            .Where(f => !f.EndsWith("BoldIdp.Domain" + Path.DirectorySeparatorChar + "Domain.cs"))
            .Where(f => writer.IsMatch(File.ReadAllText(f)))
            .ToList();
        Assert.Empty(offenders);
        var domain = File.ReadAllText(RepoFile("src/BoldIdp.Domain/Domain.cs"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(domain, @"\bStatus = targetStatus;"));
        Assert.Single(typeof(BoldIdp.Domain.DocumentContext).GetMethods(), m => m.Name == "TransitionTo");
    }

    [Fact]
    public void Lifecycle_Is_Not_Derived_From_Review_State_Or_Duplicated_In_Query_Side()
    {
        foreach (var file in SrcFiles())
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotMatch(@"(?<![A-Za-z])Status\s*=(?!=)\s*[^;]*ReviewStatus\.", text.Replace("ReviewAssignment!.ReviewStatus =", "").Replace("ReviewStatus =", ""));
        }

        var mapping = File.ReadAllText(RepoFile("src/BoldIdp.Application/MappingProfiles.cs"));
        Assert.DoesNotContain("TransitionTo(", mapping);
        Assert.DoesNotContain("CanTransitionTo(", mapping);
        var investigation = File.ReadAllText(RepoFile("src/BoldIdp.Application/RepositoryInvestigation.cs"));
        Assert.DoesNotContain("TransitionTo(", investigation);
        foreach (var query in new[] { "Documents.cs" })
        {
            var text = File.ReadAllText(RepoFile("src/BoldIdp.Application/" + query));
            Assert.DoesNotContain("ReviewStatus.Approved ? DocumentStatus", text);
        }
    }

    [Fact]
    public void No_V2_Or_Manager_Lifecycle_Contracts_Exist()
    {
        var types = typeof(BoldIdp.Domain.DocumentContext).Assembly.GetTypes()
            .Concat(typeof(BoldIdp.Application.AssemblyReference).Assembly.GetTypes());
        Assert.DoesNotContain(types, t => System.Text.RegularExpressions.Regex.IsMatch(t.Name, @"^(Lifecycle|DocumentLifecycle|DocumentStatus)(Manager|Service|Engine|Machine|Coordinator)|(Lifecycle|DocumentStatus)\w*V[0-9]+$"));
        Assert.Single(typeof(BoldIdp.Domain.DocumentContext).GetMethods(), m => m.Name == "TransitionTo");
    }

    [Fact]
    public void History_Has_One_Audit_Path_And_No_Event_Bus_Or_V2()
    {
        var types = typeof(BoldIdp.Domain.DocumentContext).Assembly.GetTypes()
            .Concat(typeof(BoldIdp.Application.AssemblyReference).Assembly.GetTypes());
        Assert.DoesNotContain(types, t => System.Text.RegularExpressions.Regex.IsMatch(t.Name, @"^(Audit|History|LifecycleHistory)(Service|Manager|Pipeline|Bus)|EventBus|HistoryEventTypesV[0-9]+|AuditFramework"));
        Assert.Single(typeof(BoldIdp.Domain.DocumentContext).GetMethods(), m => m.Name == "AddAudit");

        // The audit trail list is appended to only inside DocumentContext.AddAudit.
        var writer = new System.Text.RegularExpressions.Regex(@"AuditTrail\s*(as\s+List<AuditEntry>)?\)?\.(Add|Insert|AddRange)\(|new AuditEntry\(");
        var offenders = SrcFiles()
            .Where(f => !f.EndsWith("BoldIdp.Domain" + Path.DirectorySeparatorChar + "Domain.cs"))
            .Where(f => writer.IsMatch(File.ReadAllText(f)))
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void Package_History_Events_Remain_Unimplemented_And_Infrastructure_Creates_No_History()
    {
        var text = File.ReadAllText(RepoFile("src/BoldIdp.Domain/HistoryEventTypes.cs"));
        foreach (var name in new[] { "SchemaPackageCreated", "SchemaPackageImported", "SchemaPackageExported", "ClassifierUpdated", "DocumentationUpdated" })
            Assert.DoesNotContain(name, text);
        foreach (var f in SrcFiles().Where(f => f.Contains("BoldIdp.Infrastructure")))
            Assert.DoesNotContain("AddAudit(HistoryEventTypes.", File.ReadAllText(f));
    }

    [Fact]
    public void Repository_Read_Side_Never_Classifies_Or_Resolves_Schemas()
    {
        var forbidden = new[] { "IClassificationEngine", "ISchemaResolver", "IDocumentClassifier", ".Classify(", ".Resolve(" };
        var files = new[] { "src/BoldIdp.Application/MappingProfiles.cs", "src/BoldIdp.Application/RepositoryInvestigation.cs" }
            .Select(RepoFile).ToList();
        foreach (var f in files)
        {
            var text = File.ReadAllText(f);
            foreach (var token in forbidden) Assert.DoesNotContain(token, text);
        }

        var docs = File.ReadAllText(RepoFile("src/BoldIdp.Application/Documents.cs"));
        foreach (var handler in new[] { "GetDocumentsQueryHandler", "GetDocumentRepositoryQueryHandler", "GetRecentDocumentsQueryHandler", "GetDocumentDetailQueryHandler" })
        {
            var start = docs.IndexOf("class " + handler, StringComparison.Ordinal);
            if (start < 0) continue;
            var end = docs.IndexOf("\npublic sealed class ", start + 10, StringComparison.Ordinal);
            var body = docs.Substring(start, (end < 0 ? docs.Length : end) - start);
            foreach (var token in forbidden) Assert.DoesNotContain(token, body);
        }
    }

    [Fact]
    public void Schema_Package_Registry_Has_No_Hard_Delete_And_Catalog_Counts_Come_From_The_Package()
    {
        var repo = typeof(BoldIdp.Application.SchemaPackages.ISchemaPackageRepository);
        Assert.DoesNotContain(repo.GetMethods(), m => m.Name.Contains("Remove", StringComparison.Ordinal) || m.Name.Contains("Delete", StringComparison.Ordinal));

        var catalog = File.ReadAllText(RepoFile("src/BoldIdp.Application/SchemaPackages/Catalog/SchemaCatalog.cs"));
        Assert.Contains("p.Schema.Fields.Count", catalog);
        Assert.Contains("p.Classifier.Keywords.Count", catalog);
        Assert.DoesNotContain("FieldCount = ", catalog);
    }

    [Fact]
    public void Classification_Read_Models_Only_Use_Persisted_Confidence()
    {
        var mapping = File.ReadAllText(RepoFile("src/BoldIdp.Application/MappingProfiles.cs"));
        var start = mapping.IndexOf("internal static decimal ResolveClassificationConfidence", StringComparison.Ordinal);
        var body = mapping.Substring(start, mapping.IndexOf("internal static string ResolveClassificationModel", start, StringComparison.Ordinal) - start);

        Assert.Contains("document.ClassificationConfidence", body);
        foreach (var banned in new[] { "ConfidenceScore", "SourceDocumentType", "98.5m", "92.0m", "OcrResult", "ClassificationResult" })
        {
            Assert.DoesNotContain(banned, body);
        }
    }


    [Fact]
    public void Viewer_Query_Handlers_Must_Remain_Read_Only_And_Metadata_Only()
    {
        var docs = File.ReadAllText(RepoFile("src/BoldIdp.Application/Documents.cs"));
        foreach (var handler in new[] { "GetDocumentViewerMetadataQueryHandler", "GetDocumentViewerWorkspaceQueryHandler", "GetDocumentContentInfoQueryHandler" })
        {
            var start = docs.IndexOf("class " + handler, StringComparison.Ordinal);
            Assert.True(start >= 0, handler + " missing");
            var end = docs.IndexOf("\npublic sealed class ", start + 10, StringComparison.Ordinal);
            var body = docs.Substring(start, (end < 0 ? docs.Length : end) - start);
            Assert.DoesNotContain("IClassificationEngine", body);
            Assert.DoesNotContain("ISchemaResolver", body);
            Assert.DoesNotContain("IExtractionProvider", body);
            Assert.DoesNotContain("UpsertAsync", body);
            Assert.DoesNotContain("AddAudit", body);
        }

        var mapping = File.ReadAllText(RepoFile("src/BoldIdp.Application/MappingProfiles.cs"));
        Assert.Contains("ClassificationConfidence = document.ClassificationConfidence", mapping);
        Assert.Contains("SchemaName = PersistedText(document.SchemaName)", mapping);
        Assert.Contains("SchemaVersion = PersistedText(document.SchemaVersion)", mapping);
    }

    [Fact]
    public void Repository_Contracts_Have_No_V2_Or_Package_Members()
    {
        var types = typeof(BoldIdp.Contracts.Documents.DocumentRepositoryDto).Assembly.GetTypes();
        Assert.DoesNotContain(types, t => System.Text.RegularExpressions.Regex.IsMatch(t.Name, @"V[0-9]+$"));
        foreach (var t in types.Where(t => t.Name.StartsWith("Document") && t.Name.EndsWith("Dto")))
            Assert.DoesNotContain(t.GetProperties(), p => p.Name.StartsWith("Package", StringComparison.Ordinal) || p.Name == "SchemaSource");
    }
}
