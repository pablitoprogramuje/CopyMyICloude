global using System.IO;
using System.ComponentModel;
using System.Globalization;
using Microsoft.Win32;

namespace CopyMyICloude;

internal enum SourceKind { Usb, Photos, Drive, Folder }
internal enum Category { All, Picture, Video, Other }
internal enum Result { Waiting, Reading, Checking, Copied, Existing, Failed, Removed, Kept }

internal sealed class Entry(string id, string relative, long size, DateTime? modified, string? persistent = null)
    : INotifyPropertyChanged
{
    internal string Id => id;
    internal string? Persistent => persistent;
    public string Relative => relative;
    public string Name { get; } = Path.GetFileName(relative);
    public string Folder { get; } = Path.GetDirectoryName(relative) ?? "";
    public string Extension { get; } = Path.GetExtension(relative).TrimStart('.').ToUpperInvariant();
    public string DisplaySize => Format.Bytes(Size);
    public long Size => size;
    public DateTime? Modified => modified;
    public Category Kind => Extension switch {
        "JPG" or "JPEG" or "HEIC" or "HEIF" or "DNG" or "TIFF" or "TIF" or "GIF" or "WEBP" or
        "PNG" or "BMP" or "AVIF" or "RAW" or "JXL" => Category.Picture,
        "MOV" or "MP4" or "M4V" or "AVI" or "MKV" or "3GP" or "HEVC" or "WEBM" or "MPEG" => Category.Video,
        _ => Category.Other
    };
    public string Glyph => Kind switch { Category.Picture => "\uEB9F", Category.Video => "\uE714", _ => "\uE8A5" };
    public string Tone => Kind switch { Category.Picture => "#107568", Category.Video => "#7155C7", _ => "#4066A0" };
    public string Tint => Kind switch { Category.Picture => "#DDF5EF", Category.Video => "#EEE9FC", _ => "#E9F0FD" };
    public bool Chosen { get; set { if (field == value) return; field = value; Notify(nameof(Chosen)); } }
    public bool CanChoose => State != Result.Removed;
    public Result State { get; set { field = value; Notify(nameof(Status)); Notify(nameof(Ink)); Notify(nameof(CanChoose)); } }
    public string Status => State switch {
        Result.Reading => "Odczyt", Result.Checking => "Sprawdzam", Result.Copied => "Skopiowano",
        Result.Existing => "Już jest", Result.Removed => "Usunięto", Result.Kept => "Zachowano",
        Result.Failed => "Błąd", _ => "Gotowy"
    };
    public string Ink => State switch { Result.Failed or Result.Kept => "#AF421D",
        Result.Waiting => "#627389", _ => "#087C69" };
    public string? Detail { get; set { field = value; Notify(nameof(Detail)); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    void Notify(string name) => PropertyChanged?.Invoke(this, new(name));
}

internal static class Format
{
    public static string Bytes(long n)
    {
        if (n < 0) return "—";
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double value = n;
        int i = 0;
        while (value >= 1000 && i < units.Length - 1) { value /= 1000; i++; }
        return $"{value.ToString(i == 0 ? "0" : "0.#", CultureInfo.GetCultureInfo("pl-PL"))} {units[i]}";
    }
    public static string Duration(double seconds) => seconds switch
    {
        < 0 or > 31_536_000 => "—",
        < 60 => $"{Math.Ceiling(seconds)} s",
        < 3600 => $"{(int)seconds / 60} min {(int)seconds % 60} s",
        _ => $"{(int)seconds / 3600} godz. {(int)seconds / 60 % 60} min"
    };
}

internal interface ISource : IDisposable
{
    string Key { get; }
    string? Root { get; }
    void Scan(Action<Entry> add, Action<string> warning, CancellationToken token);
    Stream Read(Entry item);
    void Remove(Entry item, byte[] digest, CancellationToken token, Action beforeDelete);
}

internal sealed class FolderSource(string directory) : ISource
{
    public string Root { get; } = Paths.Normal(directory);
    public string Key => Root;
    public void Dispose() { }

    public void Scan(Action<Entry> add, Action<string> warning, CancellationToken token)
    {
        Paths.CheckStatePath(Root);
        Paths.CheckTree(Root, allowCloud: true);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new(Root));
        while (pending.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var node in folder.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (Paths.IsState(node.FullName) || (node.Attributes & FileAttributes.System) != 0 ||
                            node.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                            node.Name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)) continue;
                        if (node.Attributes.HasFlag(FileAttributes.ReparsePoint) && !Paths.IsPlaceholder(node.FullName))
                        {
                            warning($"Pominięto łącze: {node.Name}");
                            continue;
                        }
                        if (node is DirectoryInfo sub) pending.Push(sub);
                        else if (node is FileInfo file)
                            add(new(file.FullName, Path.GetRelativePath(Root, file.FullName), file.Length, file.LastWriteTimeUtc));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { warning($"{node.Name}: {ex.Message}"); }
                }
            }
            catch (Exception ex) when (folder.FullName != Root && ex is IOException or UnauthorizedAccessException)
            { warning($"{folder.Name}: {ex.Message}"); }
        }
    }

    public Stream Read(Entry item)
    {
        var path = Paths.Under(Root, item.Relative);
        Paths.CheckTree(path, allowCloud: true);
        var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        try
        {
            if (input.Length != item.Size || File.GetLastWriteTimeUtc(input.SafeFileHandle) != item.Modified)
                throw new IOException("Plik zmienił się po odczytaniu listy. Odśwież źródło.");
            return input;
        }
        catch { input.Dispose(); throw; }
    }

    public void Remove(Entry item, byte[] digest, CancellationToken token, Action beforeDelete)
    {
        var path = Paths.Under(Root, item.Relative);
        Paths.CheckTree(path, allowCloud: true);
        Paths.DeleteMatching(path, item, digest, token, beforeDelete);
    }
}

internal static class Cloud
{
    public static IEnumerable<string> Locations(SourceKind kind)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var pics = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        using var reg = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager");
        foreach (var provider in reg?.GetSubKeyNames() ?? [])
        {
            if (!provider.Contains("icloud", StringComparison.OrdinalIgnoreCase) &&
                !provider.Contains("apple", StringComparison.OrdinalIgnoreCase)) continue;
            using var roots = reg?.OpenSubKey(provider + @"\UserSyncRoots");
            if (roots is null) continue;
            foreach (var name in roots.GetValueNames())
            {
                if (roots.GetValue(name) is not string path) continue;
                if ((provider + path).Contains("photo", StringComparison.OrdinalIgnoreCase) == (kind == SourceKind.Photos))
                    yield return path;
            }
        }
        if (kind == SourceKind.Photos)
        {
            yield return Path.Combine(pics, @"iCloud Photos\Photos");
            yield return Path.Combine(home, @"Pictures\iCloud Photos\Photos");
            yield return Path.Combine(pics, "iCloud Photos");
        }
        else
        {
            yield return Path.Combine(home, "iCloudDrive");
            yield return Path.Combine(home, "iCloud Drive");
        }
    }
}
