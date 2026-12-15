using Haspra.Core.Common;

namespace Haspra.Security;

public sealed class HaspraPathProvider : IHaspraPathProvider
{
    public HaspraPathProvider(string? overrideDataDir = null, string? overrideCacheDir = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideDataDir))
        {
            DataDirectory = Path.GetFullPath(overrideDataDir);
            CacheDirectory = string.IsNullOrWhiteSpace(overrideCacheDir)
                ? Path.Combine(DataDirectory, "cache")
                : Path.GetFullPath(overrideCacheDir);
        }
        else if (OperatingSystem.IsWindows())
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            DataDirectory = Path.Combine(localAppData, "Haspra");
            CacheDirectory = Path.Combine(DataDirectory, "cache");
        }
        else if (OperatingSystem.IsMacOS())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            DataDirectory = Path.Combine(home, "Library", "Application Support", "Haspra");
            CacheDirectory = Path.Combine(home, "Library", "Caches", "Haspra");
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var xdgConfig = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            var xdgCache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
            DataDirectory = Path.Combine(
                string.IsNullOrWhiteSpace(xdgConfig) ? Path.Combine(home, ".config") : xdgConfig,
                "haspra");
            CacheDirectory = Path.Combine(
                string.IsNullOrWhiteSpace(xdgCache) ? Path.Combine(home, ".cache") : xdgCache,
                "haspra");
        }

        SpillsDirectory = Path.Combine(CacheDirectory, "spills");
        ConfigFilePath = Path.Combine(DataDirectory, "config.json");
        DatabaseFilePath = Path.Combine(DataDirectory, "haspra.db");
        SecretsFilePath = Path.Combine(DataDirectory, "secrets.dat");
    }

    public string DataDirectory { get; }
    public string CacheDirectory { get; }
    public string SpillsDirectory { get; }
    public string ConfigFilePath { get; }
    public string DatabaseFilePath { get; }
    public string SecretsFilePath { get; }

    public void EnsureDirectoriesExist()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(CacheDirectory);
        Directory.CreateDirectory(SpillsDirectory);

        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode dirMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            TrySetUnixMode(DataDirectory, dirMode);
            TrySetUnixMode(CacheDirectory, dirMode);
            TrySetUnixMode(SpillsDirectory, dirMode);
        }
    }

    private static void TrySetUnixMode(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows()) return;
        try { File.SetUnixFileMode(path, mode); } catch { }
    }
}
