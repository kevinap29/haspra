using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Haspra.Core.Common;
using Haspra.Security;
using Microsoft.Win32.SafeHandles;

namespace Haspra.Host.Cli;

public enum ServiceRestartStatus
{
    Restarted = 0,
    NotInstalled = 1,
    Failed = 2
}

public sealed record DaemonVersionVerificationResult(
    bool Verified,
    string? ObservedVersion,
    string? ErrorMessage);

public static partial class ServiceManagerCommand
{
    public const string WindowsHeadlessHostCommand = @"%SystemRoot%\System32\conhost.exe";
    public const string WindowsDaemonTaskName = "HaspraDaemon";
    public const string WindowsTunnelTaskName = "HaspraCloudflared";
    public const string LinuxDaemonUnitName = "haspra.service";
    public const string LinuxTunnelUnitName = "haspra-cloudflared.service";
    public const string MacOsDaemonLabel = "com.haspra.daemon";
    public const string MacOsTunnelLabel = "com.haspra.cloudflared";

    private const int DefaultAdminPort = 5101;
    private const uint ProcessQueryLimitedInformation = 0x1000u;
    private const int ErrorAccessDenied = 5;
    private const int ErrorGenFailure = 31;
    private const int ErrorInvalidParameter = 87;
    private const int ErrorInsufficientBuffer = 122;
    private const int ProcessCommandLineInformation = 60;
    private const int StatusSuccess = 0x00000000;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const int StatusBufferOverflow = unchecked((int)0x80000005);
    private const int StatusBufferTooSmall = unchecked((int)0xC0000023);
    private const int StatusAccessDenied = unchecked((int)0xC0000022);
    private const int StatusProcessIsTerminating = unchecked((int)0xC000010A);
    private const uint MaxCommandLineBufferBytes = 1024u * 1024u;
    private const long MaxHealthProbeResponseBytes = 1024L * 1024L;

    private static readonly TimeSpan WindowsStopSettleDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan WindowsProcessKillExitTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MacOsUnloadSettleDelay = TimeSpan.FromMilliseconds(1000);
    private static readonly TimeSpan DefaultVerifyTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan DefaultVerifyPollInterval = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan PerRequestVerifyTimeout = TimeSpan.FromSeconds(2);
    private static readonly JsonDocumentOptions LenientJsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public nint Buffer;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(
        SafeProcessHandle hProcess,
        uint dwFlags,
        [Out] char[] lpExeName,
        ref uint lpdwSize);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtQueryInformationProcess(
        SafeProcessHandle processHandle,
        int processInformationClass,
        nint processInformation,
        uint processInformationLength,
        out uint returnLength);

    [DllImport("libc", EntryPoint = "getuid", ExactSpelling = true)]
    private static extern uint MacOsGetUid();

    internal sealed class WindowsProcessHandle(
        int processId,
        Func<string?> getExecutablePath,
        Func<string?> getCommandLine,
        Action killTree,
        Func<CancellationToken, Task> waitForExitAsync,
        Action? disposeAction = null) : IDisposable
    {
        public int ProcessId { get; } = processId;
        public Func<string?> GetExecutablePath { get; } = getExecutablePath;
        public Func<string?> GetCommandLine { get; } = getCommandLine;
        public Action KillTree { get; } = killTree;
        public Func<CancellationToken, Task> WaitForExitAsync { get; } = waitForExitAsync;

        public void Dispose() => disposeAction?.Invoke();
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex TunnelIdentifierRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}\$?$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeUnixUserRegex();

    private sealed class Utf8StringWriter : StringWriter
    {
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        public override Encoding Encoding => Utf8NoBom;
    }

    private enum ServiceAction
    {
        Install,
        Uninstall,
        Restart,
        Status
    }

    private enum TargetOs
    {
        Windows,
        Linux,
        MacOs
    }

    private sealed class ParsedArgs
    {
        public bool ShowHelp { get; set; }
        public ServiceAction Action { get; set; }
        public string? WithTunnel { get; set; }
        public bool IsUserScope { get; set; }
        public bool DryRun { get; set; }
    }

    public static bool IsValidTunnelIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && TunnelIdentifierRegex().IsMatch(value);

    public static async Task<int> ExecuteAsync(
        string[] args,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        CancellationToken ct = default,
        string? targetOsOverride = null,
        string? executablePathOverride = null)
    {
        var outWriter = stdout ?? Console.Out;
        var errWriter = stderr ?? Console.Error;

        if (!TryParseArgs(args, out var parsed, out var parseError))
        {
            errWriter.WriteLine(parseError);
            WriteUsage(errWriter);
            return 1;
        }

        if (parsed.ShowHelp)
        {
            WriteUsage(outWriter);
            return 0;
        }

        if (parsed.WithTunnel is not null && !IsValidTunnelIdentifier(parsed.WithTunnel))
        {
            errWriter.WriteLine(
                $"Invalid --with-tunnel identifier '{parsed.WithTunnel}'. Must match ^[A-Za-z0-9][A-Za-z0-9._-]{{0,127}}$ (cannot start with '-', no spaces or shell/XML metacharacters).");
            return 1;
        }

        if (!TryResolveTargetOs(targetOsOverride, out var targetOs))
        {
            errWriter.WriteLine($"Unsupported operating system '{targetOsOverride ?? Environment.OSVersion.Platform.ToString()}'.");
            return 1;
        }

        var exePath = ResolveExecutablePath(executablePathOverride, targetOs);

        return targetOs switch
        {
            TargetOs.Windows => await HandleWindowsAsync(parsed, exePath, outWriter, errWriter, ct).ConfigureAwait(false),
            TargetOs.Linux => await HandleLinuxAsync(parsed, exePath, outWriter, errWriter, ct).ConfigureAwait(false),
            TargetOs.MacOs => await HandleMacOsAsync(parsed, exePath, outWriter, errWriter, ct).ConfigureAwait(false),
            _ => 1
        };
    }

    public static string BuildWindowsTaskXml(
        string executablePath,
        string arguments,
        string description,
        string? workingDirectory = null,
        string? userId = null,
        bool hiddenConsole = true)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            throw new ArgumentException("Executable path cannot be empty.", nameof(executablePath));

        RejectControlChars(executablePath, nameof(executablePath));
        if (executablePath.Contains('"'))
            throw new ArgumentException("Executable path cannot contain double-quote characters.", nameof(executablePath));
        if (executablePath.TrimEnd().EndsWith('\\'))
            throw new ArgumentException("Executable path cannot end with a trailing backslash.", nameof(executablePath));
        RejectControlChars(arguments, nameof(arguments));
        RejectControlChars(description, nameof(description));
        if (workingDirectory is not null) RejectControlChars(workingDirectory, nameof(workingDirectory));

        var resolvedUserId = !string.IsNullOrWhiteSpace(userId)
            ? userId.Trim()
            : (!string.IsNullOrWhiteSpace(Environment.UserDomainName)
                ? $"{Environment.UserDomainName}\\{Environment.UserName}"
                : Environment.UserName);
        if (string.IsNullOrWhiteSpace(resolvedUserId))
        {
            resolvedUserId = "haspra";
        }
        RejectControlChars(resolvedUserId, nameof(userId));

