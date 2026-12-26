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
    // 0 = null (legacy/unset), 1 = false, 2 = true
    private int _useBuiltInState;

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
        _useBuiltInState = EncodeNullableBool(options.Value.UseBuiltInSdlcPack);
    }

    public string? CurrentPath => _currentPath;
    public bool? UseBuiltInSdlcPack => DecodeNullableBool(Volatile.Read(ref _useBuiltInState));

    public async Task<Result<string?>> SetPathAsync(string? normalizedPath, CancellationToken ct = default)
    {
        var prefRes = await SetPreferenceAsync(normalizedPath, UseBuiltInSdlcPack, ct).ConfigureAwait(false);
        return prefRes.IsFailure
            ? Result<string?>.Failure(prefRes.Error!)
            : Result<string?>.Success(prefRes.Value!.SdlcBundlePath);
    }

    public async Task<Result<SdlcBundlePreference>> SetPreferenceAsync(
        string? normalizedPath,
        bool? useBuiltInSdlcPack,
        CancellationToken ct = default)
    {
        var nextPath = NormalizeBlank(normalizedPath);
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await PersistConfigAsync(nextPath, useBuiltInSdlcPack, ct).ConfigureAwait(false);
            _currentPath = nextPath;
            Volatile.Write(ref _useBuiltInState, EncodeNullableBool(useBuiltInSdlcPack));
            _options.Value.SdlcBundlePath = nextPath;
            _options.Value.UseBuiltInSdlcPack = useBuiltInSdlcPack;
            return Result<SdlcBundlePreference>.Success(new SdlcBundlePreference(_currentPath, useBuiltInSdlcPack));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var safeMessage = _outputRedactor.Redact(ex.Message);
            _logger.LogError(
                "Failed to persist SDLC bundle settings ({ExceptionType}): {Message}",
                ex.GetType().Name,
                safeMessage);
            return Result<SdlcBundlePreference>.Failure(
                HaspraErrorCodes.AtomicCommitFailed,
                gate: 5,
                message: $"Failed to persist configuration to disk: {safeMessage}");
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task PersistConfigAsync(string? nextPath, bool? useBuiltInSdlcPack, CancellationToken ct)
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

        SetCaseInsensitiveStringProperty(rootObj, "sdlcBundlePath", "SdlcBundlePath", nextPath);

        if (useBuiltInSdlcPack.HasValue || FindCaseInsensitiveKey(rootObj, "UseBuiltInSdlcPack") is not null)
        {
            SetCaseInsensitiveBoolProperty(rootObj, "useBuiltInSdlcPack", "UseBuiltInSdlcPack", useBuiltInSdlcPack);
        }

        // If a nested "Haspra" section exists and already defines SdlcBundlePath or UseBuiltInSdlcPack,
        // keep them in sync so startup binding order never re-introduces a stale override.
        var nestedSectionKey = FindCaseInsensitiveKey(rootObj, HaspraOptions.SectionName);
        if (nestedSectionKey is not null && rootObj[nestedSectionKey] is JsonObject nestedObj)
        {
            var nestedPropKey = FindCaseInsensitiveKey(nestedObj, "SdlcBundlePath");
            if (nestedPropKey is not null)
            {
                nestedObj[nestedPropKey] = nextPath is null ? null : JsonValue.Create(nextPath);
            }

            var nestedBuiltInKey = FindCaseInsensitiveKey(nestedObj, "UseBuiltInSdlcPack");
            if (nestedBuiltInKey is not null)
            {
                nestedObj[nestedBuiltInKey] = useBuiltInSdlcPack.HasValue
                    ? JsonValue.Create(useBuiltInSdlcPack.Value)
                    : null;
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

    private static void SetCaseInsensitiveStringProperty(
        JsonObject obj,
        string defaultKey,
        string lookupName,
        string? value)
    {
        var existingKey = FindCaseInsensitiveKey(obj, lookupName);
        var key = existingKey ?? defaultKey;
        obj[key] = value is null ? null : JsonValue.Create(value);
    }

    private static void SetCaseInsensitiveBoolProperty(
        JsonObject obj,
        string defaultKey,
        string lookupName,
        bool? value)
    {
        var existingKey = FindCaseInsensitiveKey(obj, lookupName);
        var key = existingKey ?? defaultKey;
        obj[key] = value.HasValue ? JsonValue.Create(value.Value) : null;
    }

    private static int EncodeNullableBool(bool? value) => value switch
    {
        true => 2,
        false => 1,
        null => 0
    };

    private static bool? DecodeNullableBool(int state) => state switch
    {
        2 => true,
        1 => false,
        _ => null
    };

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
