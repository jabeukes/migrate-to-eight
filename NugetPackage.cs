using System.Text.Json.Serialization;

namespace MigrateToEight
{
    public class NugetPackage
    {
        [JsonPropertyName("id")]
        public string Name { get; set; } = string.Empty;
        [JsonPropertyName("resolvedVersion")]
        public string ResolvedVersion { get; set; } = string.Empty;
        [JsonPropertyName("vulnerabilities")]
        public Vulnerability[] Vulnerabilities { get; set; } = [];

        public string ProjectFilePath = string.Empty;

        public bool IsTransative {  get; set; } = false;
    }

    public class Vulnerability
    {
        [JsonPropertyName("severity")]
        public string Severity { get; set; } = string.Empty;
    }
}
