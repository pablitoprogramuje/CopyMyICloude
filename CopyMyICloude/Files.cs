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
    public long Size { get; private set; } = size;
    public DateTime? Modified { get; private set; } = modified;
    // Dotyczy plików ze Zdjęć w iCloud. Bez pewnego oryginału źródło pozostaje na miejscu.
    internal bool Guarded { get; init; }
    internal bool Offline { get; private set; }
    internal CloudOriginal? Original { get; init; }
    // Zawartość pobrała aplikacja, więc po sprawdzeniu kopii może ją zwolnić. Plików pobranych wcześniej nie ruszamy.
    internal bool Downloaded { get; set; }
    // Serwer odmówił już wydania tego pliku. Przy powtórce iCloud często milczy, więc czekamy krócej.
    // Pamiętamy to do zamknięcia aplikacji, także po odświeżeniu listy i w kolejnych zadaniach.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> refusals = new(StringComparer.OrdinalIgnoreCase);
    public bool Refused
    {
        get => refusals.ContainsKey(Id);
        set { if (value) refusals[Id] = true; else refusals.TryRemove(Id, out _); }
    }
    internal void MarkOffline() => Offline = true;
    // iCloud konwertuje takie filmy przy pobieraniu i nie zawsze je udostępnia, także przy sprawnym połączeniu.
    internal bool Converts => Original is { Exact: true } cloud && cloud.Size != Size;
    internal void Adopt(long length, DateTime time)
    {
        Size = length;
        Modified = time;
        Offline = false;
        foreach (var name in new[] { nameof(DisplaySize), nameof(OriginalSize), nameof(Status), nameof(Ink), nameof(Hint) }) Notify(name);
    }
    bool Different => Original is { } cloud && (!cloud.Exact || cloud.Size != Size);
    public string OriginalSize => Different ? $"oryg. {Format.Bytes(Original!.Size)}" : "";
    // Null oznacza, że plik można usunąć po sprawdzeniu kopii.
    internal string? KeepReason => !Guarded ? null : Original switch
    {
        null => "Nie udało się potwierdzić w danych iCloud, że to oryginał.",
        { Ambiguous: true } => "iCloud wskazuje kilka zdjęć dla tego pliku. Nie można ustalić oryginału.",
        { Unknown: true } => "iCloud ma dodatkową część tego zdjęcia, ale nie podaje jej rozmiaru.",
        { Exact: false } o => $"Windows udostępnia wersję edytowaną lub zmniejszoną ({Format.Bytes(Size)}). Oryginał w iCloud ma {Format.Bytes(o.Size)}.",
        { } o when o.Size != Size => $"iCloud konwertuje ten film w Windows. Oryginał w iCloud ma {Format.Bytes(o.Size)}.",
        { } when Mismatch => "Treść pliku z Windows różni się od oryginału w iCloud mimo tego samego rozmiaru.",
        { MotionSize: > 0 } o => $"Windows nie udostępnia filmu Live Photo ({Format.Bytes(o.MotionSize)}).",
        { HasAlternative: true } => "iCloud ma drugą wersję tego zdjęcia (np. RAW), której Windows nie udostępnia.",
        { } o when !OriginalArchive.Supported(o.Signature) => "iCloud nie podaje podpisu treści, który pozwala potwierdzić oryginał.",
        _ => null
    };
    // Podpis treści odczytanej podczas kopiowania. Dotyczy bieżącego zadania.
    internal string? Content { get; set; }
    bool Mismatch => Content != null && Original is { Exact: true } cloud && cloud.Size == Size &&
        OriginalArchive.Supported(cloud.Signature) && !OriginalArchive.Same(Content, cloud.Signature);
    // Zgoda użytkownika dotyczy tylko bieżącego zadania.
    internal bool Approved { get; set; }
    // Części oryginału znalezione w archiwum po zgodnym podpisie treści. Dotyczy bieżącego zadania.
    internal ArchivedPart[]? Archive { get; set; }
    internal bool Protected => KeepReason != null && !Approved && Archive == null;
    // Czego brakuje w kopii z Windows, aby mieć w archiwum całość z iCloud.
    internal MissingPart[] Missing
    {
        get
        {
            if (Original is not { } cloud) return [];
            var parts = new List<MissingPart>();
            // Bez podpisu nie wiadomo, czy plik z Windows jest oryginałem, nawet przy zgodnym rozmiarze.
            if (!cloud.Exact || cloud.Size != Size || Mismatch || !OriginalArchive.Supported(cloud.Signature)) parts.Add(new(cloud.Size, cloud.Signature));
            if (cloud.MotionSize > 0) parts.Add(new(cloud.MotionSize, cloud.MotionSignature));
            if (cloud.HasAlternative) parts.Add(new(cloud.AlternativeSize, cloud.AlternativeSignature));
            return parts.ToArray();
        }
    }
    internal bool CanApprove => Original is { Ambiguous: false, Unknown: false };
    internal string Loss => Original is not { } cloud ? "Nieznane" : string.Join(", ", new[]
    {
        !cloud.Exact ? "Oryginał sprzed edycji" : cloud.Size != Size ? "Oryginalny zapis filmu" :
            Mismatch ? "Oryginalna treść" :
            !OriginalArchive.Supported(cloud.Signature) ? "Niepotwierdzona treść" : "",
        cloud.MotionSize > 0 ? "Film Live Photo" : "",
        cloud.HasAlternative ? "Druga wersja (np. RAW)" : ""
    }.Where(x => x.Length > 0));
    internal string ReadyLabel => KeepReason == null ? "Gotowy" : Original switch
    {
        null or { Ambiguous: true } or { Unknown: true } => "Niepewny",
        { Exact: false } => "Inna wersja",
        { } o when o.Size != Size => "Konwersja",
        { } when Mismatch => "Inna wersja",
        { MotionSize: > 0 } => "Bez filmu Live",
        { HasAlternative: true } => "Bez RAW",
        _ => "Niepewny"
    };
    public string? Hint => KeepReason is not { } reason ? Detail :
        (Detail == null || Detail == reason ? "" : Detail + "\n") + reason + (State == Result.Removed ? " Oryginał usunięto na życzenie." : " Bez osobnej zgody plik pozostanie w iCloud.");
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
        Result.Failed => "Błąd", _ => ReadyLabel
    };
    public string Ink => State switch { Result.Failed or Result.Kept => "#AF421D",
        Result.Waiting => KeepReason == null ? "#627389" : "#A35A00", _ => "#087C69" };
    public string? Detail { get; set { field = value; Notify(nameof(Detail)); Notify(nameof(Hint)); } }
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
    Stream Read(Entry item, CancellationToken token = default);
    // Po utracie urządzenia dalsze próby odczytu nie mają sensu.
    bool IsLost(Exception error) => false;
    void Remove(Entry item, byte[] digest, CancellationToken token, Action beforeDelete);
    // Kontrola całego zestawu przed pierwszym usunięciem.
    void Verify(Entry item) { }
    // Czy pozycja z listy nadal opisuje plik w źródle.
    bool Unchanged(Entry item) => true;
    // Zwalnia miejsce zajęte przez zawartość pobraną z chmury na potrzeby kopii.
    bool Release(Entry item) => false;
    // Pliki, które źródło ma teraz w zestawie tej pozycji.
    IEnumerable<string> Related(Entry item) => [];
}

