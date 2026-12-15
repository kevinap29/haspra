using System.Text.Json;

namespace Haspra.Core.Data.Entities;

public sealed class WorkspaceEntity
{
    public string Alias { get; set; } = string.Empty;
    public string RootPath { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public string Policy { get; set; } = "AskApprove";
    public string AutoApproveOverride { get; set; } = "FollowGlobal";
    public string ProtectedBranchesJson { get; set; } = "[\"main\",\"master\",\"production\"]";
    public string CreatedUtc { get; set; } = string.Empty;
    public string UpdatedUtc { get; set; } = string.Empty;

    public IReadOnlyList<string> GetProtectedBranches()
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(ProtectedBranchesJson) ?? ["main", "master", "production"];
        }
        catch
        {
            return ["main", "master", "production"];
        }
    }
}
