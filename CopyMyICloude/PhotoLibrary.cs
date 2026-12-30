using System.Runtime.InteropServices;

// Biblioteki systemowe tylko z System32, nigdy z folderu programu.
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]

namespace CopyMyICloude;

// Dane o oryginale w chmurze. Exact oznacza, że Windows udostępnia zasób oryginalny, a nie edycję lub podgląd.
internal sealed record CloudOriginal(long Size, long MotionSize, bool Exact, bool HasAlternative, bool Ambiguous = false);

// Odczyt lokalnej bazy iCloud dla Windows. Baza otwierana jest wyłącznie do odczytu.
// To nieudokumentowany format. Każdy błąd oznacza brak danych, a brak danych blokuje usuwanie.
internal static class PhotoLibrary
{
    internal static readonly string Database = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        @"Packages\AppleInc.iCloud_nzyj5cx40ttqa\LocalCache\Local\Apple Inc\iCloudPhotoLibrary\client.db");

    const string Query = """
        SELECT f.path, s.orig_size, s.compl_size,
               f.asset_key = 'resOriginalRes' AND s.has_edits = 0,
               s.alt_size > 0
        FROM fingerprint_paths f JOIN server_items s ON s.asset_id = f.fingerprint
        """;

    internal static Dictionary<string, CloudOriginal>? Load(string? database = null, string? path = null)
    {
        database ??= Database;
        nint db = 0, statement = 0;
        try
        {
            if (!File.Exists(database)) return null;
            if (Open(database, out db, 1, 0) != 0) return null;
            BusyTimeout(db, 3000);
            if (Prepare(db, path == null ? Query : Query + " WHERE f.path = ?1 COLLATE NOCASE", -1, out statement, 0) != 0) return null;
            if (path != null && Bind(statement, 1, path, -1, -1) != 0) return null;
            var found = new Dictionary<string, CloudOriginal>(StringComparer.OrdinalIgnoreCase);
            int code;
            while ((code = Step(statement)) == 100)
            {
                if (Marshal.PtrToStringUni(Text(statement, 0)) is not { Length: > 0 } name) continue;
                var item = new CloudOriginal(Number(statement, 1), Number(statement, 2), Number(statement, 3) == 1, Number(statement, 4) == 1);
                // Dwa wpisy dla jednej ścieżki nie pozwalają ustalić, którego oryginału dotyczy plik.
                if (!found.TryAdd(name, item)) found[name] = found[name] with { Ambiguous = true };
            }
            return code == 101 ? found : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or IOException) { return null; }
        finally
        {
            if (statement != 0) Finalize(statement);
            if (db != 0) Close(db);
        }
    }

    internal static CloudOriginal? Find(string path, string? database = null) => Load(database, path)?.GetValueOrDefault(path);

    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_open_v2")]
    static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string file, out nint db, int flags, nint vfs);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_busy_timeout")]
    static extern int BusyTimeout(nint db, int milliseconds);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_prepare_v2")]
    static extern int Prepare(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int length, out nint statement, nint tail);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_bind_text16", CharSet = CharSet.Unicode)]
    static extern int Bind(nint statement, int index, string value, int length, nint destructor);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_step")]
    static extern int Step(nint statement);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_text16")]
    static extern nint Text(nint statement, int column);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_int64")]
    static extern long Number(nint statement, int column);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_finalize")]
    static extern int Finalize(nint statement);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_close_v2")]
    static extern int Close(nint db);
}
