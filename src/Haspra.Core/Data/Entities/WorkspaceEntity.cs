using System.Text.Json;
using Haspra.Core.Common;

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
            var parsed = JsonSerializer.Deserialize<List<string>>(ProtectedBranchesJson);
            return parsed is null
                ? WorkspaceSeedOptions.DefaultProtectedBranches
                : HaspraOptions.NormalizeDistinctStrings(parsed);
        }
        catch
        {
            return WorkspaceSeedOptions.DefaultProtectedBranches;
        }
    }
}
