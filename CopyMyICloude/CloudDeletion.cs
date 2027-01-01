namespace CopyMyICloude;

internal enum DeletionState { NoWarning, Unknown, MissingOneDrive, RestartCloud }

// iCloud dla Windows przy starcie szuka wersji OneDrive'a. Bez niej usuwa pliki tylko z komputera i nie wysyła usunięć na serwer.
// Dziennik iCloud nie jest udokumentowany, dlatego wynik służy wyłącznie do ostrzeżenia.
internal static class CloudDeletion
{
    internal const string Command = "winget install --id Microsoft.OneDrive -e --source winget";

    internal static readonly string Logs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        @"Packages\AppleInc.iCloud_nzyj5cx40ttqa\LocalCache\Local\Logs");
    static readonly string[] Programs =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\OneDrive\OneDrive.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft OneDrive\OneDrive.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft OneDrive\OneDrive.exe")
    ];

    internal static DeletionState Check() => Check(Logs, Programs);
    internal static DeletionState Check(string logs, params string[] programs) =>
        !programs.Any(File.Exists) ? DeletionState.MissingOneDrive :
        Disabled(logs) switch { true => DeletionState.RestartCloud, false => DeletionState.NoWarning, null => DeletionState.Unknown };
    internal static bool Warns(DeletionState state) => state is DeletionState.MissingOneDrive or DeletionState.RestartCloud;

    // Liczy się ostatnie uruchomienie iCloud. Data w nazwie dziennika porządkuje pliki.
    // Czytamy początki najwyżej 10 dzienników, bo sprawdzenie działa w wątku interfejsu.
    // Brak wyniku oznacza, że dziennika nie udało się odczytać albo nie ma w nim danych startu.
    static bool? Disabled(string logs)
    {
        string[] files;
        try { files = Directory.GetFiles(logs, "iCloudPhotos.*.log"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        foreach (var path in files.OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase).Take(10))
        {
            // Niedostępny dziennik nie może ukryć wcześniejszego wpisu o wyłączeniu usuwania.
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(file);
                var start = new char[128 * 1024];
                string text = new(start, 0, reader.ReadBlock(start));
                if (text.Contains("Disabling support for sync-up-deletes", StringComparison.Ordinal)) return true;
                if (text.Contains("LogICloudInfo", StringComparison.Ordinal)) return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    internal static string Warning(DeletionState state) => state switch
    {
        DeletionState.MissingOneDrive => "Usuwanie z iCloud może nie działać. Na tym komputerze nie ma OneDrive’a, a iCloud dla Windows wymaga go do wysyłania usunięć.",
        DeletionState.RestartCloud => "Usuwanie z iCloud może nie działać. OneDrive jest zainstalowany, ale iCloud przy ostatnim starcie wyłączył wysyłanie usunięć.",
        _ => ""
    };
}
