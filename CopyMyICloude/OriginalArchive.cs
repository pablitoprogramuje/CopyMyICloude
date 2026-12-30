using System.Buffers;
using System.Security.Cryptography;

namespace CopyMyICloude;

internal sealed record ArchivedPart(string Path, string Signature);
internal sealed record MissingPart(long Size, string Signature);

// Szuka w archiwum prawdziwych oryginałów, np. zgranych przez USB albo pobranych z iCloud.com.
// iCloud przechowuje podpis treści każdego zasobu. Sama zgodność nazwy lub rozmiaru nie wystarcza.
internal static class OriginalArchive
{
    static readonly byte[] Salt = "com.apple.XattrObjectSalt\0com.apple.DataObjectSalt\0"u8.ToArray();

    internal static string Signature(Stream file, CancellationToken token, Action? wait = null)
    {
        using var hash = Begin();
        var buffer = ArrayPool<byte>.Shared.Rent(1024 * 1024);
        try
        {
            int read;
            while ((read = file.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                wait?.Invoke();
                hash.AppendData(buffer, 0, read);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        return End(hash);
    }

    internal static IncrementalHash Begin()
    {
        var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        hash.AppendData(Salt);
        return hash;
    }
    internal static string End(IncrementalHash hash) => Convert.ToBase64String([1, .. hash.GetHashAndReset()]);

    // Zapis Base64 występuje w dwóch odmianach. Różnica znaków nie oznacza innej treści.
    internal static bool Same(string one, string two) => one.Replace('_', '/').Replace('-', '+') == two.Replace('_', '/').Replace('-', '+');

    // Pierwszy bajt określa rodzaj podpisu. Nieznany rodzaj traktujemy jak brak oryginału.
    internal static bool Supported(string? signature)
    {
        if (signature is not { Length: 28 }) return false;
        var bytes = new byte[21];
        return Convert.TryFromBase64String(signature.Replace('_', '/').Replace('-', '+'), bytes, out int count) && count == 21 && bytes[0] == 1;
    }

    internal static int Match(IEnumerable<Entry> entries, string root, Action<string> progress, CancellationToken token, Action? wait = null)
    {
        var needed = entries.Where(x => x.KeepReason != null && x.CanApprove && x.Missing.Length > 0 && x.Missing.All(y => y.Size > 0 && Supported(y.Signature))).ToArray();
        if (needed.Length == 0) return 0;
        var sizes = needed.SelectMany(x => x.Missing).Select(x => x.Size).ToHashSet();
        var files = new Dictionary<long, List<string>>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
        foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
        {
            token.ThrowIfCancellationRequested();
            wait?.Invoke();
            if (!sizes.Contains(file.Length) || file.Extension.Equals(".partial", StringComparison.OrdinalIgnoreCase)) continue;
            if (!files.TryGetValue(file.Length, out var same)) files[file.Length] = same = [];
            same.Add(file.FullName);
        }
        var known = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        int found = 0;
        foreach (var entry in needed)
        {
            var parts = entry.Missing.Select(Find).ToArray();
            if (parts.Any(x => x == null)) continue;
            entry.Archive = parts!;
            found++;
        }
        return found;

        ArchivedPart? Find(MissingPart part)
        {
            foreach (var path in files.GetValueOrDefault(part.Size) ?? [])
            {
                token.ThrowIfCancellationRequested();
                if (!known.TryGetValue(path, out var signature))
                {
                    progress(Path.GetFileName(path));
                    try
                    {
                        using var stream = Transfer.OpenCopy(path);
                        signature = Signature(stream, token, wait);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    known[path] = signature;
                }
                if (signature != null && Same(signature, part.Signature)) return new(path, part.Signature);
            }
            return null;
        }
    }
}
