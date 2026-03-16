using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace MigrateToEight
{
    internal class Program
    {
        private static List<string> lookupDirectories = [];

        private static string[] targetDirectories = [];

        static async Task Main(string[] args)
        {
            AddTargetDirectoriesToLookupDirectories();
            var references = GetPackageReferences();

            foreach (var targetDirectory in targetDirectories)
            {
                DeleteConfigFiles(targetDirectory);
                UpdateAppsettings(targetDirectory);
                UpgradeProject(targetDirectory, references);
                UpdateProgramFile(targetDirectory);
            }

            await SavePackageReferencesAsCsvAsync(references);

            foreach (var targetDirectory in targetDirectories)
            {
                var projectFilePaths = Directory.GetFiles(targetDirectory, "*.csproj", SearchOption.AllDirectories);
                foreach (var filePath in projectFilePaths)
                {
                    await PackageReferenceHelper.BuildProjectAsync(filePath);
                    //await PackageReferenceHelper.TestProjectAsync(filePath);
                }
            }
        }

        private static void AddTargetDirectoriesToLookupDirectories()
        {
            foreach (var targetDirectory in targetDirectories)
            {
                if (!lookupDirectories.Contains(targetDirectory))
                {
                    lookupDirectories.Add(targetDirectory);
                }
            }
        }

        private static List<PackageReference> GetPackageReferences()
        {
            var references = new List<PackageReference>();
            foreach (var lookupDirectory in lookupDirectories)
            {
                var packageConfigFilePaths = Directory.GetFiles(lookupDirectory, "packages.config", SearchOption.AllDirectories);
                foreach (var filePath in packageConfigFilePaths)
                {
                    var packageConfigDirectory = Path.GetDirectoryName(filePath)!;
                    var packageReferenceFilePath = Directory.GetFiles(packageConfigDirectory, "*.csproj").FirstOrDefault() ?? filePath;

                    var doc = XDocument.Load(filePath);
                    foreach (var reference in doc.Descendants().Where(elem => elem.Name.LocalName == "package"))
                    {
                        var packageName = reference.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "id")!;
                        var version = reference.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "version");
                        var targetFramework = reference.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "targetFramework");
                        if (packageName != null && version != null)
                        {
                            references.Add(new PackageReference
                            {
                                ProjectFilePath = packageReferenceFilePath,
                                Name = packageName.Value,
                                CurrentVersion = version.Value,
                                CurrentTargetFramework = targetFramework!.Value,
                            });
                        }
                    }
                }

                var projectFilePaths = Directory.GetFiles(lookupDirectory, "*.csproj", SearchOption.AllDirectories);
                foreach (var filePath in projectFilePaths)
                {
                    var doc = XDocument.Load(filePath);
                    foreach (var reference in doc.Descendants().Where(elem => elem.Name.LocalName == "PackageReference"))
                    {
                        var packageName = reference.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "Include")!;
                        var version = reference.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "Version");
                        if (packageName != null && version != null)
                        {
                            references.Add(new PackageReference
                            {
                                ProjectFilePath = filePath,
                                Name = packageName.Value,
                                CurrentVersion = version.Value,
                            });
                        }
                    }
                }
            }

            foreach (var reference in references)
            {
                reference.CurrentCount = references.Count(x => x.Name == reference.Name && x.CurrentVersion == reference.CurrentVersion);
                PackageReferenceHelper.AddHighestSuggestedVersion(references, reference);
            }

            return references;
        }

        private static async Task AddPackageReferenceVulnerabilitiesAsync(List<PackageReference> references)
        {
            var vulnerabilities = new List<NugetPackage>();
            var packageReferences = references.DistinctBy(x => x.ProjectFilePath).Where(x => x.ProjectFilePath.EndsWith(".csproj", StringComparison.InvariantCultureIgnoreCase)).ToList();
            foreach (var reference in packageReferences)
            {
                Console.WriteLine($"Checking for VULNERABILITIES ({packageReferences.IndexOf(reference) + 1}) of ({packageReferences.Count}): {reference.ProjectFilePath}");
                var result = await PackageReferenceHelper.GetProjectVulnerabilitiesAsync(reference.ProjectFilePath);
                vulnerabilities.AddRange(result);
            }

            vulnerabilities = vulnerabilities.DistinctBy(x => (x.Name, x.ResolvedVersion, x.IsTransative)).ToList();

            foreach (var reference in references)
            {
                var vulnerability = vulnerabilities.FirstOrDefault(x => x.Name == reference.Name && x.ResolvedVersion == reference.SuggestedVersion);
                if (vulnerability != null)
                {
                    reference.Vulnerability = vulnerability.Vulnerabilities.FirstOrDefault()?.Severity ?? string.Empty;
                }

                var transitiveVulnerabilities = vulnerabilities
                    .Where(x => x.ProjectFilePath == reference.ProjectFilePath && x.IsTransative)
                    .Select(x => x.Name);

                reference.TransitiveVulnerabilities = string.Join("| ", transitiveVulnerabilities);
            }
        }

        private static async Task SavePackageReferencesAsCsvAsync(List<PackageReference> references)
        {
            await AddPackageReferenceVulnerabilitiesAsync(references);

            var filePath = Path.Combine(Environment.CurrentDirectory, $"package_references_{DateTime.Now.ToString("yy-MM-dd_hh-mm-ss")}.csv");
            var lines = references.Select(reference =>
            {
                return $"{reference.ProjectFilePath},{reference.Name},{reference.CurrentVersion},{reference.SuggestedVersion},{reference.CurrentCount},{reference.CurrentTargetFramework},{reference.Vulnerability},{reference.TransitiveVulnerabilities}";
            }).ToList();

            lines.Insert(0, $"{nameof(PackageReference.ProjectFilePath)},{nameof(PackageReference.Name)},{nameof(PackageReference.CurrentVersion)},{nameof(PackageReference.SuggestedVersion)},{nameof(PackageReference.CurrentCount)},{nameof(PackageReference.CurrentTargetFramework)},{nameof(PackageReference.Vulnerability)},{nameof(PackageReference.TransitiveVulnerabilities)}");

            File.WriteAllLines(filePath, lines);
        }

        private static void DeleteConfigFiles(string targetDirectory)
        {
            var filePaths = Directory.GetFiles(targetDirectory, "*", SearchOption.AllDirectories)
                                     .Where(x => !x.Contains(@"\obj\"))
                                     .Where(x => x.EndsWith("packages.config", StringComparison.InvariantCultureIgnoreCase) ||
                                     x.EndsWith("app.config", StringComparison.InvariantCultureIgnoreCase) ||
                                     x.EndsWith("AssemblyInfo.cs", StringComparison.InvariantCultureIgnoreCase));
            foreach (var filePath in filePaths)
            {
                File.Delete(filePath);
            }
        }

        private static void UpdateAppsettings(string targetDirectory)
        {
            var filePaths = Directory.GetFiles(targetDirectory, "appsettings.dev.json", SearchOption.AllDirectories);
            foreach (var filePath in filePaths)
            {
                string json = File.ReadAllText(filePath);
                JsonNode? node = JsonNode.Parse(json);
                node!["KeyVaultSettings"]!["AzureADCertThumbprint"] = "4EB64DA0E060E20BF38160A9C6676A23C9A70F9B";
                File.WriteAllText(filePath, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
        }

        private static void UpgradeProject(string targetDirectory, List<PackageReference> references)
        {
            var projectFilePaths = Directory.GetFiles(targetDirectory, "*.csproj", SearchOption.AllDirectories);
            foreach (var filePath in projectFilePaths)
            {
                var doc = XDocument.Load(filePath);
                PackageReferenceHelper.MigratePackageReferences(doc, references, filePath);
                PackageReferenceHelper.UpgradeFramework(doc);
                PackageReferenceHelper.UpgradePackageReferences(doc, references);
                doc.Save(filePath);
            }
        }

        private static void UpdateProgramFile(string targetDirectory)
        {
            var programFilePaths = Directory.GetFiles(targetDirectory, "Program.cs", SearchOption.AllDirectories);
            foreach (var filePath in programFilePaths)
            {
                string initialText = File.ReadAllText(filePath);
                string manipulatedText = initialText
                    .Replace("HeroicAutoMapperConfigurator.LoadMapsFromCallerAndReferencedAssemblies();", "")
                    .Replace("== \"-deploytest\"", "== \"-deploytest\" || true")
                    .Replace("args[0].ToLower() : null", "args[0].ToLower() : \"-deploytest\"");

                var programFileDetails = PackageReferenceHelper.GetProgramFileDetails(filePath);
                if (programFileDetails.UsesSqlClient && !programFileDetails.UsesSqlParameter)
                {
                    manipulatedText = manipulatedText.Replace("System.Data.SqlClient", "Microsoft.Data.SqlClient");
                }

                File.WriteAllText(filePath, manipulatedText);
            }
        }
    }
}
