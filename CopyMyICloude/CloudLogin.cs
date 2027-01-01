using System.Globalization;

namespace CopyMyICloude;

// Po wygaśnięciu logowania iCloud dla Windows nadal pokazuje listę plików, ale żadnego nie pobiera.
// Co około minutę zapisuje wtedy w dzienniku odmowę. Format nie jest udokumentowany, więc brak wpisów nie potwierdza logowania.
internal static class CloudLogin
{
    internal const string Help = "iCloud odrzuca logowanie na tym komputerze, dlatego nie pobiera plików. " +
        "Otwórz aplikację iCloud, zaloguj się ponownie i sprawdź, czy jedno zdjęcie otwiera się w Eksploratorze. Potem uruchom kopiowanie do tego samego folderu.";

    const string Refused = "kAOSErrorInvalidCredentials";
    // Pojedyncza odmowa zdarza się przy odświeżaniu sesji. Dopiero powtórzona w krótkim czasie oznacza brak logowania.
    const int Needed = 2;
    static readonly TimeSpan Recent = TimeSpan.FromMinutes(5);

    internal static bool Expired() => Expired(CloudDeletion.Logs, DateTime.Now);
    internal static bool Expired(string logs, DateTime now)
    {
        string[] files;
        try { files = Directory.GetFiles(logs, "iCloudPhotos.*.log"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        // Krótkie polecenia pomocnicze iCloud zakładają własne dzienniki, więc najnowszy plik nie musi należeć do głównego procesu.
        return files.OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase).Take(10).Any(path => Refuses(path, now));
    }

    static bool Refuses(string path, DateTime now)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            file.Seek(-Math.Min(file.Length, 256 * 1024), SeekOrigin.End);
            using var reader = new StreamReader(file);
            int found = 0;
            while (reader.ReadLine() is { } line)
                if (line.Contains(Refused, StringComparison.Ordinal) && Time(line) is { } time && time <= now.AddMinutes(1) && now - time <= Recent) found++;
            return found >= Needed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // Przykład: [14460 @ Fri Jan 01 2027 10:29:13.340]
    static DateTime? Time(string line)
    {
        int start = line.IndexOf("@ ", StringComparison.Ordinal), end = line.IndexOf(']');
        return start >= 0 && end > start && DateTime.TryParseExact(line[(start + 2)..end], "ddd MMM dd yyyy HH:mm:ss.fff",
            CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var time) ? time : null;
    }
}