        const string taskNs = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        using var sw = new StringWriter();
        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            OmitXmlDeclaration = false,
            Encoding = Encoding.Unicode
        };

        using (var writer = XmlWriter.Create(sw, settings))
        {
            writer.WriteStartDocument();
            writer.WriteStartElement("Task", taskNs);
            writer.WriteAttributeString("version", "1.2");

            writer.WriteStartElement("RegistrationInfo", taskNs);
            writer.WriteElementString("Description", taskNs, description);
            writer.WriteEndElement();

            writer.WriteStartElement("Triggers", taskNs);
            writer.WriteStartElement("LogonTrigger", taskNs);
            writer.WriteElementString("Enabled", taskNs, "true");
            writer.WriteElementString("UserId", taskNs, resolvedUserId);
            writer.WriteEndElement();
            writer.WriteEndElement();

            writer.WriteStartElement("Principals", taskNs);
            writer.WriteStartElement("Principal", taskNs);
            writer.WriteAttributeString("id", "Author");
            writer.WriteElementString("UserId", taskNs, resolvedUserId);
            writer.WriteElementString("LogonType", taskNs, "InteractiveToken");
            writer.WriteElementString("RunLevel", taskNs, "LeastPrivilege");
            writer.WriteEndElement();
            writer.WriteEndElement();

            writer.WriteStartElement("Settings", taskNs);
            writer.WriteElementString("MultipleInstancesPolicy", taskNs, "IgnoreNew");
            writer.WriteElementString("DisallowStartIfOnBatteries", taskNs, "false");
            writer.WriteElementString("StopIfGoingOnBatteries", taskNs, "false");
            writer.WriteElementString("AllowHardTerminate", taskNs, "true");
            writer.WriteElementString("StartWhenAvailable", taskNs, "true");
            writer.WriteElementString("RunOnlyIfNetworkAvailable", taskNs, "false");
            writer.WriteElementString("AllowStartOnDemand", taskNs, "true");
            writer.WriteElementString("Enabled", taskNs, "true");
            writer.WriteElementString("Hidden", taskNs, "true");
            writer.WriteElementString("RunOnlyIfIdle", taskNs, "false");
            writer.WriteElementString("WakeToRun", taskNs, "false");
            writer.WriteElementString("ExecutionTimeLimit", taskNs, "PT0S");
            writer.WriteElementString("Priority", taskNs, "7");
            writer.WriteStartElement("RestartOnFailure", taskNs);
            writer.WriteElementString("Interval", taskNs, "PT1M");
            writer.WriteElementString("Count", taskNs, "3");
            writer.WriteEndElement();
            writer.WriteEndElement();

            var execCommand = hiddenConsole ? WindowsHeadlessHostCommand : executablePath;
            var execArguments = hiddenConsole
                ? BuildHiddenWindowsCommandLine(executablePath, arguments)
                : arguments;

            writer.WriteStartElement("Actions", taskNs);
            writer.WriteAttributeString("Context", "Author");
            writer.WriteStartElement("Exec", taskNs);
            writer.WriteElementString("Command", taskNs, execCommand);
            if (!string.IsNullOrWhiteSpace(execArguments))
            {
                writer.WriteElementString("Arguments", taskNs, execArguments);
            }
            if (!string.IsNullOrWhiteSpace(workingDirectory))
            {
                writer.WriteElementString("WorkingDirectory", taskNs, workingDirectory);
            }
            writer.WriteEndElement();
            writer.WriteEndElement();

            writer.WriteEndElement();
            writer.WriteEndDocument();
        }

        return sw.ToString();
    }

    public static string BuildSystemdServiceUnit(
        string executablePath,
        string? arguments,
        string description,
        string? runAsUser,
        bool isUserUnit)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            throw new ArgumentException("Executable path cannot be empty.", nameof(executablePath));

        RejectControlChars(executablePath, nameof(executablePath));
        if (arguments is not null) RejectControlChars(arguments, nameof(arguments));
        RejectControlChars(description, nameof(description));
        if (runAsUser is not null) RejectControlChars(runAsUser, nameof(runAsUser));

        var escapedExe = executablePath.Contains(' ') ? $"\"{executablePath}\"" : executablePath;
        var execStart = string.IsNullOrWhiteSpace(arguments) ? escapedExe : $"{escapedExe} {arguments}";

        var lines = new List<string>
        {
            "[Unit]",
            $"Description={description}",
            "After=network-online.target",
            "Wants=network-online.target",
            "",
            "[Service]",
            "Type=simple"
        };

        if (!isUserUnit && !string.IsNullOrWhiteSpace(runAsUser))
        {
            lines.Add($"User={runAsUser}");
        }

        lines.Add($"ExecStart={execStart}");
        lines.Add("Restart=on-failure");
        lines.Add("RestartSec=3");
        lines.Add("Environment=DOTNET_EnableWriteXorExecute=0");
        lines.Add("UMask=0077");
        lines.Add("NoNewPrivileges=true");

        if (!isUserUnit)
        {
            lines.Add("PrivateTmp=true");
        }

        lines.Add("");
        lines.Add("[Install]");
        lines.Add(isUserUnit ? "WantedBy=default.target" : "WantedBy=multi-user.target");
        lines.Add("");

        return string.Join('\n', lines);
    }

    public static string BuildMacOsLaunchAgentPlist(
        string label,
        string executablePath,
        IReadOnlyList<string> arguments,
        string logDir)
    {
        if (string.IsNullOrWhiteSpace(label))
            throw new ArgumentException("Label cannot be empty.", nameof(label));
        if (string.IsNullOrWhiteSpace(executablePath))
            throw new ArgumentException("Executable path cannot be empty.", nameof(executablePath));

        RejectControlChars(label, nameof(label));
        RejectControlChars(executablePath, nameof(executablePath));
        RejectControlChars(logDir, nameof(logDir));
        foreach (var arg in arguments)
        {
            RejectControlChars(arg, nameof(arguments));
        }

        var normalizedLogDir = logDir.TrimEnd('/', '\\');
        var stdoutLog = $"{normalizedLogDir}/{label}.stdout.log";
        var stderrLog = $"{normalizedLogDir}/{label}.stderr.log";

        using var sw = new Utf8StringWriter();
        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            OmitXmlDeclaration = false,
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            NewLineChars = "\n"
        };

        using (var writer = XmlWriter.Create(sw, settings))
        {
            writer.WriteStartDocument();
            writer.WriteDocType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null);
            writer.WriteStartElement("plist");
            writer.WriteAttributeString("version", "1.0");
            writer.WriteStartElement("dict");

            writer.WriteElementString("key", "Label");
            writer.WriteElementString("string", label);

            writer.WriteElementString("key", "ProgramArguments");
            writer.WriteStartElement("array");
            writer.WriteElementString("string", executablePath);
            foreach (var arg in arguments)
            {
                writer.WriteElementString("string", arg);
            }
            writer.WriteEndElement();

            writer.WriteElementString("key", "RunAtLoad");
            writer.WriteStartElement("true");
            writer.WriteEndElement();

            writer.WriteElementString("key", "KeepAlive");
            writer.WriteStartElement("true");
            writer.WriteEndElement();

            writer.WriteElementString("key", "StandardOutPath");
            writer.WriteElementString("string", stdoutLog);

            writer.WriteElementString("key", "StandardErrorPath");
            writer.WriteElementString("string", stderrLog);

            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteEndDocument();
        }

        return sw.ToString();
    }

    public static async Task<ServiceRestartStatus> RestartInstalledServiceAsync(
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct = default,
        bool quietWhenMissing = false,
        string? expectedVersion = null,
        string? executablePathOverride = null)
    {
        if (OperatingSystem.IsWindows())
        {
            var query = await RunProcessAsync("schtasks.exe", ["/Query", "/TN", WindowsDaemonTaskName], ct).ConfigureAwait(false);
            if (query.ExitCode != 0)
            {
                if (!quietWhenMissing)
                {
                    stdout.WriteLine($"No installed Windows scheduled task '{WindowsDaemonTaskName}' found to restart.");
                }

                return ServiceRestartStatus.NotInstalled;
            }

            var resolvedExePath = ResolveExecutablePath(executablePathOverride, TargetOs.Windows);
            var installDir = Path.GetDirectoryName(resolvedExePath) ?? string.Empty;

            var stopped = await StopWindowsDaemonTaskAndProcessesAsync(installDir, stderr, ct).ConfigureAwait(false);
            if (!stopped)
            {
                return ServiceRestartStatus.Failed;
            }

            var start = await RunProcessAsync("schtasks.exe", ["/Run", "/TN", WindowsDaemonTaskName], ct).ConfigureAwait(false);
            if (start.ExitCode != 0)
            {
                stderr.WriteLine($"Failed to restart '{WindowsDaemonTaskName}': {start.CombinedOutput}");
                return ServiceRestartStatus.Failed;
            }

            var probeUri = ResolveAdminProbeEndpoint();
            var verification = await VerifyDaemonVersionAsync(probeUri, expectedVersion, ct).ConfigureAwait(false);
            if (!verification.Verified)
            {
                stderr.WriteLine(verification.ErrorMessage ?? $"Failed to verify '{WindowsDaemonTaskName}' after restart.");
                return ServiceRestartStatus.Failed;
            }

            stdout.WriteLine(string.IsNullOrWhiteSpace(verification.ObservedVersion)
                ? $"Restarted Windows scheduled task '{WindowsDaemonTaskName}'."
                : $"Restarted Windows scheduled task '{WindowsDaemonTaskName}' (running {verification.ObservedVersion}).");
            return ServiceRestartStatus.Restarted;
        }

        if (OperatingSystem.IsLinux())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var userUnit = Path.Combine(home, ".config", "systemd", "user", LinuxDaemonUnitName);
            var systemUnit = $"/etc/systemd/system/{LinuxDaemonUnitName}";

            if (!TryResolveLinuxDaemonUnitScope(userUnit, systemUnit, requestedUserScope: false, out var effectiveUserScope))
            {
                if (!quietWhenMissing)
                {
                    stdout.WriteLine("No installed systemd service found to restart.");
                }

                return ServiceRestartStatus.NotInstalled;
            }

            return await RestartLinuxUnitAsync(effectiveUserScope, stdout, stderr, ct, expectedVersion).ConfigureAwait(false);
        }

        if (OperatingSystem.IsMacOS())
        {
            var plistPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Library", "LaunchAgents", $"{MacOsDaemonLabel}.plist");
            if (!File.Exists(plistPath))
            {
                if (!quietWhenMissing)
                {
                    stdout.WriteLine($"No installed LaunchAgent '{MacOsDaemonLabel}' found to restart.");
                }

                return ServiceRestartStatus.NotInstalled;
            }

            return await RestartMacOsPlistAsync(plistPath, stdout, stderr, ct, expectedVersion).ConfigureAwait(false);
        }

        return ServiceRestartStatus.NotInstalled;
    }

    public static async Task<bool> TryRestartInstalledServiceAsync(
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct = default,
        bool quietWhenMissing = false,
        string? expectedVersion = null)
    {
        var status = await RestartInstalledServiceAsync(
            stdout,
            stderr,
            ct,
            quietWhenMissing: quietWhenMissing,
            expectedVersion: expectedVersion).ConfigureAwait(false);
        return status == ServiceRestartStatus.Restarted;
    }

    public static bool IsMatchingWindowsDaemonBinaryPath(string? candidatePath, string expectedInstallDir)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(expectedInstallDir))
        {
            return false;
        }

        var normalizedCandidate = NormalizeWindowsPathForComparison(candidatePath);
        var normalizedExpectedDir = NormalizeWindowsDirectoryForComparison(expectedInstallDir);
        if (normalizedCandidate is null || normalizedExpectedDir is null)
        {
            return false;
        }

        var lastSep = normalizedCandidate.LastIndexOf('\\');
        if (lastSep < 0 || lastSep >= normalizedCandidate.Length - 1)
        {
            return false;
        }

        var candidateDirRaw = lastSep == 2 && normalizedCandidate[1] == ':'
            ? normalizedCandidate[..(lastSep + 1)]
            : normalizedCandidate[..lastSep];
        var candidateDir = NormalizeWindowsDirectoryForComparison(candidateDirRaw);
        if (candidateDir is null ||
            !string.Equals(candidateDir, normalizedExpectedDir, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var fileName = normalizedCandidate[(lastSep + 1)..];
        if (string.Equals(fileName, "haspra.exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fileName, "haspra.exe.old", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        const string prefix = "haspra.exe.";
        const string suffix = ".old";
        if (fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
            fileName.Length > prefix.Length + suffix.Length)
        {
            var middle = fileName[prefix.Length..^suffix.Length];
            return !string.IsNullOrWhiteSpace(middle) &&
                   middle != "." &&
                   !middle.Contains('\\') &&
                   !middle.Contains('/');
        }

        return false;
    }

    public static bool TryExtractWindowsTaskTunnelIdentifier(string? taskXml, out string tunnelIdentifier)
    {
        tunnelIdentifier = string.Empty;
        if (string.IsNullOrWhiteSpace(taskXml))
        {
            return false;
        }

        try
        {
            var readerSettings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            };
            using var sr = new StringReader(taskXml);
            using var xmlReader = XmlReader.Create(sr, readerSettings);
            var doc = XDocument.Load(xmlReader);

            foreach (var exec in doc.Descendants().Where(e => string.Equals(e.Name.LocalName, "Exec", StringComparison.OrdinalIgnoreCase)))
            {
                var command = exec.Elements()
                    .FirstOrDefault(e => string.Equals(e.Name.LocalName, "Command", StringComparison.OrdinalIgnoreCase))
                    ?.Value?.Trim();
                var arguments = exec.Elements()
                    .FirstOrDefault(e => string.Equals(e.Name.LocalName, "Arguments", StringComparison.OrdinalIgnoreCase))
                    ?.Value?.Trim();

                if (string.IsNullOrWhiteSpace(arguments))
                {
                    continue;
                }

                var argTokens = TokenizeCommandLine(arguments);
                var referencesCloudflared = IsCloudflaredExecutableToken(command) ||
                                            argTokens.Any(IsCloudflaredExecutableToken);
                if (!referencesCloudflared)
                {
                    continue;
                }

                if (TryExtractTunnelIdentifierFromTokens(argTokens, startIndex: 0, out var extracted))
                {
                    tunnelIdentifier = extracted;
                    return true;
                }
            }

            return false;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    public static bool IsMatchingCloudflaredCommandLine(string? commandLine, string tunnelIdentifier)
    {
        if (string.IsNullOrWhiteSpace(commandLine) || !IsValidTunnelIdentifier(tunnelIdentifier))
        {
            return false;
        }

        var tokens = TokenizeCommandLine(commandLine);
        if (tokens.Count < 4 || !IsCloudflaredExecutableToken(tokens[0]))
        {
            return false;
        }

        return TryExtractTunnelIdentifierFromTokens(tokens, startIndex: 1, out var extracted) &&
               string.Equals(extracted, tunnelIdentifier, StringComparison.OrdinalIgnoreCase);
    }

    public static Uri ResolveAdminProbeEndpoint(string? dataDirOverride = null)
    {
        var effectiveDataDir = !string.IsNullOrWhiteSpace(dataDirOverride)
            ? dataDirOverride
            : Environment.GetEnvironmentVariable("HASPRA_DATA_DIR");
        var configPath = new HaspraPathProvider(effectiveDataDir).ConfigFilePath;

        var adminPort = DefaultAdminPort;
        IReadOnlyList<string>? allowedAdminHosts = null;

        if (File.Exists(configPath))
        {
            try
            {
                var rawJson = File.ReadAllText(configPath);
                using var doc = JsonDocument.Parse(rawJson, LenientJsonOptions);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    int? rawPort = null;
                    if (TryGetJsonInt32IgnoreCase(doc.RootElement, "AdminPort", out var rootPort))
                    {
                        rawPort = rootPort;
                    }

                    if (TryGetJsonStringArrayIgnoreCase(doc.RootElement, "AllowedAdminHosts", out var rootHosts))
                    {
                        allowedAdminHosts = rootHosts;
                    }

                    if (TryGetJsonPropertyIgnoreCase(doc.RootElement, HaspraOptions.SectionName, out var nested) &&
                        nested.ValueKind == JsonValueKind.Object)
                    {
                        if (TryGetJsonInt32IgnoreCase(nested, "AdminPort", out var nestedPort))
                        {
                            rawPort = nestedPort;
                        }

                        if (TryGetJsonStringArrayIgnoreCase(nested, "AllowedAdminHosts", out var nestedHosts))
                        {
                            allowedAdminHosts = nestedHosts;
                        }
                    }

                    if (rawPort is >= 1 and <= 65535)
                    {
                        adminPort = rawPort.Value;
                    }
                }
            }
            catch
            {
                adminPort = DefaultAdminPort;
                allowedAdminHosts = null;
            }
        }

        string? selectedHost = null;
        if (allowedAdminHosts is not null)
        {
            foreach (var rawEntry in allowedAdminHosts)
            {
                if (!TryParseAllowedLoopbackAdminHost(rawEntry, out var loopbackHost, out var explicitPort))
                {
                    continue;
                }

                if (explicitPort.HasValue && explicitPort.Value == adminPort)
                {
                    selectedHost = loopbackHost;
                    break;
                }

                selectedHost ??= loopbackHost;
            }
        }

        selectedHost ??= "127.0.0.1";
        return new Uri($"http://{selectedHost}:{adminPort}");
    }

    public static bool TryResolveLinuxDaemonUnitScope(
        string userUnitPath,
        string systemUnitPath,
        bool requestedUserScope,
        out bool effectiveUserScope) =>
        TryResolveLinuxDaemonUnitScope(userUnitPath, systemUnitPath, requestedUserScope, out effectiveUserScope, File.Exists);

    internal static bool TryResolveLinuxDaemonUnitScope(
        string userUnitPath,
        string systemUnitPath,
        bool requestedUserScope,
        out bool effectiveUserScope,
        Func<string, bool> fileExists)
    {
        if (requestedUserScope)
        {
            effectiveUserScope = true;
            return fileExists(userUnitPath);
        }

        if (fileExists(userUnitPath))
        {
            effectiveUserScope = true;
            return true;
        }

        if (fileExists(systemUnitPath))
        {
            effectiveUserScope = false;
            return true;
        }

        effectiveUserScope = false;
        return false;
    }

    public static async Task<DaemonVersionVerificationResult> VerifyDaemonVersionAsync(
        Uri adminBaseUri,
        string? expectedVersion,
        CancellationToken ct = default,
        HttpMessageHandler? httpHandler = null,
        TimeSpan? timeout = null,
        TimeSpan? pollInterval = null)
    {
        var effectiveTimeout = timeout.HasValue && timeout.Value > TimeSpan.Zero
            ? timeout.Value
            : DefaultVerifyTimeout;
        var effectivePollInterval = pollInterval.HasValue && pollInterval.Value > TimeSpan.Zero
            ? pollInterval.Value
            : DefaultVerifyPollInterval;
        var normalizedExpected = TryNormalizeVersionToken(expectedVersion, out var normExp)
            ? normExp
            : null;

        using var ownedHandler = httpHandler is null
            ? new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = PerRequestVerifyTimeout }
            : null;
        using var client = new HttpClient(httpHandler ?? ownedHandler!, disposeHandler: false)
        {
            MaxResponseContentBufferSize = MaxHealthProbeResponseBytes
        };

        var healthUri = new Uri(adminBaseUri, "/admin/api/health");
        var stateUri = new Uri(adminBaseUri, "/admin/api/state");
        var authority = adminBaseUri.GetLeftPart(UriPartial.Authority);

        var sw = Stopwatch.StartNew();
        string? lastObservedNormalized = null;
        string? lastError = null;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var remainingForReq = effectiveTimeout - sw.Elapsed;
            if (remainingForReq <= TimeSpan.Zero)
            {
                remainingForReq = TimeSpan.FromMilliseconds(250);
            }

            var reqTimeout = remainingForReq < PerRequestVerifyTimeout ? remainingForReq : PerRequestVerifyTimeout;
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(reqTimeout);

            try
            {
                using var healthRes = await client.GetAsync(healthUri, reqCts.Token).ConfigureAwait(false);
                if (healthRes.StatusCode == System.Net.HttpStatusCode.OK)
                {
                    var healthBody = await healthRes.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
                    var rawObserved = TryReadHealthVersion(healthBody);

                    if (string.IsNullOrWhiteSpace(rawObserved))
                    {
                        using var stateRes = await client.GetAsync(stateUri, reqCts.Token).ConfigureAwait(false);
                        if (stateRes.StatusCode == System.Net.HttpStatusCode.OK)
                        {
                            var stateBody = await stateRes.Content.ReadAsStringAsync(reqCts.Token).ConfigureAwait(false);
                            rawObserved = TryReadStateHostVersion(stateBody);
                        }
                    }

                    var hasValidObserved = TryNormalizeVersionToken(rawObserved, out var normalizedObserved);
                    if (hasValidObserved)
                    {
                        lastObservedNormalized = normalizedObserved;
                    }

                    if (normalizedExpected is null)
                    {
                        return new DaemonVersionVerificationResult(
                            Verified: true,
                            ObservedVersion: hasValidObserved ? $"v{normalizedObserved}" : null,
                            ErrorMessage: null);
                    }

                    if (hasValidObserved)
                    {
                        if (string.Equals(normalizedObserved, normalizedExpected, StringComparison.OrdinalIgnoreCase))
                        {
                            return new DaemonVersionVerificationResult(
                                Verified: true,
                                ObservedVersion: $"v{normalizedObserved}",
                                ErrorMessage: null);
                        }

                        lastError = $"Daemon on {authority} is running v{normalizedObserved}, expected v{normalizedExpected}.";
                    }
                    else
                    {
                        lastError = $"Daemon on {authority} responded HTTP 200 but did not report a valid version in /admin/api/health or /admin/api/state.";
                    }
                }
                else
                {
                    lastError = $"GET {healthUri} returned HTTP {(int)healthRes.StatusCode} ({healthRes.ReasonPhrase}).";
                }
            }
            catch (HttpRequestException ex)
            {
                lastError = $"Could not reach daemon at {healthUri}: {ex.Message}";
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                lastError = $"Timed out waiting for response from {healthUri}.";
            }
            catch (JsonException ex)
            {
                lastError = $"Daemon at {authority} returned invalid JSON: {ex.Message}";
            }

            var remaining = effectiveTimeout - sw.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            var delay = remaining < effectivePollInterval ? remaining : effectivePollInterval;
            await Task.Delay(delay, ct).ConfigureAwait(false);
        }

        if (lastObservedNormalized is not null && normalizedExpected is not null)
        {
            return new DaemonVersionVerificationResult(
                Verified: false,
                ObservedVersion: $"v{lastObservedNormalized}",
                ErrorMessage: $"Daemon version mismatch on {authority}: running v{lastObservedNormalized}, expected v{normalizedExpected}. An older Haspra process may still be bound to the Admin port.");
        }

        return new DaemonVersionVerificationResult(
            Verified: false,
            ObservedVersion: lastObservedNormalized is not null ? $"v{lastObservedNormalized}" : null,
            ErrorMessage: $"Timed out after {effectiveTimeout.TotalSeconds:0.#}s verifying Haspra daemon at {authority}. {lastError ?? "No healthy response received."}".Trim());
    }

    internal static async Task<bool> StopWindowsDaemonTaskAndProcessesAsync(
        string expectedInstallDir,
        TextWriter stderr,
        CancellationToken ct,
        Func<string, IReadOnlyList<string>, CancellationToken, Task<ProcessRunResult>>? runProcessAsync = null,
        Func<IReadOnlyList<WindowsProcessHandle>>? enumerateCandidates = null,
        int? currentProcessId = null,
        TimeSpan? killExitTimeout = null,
        TimeSpan? settleDelay = null)
    {
        var runner = runProcessAsync ?? RunProcessAsync;
        var enumerator = enumerateCandidates ?? EnumerateLiveWindowsDaemonProcesses;
        var selfPid = currentProcessId ?? Environment.ProcessId;
        var effectiveKillTimeout = killExitTimeout ?? WindowsProcessKillExitTimeout;
        var effectiveSettleDelay = settleDelay ?? WindowsStopSettleDelay;

        var stop = await runner("schtasks.exe", ["/End", "/TN", WindowsDaemonTaskName], ct).ConfigureAwait(false);

        var hadFailure = false;
        var killedAny = false;
        var candidates = enumerator();
        try
        {
            foreach (var candidate in candidates)
            {
                if (candidate.ProcessId == selfPid)
                {
                    continue;
                }

                string? candidatePath;
                try
                {
                    candidatePath = candidate.GetExecutablePath();
                }
                catch (InvalidOperationException)
                {
                    continue;
                }
                catch (Win32Exception ex)
                {
                    stderr.WriteLine(
                        $"Failed to inspect running Haspra process (PID {candidate.ProcessId}): {ex.Message} (Win32 error {ex.NativeErrorCode}). Re-run from an elevated terminal or stop the process manually.");
                    hadFailure = true;
                    continue;
                }

                if (!IsMatchingWindowsDaemonBinaryPath(candidatePath, expectedInstallDir))
                {
                    continue;
                }

                var stoppedProc = await TerminateWindowsProcessAsync(
                    candidate,
                    $"Haspra process (PID {candidate.ProcessId}, '{candidatePath}')",
                    effectiveKillTimeout,
                    stderr,
                    ct).ConfigureAwait(false);
                if (stoppedProc)
                {
                    killedAny = true;
                }
                else
                {
                    hadFailure = true;
                }
            }
        }
        finally
        {
            foreach (var candidate in candidates)
            {
                candidate.Dispose();
            }
        }

        if (!hadFailure && !killedAny && stop.ExitCode == 0 && effectiveSettleDelay > TimeSpan.Zero)
        {
            await Task.Delay(effectiveSettleDelay, ct).ConfigureAwait(false);
        }

        return !hadFailure;
    }

    internal static async Task<bool> StopWindowsTunnelTaskAndProcessesAsync(
        TextWriter stderr,
        CancellationToken ct,
        Func<string, IReadOnlyList<string>, CancellationToken, Task<ProcessRunResult>>? runProcessAsync = null,
        Func<IReadOnlyList<WindowsProcessHandle>>? enumerateCandidates = null,
        int? currentProcessId = null,
        TimeSpan? killExitTimeout = null,
        TimeSpan? settleDelay = null)
    {
        var runner = runProcessAsync ?? RunProcessAsync;
        var enumerator = enumerateCandidates ?? EnumerateLiveWindowsCloudflaredProcesses;
        var selfPid = currentProcessId ?? Environment.ProcessId;
        var effectiveKillTimeout = killExitTimeout ?? WindowsProcessKillExitTimeout;
        var effectiveSettleDelay = settleDelay ?? WindowsStopSettleDelay;

        var xmlQuery = await runner("schtasks.exe", ["/Query", "/TN", WindowsTunnelTaskName, "/XML"], ct).ConfigureAwait(false);
        var targetTunnelId = string.Empty;
        var hasTunnelId = xmlQuery.ExitCode == 0 &&
                          TryExtractWindowsTaskTunnelIdentifier(xmlQuery.Stdout, out targetTunnelId);

        var stop = await runner("schtasks.exe", ["/End", "/TN", WindowsTunnelTaskName], ct).ConfigureAwait(false);

        if (!hasTunnelId)
        {
            if (stop.ExitCode == 0 && effectiveSettleDelay > TimeSpan.Zero)
            {
                await Task.Delay(effectiveSettleDelay, ct).ConfigureAwait(false);
            }

            return true;
        }

        var hadFailure = false;
        var killedAny = false;
        var candidates = enumerator();
        try
        {
            foreach (var candidate in candidates)
            {
                if (candidate.ProcessId == selfPid)
                {
                    continue;
                }

                string? commandLine;
                try
                {
                    commandLine = candidate.GetCommandLine();
                }
                catch (InvalidOperationException)
                {
                    continue;
                }
                catch (Win32Exception ex)
                {
                    stderr.WriteLine(
                        $"Failed to inspect running cloudflared process (PID {candidate.ProcessId}): {ex.Message} (Win32 error {ex.NativeErrorCode}). Re-run from an elevated terminal or stop the tunnel process manually.");
                    hadFailure = true;
                    continue;
                }

                if (!IsMatchingCloudflaredCommandLine(commandLine, targetTunnelId))
                {
                    continue;
                }

                var stoppedProc = await TerminateWindowsProcessAsync(
                    candidate,
                    $"cloudflared tunnel '{targetTunnelId}' (PID {candidate.ProcessId})",
                    effectiveKillTimeout,
                    stderr,
                    ct).ConfigureAwait(false);
                if (stoppedProc)
                {
                    killedAny = true;
                }
                else
                {
                    hadFailure = true;
                }
            }
        }
        finally
        {
            foreach (var candidate in candidates)
            {
                candidate.Dispose();
            }
        }

        if (!hadFailure && !killedAny && stop.ExitCode == 0 && effectiveSettleDelay > TimeSpan.Zero)
        {
            await Task.Delay(effectiveSettleDelay, ct).ConfigureAwait(false);
        }

        return !hadFailure;
    }

    private static async Task<bool> TerminateWindowsProcessAsync(
        WindowsProcessHandle candidate,
        string label,
        TimeSpan killExitTimeout,
        TextWriter stderr,
        CancellationToken ct)
    {
        try
        {
            candidate.KillTree();
        }
        catch (InvalidOperationException)
        {
            return true;
        }
        catch (Win32Exception ex)
        {
            stderr.WriteLine(
                $"Failed to stop {label}: {ex.Message} (Win32 error {ex.NativeErrorCode}). Re-run from an elevated terminal or stop the process manually.");
            return false;
        }

        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        waitCts.CancelAfter(killExitTimeout);
        try
        {
            await candidate.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
            return true;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            stderr.WriteLine(
                $"Timed out waiting {killExitTimeout.TotalSeconds:0.#}s for {label} to exit.");
            return false;
        }
    }

    internal static async Task<ServiceRestartStatus> RestartLinuxUnitAsync(
        bool isUserScope,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct,
        string? expectedVersion = null,
        Func<bool, IReadOnlyList<string>, CancellationToken, Task<ProcessRunResult>>? runSystemctlAsync = null,
        Func<string?, CancellationToken, Task<DaemonVersionVerificationResult>>? verifyVersionAsync = null)
    {
        var systemctl = runSystemctlAsync ?? RunSystemctlAsync;
        var res = await systemctl(isUserScope, ["restart", LinuxDaemonUnitName], ct).ConfigureAwait(false);
        if (res.ExitCode != 0)
        {
            stderr.WriteLine(isUserScope
                ? $"Failed to restart user systemd service: {res.CombinedOutput}"
                : $"Failed to restart systemd service (try with sudo): {res.CombinedOutput}");
            return ServiceRestartStatus.Failed;
        }

        var verifier = verifyVersionAsync ?? ((exp, token) => VerifyDaemonVersionAsync(ResolveAdminProbeEndpoint(), exp, token));
        var verification = await verifier(expectedVersion, ct).ConfigureAwait(false);
        if (!verification.Verified)
        {
            stderr.WriteLine(verification.ErrorMessage ?? $"Failed to verify systemd service '{LinuxDaemonUnitName}' after restart.");
            return ServiceRestartStatus.Failed;
        }

        var versionSuffix = string.IsNullOrWhiteSpace(verification.ObservedVersion)
            ? string.Empty
            : $" (running {verification.ObservedVersion})";
        stdout.WriteLine(isUserScope
            ? $"Restarted user systemd service '{LinuxDaemonUnitName}'{versionSuffix}."
            : $"Restarted systemd service '{LinuxDaemonUnitName}'{versionSuffix}.");
        return ServiceRestartStatus.Restarted;
    }

    internal static async Task<ServiceRestartStatus> RestartMacOsPlistAsync(
        string plistPath,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct,
        string? expectedVersion = null,
        Func<string, IReadOnlyList<string>, CancellationToken, Task<ProcessRunResult>>? runProcessAsync = null,
        Func<CancellationToken, Task<string?>>? resolveUidAsync = null,
        Func<string?, CancellationToken, Task<DaemonVersionVerificationResult>>? verifyVersionAsync = null,
        TimeSpan? settleDelay = null)
    {
        var runner = runProcessAsync ?? RunProcessAsync;
        var uidResolver = resolveUidAsync ?? (token => ResolveMacOsUidAsync(runner, token));
        var effectiveSettleDelay = settleDelay ?? MacOsUnloadSettleDelay;

        var restarted = false;
        var uid = await uidResolver(ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(uid))
        {
            var kickstart = await runner("launchctl", ["kickstart", "-k", $"gui/{uid}/{MacOsDaemonLabel}"], ct).ConfigureAwait(false);
            if (kickstart.ExitCode == 0)
            {
                restarted = true;
            }
        }

        if (!restarted)
        {
            await runner("launchctl", ["unload", plistPath], ct).ConfigureAwait(false);
            if (effectiveSettleDelay > TimeSpan.Zero)
            {
                await Task.Delay(effectiveSettleDelay, ct).ConfigureAwait(false);
            }

            var load = await runner("launchctl", ["load", "-w", plistPath], ct).ConfigureAwait(false);
            if (load.ExitCode != 0)
            {
                stderr.WriteLine($"Failed to restart LaunchAgent: {load.CombinedOutput}");
                return ServiceRestartStatus.Failed;
            }
        }

        var verifier = verifyVersionAsync ?? ((exp, token) => VerifyDaemonVersionAsync(ResolveAdminProbeEndpoint(), exp, token));
        var verification = await verifier(expectedVersion, ct).ConfigureAwait(false);
        if (!verification.Verified)
        {
            stderr.WriteLine(verification.ErrorMessage ?? $"Failed to verify LaunchAgent '{MacOsDaemonLabel}' after restart.");
            return ServiceRestartStatus.Failed;
        }

        var versionSuffix = string.IsNullOrWhiteSpace(verification.ObservedVersion)
            ? string.Empty
            : $" (running {verification.ObservedVersion})";
        stdout.WriteLine($"Restarted LaunchAgent '{MacOsDaemonLabel}'{versionSuffix}.");
        return ServiceRestartStatus.Restarted;
    }

    private static async Task<string?> ResolveMacOsUidAsync(
        Func<string, IReadOnlyList<string>, CancellationToken, Task<ProcessRunResult>> runProcessAsync,
        CancellationToken ct)
    {
        if (OperatingSystem.IsMacOS())
        {
            try
            {
                return MacOsGetUid().ToString(CultureInfo.InvariantCulture);
            }
            catch
            {
                // Fallback to 'id -u' below
            }
        }

        var idRes = await runProcessAsync("id", ["-u"], ct).ConfigureAwait(false);
        if (idRes.ExitCode == 0 &&
            uint.TryParse(idRes.Stdout.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedUid))
        {
            return parsedUid.ToString(CultureInfo.InvariantCulture);
        }

        return null;
    }

    private static string BuildHiddenWindowsCommandLine(string executablePath, string arguments)
    {
        var quotedExe = $"\"{executablePath}\"";
        var targetCmd = string.IsNullOrWhiteSpace(arguments)
            ? quotedExe
            : $"{quotedExe} {arguments}";
        return $"--headless {targetCmd}";
    }

    private static async Task<int> HandleWindowsAsync(
        ParsedArgs parsed,
        string exePath,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var workingDir = Path.GetDirectoryName(exePath);

        if (parsed.Action == ServiceAction.Install)
        {
            var daemonXml = BuildWindowsTaskXml(
                executablePath: exePath,
                arguments: string.Empty,
                description: "Haspra Local Workspace MCP & Admin Daemon",
                workingDirectory: workingDir);

            string? tunnelXml = null;
            string? cloudflaredPath = null;
            if (parsed.WithTunnel is not null)
            {
                cloudflaredPath = parsed.DryRun
                    ? "cloudflared.exe"
                    : TryFindExecutableOnPath("cloudflared.exe", "cloudflared");

                if (cloudflaredPath is null)
                {
                    stderr.WriteLine("'cloudflared' executable was not found in PATH. Install cloudflared first or omit --with-tunnel.");
                    return 1;
                }

                tunnelXml = BuildWindowsTaskXml(
                    executablePath: cloudflaredPath,
                    arguments: $"tunnel run {parsed.WithTunnel}",
                    description: $"Haspra Cloudflare Tunnel ({parsed.WithTunnel})");
            }

            if (parsed.DryRun)
            {
                stdout.WriteLine($"[DRY-RUN] Windows Task XML ({WindowsDaemonTaskName}):");
                stdout.WriteLine(daemonXml);
                stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /Create /TN {WindowsDaemonTaskName} /XML <temp-xml> /F");
                stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /Run /TN {WindowsDaemonTaskName}");

                if (tunnelXml is not null)
                {
                    stdout.WriteLine();
                    stdout.WriteLine($"[DRY-RUN] Windows Task XML ({WindowsTunnelTaskName}):");
                    stdout.WriteLine(tunnelXml);
                    stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /Create /TN {WindowsTunnelTaskName} /XML <temp-xml> /F");
                    stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /Run /TN {WindowsTunnelTaskName}");
                }

                return 0;
            }

            var daemonInstalled = await InstallWindowsTaskAsync(
                WindowsDaemonTaskName,
                daemonXml,
                stdout,
                stderr,
                ct,
                daemonInstallDir: workingDir).ConfigureAwait(false);
            if (!daemonInstalled) return 1;

            if (tunnelXml is not null)
            {
                var tunnelInstalled = await InstallWindowsTaskAsync(
                    WindowsTunnelTaskName,
                    tunnelXml,
                    stdout,
                    stderr,
                    ct).ConfigureAwait(false);
                if (!tunnelInstalled) return 1;
            }

            return 0;
        }

        if (parsed.Action == ServiceAction.Restart)
        {
            if (parsed.DryRun)
            {
                stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /End /TN {WindowsDaemonTaskName}");
                stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /Run /TN {WindowsDaemonTaskName}");
                return 0;
            }

            var restartStatus = await RestartInstalledServiceAsync(
                stdout,
                stderr,
                ct,
                quietWhenMissing: false,
                expectedVersion: HaspraVersion.Current,
                executablePathOverride: exePath).ConfigureAwait(false);
            return restartStatus == ServiceRestartStatus.Restarted ? 0 : 1;
        }

        if (parsed.Action == ServiceAction.Uninstall)
        {
            if (parsed.DryRun)
            {
                stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /End /TN {WindowsDaemonTaskName}");
                stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /Delete /TN {WindowsDaemonTaskName} /F");
                stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /End /TN {WindowsTunnelTaskName} (if present)");
                stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /Delete /TN {WindowsTunnelTaskName} /F (if present)");
                return 0;
            }

            var daemonStopped = await StopWindowsDaemonTaskAndProcessesAsync(workingDir ?? string.Empty, stderr, ct).ConfigureAwait(false);
            var del = await RunProcessAsync("schtasks.exe", ["/Delete", "/TN", WindowsDaemonTaskName, "/F"], ct).ConfigureAwait(false);
            if (del.ExitCode == 0)
            {
                stdout.WriteLine($"Uninstalled Windows scheduled task '{WindowsDaemonTaskName}'.");
            }
            else
            {
                stdout.WriteLine($"Task '{WindowsDaemonTaskName}' was not installed or could not be removed: {del.CombinedOutput}");
            }

            var tunnelStopped = true;
            var tunnelQuery = await RunProcessAsync("schtasks.exe", ["/Query", "/TN", WindowsTunnelTaskName], ct).ConfigureAwait(false);
            if (tunnelQuery.ExitCode == 0)
            {
                tunnelStopped = await StopWindowsTunnelTaskAndProcessesAsync(stderr, ct).ConfigureAwait(false);
                var delTunnel = await RunProcessAsync("schtasks.exe", ["/Delete", "/TN", WindowsTunnelTaskName, "/F"], ct).ConfigureAwait(false);
                if (delTunnel.ExitCode == 0)
                {
                    stdout.WriteLine($"Uninstalled Windows scheduled task '{WindowsTunnelTaskName}'.");
                }
            }

            return daemonStopped && tunnelStopped ? 0 : 1;
        }

        // Status
        if (parsed.DryRun)
        {
            stdout.WriteLine($"[DRY-RUN] Command: schtasks.exe /Query /TN {WindowsDaemonTaskName} /FO LIST");
            return 0;
        }

        var status = await RunProcessAsync("schtasks.exe", ["/Query", "/TN", WindowsDaemonTaskName, "/FO", "LIST"], ct).ConfigureAwait(false);
        if (status.ExitCode == 0)
        {
            stdout.WriteLine(status.Stdout.Trim());
        }
        else
        {
            stdout.WriteLine($"Windows scheduled task '{WindowsDaemonTaskName}' is not installed.");
        }

        var tunnelStatus = await RunProcessAsync("schtasks.exe", ["/Query", "/TN", WindowsTunnelTaskName, "/FO", "LIST"], ct).ConfigureAwait(false);
        if (tunnelStatus.ExitCode == 0)
        {
            stdout.WriteLine();
            stdout.WriteLine(tunnelStatus.Stdout.Trim());
        }

        return status.ExitCode == 0 ? 0 : 1;
    }

    private static async Task<bool> InstallWindowsTaskAsync(
        string taskName,
        string taskXml,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct,
        string? daemonInstallDir = null)
    {
        var existing = await RunProcessAsync("schtasks.exe", ["/Query", "/TN", taskName], ct).ConfigureAwait(false);
        if (existing.ExitCode == 0)
        {
            if (string.Equals(taskName, WindowsDaemonTaskName, StringComparison.OrdinalIgnoreCase))
            {
                var stopped = await StopWindowsDaemonTaskAndProcessesAsync(daemonInstallDir ?? string.Empty, stderr, ct).ConfigureAwait(false);
                if (!stopped)
                {
                    return false;
                }
            }
            else if (string.Equals(taskName, WindowsTunnelTaskName, StringComparison.OrdinalIgnoreCase))
            {
                var stopped = await StopWindowsTunnelTaskAndProcessesAsync(stderr, ct).ConfigureAwait(false);
                if (!stopped)
                {
                    return false;
                }
            }
            else
            {
                var stop = await RunProcessAsync("schtasks.exe", ["/End", "/TN", taskName], ct).ConfigureAwait(false);
                if (stop.ExitCode == 0)
                {
                    await Task.Delay(WindowsStopSettleDelay, ct).ConfigureAwait(false);
                }
            }
        }

        var tempXmlPath = Path.Combine(Path.GetTempPath(), $"haspra-task-{Guid.NewGuid():N}.xml");
        try
        {
            // Windows schtasks.exe loads /XML into a UTF-16 COM BSTR for MSXML6; write UTF-16LE with BOM matching encoding="utf-16".
            await File.WriteAllTextAsync(tempXmlPath, taskXml, Encoding.Unicode, ct).ConfigureAwait(false);

            var create = await RunProcessAsync(
                "schtasks.exe",
                ["/Create", "/TN", taskName, "/XML", tempXmlPath, "/F"],
                ct).ConfigureAwait(false);

            if (create.ExitCode != 0)
            {
                stderr.WriteLine($"Failed to create Windows scheduled task '{taskName}': {create.CombinedOutput}");
                return false;
            }

            var run = await RunProcessAsync("schtasks.exe", ["/Run", "/TN", taskName], ct).ConfigureAwait(false);
            if (run.ExitCode != 0)
            {
                stderr.WriteLine($"Created task '{taskName}', but failed to start it immediately: {run.CombinedOutput}");
                return false;
            }

            stdout.WriteLine($"Installed and started Windows scheduled task '{taskName}'.");
            return true;
        }
        finally
        {
            try { if (File.Exists(tempXmlPath)) File.Delete(tempXmlPath); } catch { }
        }
    }

    private static async Task<int> HandleLinuxAsync(
        ParsedArgs parsed,
        string exePath,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var unitDir = parsed.IsUserScope
            ? $"{home.TrimEnd('/')}/.config/systemd/user"
            : "/etc/systemd/system";
        var daemonUnitPath = $"{unitDir}/{LinuxDaemonUnitName}";
        var tunnelUnitPath = $"{unitDir}/{LinuxTunnelUnitName}";
        var systemctlScopePrefix = parsed.IsUserScope ? "--user " : string.Empty;

        if (parsed.Action == ServiceAction.Install)
        {
            var runAsUser = parsed.IsUserScope
                ? null
                : ResolveLinuxSystemRunAsUser(Environment.GetEnvironmentVariable("SUDO_USER"), Environment.UserName);
            var daemonUnit = BuildSystemdServiceUnit(
                executablePath: exePath,
                arguments: null,
                description: "Haspra Local Workspace MCP & Admin Daemon",
                runAsUser: runAsUser,
                isUserUnit: parsed.IsUserScope);

            string? tunnelUnit = null;
            if (parsed.WithTunnel is not null)
            {
                var cloudflaredPath = parsed.DryRun
                    ? "/usr/bin/cloudflared"
                    : TryFindExecutableOnPath("cloudflared");

                if (cloudflaredPath is null)
                {
                    stderr.WriteLine("'cloudflared' executable was not found in PATH. Install cloudflared first or omit --with-tunnel.");
                    return 1;
                }

                tunnelUnit = BuildSystemdServiceUnit(
                    executablePath: cloudflaredPath,
                    arguments: $"tunnel run {parsed.WithTunnel}",
                    description: $"Haspra Cloudflare Tunnel ({parsed.WithTunnel})",
                    runAsUser: runAsUser,
                    isUserUnit: parsed.IsUserScope);
            }

            if (parsed.DryRun)
            {
                stdout.WriteLine($"[DRY-RUN] Unit path: {daemonUnitPath}");
                stdout.WriteLine(daemonUnit);
                stdout.WriteLine($"[DRY-RUN] Command: systemctl {systemctlScopePrefix}daemon-reload");
                stdout.WriteLine($"[DRY-RUN] Command: systemctl {systemctlScopePrefix}enable --now {LinuxDaemonUnitName}");

                if (tunnelUnit is not null)
                {
                    stdout.WriteLine();
                    stdout.WriteLine($"[DRY-RUN] Unit path: {tunnelUnitPath}");
                    stdout.WriteLine(tunnelUnit);
                    stdout.WriteLine($"[DRY-RUN] Command: systemctl {systemctlScopePrefix}enable --now {LinuxTunnelUnitName}");
                }

                return 0;
            }

            try
            {
                Directory.CreateDirectory(unitDir);
                await CliCommandHandler.WriteFileAtomicAsync(daemonUnitPath, daemonUnit, restrictUnixPermissions: false, ct).ConfigureAwait(false);
                if (tunnelUnit is not null)
                {
                    await CliCommandHandler.WriteFileAtomicAsync(tunnelUnitPath, tunnelUnit, restrictUnixPermissions: false, ct).ConfigureAwait(false);
                }
            }
            catch (UnauthorizedAccessException)
            {
                stderr.WriteLine($"Permission denied writing '{daemonUnitPath}'. Run with sudo or pass --user for a rootless user service.");
                return 1;
            }

            var reload = await RunSystemctlAsync(parsed.IsUserScope, ["daemon-reload"], ct).ConfigureAwait(false);
            if (reload.ExitCode != 0)
            {
                stderr.WriteLine($"systemctl daemon-reload failed: {reload.CombinedOutput}");
                return 1;
            }

            var enable = await RunSystemctlAsync(parsed.IsUserScope, ["enable", "--now", LinuxDaemonUnitName], ct).ConfigureAwait(false);
            if (enable.ExitCode != 0)
            {
                stderr.WriteLine($"Failed to enable/start '{LinuxDaemonUnitName}': {enable.CombinedOutput}");
                return 1;
            }

            stdout.WriteLine($"Installed and started systemd unit: {daemonUnitPath}");

            if (tunnelUnit is not null)
            {
                var enableTunnel = await RunSystemctlAsync(parsed.IsUserScope, ["enable", "--now", LinuxTunnelUnitName], ct).ConfigureAwait(false);
                if (enableTunnel.ExitCode != 0)
                {
                    stderr.WriteLine($"Failed to enable/start '{LinuxTunnelUnitName}': {enableTunnel.CombinedOutput}");
                    return 1;
                }

                stdout.WriteLine($"Installed and started systemd unit: {tunnelUnitPath}");
            }

            return 0;
        }

        if (parsed.Action == ServiceAction.Restart)
        {
            if (parsed.DryRun)
            {
                stdout.WriteLine($"[DRY-RUN] Command: systemctl {systemctlScopePrefix}restart {LinuxDaemonUnitName}");
                return 0;
            }

            var userDaemonUnitPath = $"{home.TrimEnd('/')}/.config/systemd/user/{LinuxDaemonUnitName}";
            var systemDaemonUnitPath = $"/etc/systemd/system/{LinuxDaemonUnitName}";

            if (!TryResolveLinuxDaemonUnitScope(userDaemonUnitPath, systemDaemonUnitPath, parsed.IsUserScope, out var effectiveUserScope))
            {
                stdout.WriteLine(parsed.IsUserScope
                    ? $"No installed user systemd service '{LinuxDaemonUnitName}' found to restart."
                    : "No installed systemd service found to restart.");
                return 1;
            }

            var restartStatus = await RestartLinuxUnitAsync(
                effectiveUserScope,
                stdout,
                stderr,
                ct,
                expectedVersion: HaspraVersion.Current).ConfigureAwait(false);
            return restartStatus == ServiceRestartStatus.Restarted ? 0 : 1;
        }

        if (parsed.Action == ServiceAction.Uninstall)
        {
            if (parsed.DryRun)
            {
                stdout.WriteLine($"[DRY-RUN] Command: systemctl {systemctlScopePrefix}disable --now {LinuxDaemonUnitName}");
                stdout.WriteLine($"[DRY-RUN] Remove: {daemonUnitPath}");
                stdout.WriteLine($"[DRY-RUN] Command: systemctl {systemctlScopePrefix}daemon-reload");
                return 0;
            }

            await RunSystemctlAsync(parsed.IsUserScope, ["disable", "--now", LinuxDaemonUnitName], ct).ConfigureAwait(false);
            if (File.Exists(daemonUnitPath))
            {
                File.Delete(daemonUnitPath);
            }

            if (File.Exists(tunnelUnitPath))
            {
                await RunSystemctlAsync(parsed.IsUserScope, ["disable", "--now", LinuxTunnelUnitName], ct).ConfigureAwait(false);
                File.Delete(tunnelUnitPath);
            }

            await RunSystemctlAsync(parsed.IsUserScope, ["daemon-reload"], ct).ConfigureAwait(false);
            stdout.WriteLine($"Uninstalled systemd service '{LinuxDaemonUnitName}'.");
            return 0;
        }

        // Status
        if (parsed.DryRun)
        {
            stdout.WriteLine($"[DRY-RUN] Command: systemctl {systemctlScopePrefix}status {LinuxDaemonUnitName} --no-pager");
            return 0;
        }

        var status = await RunSystemctlAsync(parsed.IsUserScope, ["status", LinuxDaemonUnitName, "--no-pager"], ct).ConfigureAwait(false);
        stdout.WriteLine(status.CombinedOutput);
        return status.ExitCode;
    }

    private static async Task<int> HandleMacOsAsync(
        ParsedArgs parsed,
        string exePath,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('/', '\\');
        var agentsDir = $"{home}/Library/LaunchAgents";
        var logDir = $"{home}/Library/Logs/Haspra";
        var daemonPlistPath = $"{agentsDir}/{MacOsDaemonLabel}.plist";
        var tunnelPlistPath = $"{agentsDir}/{MacOsTunnelLabel}.plist";

        if (parsed.Action == ServiceAction.Install)
        {
            var daemonPlist = BuildMacOsLaunchAgentPlist(MacOsDaemonLabel, exePath, [], logDir);

            string? tunnelPlist = null;
            if (parsed.WithTunnel is not null)
            {
                var cloudflaredPath = parsed.DryRun
                    ? "/opt/homebrew/bin/cloudflared"
                    : TryFindExecutableOnPath("cloudflared");

                if (cloudflaredPath is null)
                {
                    stderr.WriteLine("'cloudflared' executable was not found in PATH. Install cloudflared first or omit --with-tunnel.");
                    return 1;
                }

                tunnelPlist = BuildMacOsLaunchAgentPlist(
                    MacOsTunnelLabel,
                    cloudflaredPath,
                    ["tunnel", "run", parsed.WithTunnel],
                    logDir);
            }

            if (parsed.DryRun)
            {
                stdout.WriteLine($"[DRY-RUN] LaunchAgent plist: {daemonPlistPath}");
                stdout.WriteLine(daemonPlist);
                stdout.WriteLine($"[DRY-RUN] Command: launchctl load -w {daemonPlistPath}");

                if (tunnelPlist is not null)
                {
                    stdout.WriteLine();
                    stdout.WriteLine($"[DRY-RUN] LaunchAgent plist: {tunnelPlistPath}");
                    stdout.WriteLine(tunnelPlist);
                    stdout.WriteLine($"[DRY-RUN] Command: launchctl load -w {tunnelPlistPath}");
                }

                return 0;
            }

            Directory.CreateDirectory(agentsDir);
            Directory.CreateDirectory(logDir);
            await CliCommandHandler.WriteFileAtomicAsync(daemonPlistPath, daemonPlist, restrictUnixPermissions: false, ct).ConfigureAwait(false);
            await RunProcessAsync("launchctl", ["unload", daemonPlistPath], ct).ConfigureAwait(false);
            var load = await RunProcessAsync("launchctl", ["load", "-w", daemonPlistPath], ct).ConfigureAwait(false);
            if (load.ExitCode != 0)
            {
                stderr.WriteLine($"Failed to load LaunchAgent '{MacOsDaemonLabel}': {load.CombinedOutput}");
                return 1;
            }

            stdout.WriteLine($"Installed and loaded LaunchAgent: {daemonPlistPath}");

            if (tunnelPlist is not null)
            {
                await CliCommandHandler.WriteFileAtomicAsync(tunnelPlistPath, tunnelPlist, restrictUnixPermissions: false, ct).ConfigureAwait(false);
                await RunProcessAsync("launchctl", ["unload", tunnelPlistPath], ct).ConfigureAwait(false);
                var loadTunnel = await RunProcessAsync("launchctl", ["load", "-w", tunnelPlistPath], ct).ConfigureAwait(false);
                if (loadTunnel.ExitCode != 0)
                {
                    stderr.WriteLine($"Failed to load LaunchAgent '{MacOsTunnelLabel}': {loadTunnel.CombinedOutput}");
                    return 1;
                }

                stdout.WriteLine($"Installed and loaded LaunchAgent: {tunnelPlistPath}");
            }

            return 0;
        }

        if (parsed.Action == ServiceAction.Restart)
        {
            if (parsed.DryRun)
            {
                stdout.WriteLine($"[DRY-RUN] Command: launchctl kickstart -k gui/<uid>/{MacOsDaemonLabel}");
                stdout.WriteLine($"[DRY-RUN] Fallback: launchctl unload {daemonPlistPath}");
                stdout.WriteLine($"[DRY-RUN] Fallback: launchctl load -w {daemonPlistPath}");
                return 0;
            }

            if (!File.Exists(daemonPlistPath))
            {
                stdout.WriteLine($"No installed LaunchAgent '{MacOsDaemonLabel}' found to restart.");
                return 1;
            }

            var restartStatus = await RestartMacOsPlistAsync(
                daemonPlistPath,
                stdout,
                stderr,
                ct,
                expectedVersion: HaspraVersion.Current).ConfigureAwait(false);
            return restartStatus == ServiceRestartStatus.Restarted ? 0 : 1;
        }

        if (parsed.Action == ServiceAction.Uninstall)
        {
            if (parsed.DryRun)
            {
                stdout.WriteLine($"[DRY-RUN] Command: launchctl unload {daemonPlistPath}");
                stdout.WriteLine($"[DRY-RUN] Remove: {daemonPlistPath}");
                return 0;
            }

            if (File.Exists(daemonPlistPath))
            {
                await RunProcessAsync("launchctl", ["unload", daemonPlistPath], ct).ConfigureAwait(false);
                File.Delete(daemonPlistPath);
            }

            if (File.Exists(tunnelPlistPath))
            {
                await RunProcessAsync("launchctl", ["unload", tunnelPlistPath], ct).ConfigureAwait(false);
                File.Delete(tunnelPlistPath);
            }

            stdout.WriteLine($"Uninstalled LaunchAgent '{MacOsDaemonLabel}'.");
            return 0;
        }

        // Status
        if (parsed.DryRun)
        {
            stdout.WriteLine($"[DRY-RUN] Command: launchctl list {MacOsDaemonLabel}");
            return 0;
        }

        var status = await RunProcessAsync("launchctl", ["list", MacOsDaemonLabel], ct).ConfigureAwait(false);
        stdout.WriteLine(status.CombinedOutput);
        return status.ExitCode;
    }

    private static Task<ProcessRunResult> RunSystemctlAsync(
        bool isUserScope,
        IReadOnlyList<string> args,
        CancellationToken ct)
    {
        var fullArgs = new List<string>(args.Count + 1);
        if (isUserScope)
        {
            fullArgs.Add("--user");
        }
        fullArgs.AddRange(args);
        return RunProcessAsync("systemctl", fullArgs, ct);
    }

    internal sealed record ProcessRunResult(int ExitCode, string Stdout, string Stderr)
    {
        public string CombinedOutput =>
            string.IsNullOrWhiteSpace(Stderr)
                ? Stdout.Trim()
                : string.IsNullOrWhiteSpace(Stdout)
                    ? Stderr.Trim()
                    : $"{Stdout.Trim()}\n{Stderr.Trim()}";
    }

    private static IReadOnlyList<WindowsProcessHandle> EnumerateLiveWindowsDaemonProcesses() =>
        EnumerateLiveWindowsProcesses(name =>
            string.Equals(name, "haspra", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("haspra.exe", StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<WindowsProcessHandle> EnumerateLiveWindowsCloudflaredProcesses() =>
        EnumerateLiveWindowsProcesses(name =>
            string.Equals(name, "cloudflared", StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<WindowsProcessHandle> EnumerateLiveWindowsProcesses(Func<string, bool> namePredicate)
    {
        var matches = new List<WindowsProcessHandle>();
        foreach (var proc in Process.GetProcesses())
        {
            var matched = false;
            try
            {
                if (namePredicate(proc.ProcessName))
                {
                    var pid = proc.Id;
                    var captured = proc;
                    matches.Add(new WindowsProcessHandle(
                        processId: pid,
                        getExecutablePath: () => TryGetWindowsProcessImagePath(captured),
                        getCommandLine: () => TryGetWindowsProcessCommandLine(pid),
                        killTree: () => captured.Kill(entireProcessTree: true),
                        waitForExitAsync: token => captured.WaitForExitAsync(token),
                        disposeAction: captured.Dispose));
                    matched = true;
                }
            }
            catch (InvalidOperationException)
            {
                // Process exited while enumerating
            }
            finally
            {
                if (!matched)
                {
                    proc.Dispose();
                }
            }
        }

        return matches;
    }

    private static string? TryGetWindowsProcessImagePath(Process process)
    {
        if (!OperatingSystem.IsWindows())
        {
            return process.MainModule?.FileName;
        }

        int pid;
        try
        {
            pid = process.Id;
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        using var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, pid);
        if (handle.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            if (err == ErrorInvalidParameter)
            {
                return null;
            }

            throw new Win32Exception(err);
        }

        var capacity = 1024u;
        while (capacity <= 32768u)
        {
            var buffer = new char[capacity];
            var size = capacity;
            if (QueryFullProcessImageNameW(handle, 0, buffer, ref size))
            {
                return new string(buffer, 0, (int)size);
            }

            var err = Marshal.GetLastWin32Error();
            if (err == ErrorInsufficientBuffer)
            {
                capacity *= 2u;
                continue;
            }

            if (err is ErrorInvalidParameter or ErrorGenFailure)
            {
                try
                {
                    if (process.HasExited)
                    {
                        return null;
                    }
                }
                catch (InvalidOperationException)
                {
                    return null;
                }
            }

            throw new Win32Exception(err);
        }

        return null;
    }

    internal static string? TryGetWindowsProcessCommandLine(int pid)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using var handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, pid);
        if (handle.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            if (err == ErrorInvalidParameter)
            {
                return null;
            }

            throw new Win32Exception(err);
        }

        var minHeaderSize = (uint)Marshal.SizeOf<UnicodeString>();
        var bufferSize = 0u;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (bufferSize == 0u)
            {
                var probeStatus = NtQueryInformationProcess(
                    handle,
                    ProcessCommandLineInformation,
                    nint.Zero,
                    0,
                    out var requiredLength);

                if (probeStatus == StatusAccessDenied)
                {
                    throw new Win32Exception(ErrorAccessDenied);
                }

                if (probeStatus == StatusProcessIsTerminating)
                {
                    return null;
                }

                if (probeStatus is not (StatusInfoLengthMismatch or StatusBufferTooSmall or StatusBufferOverflow) ||
                    requiredLength < minHeaderSize ||
                    requiredLength > MaxCommandLineBufferBytes)
                {
                    return null;
                }

                bufferSize = requiredLength;
            }

            if (bufferSize < minHeaderSize || bufferSize > MaxCommandLineBufferBytes)
            {
                return null;
            }

            var buffer = Marshal.AllocHGlobal((int)bufferSize);
            try
            {
                var status = NtQueryInformationProcess(
                    handle,
                    ProcessCommandLineInformation,
                    buffer,
                    bufferSize,
                    out var returnLength);

                if (status == StatusSuccess)
                {
                    var unicodeString = Marshal.PtrToStructure<UnicodeString>(buffer);
                    if (unicodeString.Length == 0 || unicodeString.Buffer == nint.Zero)
                    {
                        return string.Empty;
                    }

                    var bufStart = (nuint)buffer;
                    var bufEnd = bufStart + bufferSize;
                    var strStart = (nuint)unicodeString.Buffer;
                    if (strStart < bufStart + minHeaderSize || strStart > bufEnd || unicodeString.Length > bufEnd - strStart)
                    {
                        return null;
                    }

                    return Marshal.PtrToStringUni(unicodeString.Buffer, unicodeString.Length / 2);
                }

                if (status == StatusAccessDenied)
                {
                    throw new Win32Exception(ErrorAccessDenied);
                }

                if (status == StatusProcessIsTerminating)
                {
                    return null;
                }

                if (status is StatusInfoLengthMismatch or StatusBufferTooSmall or StatusBufferOverflow)
                {
                    if (returnLength > bufferSize && returnLength >= minHeaderSize && returnLength <= MaxCommandLineBufferBytes)
                    {
                        bufferSize = returnLength;
                        continue;
                    }

                    return null;
                }

                return null;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        return null;
    }

    internal static IReadOnlyList<string> TokenizeCommandLine(string commandLine)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return tokens;
        }

        var i = 0;
        var len = commandLine.Length;
        var current = new StringBuilder();

        while (i < len)
        {
            while (i < len && char.IsWhiteSpace(commandLine[i]))
            {
                i++;
            }

            if (i >= len)
            {
                break;
            }

            current.Clear();
            var inQuotes = false;
            var hasToken = false;

            while (i < len)
            {
                var ch = commandLine[i];
                if (!inQuotes && char.IsWhiteSpace(ch))
                {
                    break;
                }

                if (ch == '\\')
                {
                    var slashCount = 0;
                    while (i < len && commandLine[i] == '\\')
                    {
                        slashCount++;
                        i++;
                    }

                    if (i < len && commandLine[i] == '"')
                    {
                        current.Append('\\', slashCount / 2);
                        if (slashCount % 2 == 1)
                        {
                            current.Append('"');
                            hasToken = true;
                        }
                        else
                        {
                            inQuotes = !inQuotes;
                            hasToken = true;
                        }

                        i++;
                    }
                    else
                    {
                        current.Append('\\', slashCount);
                        hasToken = true;
                    }

                    continue;
                }

                if (ch == '"')
                {
                    if (inQuotes && i + 1 < len && commandLine[i + 1] == '"')
                    {
                        current.Append('"');
                        i += 2;
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                        i++;
                    }

                    hasToken = true;
                    continue;
                }

                current.Append(ch);
                hasToken = true;
                i++;
            }

            if (hasToken)
            {
                tokens.Add(current.ToString());
            }
        }

        return tokens;
    }

    private static bool IsCloudflaredExecutableToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var trimmed = token.Trim().Trim('"');
        var lastSep = trimmed.LastIndexOfAny(['\\', '/']);
        var fileName = lastSep >= 0 ? trimmed[(lastSep + 1)..] : trimmed;
        return string.Equals(fileName, "cloudflared", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(fileName, "cloudflared.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryExtractTunnelIdentifierFromTokens(
        IReadOnlyList<string> tokens,
        int startIndex,
        out string tunnelIdentifier)
    {
        tunnelIdentifier = string.Empty;
        var tunnelIdx = -1;
        for (var i = startIndex; i < tokens.Count; i++)
        {
            if (string.Equals(tokens[i], "tunnel", StringComparison.OrdinalIgnoreCase))
            {
                tunnelIdx = i;
                break;
            }
        }

        if (tunnelIdx < 0)
        {
            return false;
        }

        var runIdx = -1;
        for (var i = tunnelIdx + 1; i < tokens.Count; i++)
        {
            if (string.Equals(tokens[i], "run", StringComparison.OrdinalIgnoreCase))
            {
                runIdx = i;
                break;
            }
        }

        if (runIdx < 0 || runIdx + 1 >= tokens.Count)
        {
            return false;
        }

        var candidate = tokens[runIdx + 1];
        if (!IsValidTunnelIdentifier(candidate))
        {
            return false;
        }

        tunnelIdentifier = candidate;
        return true;
    }

    private static string? NormalizeWindowsPathForComparison(string path)
    {
        var trimmed = path.Trim().Replace('/', '\\');
        if (trimmed.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            trimmed = trimmed[4..];
        }
        else if (trimmed.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            trimmed = trimmed[4..];
        }

        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                return Path.GetFullPath(trimmed);
            }
            catch
            {
                return null;
            }
        }

        return trimmed;
    }

    private static string? NormalizeWindowsDirectoryForComparison(string dir)
    {
        var normalized = NormalizeWindowsPathForComparison(dir);
        if (normalized is null)
        {
            return null;
        }

        if (normalized.Length > 3 || (normalized.Length == 3 && normalized[1] != ':'))
        {
            normalized = normalized.TrimEnd('\\');
        }

        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }

    private static bool TryGetJsonPropertyIgnoreCase(JsonElement obj, string propertyName, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static bool TryGetJsonInt32IgnoreCase(JsonElement obj, string propertyName, out int value)
    {
        value = 0;
        if (!TryGetJsonPropertyIgnoreCase(obj, propertyName, out var prop))
        {
            return false;
        }

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out value))
        {
            return true;
        }

        if (prop.ValueKind == JsonValueKind.String &&
            int.TryParse(prop.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        return false;
    }

    private static bool TryGetJsonStringArrayIgnoreCase(JsonElement obj, string propertyName, out IReadOnlyList<string> values)
    {
        values = [];
        if (!TryGetJsonPropertyIgnoreCase(obj, propertyName, out var prop) || prop.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var list = new List<string>();
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var str = item.GetString();
                if (!string.IsNullOrWhiteSpace(str))
                {
                    list.Add(str);
                }
            }
        }

        values = list;
        return true;
    }

    private static bool TryParseAllowedLoopbackAdminHost(string? rawEntry, out string loopbackHost, out int? explicitPort)
    {
        loopbackHost = string.Empty;
        explicitPort = null;
        if (string.IsNullOrWhiteSpace(rawEntry))
        {
            return false;
        }

        var text = rawEntry.Trim();
        foreach (var ch in text)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch) || ch is '/' or '?' or '#' or '@')
            {
                return false;
            }
        }

        if (!Uri.TryCreate($"http://{text}", UriKind.Absolute, out var candidateUri))
        {
            return false;
        }

        if (candidateUri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(candidateUri.Query) ||
            !string.IsNullOrEmpty(candidateUri.Fragment) ||
            !string.IsNullOrEmpty(candidateUri.UserInfo))
        {
            return false;
        }

        var hostLower = candidateUri.Host.ToLowerInvariant();
        if (hostLower is not ("127.0.0.1" or "localhost" or "[::1]"))
        {
            return false;
        }

        var hasExplicitPort = text.StartsWith('[')
            ? text.Contains("]:", StringComparison.Ordinal)
            : text.Contains(':');
        if (hasExplicitPort)
        {
            if (candidateUri.Port is < 1 or > 65535)
            {
                return false;
            }

            explicitPort = candidateUri.Port;
        }

        loopbackHost = hostLower;
        return true;
    }

    private static bool TryNormalizeVersionToken(string? raw, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        var plusIdx = trimmed.IndexOf('+');
        if (plusIdx >= 0)
        {
            trimmed = trimmed[..plusIdx];
        }

        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        trimmed = trimmed.Trim();
        if (string.IsNullOrEmpty(trimmed) ||
            string.Equals(trimmed, "0.0.0", StringComparison.Ordinal) ||
            string.Equals(trimmed, "0.0.0.0", StringComparison.Ordinal))
        {
            return false;
        }

        normalized = HaspraVersion.NormalizeVersion(trimmed);
        return !string.IsNullOrWhiteSpace(normalized);
    }

    private static string? TryReadHealthVersion(string json)
    {
        using var doc = JsonDocument.Parse(json, LenientJsonOptions);
        if (TryGetJsonPropertyIgnoreCase(doc.RootElement, "version", out var versionProp) &&
            versionProp.ValueKind == JsonValueKind.String)
        {
            return versionProp.GetString();
        }

        return null;
    }

    private static string? TryReadStateHostVersion(string json)
    {
        using var doc = JsonDocument.Parse(json, LenientJsonOptions);
        if (TryGetJsonPropertyIgnoreCase(doc.RootElement, "host", out var hostProp) &&
            hostProp.ValueKind == JsonValueKind.Object &&
            TryGetJsonPropertyIgnoreCase(hostProp, "version", out var versionProp) &&
            versionProp.ValueKind == JsonValueKind.String)
        {
            return versionProp.GetString();
        }

        return null;
    }

    private static async Task<ProcessRunResult> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true
            };
            foreach (var arg in arguments)
            {
                psi.ArgumentList.Add(arg);
            }

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return new ProcessRunResult(-1, string.Empty, $"Failed to start '{fileName}'.");
            }

            proc.StandardInput.Close();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));

            var outTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var errTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

            var stdout = await outTask.ConfigureAwait(false);
            var stderr = await errTask.ConfigureAwait(false);
            return new ProcessRunResult(proc.ExitCode, stdout, stderr);
        }
        catch (Exception ex)
        {
            return new ProcessRunResult(-1, string.Empty, ex.Message);
        }
    }

    private static string? TryFindExecutableOnPath(params string[] candidates)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var name in candidates)
            {
                var full = Path.Combine(dir, name);
                if (File.Exists(full))
                {
                    return full;
                }
            }
        }

        return null;
    }

    private static string ResolveExecutablePath(string? overridePath, TargetOs targetOs)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return overridePath.Trim();
        }

        var current = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(current))
        {
            return current;
        }

        return targetOs switch
        {
            TargetOs.Windows => @"C:\Program Files\Haspra\haspra.exe",
            _ => "/usr/local/bin/haspra"
        };
    }

    private static bool TryResolveTargetOs(string? targetOsOverride, out TargetOs targetOs)
    {
        if (!string.IsNullOrWhiteSpace(targetOsOverride))
        {
            switch (targetOsOverride.Trim().ToLowerInvariant())
            {
                case "windows":
                case "win":
                case "win-x64":
                    targetOs = TargetOs.Windows;
                    return true;
                case "linux":
                case "linux-x64":
                    targetOs = TargetOs.Linux;
                    return true;
                case "macos":
                case "osx":
                case "darwin":
                case "osx-arm64":
                case "osx-x64":
                    targetOs = TargetOs.MacOs;
                    return true;
                default:
                    targetOs = default;
                    return false;
            }
        }

        if (OperatingSystem.IsWindows())
        {
            targetOs = TargetOs.Windows;
            return true;
        }

        if (OperatingSystem.IsLinux())
        {
            targetOs = TargetOs.Linux;
            return true;
        }

        if (OperatingSystem.IsMacOS())
        {
            targetOs = TargetOs.MacOs;
            return true;
        }

        targetOs = default;
        return false;
    }

    public static string ResolveLinuxSystemRunAsUser(string? sudoUser, string fallbackUser)
    {
        if (!string.IsNullOrWhiteSpace(sudoUser))
        {
            var trimmed = sudoUser.Trim();
            if (!string.Equals(trimmed, "root", StringComparison.OrdinalIgnoreCase) &&
                !trimmed.Any(char.IsControl) &&
                SafeUnixUserRegex().IsMatch(trimmed))
            {
                return trimmed;
            }
        }

        return fallbackUser;
    }

    private static void RejectControlChars(string value, string paramName)
    {
        if (value.Any(char.IsControl))
        {
            throw new ArgumentException($"Value for '{paramName}' cannot contain control characters.", paramName);
        }
    }

    private static bool TryParseArgs(string[] args, out ParsedArgs parsed, out string error)
    {
        parsed = new ParsedArgs();
        error = string.Empty;

        var startIndex = args.Length > 0 && string.Equals(args[0].Trim(), "service", StringComparison.OrdinalIgnoreCase)
            ? 1
            : 0;

        if (startIndex >= args.Length)
        {
            error = "Missing service action. Expected: install, uninstall, restart, or status.";
            return false;
        }

        var actionToken = args[startIndex].Trim().ToLowerInvariant();
        if (actionToken is "--help" or "-h" or "help")
        {
            parsed.ShowHelp = true;
            return true;
        }

        switch (actionToken)
        {
            case "install":
                parsed.Action = ServiceAction.Install;
                break;
            case "uninstall":
                parsed.Action = ServiceAction.Uninstall;
                break;
            case "restart":
                parsed.Action = ServiceAction.Restart;
                break;
            case "status":
                parsed.Action = ServiceAction.Status;
                break;
            default:
                error = $"Unknown service action '{actionToken}'. Expected: install, uninstall, restart, or status.";
                return false;
        }

        for (var i = startIndex + 1; i < args.Length; i++)
        {
            var arg = args[i].Trim();
            if (arg is "--help" or "-h")
            {
                parsed.ShowHelp = true;
                return true;
            }

            if (string.Equals(arg, "--user", StringComparison.OrdinalIgnoreCase))
            {
                parsed.IsUserScope = true;
                continue;
            }

            if (string.Equals(arg, "--dry-run", StringComparison.OrdinalIgnoreCase))
            {
                parsed.DryRun = true;
                continue;
            }

            if (string.Equals(arg, "--with-tunnel", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length)
                {
                    error = "Missing value for --with-tunnel.";
                    return false;
                }

                parsed.WithTunnel = args[++i].Trim();
                continue;
            }

            if (arg.StartsWith("--with-tunnel=", StringComparison.OrdinalIgnoreCase))
            {
                parsed.WithTunnel = arg["--with-tunnel=".Length..].Trim();
                continue;
            }

            error = $"Unknown option for 'service': '{arg}'.";
            return false;
        }

        return true;
    }

    private static void WriteUsage(TextWriter writer)
    {
        writer.WriteLine("Usage: haspra service <install|uninstall|restart|status> [options]");
        writer.WriteLine("Options:");
        writer.WriteLine("  --with-tunnel <name-or-uuid>   Also manage companion cloudflared tunnel service");
        writer.WriteLine("  --user                         Install Linux systemd unit in ~/.config/systemd/user");
        writer.WriteLine("  --dry-run                      Print generated unit/XML/plist without modifying OS");
    }
}
