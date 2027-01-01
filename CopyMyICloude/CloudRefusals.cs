using System.Text;
using System.Text.RegularExpressions;

namespace CopyMyICloude;

// iCloud zapisuje odmowę serwera w dzienniku od razu, ale otwarcie pliku w Windows czeka dalej nawet kilka minut.
// Dziennik nie jest udokumentowany. Bez rozpoznanego wpisu działa zwykły limit czasu.
internal sealed class CloudRefusals(string logs)
{
    internal static readonly CloudRefusals Shared = new(CloudDeletion.Logs);
    static readonly Regex Missing = new(@"message - Record not found, for: ([0-9A-Fa-f-]{36})", RegexOptions.CultureInvariant);
    static readonly Regex Failed = new(@"File download deferred or failed: ([0-9A-Fa-f-]{36}), (.+?)!?\s*$", RegexOptions.CultureInvariant);
    readonly object sync = new();
    readonly Dictionary<string, long> offsets = new(StringComparer.OrdinalIgnoreCase);
    // Odmowa dotyczy jednego żądania. Późniejszy zwykły błąd tego samego pliku nie jest już odmową.
    readonly HashSet<string> missing = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, long> names = new(StringComparer.OrdinalIgnoreCase);
    long version, next;
    bool started;

    // Znacznik chwili przed żądaniem. Liczą się tylko odmowy odczytane później.
    internal long Mark() { lock (sync) { Update(0); return version; } }
    internal bool Since(string name, long mark, int interval = 300)
    {
        lock (sync) { Update(interval); return names.GetValueOrDefault(name) > mark; }
    }

    void Update(int interval)
    {
        if (interval > 0 && Environment.TickCount64 < next) return;
        next = Environment.TickCount64 + 300;
        try
        {
            foreach (var path in Directory.GetFiles(logs, "iCloudPhotos.*.log").OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase).Take(3))
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                // Wpisy sprzed uruchomienia pomijamy. Dziennik założony później czytamy od początku.
                long from = offsets.TryGetValue(path, out long known) && known <= file.Length ? known : started ? 0 : file.Length;
                offsets[path] = from;
                if (file.Length == from) continue;
                file.Position = from;
                var data = new byte[Math.Min(file.Length - from, 4 * 1024 * 1024)];
                int count = file.ReadAtLeast(data, data.Length, false), end = Array.LastIndexOf(data, (byte)'\n', count - 1) + 1;
                if (end == 0) { if (count == 4 * 1024 * 1024) offsets[path] = from + count; continue; }
                offsets[path] = from + end;
                version++;
                foreach (var line in Encoding.UTF8.GetString(data, 0, end).Split('\n'))
                    if (Missing.Match(line) is { Success: true } lost) missing.Add(lost.Groups[1].Value);
                    else if (Failed.Match(line) is { Success: true } failed && missing.Remove(failed.Groups[1].Value)) names[failed.Groups[2].Value] = version;
            }
            started = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
