using System.Runtime.InteropServices;

// Biblioteki systemowe tylko z System32, nigdy z folderu programu.
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]

namespace CopyMyICloude;

// Dane o oryginale w chmurze. Exact oznacza, że Windows udostępnia zasób oryginalny, a nie edycję lub podgląd.
internal sealed record CloudOriginal(long Size, long MotionSize, bool Exact, bool HasAlternative, bool Ambiguous = false,
    string Signature = "", string MotionSignature = "", long AlternativeSize = 0, string AlternativeSignature = "", bool Unknown = false);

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
               s.alt_size, s.orig_fingerprint, s.compl_fingerprint, s.alt_fingerprint
        FROM fingerprint_paths f JOIN server_items s ON s.asset_id = f.fingerprint
        """;

    internal static Dictionary<string, CloudOriginal>? Load(string? database = null, string? path = null) => Read(
        path == null ? Query : Query + " WHERE f.path = ?1 COLLATE NOCASE", database, path,
        row => new CloudOriginal(Number(row, 1), Number(row, 2), Number(row, 3) == 1, Number(row, 4) > 0, false,
            Word(row, 5), Word(row, 6), Number(row, 4), Word(row, 7),
            // Podpis bez rozmiaru oznacza, że część istnieje, ale nie da się jej sprawdzić.
            (Number(row, 2) <= 0 && Word(row, 6).Length > 0) || (Number(row, 4) <= 0 && Word(row, 7).Length > 0)),
        // Dwa wpisy dla jednej ścieżki nie pozwalają ustalić, którego oryginału dotyczy plik.
        item => item with { Ambiguous = true });

    // Parametry oryginałów wyłącznie do pokazania użytkownikowi.
    internal static Dictionary<string, MediaDetails>? Details(string? database = null) => Read(
        "SELECT f.path, s.codec, s.videoFrameRate, s.master_rec FROM fingerprint_paths f JOIN server_items s ON s.asset_id = f.fingerprint",
        database, null, row =>
        {
            int length = Bytes(row, 3);
            var record = new byte[Math.Max(0, length)];
            if (length > 0) Marshal.Copy(Blob(row, 3), record, 0, length);
            return new MediaDetails(Dimension(record, "resOriginalWidth"u8), Dimension(record, "resOriginalHeight"u8),
                Marshal.PtrToStringUni(Text(row, 1)) ?? "", Number(row, 2));
        }, item => item);

    static string Word(nint row, int column) => Marshal.PtrToStringUni(Text(row, column)) ?? "";

    // Pole rekordu CloudKit: nazwa, a za nią zagnieżdżona liczba w zapisie protobuf.
    internal static int Dimension(ReadOnlySpan<byte> record, ReadOnlySpan<byte> name)
    {
        int start = record.IndexOf(name);
        if (start < 0) return 0;
        var field = record[(start + name.Length)..];
        if (field.Length < 6 || field[0] != 0x12 || field[2] != 0x08 || field[3] != 0x07 || field[4] != 0x20) return 0;
        long value = 0;
        for (int i = 5, shift = 0; i < field.Length && shift < 28; i++, shift += 7)
        {
            value |= (long)(field[i] & 0x7F) << shift;
            if ((field[i] & 0x80) == 0) return value <= 100_000 ? (int)value : 0;
        }
        return 0;
    }

    static Dictionary<string, T>? Read<T>(string sql, string? database, string? path, Func<nint, T> parse, Func<T, T> repeated)
    {
        database ??= Database;
        nint db = 0, statement = 0;
        try
        {
            if (!File.Exists(database)) return null;
            if (Open(database, out db, 1, 0) != 0) return null;
            BusyTimeout(db, 3000);
            if (Prepare(db, sql, -1, out statement, 0) != 0) return null;
            if (path != null && Bind(statement, 1, path, -1, -1) != 0) return null;
            var found = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
            int code;
            while ((code = Step(statement)) == 100)
            {
                if (Marshal.PtrToStringUni(Text(statement, 0)) is not { Length: > 0 } name) continue;
                if (!found.TryAdd(name, parse(statement))) found[name] = repeated(found[name]);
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
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_blob")]
    static extern nint Blob(nint statement, int column);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_bytes")]
    static extern int Bytes(nint statement, int column);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_finalize")]
    static extern int Finalize(nint statement);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_close_v2")]
    static extern int Close(nint db);
}