// Plik w źródle różni się od skopiowanego. Zostaje w źródle, ale nie świadczy o problemie z pozostałymi.
internal sealed class SourceChangedException(string message) : IOException(message);

internal sealed class FolderSource(string directory, bool photos = false, string? database = null) : ISource
{
    // Przejściowe błędy pobierania z chmury. iCloud zwraca je także w trakcie konwersji filmu.
    static readonly int[] CloudBusy = [388, 389, 391, 393, 426];
    static readonly int[] Delays = [2, 5, 10, 20, 30];
    readonly string[] photoRoots = Cloud.Locations(SourceKind.Photos).Where(Path.IsPathFullyQualified)
        .Select(Path.TrimEndingDirectorySeparator).ToArray();
    public string Root { get; } = Paths.Normal(directory);
    public string Key => Root;
    public void Dispose() { }

    public void Scan(Action<Entry> add, Action<string> warning, CancellationToken token)
    {
        Paths.CheckStatePath(Root);
        Paths.CheckTree(Root, allowCloud: true);
        var library = PhotoLibrary.Load(database);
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
                        {
                            var original = library?.GetValueOrDefault(file.FullName);
                            var entry = new Entry(file.FullName, Path.GetRelativePath(Root, file.FullName), file.Length, file.LastWriteTimeUtc)
                            {
                                Original = original,
                                Guarded = IsPhoto(file.FullName, original)
                            };
                            if (entry.Guarded && IsOffline(file.Attributes)) entry.MarkOffline();
                            add(entry);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { warning($"{node.Name}: {ex.Message}"); }
                }
            }
            catch (Exception ex) when (folder.FullName != Root && ex is IOException or UnauthorizedAccessException)
            { warning($"{folder.Name}: {ex.Message}"); }
        }
    }

    bool IsPhoto(string path, CloudOriginal? original) =>
        photos || original != null || photoRoots.Any(root => Paths.Within(path, root));

    static bool IsOffline(FileAttributes attributes) => ((int)attributes & 0x00441000) != 0;

    // Odczyt z chmury potrafi nie wrócić wcale. Osobny wątek pozwala wtedy pominąć plik albo zatrzymać zadanie.
    internal static T Limited<T>(Func<T> work, CancellationToken token, int limit = 90_000, bool download = false, Func<bool>? refused = null)
    {
        // Porzucone pobierania zajmują wątki do czasu odpowiedzi systemu. Pliki, które już są na dysku, nie czekają na nie.
        for (long end = Environment.TickCount64 + limit; download && Stuck >= 16;)
        {
            if (Environment.TickCount64 >= end) throw new CloudTimeoutException("iCloud nie odpowiada na wcześniejsze żądania. Spróbuj ponownie później.");
            token.WaitHandle.WaitOne(Math.Min(limit, 500));
            token.ThrowIfCancellationRequested();
        }
        uint thread = 0;
        var probe = Task.Factory.StartNew(() => { Volatile.Write(ref thread, Paths.ThreadId()); return work(); }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        bool finished = false, denied = false;
        try
        {
            if (refused == null) finished = Task.WaitAny([probe], limit, token) == 0;
            else
                for (long end = Environment.TickCount64 + limit; !finished && !denied && Environment.TickCount64 < end;)
                    if (!(finished = Task.WaitAny([probe], 300, token) == 0)) denied = refused();
        }
        finally
        {
            if (!finished)
            {
                // Porzucone otwarcie przerywamy, bo inaczej zajmuje miejsce następnym pobraniom.
                if (download && Volatile.Read(ref thread) is var id and not 0 && !probe.IsCompleted) Paths.CancelWait(id);
                Interlocked.Increment(ref stuck);
                probe.ContinueWith(x =>
                {
                    Interlocked.Decrement(ref stuck);
                    if (x.Status == TaskStatus.RanToCompletion) (x.Result as IDisposable)?.Dispose();
                    else _ = x.Exception;
                }, TaskScheduler.Default);
            }
        }
        if (denied) throw new CloudRefusedException();
        if (!finished) throw new CloudTimeoutException("iCloud nie odpowiedział w ciągu 90 s. Pominięto plik. Spróbuj ponownie później.");
        return probe.GetAwaiter().GetResult();
    }
    static int stuck;
    internal static int Stuck => Volatile.Read(ref stuck);

    // Limit obejmuje też dalszą część filmu, bo iCloud może przerwać pobieranie w połowie.
    // Jeden wątek obsługuje cały strumień. Po przekroczeniu czasu sam zamyka plik, gdy system wreszcie odpowie.
    internal sealed class LimitedStream(Stream input, CancellationToken token, int limit = 90_000) : Stream
    {
        readonly SemaphoreSlim request = new(0), answer = new(0);
        readonly byte[] block = new byte[1024 * 1024];
        readonly object sync = new();
        Thread? worker;
        Exception? failure;
        int size, read;
        uint thread;
        bool closed, pending;

        void Work()
        {
            Volatile.Write(ref thread, Paths.ThreadId());
            while (true)
            {
                request.Wait();
                if (closed)
                {
                    // Anulowanie mogło wyprzedzić rozpoczęcie odczytu.
                    lock (sync) if (pending) { pending = false; Interlocked.Decrement(ref stuck); }
                    break;
                }
                failure = null;
                try { read = input.Read(block, 0, size); } catch (Exception ex) { failure = ex; }
                lock (sync)
                {
                    pending = false;
                    if (closed) { Interlocked.Decrement(ref stuck); break; }
                    answer.Release();
                }
            }
            input.Dispose();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            if (worker == null)
            {
                worker = new Thread(Work) { IsBackground = true, Name = "Odczyt iCloud" };
                worker.Start();
            }
            size = Math.Min(count, block.Length);
            lock (sync) pending = true;
            request.Release();
            bool ready = false;
            try { ready = answer.Wait(limit, token); }
            finally { if (!ready) Close(); }
            if (!ready) throw new CloudTimeoutException("iCloud nie odpowiedział w ciągu 90 s. Pominięto plik. Spróbuj ponownie później.");
            if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
            Buffer.BlockCopy(block, 0, buffer, offset, read);
            return read;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                lock (sync)
                {
                    if (!closed)
                    {
                        closed = true;
                        if (worker == null) input.Dispose();
                        else if (pending)
                        {
                            Interlocked.Increment(ref stuck);
                            // Przerwany odczyt zwalnia wątek, uchwyt i bufor. Blokada gwarantuje, że wątek jeszcze działa.
                            if (Volatile.Read(ref thread) is var id and not 0) Paths.CancelWait(id);
                        }
                        else request.Release();
                    }
                }
            // Wolny strumień zamykamy od razu, aby nie blokował pliku przed usunięciem.
            if (disposing && worker != null && !pending) worker.Join(5000);
            base.Dispose(disposing);
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => input.Length;
        public override long Position { get => input.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // iCloud konwertuje filmy dopiero przy pobieraniu. Zmienia wtedy rozmiar i datę pliku z listy.
    static void Download(Entry item, string path, CancellationToken token)
    {
        bool remote = IsOffline(File.GetAttributes(path));
        long mark = CloudRefusals.Shared.Mark();
        bool Refused() => item.Guarded && CloudRefusals.Shared.Since(item.Name, mark);
        // Limit obejmuje wszystkie próby, bo system sam zgłasza błąd po minucie i każda powtórka trwałaby tyle samo. Konwersja filmu potrzebuje więcej czasu.
        long end = item.Converts ? long.MaxValue : Environment.TickCount64 + (item.Refused ? 20_000 : 90_000);
        IOException Denied(bool fresh) { item.Refused = true; return new CloudRefusedException(fresh); }
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var (length, time) = Limited(() =>
                {
                    using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
                    file.ReadByte();
                    return (file.Length, File.GetLastWriteTimeUtc(file.SafeFileHandle));
                }, token, (int)Math.Clamp(end - Environment.TickCount64, 1000, 90_000), true, Refused);
                if (length == 0 && item.Size > 0) throw new EmptySourceException("iCloud zwrócił pusty plik. Spróbuj ponownie później.");
                item.Adopt(length, time);
                item.Downloaded = remote;
                item.Refused = false;
                return;
            }
            catch (CloudRefusedException) { throw Denied(true); }
            catch (CloudTimeoutException) when (item.Refused) { throw Denied(false); }
            catch (IOException ex) when ((ex.HResult & 0xFFFF0000) == 0x80070000 && CloudBusy.Contains(ex.HResult & 0xFFFF))
            {
                if (Refused()) throw Denied(true);
                if (item.Refused && Environment.TickCount64 >= end) throw Denied(false);
                if (Environment.TickCount64 >= end) throw new CloudTimeoutException("iCloud nie odpowiedział w ciągu 90 s. Pominięto plik. Spróbuj ponownie później.");
                if (attempt >= Delays.Length)
                    throw new IOException($"iCloud nie udostępnił pliku mimo {attempt + 1} prób. Spróbuj później lub otwórz go w Eksploratorze. {ex.Message}");
                token.WaitHandle.WaitOne((int)Math.Clamp(end - Environment.TickCount64, 0, Delays[attempt] * 1000));
            }
        }
    }

    public Stream Read(Entry item, CancellationToken token = default)
    {
        var path = Paths.Under(Root, item.Relative);
        Paths.CheckTree(path, allowCloud: true);
        if (item.Offline) Download(item, path, token);
        FileStream Open() => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        var input = item.Guarded ? Limited(Open, token) : Open();
        try
        {
            if (input.Length != item.Size || File.GetLastWriteTimeUtc(input.SafeFileHandle) != item.Modified)
                throw new SourceChangedException("Plik zmienił się po odczytaniu listy. Odśwież źródło.");
            return item.Guarded ? new LimitedStream(input, token) : input;
        }
        catch { input.Dispose(); throw; }
    }

    public bool Release(Entry item)
    {
        try
        {
            var path = Paths.Under(Root, item.Relative);
            // 0x80000: użytkownik wybrał „Zawsze zachowuj na tym urządzeniu”.
            // Windows ukrywa znacznik pliku chmurowego przed zwykłymi aplikacjami. Plikom spoza chmury sam odmawia zwolnienia.
            if (!item.Downloaded || ((int)File.GetAttributes(path) & 0x80000) != 0) return false;
            // Antywirus lub Eksplorator może jeszcze przez chwilę czytać nowy plik.
            for (int attempt = 0; ; attempt++)
            {
                // iCloud może nie odpowiedzieć także na zwolnienie. Kopia jest już gotowa, więc nie czekamy długo.
                if (Limited(() => Paths.Dehydrate(path, item.Size, item.Modified), default, 15_000) == 0) break;
                if (attempt == 3) return false;
                Thread.Sleep(150);
            }
            item.Downloaded = false;
            item.MarkOffline();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public void Verify(Entry item)
    {
        // Zdjęcie mogło zostać zmienione na innym urządzeniu już po odczytaniu listy.
        if (!item.Guarded) return;
        var path = Paths.Under(Root, item.Relative);
        // Nieudany odczyt bazy dotyczy wszystkich zdjęć, więc przerywa usuwanie. Zmiana jednej pozycji go nie przerywa.
        if (PhotoLibrary.Load(database, path) is not { } library)
            throw new IOException("Nie można odczytać danych iCloud. Przerwano usuwanie. Plik pozostawiono.");
        if (item.Protected || library.GetValueOrDefault(path) != item.Original)
            throw new SourceChangedException("Dane oryginału w iCloud zmieniły się. Odśwież listę. Plik pozostawiono.");
    }

    public bool Unchanged(Entry item)
    {
        var file = new FileInfo(Paths.Under(Root, item.Relative));
        return file.Exists && file.Length == item.Size && file.LastWriteTimeUtc == item.Modified &&
            (!item.Guarded || PhotoLibrary.Find(file.FullName, database) == item.Original);
    }

    public IEnumerable<string> Related(Entry item)
    {
        // Tylko nazwy z zestawu, bo folder może mieć dziesiątki tysięcy plików.
        string stem = Path.GetFileNameWithoutExtension(item.Name), folder = Path.Combine(Root, item.Folder);
        if (stem.StartsWith("IMG_E", StringComparison.OrdinalIgnoreCase)) stem = "IMG_" + stem[5..];
        var names = stem.StartsWith("IMG_", StringComparison.OrdinalIgnoreCase) ? new[] { stem, "IMG_E" + stem[4..] } : [stem];
        return names.SelectMany(x => Directory.EnumerateFiles(folder, x + ".*")).Select(x => Path.GetRelativePath(Root, x));
    }

    public void Remove(Entry item, byte[] digest, CancellationToken token, Action beforeDelete)
    {
        var path = Paths.Under(Root, item.Relative);
        Paths.CheckTree(path, allowCloud: true);
        Verify(item);
        Paths.DeleteMatching(path, item, digest, token, () =>
        {
            beforeDelete();
            // Odczyt dużego filmu lub pauza mogły trwać długo.
            Verify(item);
        });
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
        }
        else
        {
            yield return Path.Combine(home, "iCloudDrive");
            yield return Path.Combine(home, "iCloud Drive");
        }
    }
}
