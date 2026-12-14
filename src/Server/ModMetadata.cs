using SPTarkov.Server.Core.Models.Spt.Mod;

namespace FullRepairTool;

public sealed class ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.lsxj.fullrepairtool";
    public string Name { get; init; } = "Full Repair Tool";
    public string Author { get; init; } = "LSXJ";
    public List<string> Contributors { get; init; } = new();
    public SemanticVersioning.Version Version { get; init; } = new("1.2.3", false);
    public SemanticVersioning.Range SptVersion { get; init; } = new("~4.1.6", false);
    public bool HasPrepatcher { get; init; } = false;
    public List<string> Incompatibilities { get; init; } = new();
    public Dictionary<string, SemanticVersioning.Range> ModDependencies { get; init; } = new();
    public string Url { get; init; } = "";
    public string License { get; init; } = "MIT";
}
