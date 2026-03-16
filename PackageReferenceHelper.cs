using NuGet.Common;
using NuGet.Packaging;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace MigrateToEight
{
    internal class PackageReferenceHelper
    {
        private const string nugetUrl = "https://api.nuget.org/v3/index.json";
        private static SourceCacheContext nugetSourceCacheContext = new SourceCacheContext();
        private static SourceRepository nugetSourceRepository = Repository.Factory.GetCoreV3(nugetUrl);
        private static FindPackageByIdResource? findPackageByIdResource;

        private static PackageReference[] packageReferenceOverrides = [];

        private static string[] excludePackageReferences = [];

        public static void UpgradeFramework(XDocument doc)
        {
            var project = doc.Descendants().FirstOrDefault(elem => elem.Name.LocalName == "Project");
            project?.RemoveAttributes();
            project?.SetAttributeValue("Sdk", "Microsoft.NET.Sdk");

            var imports = doc.Descendants().Where(elem => elem.Name.LocalName == "Import");
            imports.Remove();

            var targetFrameworkVersion = doc.Descendants().FirstOrDefault(elem => elem.Name.LocalName == "TargetFrameworkVersion");
            targetFrameworkVersion?.Remove();

            var references = doc.Descendants().Where(elem => elem.Name.LocalName == "Reference");
            references.Remove();

            var none = doc.Descendants().Where(elem => elem.Name.LocalName == "None" &&
            elem.Attributes().Any(attr => attr.Value.Equals("app.config", StringComparison.InvariantCultureIgnoreCase) ||
            attr.Value.Equals("packages.config", StringComparison.InvariantCultureIgnoreCase)));
            none.Remove();

            var compile = doc.Descendants().Where(elem => elem.Name.LocalName == "Compile");
            compile.Remove();

            var errorReport = doc.Descendants().Where(elem => elem.Name.LocalName == "ErrorReport");
            errorReport.Remove();

            var runCodeAnalysis = doc.Descendants().Where(elem => elem.Name.LocalName == "RunCodeAnalysis");
            runCodeAnalysis.Remove();

            var ensureNuGetPackageBuildImports = doc.Descendants().FirstOrDefault(elem => elem.Name.LocalName == "Target" &&
            elem.Attributes().Any(attr => attr.Value.Equals("EnsureNuGetPackageBuildImports", StringComparison.InvariantCultureIgnoreCase)));
            ensureNuGetPackageBuildImports?.Remove();

            var firstPropertyGroup = doc.Descendants().FirstOrDefault(elem => elem.Name.LocalName == "PropertyGroup");

            var targetFramework = doc.Descendants().FirstOrDefault(elem => elem.Name.LocalName == "TargetFramework");
            if (targetFramework == null)
            {
                firstPropertyGroup?.Add(new XElement("TargetFramework", "net8.0"));
            }
            else
            {
                targetFramework.Value = "net8.0";
            }

            var implicitUsings = doc.Descendants().FirstOrDefault(elem => elem.Name.LocalName == "ImplicitUsings");
            if (implicitUsings == null)
            {
                firstPropertyGroup?.Add(new XElement("ImplicitUsings", "disable"));
            }

            var nullable = doc.Descendants().FirstOrDefault(elem => elem.Name.LocalName == "Nullable");
            if (nullable == null)
            {
                firstPropertyGroup?.Add(new XElement("Nullable", "disable"));
            }

            var configurations = doc.Descendants().FirstOrDefault(elem => elem.Name.LocalName == "Configurations");
            if (configurations == null)
            {
                firstPropertyGroup?.Add(new XElement("Configurations", "Debug;Release;dev;qa;prod"));
            }

            foreach (var elem in doc.Descendants())
            {
                elem.Name = elem.Name.LocalName;
            }
        }

        public static void MigratePackageReferences(XDocument doc, List<PackageReference> references, string projectFilePath)
        {
            var packageReferences = references.Where(reference => reference.ProjectFilePath.Equals(projectFilePath, StringComparison.InvariantCultureIgnoreCase) &&
                !doc.Descendants().Attributes().Any(attr => attr.Name == "Include" && attr.Value.Equals(reference.Name, StringComparison.InvariantCultureIgnoreCase)));

            var itemGroup = doc.Descendants().FirstOrDefault(elem => elem.Name.LocalName == "Reference")?.Parent;
            if (itemGroup == null)
            {
                itemGroup = doc.Descendants().FirstOrDefault(elem => elem.Name.LocalName == "PackageReference")?.Parent;
                if (itemGroup == null)
                {
                    throw new InvalidOperationException("Could not find package reference item group.");
                }
            }

            foreach (var reference in packageReferences)
            {
                var packageReference = new XElement("PackageReference");
                packageReference.SetAttributeValue("Include", reference.Name);
                packageReference.SetAttributeValue("Version", reference.CurrentVersion);
                itemGroup.Add(packageReference);
            }

            var programFilePath = Path.Combine(Path.GetDirectoryName(projectFilePath)!, "Program.cs");
            if (File.Exists(programFilePath))
            {
                var programFileDetails = GetProgramFileDetails(programFilePath);
                if (programFileDetails.UsesSqlClient && !programFileDetails.UsesSqlParameter)
                {
                    var packageReference = new XElement("PackageReference");
                    packageReference.SetAttributeValue("Include", "Microsoft.Data.SqlClient");
                    packageReference.SetAttributeValue("Version", "");
                    itemGroup.Add(packageReference);
                }
            }

            var projectPackageReferences = doc.Descendants().Where(elem => elem.Name.LocalName == "PackageReference").ToList();
            for (int i = projectPackageReferences.Count() - 1; i >= 0; i--)
            {
                var include = projectPackageReferences[i].Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "Include");
                if (include != null && excludePackageReferences.Contains(include.Value))
                {
                    projectPackageReferences[i].Remove();
                }
            }
        }

        public static void UpgradePackageReferences(XDocument doc, List<PackageReference> references)
        {
            foreach (var packageReference in doc.Descendants().Where(elem => elem.Name.LocalName == "PackageReference"))
            {
                var include = packageReference.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "Include");
                if (include != null)
                {
                    var reference = references.FirstOrDefault(x => x.Name == include.Value);
                    if (reference != null)
                    {
                        var version = packageReference.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "Version");
                        if (version != null)
                        {
                            version.Value = reference.SuggestedVersion;
                        }
                    }
                }
            }
        }

        public static async Task BuildProjectAsync(string filePath)
        {
            var cleanProcessStartInfo = new ProcessStartInfo
            {
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                FileName = "dotnet.exe",
                Arguments = $"clean {filePath}"
            };

            using (var cleanProcess = Process.Start(cleanProcessStartInfo))
            {
                await cleanProcess!.WaitForExitAsync();

                if (cleanProcess.ExitCode == 0)
                {
                    var buildProcessStartInfo = new ProcessStartInfo
                    {
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden,
                        FileName = "dotnet.exe",
                        Arguments = $"build {filePath}"
                    };

                    using (var buildProcess = Process.Start(buildProcessStartInfo))
                    {
                        await buildProcess!.WaitForExitAsync();

                        if (buildProcess.ExitCode == 0)
                        {
                            Console.WriteLine($"[SUCCESS]: The following project compiled successfully: {filePath}");
                        }
                        else
                        {
                            Console.WriteLine($"[ERROR]: The following project did not compile successfully: {filePath}");
                        }
                    }
                }
                else
                {
                    Console.WriteLine($"[ERROR]: The following project did not compile successfully: {filePath}");
                }
            }
        }

        public static async Task TestProjectAsync(string filePath)
        {
            var debugFolder = Path.Combine(Path.GetDirectoryName(filePath)!, "bin\\Debug");
            var filePaths = Directory.GetFiles(debugFolder, "*.exe", SearchOption.AllDirectories);
            if (filePaths.Length == 1)
            {
                var testProcessStartInfo = new ProcessStartInfo
                {
                    FileName = filePaths.First(),
                    Arguments = $"-deploytest"
                };

                using (var testProcess = Process.Start(testProcessStartInfo))
                {
                    await testProcess!.WaitForExitAsync();

                    if (testProcess.ExitCode == 0)
                    {
                        Console.WriteLine($"[SUCCESS]: The following project test/s passed: {filePath}");
                    }
                    else
                    {
                        Console.WriteLine($"[ERROR]: The following project test/s did not pass: {filePath}");
                    }
                }
            }
            else if (filePaths.Length > 1)
            {
                Console.WriteLine($"[ERROR]: More than one executable found: {debugFolder}");
            }
            else
            {
                Console.WriteLine($"[INFO]: No executable found to run: {debugFolder}");
            }
        }

        public static void AddHighestSuggestedVersion(List<PackageReference> references, PackageReference reference)
        {
            var referenceOverride = packageReferenceOverrides.FirstOrDefault(x => x.Name == reference.Name);
            if (referenceOverride != null)
            {
                reference.SuggestedVersion = referenceOverride.CurrentVersion;
                return;
            }

            PackageReference suggestedReference = reference;
            foreach (var currentReference in references.Where(x => x.Name == reference.Name))
            {
                var suggestedVersion = suggestedReference.GetCurrentVersion();
                var currentVersion = currentReference.GetCurrentVersion();

                if (currentVersion.Item1 != null)
                {
                    if (suggestedVersion.Item1 == null || currentVersion.Item1 > suggestedVersion.Item1)
                    {
                        suggestedReference = currentReference;
                        continue;
                    }
                    else if (currentVersion.Item1 < suggestedVersion.Item1)
                    {
                        continue;
                    }
                }
                if (currentVersion.Item2 != null)
                {
                    if (suggestedVersion.Item2 == null || currentVersion.Item2 > suggestedVersion.Item2)
                    {
                        suggestedReference = currentReference;
                        continue;
                    }
                    else if (currentVersion.Item2 < suggestedVersion.Item2)
                    {
                        continue;
                    }
                }
                if (currentVersion.Item3 != null)
                {
                    if (suggestedVersion.Item3 == null || currentVersion.Item3 > suggestedVersion.Item3)
                    {
                        suggestedReference = currentReference;
                        continue;
                    }
                    else if (currentVersion.Item3 < suggestedVersion.Item3)
                    {
                        continue;
                    }
                }
            }

            reference.SuggestedVersion = suggestedReference.CurrentVersion;
        }

        public static async Task<List<NugetPackage>> GetProjectVulnerabilitiesAsync(string filePath)
        {
            var vulnerabilities = new List<NugetPackage>();

            var processStartInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = $"list {filePath} package --include-transitive --vulnerable --framework net8.0 --format json --source {nugetUrl}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using (var process = Process.Start(processStartInfo))
            {
                string processOutput = await process!.StandardOutput.ReadToEndAsync();
                process.WaitForExit();

                if (process.ExitCode == 0 && processOutput.Contains("vulnerabilities"))
                {
                    JsonNode? node = JsonNode.Parse(processOutput);
                    var topLevelPackages = node?["projects"]?[0]?["frameworks"]?[0]?["topLevelPackages"]?.Deserialize<List<NugetPackage>>();
                    if (topLevelPackages != null)
                    {
                        vulnerabilities.AddRange(topLevelPackages);
                    }

                    var transitivePackages = node?["projects"]?[0]?["frameworks"]?[0]?["transitivePackages"]?.Deserialize<List<NugetPackage>>();
                    if (transitivePackages != null)
                    {
                        foreach (var package in transitivePackages)
                        {
                            package.IsTransative = true;
                        }
                        vulnerabilities.AddRange(transitivePackages);
                    }

                    foreach (var vulnerability in vulnerabilities)
                    {
                        vulnerability.ProjectFilePath = filePath;
                    }
                }

                return vulnerabilities.Where(x => x.Vulnerabilities.Select(x => x.Severity).Contains("High") || x.Vulnerabilities.Select(x => x.Severity).Contains("Critical")).ToList();
            }
        }

        public static async Task GetPackageVersionsAsync(string name)
        {
            if (findPackageByIdResource == null)
            {
                findPackageByIdResource = await nugetSourceRepository.GetResourceAsync<FindPackageByIdResource>();
            }

            var versions = await findPackageByIdResource.GetAllVersionsAsync(
                name,
                nugetSourceCacheContext,
                NullLogger.Instance,
                CancellationToken.None);

            foreach (NuGetVersion version in versions.Reverse())
            {
                await GetPackageTargetFrameworks(name, version);
            }
        }

        public static async Task GetPackageTargetFrameworks(string name, NuGetVersion version)
        {
            using (var packageStream = new MemoryStream())
            {
                await findPackageByIdResource!.CopyNupkgToStreamAsync(
                    name,
                    version,
                    packageStream,
                    nugetSourceCacheContext,
                    NullLogger.Instance,
                    CancellationToken.None);

                using (var packageReader = new PackageArchiveReader(packageStream))
                {
                    var nuspecReader = await packageReader.GetNuspecReaderAsync(CancellationToken.None);

                    Console.WriteLine($"Name: {name}");
                    Console.WriteLine($"Version: {version}");
                    foreach (var dependencyGroup in nuspecReader.GetDependencyGroups())
                    {
                        Console.WriteLine($" - {dependencyGroup.TargetFramework.GetFrameworkString()}");
                    }
                }
            }
        }

        public static ProgramFileDetails GetProgramFileDetails(string filePath)
        {
            var programFileDetails = new ProgramFileDetails();
            var fileContents = File.ReadAllText(filePath);

            programFileDetails.UsesSqlClient = fileContents.Contains("Data.SqlClient");
            programFileDetails.UsesSqlParameter = fileContents.Contains("SqlParameter");

            return programFileDetails;
        }
    }
}
