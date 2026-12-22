using Haspra.Core.Common;
using Microsoft.Extensions.Configuration;

namespace Haspra.Host.Configuration;

/// <summary>
/// Binds <see cref="HaspraOptions"/> from <see cref="IConfiguration"/> with replace semantics for list
/// properties instead of .NET <c>ConfigurationBinder</c>'s default list-append behavior, while preserving
/// non-empty default initializers when keys are omitted or <c>null</c>.
/// </summary>
public static class HaspraOptionsBinder
{
    public static HaspraOptions Bind(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new HaspraOptions();
        Bind(configuration, options);
        return options;
    }

    public static void Bind(IConfiguration configuration, HaspraOptions target)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(target);

        // Pass 1: flat root config.json / environment variables
        ApplySection(configuration, target);

        // Pass 2: optional nested "Haspra" section override
        var nested = configuration.GetSection(HaspraOptions.SectionName);
        if (nested.GetChildren().Any())
        {
            ApplySection(nested, target);
        }

        target.Normalize();
    }

    private static void ApplySection(IConfiguration section, HaspraOptions target)
    {
        target.OAuth ??= new OAuthOptions();

        // Snapshot previous lists and detach them from target before section.Bind(target)
        // so ConfigurationBinder can never mutate the snapshots or append onto defaults.
        var prevAllowedHosts = target.AllowedHosts;
        var prevAllowedOrigins = target.AllowedOrigins;
        var prevAllowedAdminHosts = target.AllowedAdminHosts;
        var prevRedirectPatterns = target.OAuth.AllowedRedirectUriPatterns;
        var prevWorkspaces = target.Workspaces;

        target.AllowedHosts = [];
        target.AllowedOrigins = [];
        target.AllowedAdminHosts = [];
        target.OAuth.AllowedRedirectUriPatterns = [];
        target.Workspaces = [];

        section.Bind(target);

        target.OAuth ??= new OAuthOptions();

        target.AllowedHosts = BindStringListOrKeep(
            section.GetSection(nameof(HaspraOptions.AllowedHosts)),
            prevAllowedHosts);

        target.AllowedOrigins = BindStringListOrKeep(
            section.GetSection(nameof(HaspraOptions.AllowedOrigins)),
            prevAllowedOrigins);

        target.AllowedAdminHosts = BindStringListOrKeep(
            section.GetSection(nameof(HaspraOptions.AllowedAdminHosts)),
            prevAllowedAdminHosts);

        target.OAuth.AllowedRedirectUriPatterns = BindStringListOrKeep(
            section.GetSection(nameof(HaspraOptions.OAuth))
                .GetSection(nameof(OAuthOptions.AllowedRedirectUriPatterns)),
            prevRedirectPatterns);

        target.Workspaces = BindWorkspacesOrKeep(
            section.GetSection(nameof(HaspraOptions.Workspaces)),
            prevWorkspaces);
    }

    private static List<string> BindStringListOrKeep(
        IConfigurationSection listSection,
        List<string>? previous)
    {
        var children = listSection.GetChildren().ToList();
        if (children.Count > 0)
        {
            return HaspraOptions.NormalizeDistinctStrings(children.Select(c => c.Value ?? string.Empty));
        }

        // JsonConfigurationFileParser emits exact empty string "" for explicit empty JSON arrays [].
        // Omitted keys, JSON null (Value == null), and non-array scalar env vars (e.g. AllowedHosts=*)
        // keep the previous/default list to avoid accidental security downgrades.
        if (listSection.Value is "")
        {
            return [];
        }

        return previous is null ? [] : HaspraOptions.NormalizeDistinctStrings(previous);
    }

    private static List<WorkspaceSeedOptions> BindWorkspacesOrKeep(
        IConfigurationSection workspacesSection,
        List<WorkspaceSeedOptions>? previous)
    {
        var children = workspacesSection.GetChildren().ToList();
        if (children.Count > 0)
        {
            var result = new List<WorkspaceSeedOptions>(children.Count);
            foreach (var child in children)
            {
                result.Add(BindWorkspaceSeed(child));
            }

            return result;
        }

        if (workspacesSection.Value is "")
        {
            return [];
        }

        return previous ?? [];
    }

    private static WorkspaceSeedOptions BindWorkspaceSeed(IConfigurationSection child)
    {
        var seed = new WorkspaceSeedOptions();
        var prevBranches = seed.ProtectedBranches;
        seed.ProtectedBranches = [];

        child.Bind(seed);

        seed.ProtectedBranches = BindStringListOrKeep(
            child.GetSection(nameof(WorkspaceSeedOptions.ProtectedBranches)),
            prevBranches);

        return seed;
    }
}
