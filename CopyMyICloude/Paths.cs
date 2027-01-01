using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CopyMyICloude;

internal static class Paths
{
    internal static readonly string Settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CopyMyICloude");
    internal static bool IsState(string path) => Within(path, Settings);
    internal static void CheckStatePath(string path)
    {
        if (IsState(path)) throw new IOException("Wybierz folder poza ustawieniami i raportami programu.");
    }

    internal static string Normal(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\?\") || path.StartsWith(@"\\.\") ||
            path.Contains('/') || path.IndexOf(':', 2) >= 0)
            throw new IOException(@"Wskaż pełną ścieżkę, np. D:\Zdjęcia lub \\serwer\udział\Zdjęcia.");
        string result = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        foreach (var part in result[Path.GetPathRoot(result)!.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            Segment(part);
        return result;
    }

    internal static string Segment(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.EndsWith('.') || name.EndsWith(' ') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            System.Text.RegularExpressions.Regex.IsMatch(name.Split('.')[0].TrimEnd(),
                @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new IOException($"Nazwa nieobsługiwana w Windows: {name}");
        return name;
    }

    public static string Under(string root, string relative)
    {
        foreach (var part in relative.Split('\\')) Segment(part);
        var file = Path.Combine(root, relative);
        CheckStatePath(file);
        return file;
    }

    internal static bool Within(string path, string root) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + "\\", StringComparison.OrdinalIgnoreCase);

    internal static void Separate(string one, string two)
    {
        if (Within(one, two) || Within(two, one))
            throw new IOException("Źródło i archiwum muszą być rozłączne. Wybierz inny folder.");
    }

    public static string Prepare(string? source, string destination)
    {
        string dest = Normal(destination.Trim());
        CheckStatePath(dest);
        if (source != null) Separate(source, dest);
        foreach (var path in Cloud.Locations(SourceKind.Photos).Concat(Cloud.Locations(SourceKind.Drive)))
            if (Path.IsPathFullyQualified(path) && Within(dest, Normal(path)))
                throw new IOException("Wybierz archiwum poza iCloud.");
        for (string? p = dest; p != null; p = Path.GetDirectoryName(p))
            if (Directory.Exists(p)) { CheckTree(p, false); break; }
        Directory.CreateDirectory(dest);
        CheckTree(dest, false);
        if (source != null) Separate(FinalPath(source), FinalPath(dest));
        return dest;
    }

    internal static IEnumerable<string> Components(string path)
    {
        // Windows nie gwarantuje odczytu atrybutów samego udziału UNC.
        // Jego dostępność sprawdzają operacje otwarcia katalogu i zapisu.
        string? share = path.StartsWith(@"\\", StringComparison.Ordinal) ? Path.GetPathRoot(path) : null;
        for (string? p = path; p != null; p = Path.GetDirectoryName(p))
        {
            if (share != null && p.TrimEnd('\\').Equals(share, StringComparison.OrdinalIgnoreCase)) yield break;
            yield return p;
        }
    }

    public static void CheckTree(string path, bool allowCloud)
    {
        foreach (var p in Components(path))
            if (File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint) && !(allowCloud && IsPlaceholder(p)))
                throw new IOException($"Ścieżka zawiera łącze lub folder synchronizowany: {p}");
    }

    static string FinalPath(string path)
    {
        using var handle = Open(path, 0, 7, 0x02000000);
        var buffer = new StringBuilder(32768);
        uint count = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
        if (count == 0 || count >= buffer.Capacity) throw Error();
        return Path.TrimEndingDirectorySeparator(buffer.ToString());
    }

    internal static long? Available(string folder) =>
        GetDiskFreeSpaceEx(Path.EndsInDirectorySeparator(folder) ? folder : folder + "\\", out ulong bytes, out _, out _)
            ? (long)Math.Min(bytes, long.MaxValue) : null;

    internal static bool IsPlaceholder(string path)
    {
        using var handle = Open(path, 0, 7, 0x02200000);
        if (!GetFileInformationByHandleEx(handle, 9, out var info, 8)) throw Error();
        return (info.Tag & 0xFFFF0FFF) == 0x9000001A;
    }

    // Windows odmawia zwolnienia pliku, którego zmian nie wysłano jeszcze do chmury.
    // Wyłączny uchwyt gwarantuje, że nikt nie czyta pliku w trakcie.
    internal static int Dehydrate(string path, long size, DateTime? modified)
    {
        using var handle = CreateFile(path, 0x80000000 | 0x0002, 0, 0, 3, 0x00200000, 0);
        if (handle.IsInvalid) return Marshal.GetHRForLastWin32Error();
        if (RandomAccess.GetLength(handle) != size || File.GetLastWriteTimeUtc(handle) != modified) return -1;
        return CfDehydratePlaceholder(handle, 0, -1, 0, 0);
    }

    // Blokada zapisu i usunięcie przez ten sam uchwyt wykluczają podmianę po porównaniu.
    internal static void DeleteMatching(string path, Entry item, byte[] digest, CancellationToken token, Action beforeDelete)
    {
        // Samo otwarcie też potrafi czekać na iCloud. Spóźniony uchwyt zostanie zamknięty bez usuwania.
        T Ready<T>(Func<T> open) => item.Guarded ? FolderSource.Limited(open, token) : open();
        using var handle = Ready(() => Open(path, 0x80010000, 1, 0x08000000));
        using var file = new FileStream(handle, FileAccess.Read, 1);
        // iCloud mógł zwolnić lokalną zawartość po skopiowaniu, więc ten odczyt też wymaga limitu czasu.
        byte[] Sum()
        {
            if (!item.Guarded) return Transfer.Hash(file, token);
            // Osobny uchwyt, bo strumień z limitem zamyka swój plik. Uchwyt usuwania nadal blokuje zapis.
            using var limited = new FolderSource.LimitedStream(
                Ready(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1)), token);
            return Transfer.Hash(limited, token);
        }
        if (file.Length != item.Size || File.GetLastWriteTimeUtc(handle) != item.Modified || !Sum().SequenceEqual(digest))
            throw new SourceChangedException("Źródło zmieniło się po zapisie kopii.");
        beforeDelete();
        token.ThrowIfCancellationRequested();
        int delete = 1;
        if (!SetFileInformationByHandle(handle, 4, ref delete, 4)) throw Error();
    }

    internal static uint ThreadId() => GetCurrentThreadId();
    // Przerywa oczekiwanie na chmurę w porzuconym wątku. Plik i jego zawartość pozostają bez zmian.
    internal static void CancelWait(uint id)
    {
        nint thread = OpenThread(1, false, id);
        if (thread == 0) return;
        try { CancelSynchronousIo(thread); } finally { CloseHandle(thread); }
    }

    private static IOException Error() => new(new Win32Exception(Marshal.GetLastWin32Error()).Message);
    private static SafeFileHandle Open(string path, uint access, uint share, uint flags)
    {
        var handle = CreateFile(path, access, share, 0, 3, flags, 0);
        if (handle.IsInvalid) throw Error();
        return handle;
    }

    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] static extern nint OpenThread(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll")] static extern bool CancelSynchronousIo(nint thread);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
    [DllImport("cldapi.dll")]
    static extern int CfDehydratePlaceholder(SafeFileHandle file, long offset, long length, int flags, nint overlapped);
    [StructLayout(LayoutKind.Sequential)] struct TagInfo { public uint Attributes, Tag; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint mode, uint flags, nint template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder name, uint size, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref int data, uint length);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out TagInfo data, uint length);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetDiskFreeSpaceEx(string path, out ulong available, out ulong total, out ulong free);
}
