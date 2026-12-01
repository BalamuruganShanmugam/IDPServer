#addin nuget:?package=Cake.FileHelpers&version=3.3.0

// Target - The task you want to start. Runs the Default task if not specified.
var target = Argument("Target", "Default");

// Configuration - The build configuration (Debug/Release) to use.
var configuration = 
    HasArgument("Configuration") 
        ? Argument<string>("Configuration") 
        : EnvironmentVariable("Configuration") ?? "Release";

// The build number to use in the version number of the built assemblies.
var buildNumber =
    HasArgument("BuildNumber") ? Argument<int>("BuildNumber") :
    AppVeyor.IsRunningOnAppVeyor ? AppVeyor.Environment.Build.Number :
    TravisCI.IsRunningOnTravisCI ? TravisCI.Environment.Build.BuildNumber :
    EnvironmentVariable("BuildNumber") != null ? int.Parse(EnvironmentVariable("BuildNumber")) : 0;

// Package version in format major.minor.patch
var version = HasArgument("ShortVersion") ? Argument<string>("ShortVersion") : EnvironmentVariable("ShortVersion");
version = !string.IsNullOrWhiteSpace(version) ? version : "1.0.0";
var assemblyVersion = $"{version}.{buildNumber}";

// Text suffix of the package version
var versionSuffix = HasArgument("VersionSuffix") ? Argument<string>("VersionSuffix") : EnvironmentVariable("VersionSuffix");
var packageVersion = version + (!string.IsNullOrWhiteSpace(versionSuffix) ? $"-{versionSuffix}-build{buildNumber}" : "");

// A directory path to an Artifacts directory.
var artifactsDirectory = MakeAbsolute(Directory("./artifacts"));
var fileName = "boldidp";
var cireports = Argument("cireports", "../cireports");
var warningsFolder = cireports + "/warnings/";
var errorlogsFolder = cireports + "/errorlogs/";

// Deletes the contents of the Artifacts folder if it should contain anything from a previous build.
Task("Clean").Does(() => 
{
    CleanDirectory(artifactsDirectory);
    Information("Artifacts directory cleaned");
})
.OnError(exception =>
{
    FileWriteText("../cakelog.txt", "Error occurred while cleaning: " + exception.ToString());
    throw new Exception("Cake process failed on Clean task");
});

// Restore NuGet packages for all projects
Task("Restore")
    .IsDependentOn("Clean")
    .Does(() =>
    {
        Information("Restoring NuGet packages...");
        var solutions = GetFiles("../*.sln");
        foreach(var solution in solutions)
        {
            Information("Restoring: " + solution);
            DotNetCoreRestore(solution.FullPath);
        }
        Information("NuGet packages restored");
    })
    .OnError(exception =>
    {
        FileWriteText("../cakelog.txt", "Error occurred during restore: " + exception.ToString());
        throw new Exception("Cake process failed on Restore task");
    });

// Find all csproj projects and build them using the build configuration specified as an argument.
Task("Build")
    .IsDependentOn("Restore")
    .Does(() =>
    {
        Information("Starting build process...");
        
        // Clean up warnings and error logs from previous builds
        if (DirectoryExists(warningsFolder))
        {
            DeleteDirectory(warningsFolder, new DeleteDirectorySettings 
            {
                Recursive = true,
                Force = true
            });
        }
        
        if (DirectoryExists(errorlogsFolder))
        {
            DeleteDirectory(errorlogsFolder, new DeleteDirectorySettings 
            {
                Recursive = true,
                Force = true
            });
        }
        
        var projectCount = 0;
        
        // Build all projects in src directory
        var projects = GetFiles("../src/**/*.csproj");
        Information("Found {0} projects to build", projects.Count());
        
        foreach(var project in projects)
        {
            var settings = new DotNetCoreMSBuildSettings();
            
            // Create warnings log
            if (!DirectoryExists(warningsFolder))
            {
                CreateDirectory(warningsFolder);
            }
            settings.FileLoggers.Add(new MSBuildFileLoggerSettings()
            {
                LogFile = warningsFolder + fileName + "_" + projectCount + ".txt",
                SummaryOutputLevel = MSBuildLoggerOutputLevel.WarningsOnly
            });
            
            // Create errors log
            if (!DirectoryExists(errorlogsFolder))
            {
                CreateDirectory(errorlogsFolder);
            }
            settings.FileLoggers.Add(new MSBuildFileLoggerSettings()
            {
                LogFile = errorlogsFolder + fileName + "_" + projectCount + ".txt",
                SummaryOutputLevel = MSBuildLoggerOutputLevel.ErrorsOnly
            });
            
            Information("Building project: " + project);
            
            try
            {
                DotNetCoreBuild(
                    project.GetDirectory().FullPath,
                    new DotNetCoreBuildSettings()
                    {
                        Configuration = configuration,
                        MSBuildSettings = settings,
                        ArgumentCustomization = args => args
                            .Append($"/p:Version={version}")
                            .Append($"/p:AssemblyVersion={assemblyVersion}")
                    });
                
                Information("✓ Successfully built: " + project.GetFilename());
                projectCount++;
            }
            catch(Exception ex)
            {
                Information("✗ Failed to build: " + project.GetFilename());
                Information("Error: " + ex.Message);
                throw;
            }
        }
        
        Information("All {0} projects built successfully", projectCount);
    })
    .OnError(exception =>
    {
        FileWriteText("../cakelog.txt", "Error occurred during build: " + exception.ToString());
        throw new Exception("Cake process failed on Build task");
    });

// The default task to run if none is explicitly specified.
Task("Default")
    .IsDependentOn("Build");

// Executes the task specified in the target argument.
RunTarget(target);
