using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Haspra.Core.Common;

public sealed class SdlcBundleConfigStore : ISdlcBundleConfigStore, IDisposable
{
    private static readonly JsonSerializerOptions WriteJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private static readonly JsonDocumentOptions LenientJsonDocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly IOptions<HaspraOptions> _options;
    private readonly IHaspraPathProvider _pathProvider;
    private readonly IOutputRedactor _outputRedactor;
    private readonly ILogger<SdlcBundleConfigStore> _logger;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private volatile string? _currentPath;

    public SdlcBundleConfigStore(
        IOptions<HaspraOptions> options,
        IHaspraPathProvider pathProvider,
        IOutputRedactor outputRedactor,
        ILogger<SdlcBundleConfigStore> logger)
    {
        _options = options;
        _pathProvider = pathProvider;
        _outputRedactor = outputRedactor;
        _logger = logger;
        _currentPath = NormalizeBlank(options.Value.SdlcBundlePath);
    }

    public string? CurrentPath => _currentPath;

    public async Task<Result<string?>> SetPathAsync(string? normalizedPath, CancellationToken ct = default)
    {
        var nextValue = NormalizeBlank(normalizedPath);
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await PersistConfigAsync(nextValue, ct).ConfigureAwait(false);
            _currentPath = nextValue;
            _options.Value.SdlcBundlePath = nextValue;
            return Result<string?>.Success(_currentPath);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var safeMessage = _outputRedactor.Redact(ex.Message);
            _logger.LogError(
                "Failed to persist SdlcBundlePath ({ExceptionType}): {Message}",
                ex.GetType().Name,
                safeMessage);
            return Result<string?>.Failure(
                HaspraErrorCodes.AtomicCommitFailed,
                gate: 5,
                message: $"Failed to persist configuration to disk: {safeMessage}");
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task PersistConfigAsync(string? nextPath, CancellationToken ct)
    {
        _pathProvider.EnsureDirectoriesExist();
        var configPath = _pathProvider.ConfigFilePath;

        JsonObject rootObj;
        if (File.Exists(configPath))
        {
            var rawJson = await File.ReadAllTextAsync(configPath, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(rawJson) &&
                JsonNode.Parse(rawJson, documentOptions: LenientJsonDocumentOptions) is JsonObject parsed)
            {
                rootObj = parsed;
            }
            else
            {
                rootObj = SerializeCurrentOptionsAsObject();
            }
        }
        else
        {
            rootObj = SerializeCurrentOptionsAsObject();
        }

        SetCaseInsensitiveProperty(rootObj, "sdlcBundlePath", nextPath);

        // If a nested "Haspra" section exists and already defines SdlcBundlePath, keep it in sync
        // so startup binding order never re-introduces a stale override.
        var nestedSectionKey = FindCaseInsensitiveKey(rootObj, HaspraOptions.SectionName);
        if (nestedSectionKey is not null && rootObj[nestedSectionKey] is JsonObject nestedObj)
        {
            var nestedPropKey = FindCaseInsensitiveKey(nestedObj, "SdlcBundlePath");
            if (nestedPropKey is not null)
            {
                nestedObj[nestedPropKey] = nextPath is null ? null : JsonValue.Create(nextPath);
            }
        }

        var updatedJson = rootObj.ToJsonString(WriteJsonOptions);
        await AtomicFileWriter.WriteTextAtomicAsync(
            configPath,
            updatedJson,
            restrictUnixPermissions: true,
            ct).ConfigureAwait(false);
    }

    private JsonObject SerializeCurrentOptionsAsObject()
    {
        var json = JsonSerializer.Serialize(_options.Value, WriteJsonOptions);
        return JsonNode.Parse(json) as JsonObject ?? new JsonObject();
    }

    private static void SetCaseInsensitiveProperty(JsonObject obj, string defaultKey, string? value)
    {
        var existingKey = FindCaseInsensitiveKey(obj, "SdlcBundlePath");
        var key = existingKey ?? defaultKey;
        obj[key] = value is null ? null : JsonValue.Create(value);
    }

    private static string? FindCaseInsensitiveKey(JsonObject obj, string targetName)
    {
        foreach (var kvp in obj)
        {
            if (string.Equals(kvp.Key, targetName, StringComparison.OrdinalIgnoreCase))
            {
                return kvp.Key;
            }
        }

        return null;
    }

    private static string? NormalizeBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public void Dispose() => _writeLock.Dispose();
}
