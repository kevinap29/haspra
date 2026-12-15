using System.Text;

namespace Haspra.Core.Common;

public static class BinaryFileDetector
{
    private const int SampleSizeBytes = 8192;

    public static async Task<bool> IsBinaryOrInvalidUtf8Async(string path, CancellationToken ct = default)
    {
        var buffer = new byte[SampleSizeBytes];
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, useAsync: true);
        var read = await fs.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
        if (read == 0)
        {
            return false;
        }

        for (var i = 0; i < read; i++)
        {
            if (buffer[i] == 0x00)
            {
                return true;
            }
        }

        var isEof = read < buffer.Length || fs.Position >= fs.Length;
        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        try
        {
            var decoder = strictUtf8.GetDecoder();
            // Skip UTF-8 BOM if present at byte 0
            var offset = read >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF ? 3 : 0;
            _ = decoder.GetCharCount(buffer, offset, read - offset, flush: isEof);
            return false;
        }
        catch (DecoderFallbackException)
        {
            return true;
        }
    }
}
