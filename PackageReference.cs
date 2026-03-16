namespace MigrateToEight
{
    internal class PackageReference
    {
        public string ProjectFilePath { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string CurrentVersion { get; set; } = string.Empty;
        public string CurrentTargetFramework { get; set; } = string.Empty;
        public int CurrentCount { get; set; }
        public string SuggestedVersion { get; set; } = string.Empty;
        public string Vulnerability {  get; set; } = string.Empty;
        public string TransitiveVulnerabilities { get; set; } = string.Empty;

        public (int?, int?, int?) GetCurrentVersion()
        {
            (int?, int?, int?) currentVersion = default;

            var sections = this.CurrentVersion.Split(".");
            if (sections.Length > 0)
            {
                int.TryParse(sections[0], out var majorResult);
                currentVersion.Item1 = majorResult;
            }
            if (sections.Length > 1)
            {
                int.TryParse(sections[1], out var minorResult);
                currentVersion.Item2 = minorResult;
            }
            if (sections.Length > 2)
            {
                int.TryParse(sections[2], out var patchResult);
                currentVersion.Item3 = patchResult;
            }

            return currentVersion;
        }
    }
}
