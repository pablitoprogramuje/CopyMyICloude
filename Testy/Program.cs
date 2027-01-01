global using System.IO;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CopyMyICloude;

internal static class Program
{
    static readonly string Root = Path.Combine(Path.GetTempPath(), "CopyMyICloude-tests-" + Guid.NewGuid().ToString("N"));
    static readonly string Logs = Path.Combine(Root, "Raporty");
    static int checks;
    static void Check(bool success, string name)
    {
        if (!success) throw new Exception($"Niepowodzenie: {name}");
        Console.WriteLine($"OK {++checks}. {name}");
    }

    static void Throws<T>(Action action, string test) where T : Exception
    {
        try { action(); } catch (T) { Check(true, test); return; }
        throw new Exception("Brakuje wyjątku: " + test);
    }

    static Entry[] Scan(ISource source)
    {
        var list = new List<Entry>();
        source.Scan(list.Add, x => throw new Exception(x), default);
        return list.OrderBy(x => x.Relative).ToArray();
    }

    [STAThread]
    public static int Main(string[] args)
    {
        Directory.CreateDirectory(Root);
        try
        {
            if (args.Length == 1 && args[0] == "--okno") { Render(); return 0; }
            if (args is ["--odczyt" or "--lista", "usb" or "zdjecia" or "drive"])
                return Task.Run(() => Probe(args[1], args[0] == "--odczyt")).GetAwaiter().GetResult();
            if (args is ["--parametry", _]) { Console.WriteLine(MediaDetails.Read(Path.GetFullPath(args[1]))?.ToString() ?? "brak danych"); return 0; }
            if (args is ["--oryginaly", _])
            {
                using var library = new FolderSource(Cloud.Locations(SourceKind.Photos).First(Directory.Exists), true);
                var entries = Scan(library);
                var clock = Stopwatch.StartNew();
                int found = OriginalArchive.Match(entries, Path.GetFullPath(args[1]), _ => { }, default);
                Console.WriteLine($"Chronione: {entries.Count(x => x.KeepReason != null)}, oryginał w archiwum: {found}, czas {clock.Elapsed.TotalSeconds:0} s");
                foreach (var entry in entries.Where(x => x.Archive != null))
                    Console.WriteLine($"  {entry.Status}, {Format.Bytes(entry.Original!.Size)}, części: {entry.Archive!.Length}");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--logowanie") { Console.WriteLine($"Wygasłe logowanie: {CloudLogin.Expired()}"); return 0; }
            if (args is ["--tempo"]) return Pace();
            if (args is ["--odmowy", _]) return RefusalProbe(File.ReadAllLines(args[1]));
            if (args is ["--zwalnianie", _]) return ReleaseProbe(args[1]);
            if (args.Length == 1 && args[0] == "--konwersja") return Conversion();
            if (args.Length == 1 && args[0] == "--usb")
            {
                Task.Run(() =>
                {
                    using var phone = Phone.Connect();
                    Console.WriteLine($"Pamięć WPD: {phone.Space()?.ToString() ?? "brak danych"}");
                    using var abort = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                    int count = 0, errors = 0;
                    long bytes = 0;
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        phone.Scan(item =>
                        {
                            bytes += Math.Max(0, item.Size);
                            if (++count == 100) abort.Cancel();
                        }, _ => errors++, abort.Token);
                    }
                    catch (OperationCanceledException) when (abort.IsCancellationRequested) { }
                    Console.WriteLine($"Odczyt metadanych. Liczba: {count}, bajty: {bytes}, ostrzeżenia: {errors}, czas: {sw.Elapsed}.");
                }).GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--icloud")
            {
                foreach (var kind in new[] { SourceKind.Photos, SourceKind.Drive })
                    Console.WriteLine($"{kind}: {Cloud.Locations(kind).Any(Directory.Exists)}");
                return 0;
            }
            LocalTests();
            CloudTests();
            StopTests();
            PlaceholderTests();
            UsbTests();
            Console.WriteLine($"Zakończono pomyślnie. Liczba prób: {checks}.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally
        {
            if (Path.GetDirectoryName(Path.GetFullPath(Root)) == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()))
                && Path.GetFileName(Root).StartsWith("CopyMyICloude-tests-"))
                Directory.Delete(Root, true);
        }
    }

    // Tylko na wyraźne żądanie. Dane próbki pozostają w pamięci, bez zapisu treści ani nazw.
    static int Probe(string kind, bool sample)
    {
        try
        {
            using ISource source = kind == "usb" ? Phone.Connect() :
                new FolderSource(Cloud.Locations(kind == "drive" ? SourceKind.Drive : SourceKind.Photos)
                .First(Directory.Exists), kind != "drive");
            if (source is Phone phone) Console.WriteLine($"Pamięć: {phone.Space()}");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
            int errors = 0;
            var items = new List<Entry>();
            var sw = Stopwatch.StartNew();
            source.Scan(item =>
            {
                items.Add(item);
                if (items.Count % 10000 == 0) Console.WriteLine($"Skan: {items.Count} elementów, {sw.Elapsed.TotalSeconds:0.0} s");
            }, _ => errors++, timeout.Token);
            Console.WriteLine($"Lista {kind}: {items.Count} pozycji, zdjęcia {items.Count(i => i.Kind == Category.Picture)}, filmy {items.Count(i => i.Kind == Category.Video)}, bajty {items.Sum(i => Math.Max(i.Size, 0))}, nieznane rozmiary {items.Count(i => i.Size < 0)}, ostrzeżenia {errors}, czas {sw.Elapsed.TotalSeconds:0.00} s");
            if (kind == "zdjecia")
            {
                Console.WriteLine($"Oryginały w iCloud: {items.Sum(i => i.Original?.Size ?? 0)}, filmy Live: {items.Sum(i => i.Original?.MotionSize ?? 0)}, można usunąć: {Transfer.Removable(items)}");
                foreach (var group in items.GroupBy(i => i.Status)) Console.WriteLine($"  {group.Key}: {group.Count()}");
            }
            if (kind == "zdjecia") Console.WriteLine($"Znana rozdzielczość oryginału: {(PhotoLibrary.Details() ?? []).Values.Count(x => x is { Width: > 0, Height: > 0 })}");
            if (kind == "drive" || !sample) return 0;
            long total = 0;
            int verified = 0;
            sw.Restart();
            foreach (var item in items.Where(i => i.Kind == Category.Picture && i.Size is > 0 and <= 16_000_000).Take(3))
            {
                try
                {
                    using var input = source.Read(item);
                    using var copy = new MemoryStream((int)item.Size);
                    using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buffer = new byte[256 * 1024];
                    int n;
                    while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (copy.Length + n > item.Size) throw new InvalidDataException();
                        digest.AppendData(buffer, 0, n);
                        copy.Write(buffer, 0, n);
                    }
                    copy.Position = 0;
                    if (copy.Length != item.Size || !Transfer.Hash(copy, timeout.Token).SequenceEqual(digest.GetHashAndReset()))
                        throw new InvalidDataException();
                    total += copy.Length;
                    verified++;
                }
                catch (Exception ex) { Console.WriteLine($"Błąd próbki: {ex.GetType().Name} 0x{ex.HResult:X8}"); }
            }
            Console.WriteLine($"Porównano: {verified}/3, bajty {total}, czas {sw.Elapsed.TotalSeconds:0.000} s, {total / 1e6 / sw.Elapsed.TotalSeconds:0.00} MB/s.");
            return verified == 3 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Błąd odczytu {kind}: {ex.GetType().Name} 0x{ex.HResult:X8}, metoda {ex.TargetSite?.Name}");
            return 1;
        }
    }

    // Tylko na wyraźne żądanie. Kopiuje do katalogu tymczasowego trzy najmniejsze niepobrane filmy, bez usuwania źródła.
    static int Conversion()
    {
        using var source = new FolderSource(Cloud.Locations(SourceKind.Photos).First(Directory.Exists), true);
        var films = Scan(source).Where(x => x.Offline && x.Status == "Konwersja").OrderBy(x => x.Size).Take(3).ToArray();
        var before = films.Select(x => x.Size).ToArray();
        var job = new Transfer(source, Path.Combine(Root, "Filmy"), films, Logs, 3);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try { job.Copy(limit.Token); } catch (OperationCanceledException) { Console.WriteLine("Przekroczono czas próby."); }
        for (int i = 0; i < films.Length; i++)
            Console.WriteLine($"{films[i].State}: lista {before[i]}, po pobraniu {films[i].Size}, oryginał {films[i].Original?.Size}, błąd: {(films[i].State == Result.Failed ? films[i].Detail : "brak")}");
        Console.WriteLine($"Błędy: {job.Errors}, suma {job.Processed}/{job.Total}");
        return job.Errors == 0 && job.Completed == films.Length ? 0 : 1;
    }

    static void LocalTests()
    {
        Check(StorageInfo.FromDevice(0, 0) == null && StorageInfo.FromDevice(10, 11) == null &&
              StorageInfo.FromDevice(ulong.MaxValue, 0) == null, "odrzucanie niepoprawnych odczytów WPD");
        Check(StorageInfo.FromDevice(100, 25) is { Percent: 75, Used: 75, Free: 25 }, "zajętość wg telefonu");
        Check(StorageInfo.Folder(100, 40) is { Percent: 60, Used: 60 } &&
              StorageInfo.Folder(100, 100) is { Percent: 0 } && StorageInfo.Folder(0, 0) == null,
              "pasek plików pozostałych na liście po usuwaniu");
        string input = Path.Combine(Root, "Źródło");
        string output = Path.Combine(Root, "Kopia");
        Directory.CreateDirectory(Path.Combine(input, "grudzień"));
        File.WriteAllText(Path.Combine(input, "grudzień", "IMG_001.heic"), "zdjęcie");
        File.WriteAllBytes(Path.Combine(input, "grudzień", "IMG_001.mov"), RandomNumberGenerator.GetBytes(2_200_008));
        File.WriteAllText(Path.Combine(input, "plik.txt"), "ABC");
        File.WriteAllBytes(Path.Combine(input, "zero.dat"), []);
        using var source = new FolderSource(input);
        Entry[] batch = Scan(source);
        Transfer Run(Entry[] entries, Cleanup mode = Cleanup.Never, string? dest = null) =>
            new(source, dest ?? output, entries, Logs, 4, mode, batch);
        Check(batch.Length == 4 && batch[0].Kind == Category.Picture && batch[1].Kind == Category.Video, "odczyt i typy plików");
        Throws<IOException>(() => Paths.Prepare(input, input), "identyczne źródło i cel");
        Throws<IOException>(() => Paths.Prepare(input, Path.Combine(input, "test")), "zagnieżdżony cel");
        Throws<IOException>(() => Paths.Prepare(input, Root), "cel nadrzędny");
        Throws<IOException>(() => Paths.Prepare(input, Paths.Settings), "blokada katalogu ustawień");
        Throws<IOException>(() => Paths.Under(Paths.Settings, "cel.txt"), "ochrona ostatnio używanej ścieżki");
        foreach (string invalid in new[] { @"..\plik", @"x\..\y", @"C:\dane", "plik:abc", "nul.txt", "folder. ", @"\\a\b" })
            Throws<IOException>(() => Paths.Under(output, invalid), "blokada nazwy " + invalid);
        Check(Paths.Normal(@"\\NAS\zdjecia\2026") == @"\\NAS\zdjecia\2026", "ścieżka UNC");
        Check(Paths.Components(@"\\NAS\zdjecia\2026\grudzień").SequenceEqual(
            [@"\\NAS\zdjecia\2026\grudzień", @"\\NAS\zdjecia\2026"]), "kontrola wszystkich podfolderów udziału UNC");
        Check(!Paths.Components(@"\\NAS\zdjecia\").Any() && !Paths.Components(@"\\NAS\zdjecia").Any(),
            "pominięcie odczytu atrybutów samego udziału UNC");
        Check(Paths.Components(@"D:\archiwum\2026").SequenceEqual([@"D:\archiwum\2026", @"D:\archiwum", @"D:\"]),
            "kontrola pełnej ścieżki lokalnej");
        var first = Run(batch);
        first.Copy(default);
        Check(first.Errors == 0 && first.Completed == 4 && first.Total == first.Written && first.Processed == first.Total,
            "liczniki i kopiowanie równoległe");
        Check(batch.All(e => File.ReadAllBytes(e.Id).SequenceEqual(File.ReadAllBytes(Path.Combine(output, e.Relative)))), "identyczne bajty i podkatalogi");
        Check(File.ReadAllLines(first.Report).Length == 4, "raport każdej pozycji");
        Throws<InvalidOperationException>(() => first.Clean(default), "brak zgody na usunięcie");
        var resume = Run(batch);
        resume.Copy(default);
        Check(resume.Skipped == 4 && resume.Written == 0, "wznowienie bez ponownego zapisu");
        string copy = Path.Combine(output, "plik.txt");
        File.WriteAllText(copy, "XYZ");
        var collision = Run([batch[2]]);
        collision.Copy(default);
        Check(collision.Errors == 0 && File.ReadAllText(copy) == "XYZ" &&
            File.ReadAllText(Directory.GetFiles(output, "plik (*).txt").Single()) == "ABC", "różna treść tej samej długości");
        var repeat = Run([batch[2]]);
        repeat.Copy(default);
        Check(repeat.Skipped == 1 && repeat.Written == 0, "wznowienie po kolizji");
        Throws<IOException>(() => Run([batch[0]], Cleanup.Immediately).Copy(default), "niepełny zestaw Live Photo");
        Throws<IOException>(() => Run(batch, Cleanup.AtEnd).Copy(default), "blokada usuwania plików pustych");
        var clean = Run([batch[2]], Cleanup.AtEnd);
        clean.Copy(default);
        File.WriteAllText(batch[2].Detail!, "DEF");
        clean.Clean(default);
        Check(clean.Kept == 1 && clean.Removed == 0 && File.Exists(batch[2].Id), "źródło zachowane po zmianie kopii");
        string other = Path.Combine(Root, "Inne");
        var change = Run([batch[2]], Cleanup.AtEnd, other);
        change.Copy(default);
        File.WriteAllText(batch[2].Id, "UVW");
        File.SetLastWriteTimeUtc(batch[2].Id, batch[2].Modified!.Value);
        change.Clean(default);
        Check(change.Kept == 1 && File.Exists(batch[2].Id), "podmiana źródła z zachowaniem rozmiaru i daty");
        var finish = Run([batch[2]], Cleanup.AtEnd, other);
        finish.Copy(default);
        Check(File.Exists(batch[2].Id) && finish.Errors == 0, "źródło zachowane do końcowego potwierdzenia");
        finish.Clean(default);
        Check(finish.Removed == 1 && !File.Exists(batch[2].Id) && File.ReadAllText(batch[2].Detail!) == "UVW", "usuwanie po potwierdzeniu całego zadania");
        Check(finish.RemovedBytes == 3 && clean.RemovedBytes == 0, "licznik uwzględnia wyłącznie potwierdzone usunięcia");
        var groupTest = Run(batch[..2], Cleanup.AtEnd, Path.Combine(Root, "Grupa"));
        groupTest.Copy(default);
        File.WriteAllText(batch[1].Detail!, "zmiana");
        groupTest.Clean(default);
        Check(groupTest.Kept == 1 && groupTest.Removed == 0 && batch[..2].All(x => File.Exists(x.Id)),
            "uszkodzenie filmu chroni także zdjęcie przed usunięciem");
        var now = Run(batch[..2], Cleanup.Immediately);
        now.Copy(default);
        Check(now.Removed == 2 && now.Skipped == 2 && batch[..2].All(x => !File.Exists(x.Id)), "bieżące usuwanie zweryfikowanej pary");
        Check(now.RemovedBytes == batch[0].Size + batch[1].Size, "licznik obu elementów zestawu");
        using var cancel = new CancellationTokenSource();
        var paused = Run([batch[3]]);
        paused.Pause(true);
        var task = Task.Run(() => paused.Copy(cancel.Token));
        Check(!task.Wait(200), "pauza");
        cancel.Cancel();
        Throws<OperationCanceledException>(() => task.GetAwaiter().GetResult(), "zatrzymanie podczas pauzy");

        using var fake = new Simulated();
        var entries = Scan(fake);
        var faulty = new Transfer(fake, Path.Combine(Root, "Awaria"), entries, Logs, 1, Cleanup.AtEnd, entries);
        faulty.Copy(default);
        Check(faulty.Errors == 1 && fake.Deleted.Count == 0 && faulty.Removable() == 2, "niepełny odczyt USB");
        faulty.Clean(default);
        Check(fake.Deleted.SequenceEqual(["a.heic", "c.heic"]) && faulty.Partial == 1 && faulty.Guarded == 0, "po zgodzie usunięte tylko pełne zestawy, błąd chroni swoją parę");
        fake.Deleted.Clear();
        var live = new Transfer(fake, Path.Combine(Root, "Natychmiast"), entries, Logs, 2, Cleanup.Immediately, entries);
        live.Copy(default);
        Check(live.Errors == 1 && fake.Deleted.SequenceEqual(["a.heic"]), "błąd w grupie blokuje dalsze usuwanie");
        Check(!Directory.EnumerateFiles(Root, "*.partial", SearchOption.AllDirectories).Any(), "sprzątanie niedokończonych plików");
        var large = Catalog();
        var probe = new Transfer(fake, output, large, Logs, 4);
        Check(probe.Count == 38_000 && probe.Total >= 200_000_000_000, "38 000 wpisów i 200 GB bez przepełnienia");
        var begin = Stopwatch.StartNew();
        Transfer.CheckGroups(large, large);
        Console.WriteLine($"Kontrola grup dla 38 000 wpisów: {begin.ElapsedMilliseconds} ms");
        var benchFolder = Directory.CreateDirectory(Path.Combine(Root, "Wejście")).FullName;
        var block = RandomNumberGenerator.GetBytes(1_000_000);
        for (int i = 0; i < 100; i++) File.WriteAllBytes(Path.Combine(benchFolder, $"file-{i}.bin"), block);
        using var local = new FolderSource(benchFolder);
        var bench = new Transfer(local, Path.Combine(Root, "Wyjście"), Scan(local), Logs, 2);
        begin.Restart();
        bench.Copy(default);
        begin.Stop();
        Check(bench.Errors == 0 && bench.Completed == 100 && bench.Written == 100_000_000, "100 plików po 1 MB z kontrolą SHA-256");
        Console.WriteLine($"Próba lokalna 100 MB: {begin.ElapsedMilliseconds} ms, {100 / begin.Elapsed.TotalSeconds:0.0} MB/s");
    }

    static void CloudTests()
    {
        string input = Directory.CreateDirectory(Path.Combine(Root, "Biblioteka")).FullName;
        string db = Path.Combine(Root, "client.db");
        var rows = new (string Name, int Local, long Original, long Motion, string Key, int Edits, long Alternative)[]
        {
            ("dobry.heic", 10, 10, 0, "resOriginalRes", 0, 0), ("edycja.mp4", 10, 90, 0, "resVidMedRes", 1, 0),
            ("konwersja.mov", 23, 10, 0, "resOriginalRes", 0, 0), ("live.heic", 10, 10, 5, "resOriginalRes", 0, 0),
            ("raw.jpg", 10, 10, 0, "resOriginalRes", 0, 70), ("para.heic", 10, 10, 0, "resOriginalRes", 0, 0),
            ("para.mov", 23, 10, 0, "resOriginalRes", 0, 0)
        };
        var sql = new System.Text.StringBuilder("CREATE TABLE server_items(asset_id,orig_size,compl_size,has_edits,alt_size,orig_fingerprint,compl_fingerprint,alt_fingerprint);CREATE TABLE fingerprint_paths(fingerprint,asset_key,path);");
        foreach (var r in rows)
        {
            string file = Path.Combine(input, r.Name);
            File.WriteAllBytes(file, RandomNumberGenerator.GetBytes(r.Local));
            sql.Append($"INSERT INTO server_items VALUES('{r.Name}',{r.Original},{r.Motion},{r.Edits},{r.Alternative},'{Sum(file)}','','');INSERT INTO fingerprint_paths VALUES('{r.Name}','{r.Key}','{file}');");
        }
        File.WriteAllText(Path.Combine(input, "nieznany.jpg"), "x");
        Sql(db, sql.ToString());
        using var source = new FolderSource(input, true, db);
        var list = Scan(source);
        Entry Item(string name) => list.Single(x => x.Name == name);
        Check(Item("dobry.heic").KeepReason == null && Item("dobry.heic").Status == "Gotowy", "potwierdzony oryginał z iCloud");
        foreach (var (name, label) in new[] { ("edycja.mp4", "Inna wersja"), ("konwersja.mov", "Konwersja"),
            ("live.heic", "Bez filmu Live"), ("raw.jpg", "Bez RAW"), ("nieznany.jpg", "Niepewny") })
            Check(Item(name).KeepReason != null && Item(name).Status == label, "blokada usuwania: " + label);
        Check(Item("edycja.mp4").OriginalSize == "oryg. 90 B" && Item("dobry.heic").OriginalSize == "", "rozmiar oryginału na liście");
        Check(Transfer.Removable(list) == 1, "niepewny film chroni zdjęcie z zestawu");
        Entry[] mixedSets = [new("x", "x.jpg", 5, null), new("y", "y.heic", 5, null) { Guarded = true, Original = new(5, 0, true, false, false, Zeros) }, new("z", "y.mov", 5, null) { Guarded = true }];
        Check(mixedSets[1].KeepReason == null && Transfer.Deletable(mixedSets).Single() == mixedSets[0], "ostrzeżenie liczone zestawami");
        foreach (string part in new[] { "compl", "alt" })
        foreach (string none in new[] { "0", "NULL" })
        {
            Sql(db, $"UPDATE server_items SET {part}_size={none},{part}_fingerprint='x' WHERE asset_id='dobry.heic'");
            var unsure = Scan(source).Single(x => x.Name == "dobry.heic");
            Check(unsure.Protected && !unsure.CanApprove && unsure.Status == "Niepewny", $"dodatkowa część bez rozmiaru ({part}, {none})");
            Sql(db, $"UPDATE server_items SET {part}_size=0,{part}_fingerprint='' WHERE asset_id='dobry.heic'");
        }
        foreach (var mode in new[] { Cleanup.AtEnd, Cleanup.Immediately })
        {
            var job = new Transfer(source, Path.Combine(Root, "Chmura" + mode), list, Logs, 2, mode, list);
            job.Copy(default);
            if (mode == Cleanup.AtEnd)
            {
                Sql(db, "UPDATE server_items SET orig_size=11 WHERE asset_id='dobry.heic'");
                job.Clean(default);
                Check(job.Removed == 0 && job.Kept == 1 && File.Exists(Item("dobry.heic").Id), "zmiana w iCloud po odczycie listy blokuje usunięcie");
                Sql(db, "UPDATE server_items SET orig_size=10 WHERE asset_id='dobry.heic'");
                // Brak odpowiedzi bazy nie jest zmianą zdjęcia, więc wstrzymuje też zwykłe pliki.
                string lone = Path.Combine(Root, "BezBazy"), usual = Path.Combine(lone, "zwykly.jpg"), copyDb = Path.Combine(Root, "kopia.db");
                Directory.CreateDirectory(lone);
                File.WriteAllText(usual, "zwykły");
                string photo = Path.Combine(lone, "a.heic");
                File.Copy(Item("dobry.heic").Id, photo);
                Sql(copyDb, $"CREATE TABLE server_items(asset_id,orig_size,compl_size,has_edits,alt_size,orig_fingerprint,compl_fingerprint,alt_fingerprint);CREATE TABLE fingerprint_paths(fingerprint,asset_key,path);INSERT INTO server_items VALUES('a',10,0,0,0,'{Sum(photo)}','','');INSERT INTO fingerprint_paths VALUES('a','resOriginalRes','{photo}');");
                using var mixed = new FolderSource(lone, false, copyDb);
                var both = Scan(mixed).OrderBy(x => x.Name).ToArray();
                var halted = new Transfer(mixed, Path.Combine(Root, "KopiaBezBazy"), both, Logs, 1, Cleanup.AtEnd, both);
                halted.Copy(default);
                Check(mixed.Unchanged(both[0]) && halted.Removable() == 2, "zgodna pozycja przed awarią bazy");
                File.Move(copyDb, copyDb + ".brak");
                Check(!mixed.Unchanged(both[0]), "bez bazy nie wiadomo, czy zdjęcie jest aktualne");
                halted.Clean(default);
                Check(halted.Removed == 0 && halted.Kept == 1 && File.Exists(usual), "awaria bazy iCloud wstrzymuje całe usuwanie");
                continue;
            }
            Check(job.Pending.Length == list.Length - 1 && job.Guarded == 0, "chronione pozycje czekają na decyzję");
            job.Clean(default);
            Check(job.Errors == 0 && job.Removed == 1 && job.Guarded == list.Length - 1 && !File.Exists(Item("dobry.heic").Id) &&
                list.Where(x => x.Name != "dobry.heic").All(x => File.Exists(x.Id)), "usunięty wyłącznie potwierdzony oryginał");
            Check(File.ReadAllLines(job.Report).Any(x => x.Contains("konwersja.mov") && x.Contains("\"Note\":\"")), "raport opisuje wersję inną niż oryginał");
        }
        // Osobny katalog: film chroniony, jego zdjęcie, niezależny oryginał i zwykły plik.
        foreach (var mode in new[] { Cleanup.AtEnd, Cleanup.Immediately })
        foreach (bool safeFails in new[] { false, true })
        {
            CloudOriginal exact = new(5, 0, true, false, false, Zeros), other = new(9, 0, true, false);
            Entry Make(string name, CloudOriginal original) => new(name, name, 5, null) { Guarded = true, Original = original };
            Entry[] files = [Make("a.mov", other), Make("b.heic", exact), Make("b.mov", other), Make("c.heic", exact), Make("d.heic", exact)];
            using var cloud = new Simulated { EmptyAt = "a.mov", FailAt = safeFails ? "c.heic" : null };
            var job = new Transfer(cloud, Path.Combine(Root, $"Blad{mode}{safeFails}"), files, Logs, 1, mode, files);
            job.Copy(default);
            if (mode == Cleanup.AtEnd) { Check(cloud.Deleted.Count == 0, "nic nie znika przed zgodą"); job.Clean(default); }
            Check(job.Errors == (safeFails ? 3 : 2) && job.BlockingErrors == (safeFails ? 1 : 0) &&
                cloud.Deleted.SequenceEqual(!safeFails ? ["c.heic", "d.heic"] : mode == Cleanup.AtEnd ? ["d.heic"] : []), $"błąd chronionego filmu nie wstrzymuje reszty ({mode}, {safeFails})");
        }
        // Zgoda na usunięcie oryginału przy kopii w innej wersji, osobno dla każdej pozycji.
        foreach (var mode in new[] { Cleanup.AtEnd, Cleanup.Immediately })
        {
            CloudOriginal other = new(9, 0, false, false);
            Entry Make(string name, CloudOriginal? original) => new(name, name, 5, null) { Guarded = true, Original = original };
            Entry[] files = [Make("a.mp4", other), Make("b.heic", new(5, 0, true, false, false, Zeros)), Make("b.mov", other), Make("c.mp4", other), Make("d.jpg", null)];
            using var cloud = new Simulated { ShortAt = "" };
            var job = new Transfer(cloud, Path.Combine(Root, "Zgoda" + mode), files, Logs, 1, mode, files);
            job.Copy(default);
            Check(cloud.Deleted.Count == 0 && job.Pending.Length == 5 && job.Removable() == 0 && !files[4].CanApprove, $"decyzja dopiero po skopiowaniu ({mode})");
            Check(job.Companions() == 1 && job.Decisions().Length == 3, $"zdjęcie z pary usuwane razem z filmem nie jest liczone jako zachowane ({mode})");
            files[0].Approved = files[2].Approved = true;
            Check(job.Removable() == 3 && job.RemovableCloudBytes() == 23, $"zgoda liczona zestawami ({mode})");
            job.Clean(default);
            Check(cloud.Deleted.SequenceEqual(["a.mp4", "b.heic", "b.mov"]) && job.Removed == 3 && job.Guarded == 2 && files[3].State == Result.Kept, $"usunięte wyłącznie zaznaczone oryginały ({mode})");
        }
        {
            var edited = Scan(source).Single(x => x.Name == "edycja.mp4");
            edited.Approved = true;
            var job = new Transfer(source, Path.Combine(Root, "ZgodaPlik"), [edited], Logs, 1, Cleanup.AtEnd, [edited]);
            job.Copy(default);
            job.Clean(default);
            Check(job.Removed == 1 && !File.Exists(edited.Id) && File.ReadAllText(job.Report).Contains("Usuni"), "zgoda działa też z kontrolą bazy iCloud");
        }
        foreach (string change in new[] { "", "treść", "brak filmu" })
        {
            string archive = Path.Combine(Root, "Archiwum" + change), manual = Directory.CreateDirectory(Path.Combine(archive, "Pobrane")).FullName;
            byte[] whole = RandomNumberGenerator.GetBytes(900), motion = RandomNumberGenerator.GetBytes(70), decoy = RandomNumberGenerator.GetBytes(900);
            string Sign(byte[] bytes) => OriginalArchive.Signature(new MemoryStream(bytes), default);
            Entry Make(string name, CloudOriginal original) => new(name, name, 5, null) { Guarded = true, Original = original };
            Entry[] files =
            [
                Make("a.mp4", new(900, 0, false, false, false, Sign(whole))),
                Make("b.heic", new(5, 70, true, false, false, Zeros, Sign(motion))),
                Make("c.mp4", new(900, 0, false, false, false, Sign(RandomNumberGenerator.GetBytes(900)))),
                Make("d.mp4", new(900, 0, false, false, false, "nieznany podpis"))
            ];
            File.WriteAllBytes(Path.Combine(manual, "0.mp4"), decoy);
            File.WriteAllBytes(Path.Combine(manual, "oryginal.mp4"), whole);
            if (change != "brak filmu") File.WriteAllBytes(Path.Combine(manual, "live.mov"), motion);
            using var cloud = new Simulated { ShortAt = "" };
            var job = new Transfer(cloud, archive, files, Logs, 1, Cleanup.AtEnd, files);
            job.Copy(default);
            int expected = change == "brak filmu" ? 1 : 2;
            Check(OriginalArchive.Match(files, archive, _ => { }, default) == expected && job.Removable() == expected &&
                files[2].Protected && files[3].Protected, $"oryginał rozpoznany tylko po podpisie ({change})");
            if (change == "treść") File.WriteAllBytes(Path.Combine(manual, "oryginal.mp4"), decoy);
            job.Clean(default);
            Check(change == "treść" ? job.Kept == 1 && cloud.Deleted.Count == 0 : cloud.Deleted.SequenceEqual(expected == 2 ? ["a.mp4", "b.heic"] : ["a.mp4"]),
                $"usuwanie po ponownej kontroli oryginału ({change})");
            if (change == "") Check(File.ReadAllLines(job.Report).Count(x => x.Contains("oryginal.mp4") || x.Contains("live.mov")) == 2, "raport wskazuje oryginał w archiwum");
        }
        {
            // Podpis ze znakiem "/" musi zostać rozpoznany w obu odmianach Base64.
            byte[] bytes;
            string sign;
            do { bytes = RandomNumberGenerator.GetBytes(900); sign = OriginalArchive.Signature(new MemoryStream(bytes), default); } while (!sign.Contains('/'));
            string folder = Directory.CreateDirectory(Path.Combine(Root, "Podpis")).FullName;
            File.WriteAllBytes(Path.Combine(folder, "x.mp4"), bytes);
            foreach (string form in new[] { sign, sign.Replace('/', '_') })
            {
                var one = new Entry("a.mp4", "a.mp4", 5, null) { Guarded = true, Original = new(900, 0, false, false, false, form) };
                Check(OriginalArchive.Match([one], folder, _ => { }, default) == 1, "podpis niezależny od odmiany Base64");
            }
            // Plik o rozmiarze oryginału, ale innej treści.
            foreach (bool same in new[] { true, false })
            {
                var exact = new Entry("a.heic", "a.heic", 5, null) { Guarded = true,
                    Original = new(5, 0, true, false, false, OriginalArchive.Signature(new MemoryStream(same ? new byte[5] : [1, 2, 3, 4, 5]), default)) };
                using var cloud = new Simulated { ShortAt = "" };
                var job = new Transfer(cloud, Path.Combine(Root, "Tresc" + same), [exact], Logs, 1, Cleanup.AtEnd, [exact]);
                job.Copy(default);
                job.Clean(default);
                Check(cloud.Deleted.Count == (same ? 1 : 0) && job.Guarded == (same ? 0 : 1) && exact.Protected != same && job.Decisions().Length == (same ? 0 : 1), $"zgodny rozmiar nie zastępuje podpisu ({same})");
            }
            foreach (string bad in new[] { "nieznany podpis", OriginalArchive.Signature(new MemoryStream([1, 2, 3, 4, 5]), default) })
            {
                // Znaleziony film Live nie zwalnia z kontroli samego zdjęcia.
                var live1 = new Entry("a.heic", "a.heic", 5, null) { Guarded = true, Original = new(5, 900, true, false, false, bad, sign) };
                using var cloud = new Simulated { ShortAt = "" };
                var job = new Transfer(cloud, Path.Combine(Root, "Live" + bad.Length), [live1], Logs, 1, Cleanup.AtEnd, [live1]);
                job.Copy(default);
                Check(OriginalArchive.Match([live1], folder, _ => { }, default) == 0, "film Live nie wystarcza bez podpisu zdjęcia");
                job.Clean(default);
                Check(cloud.Deleted.Count == 0 && job.Kept + job.Guarded == 1, "podpis zdjęcia sprawdzany także przy znalezionym filmie Live");
            }
            foreach (string none in new[] { "", "nieznany podpis" })
            {
                var blank = new Entry("a.heic", "a.heic", 5, null) { Guarded = true, Original = new(5, 0, true, false, false, none) };
                using var cloud = new Simulated { ShortAt = "" };
                var job = new Transfer(cloud, Path.Combine(Root, "Brak" + none.Length), [blank], Logs, 1, Cleanup.AtEnd, [blank]);
                job.Copy(default);
                Check(blank.Protected && blank.ReadyLabel == "Niepewny" && job.Removable() == 0, "brak podpisu chroni oryginał");
                blank.Approved = true;
                job.Clean(default);
                Check(cloud.Deleted.Count == 1, "osobna zgoda przy braku podpisu");
            }
            // Pobranie zmienia rozmiar na zgodny z oryginałem już po udzieleniu zgody.
            var late = new Entry("a.mov", "a.mov", 7, null) { Guarded = true, Original = new(5, 0, true, false, false, Zeros) };
            using var changing = new Simulated { ShortAt = "", OnRead = x => x.Adopt(5, DateTime.UtcNow) };
            var now = new Transfer(changing, Path.Combine(Root, "Pozno"), [late], Logs, 1, Cleanup.Immediately, [late]);
            now.Copy(default);
            Check(changing.Deleted.Count == 0 && now.Removable() == 1, "pobrany film nie znika bez pytania");
            // Synchronizacja dodaje plik do zestawu po odczytaniu listy.
            using var growing = new Simulated { ShortAt = "", Extra = "a.aae" };
            var list1 = Scan(growing)[..1];
            var grown = new Transfer(growing, Path.Combine(Root, "Nowy"), list1, Logs, 1, Cleanup.AtEnd, list1);
            grown.Copy(default);
            grown.Clean(default);
            Check(growing.Deleted.Count == 0 && grown.Kept == 1, "nowy plik w zestawie blokuje usunięcie");
            // Ten sam przypadek, ale plik pojawia się dopiero przy ostatniej kontroli, np. po pauzie.
            using var slowly = new Simulated { ShortAt = "", LateExtra = "b.aae" };
            var pair2 = Scan(slowly)[1..3];
            var last = new Transfer(slowly, Path.Combine(Root, "Pozniej"), pair2, Logs, 1, Cleanup.AtEnd, pair2);
            last.Copy(default);
            last.Clean(default);
            Check(slowly.Deleted.Count == 0 && last.Kept == 1, "nowy plik po pauzie blokuje usunięcie całej pary");
            using var gone = new Simulated { ShortAt = "", LostOnRemove = "b.heic" };
            var phone = Scan(gone);
            var dropped = new Transfer(gone, Path.Combine(Root, "Odlaczony"), phone, Logs, 1, Cleanup.Immediately, phone);
            Throws<SourceLostException>(() => dropped.Copy(default), "utrata telefonu podczas usuwania zatrzymuje zadanie");
            Check(gone.Deleted.SequenceEqual(["a.heic"]) && phone[3].State == Result.Waiting, "po utracie telefonu nie ma dalszych prób");
            // Zgoda nie pomoże, gdy drugi plik zestawu jest niepewny albo nieskopiowany.
            Entry Pair(string name, CloudOriginal original) => new(name, name, 5, null) { Guarded = true, Original = original };
            CloudOriginal live2 = new(5, 7, true, false, false, Zeros);
            Entry[] sets = [Pair("a.heic", live2), Pair("a.mov", live2 with { Ambiguous = true }), Pair("b.heic", live2), Pair("b.mov", live2), Pair("c.heic", live2)];
            using var mixed = new Simulated { ShortAt = "b.mov" };
            var choice = new Transfer(mixed, Path.Combine(Root, "Wybor"), sets, Logs, 1, Cleanup.AtEnd, sets);
            choice.Copy(default);
            Check(choice.Decisions().Select(x => x.Item.Name).SequenceEqual(["c.heic"]), "decyzja tylko o zestawach, które można usunąć");
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            for (int i = 0; i < 60; i++)
            {
                using var early = new FolderSource.LimitedStream(new MemoryStream([1]), stop.Token);
                try { _ = early.Read(new byte[1], 0, 1); } catch (OperationCanceledException) { }
            }
            Check(SpinWait.SpinUntil(() => FolderSource.Stuck == 0, 5000), "anulowane odczyty nie zajmują limitu");
            // Zawieszone pobierania wstrzymują tylko kolejne pobierania.
            using (var blocked16 = new ManualResetEventSlim())
            {
                for (int i = 0; i < 16; i++)
                    try { FolderSource.Limited(() => { blocked16.Wait(); return 0; }, default, 1); } catch (IOException) { }
                Check(FolderSource.Stuck == 16, "limit zawieszonych pobrań");
                string ondisk = Directory.CreateDirectory(Path.Combine(Root, "NaDysku")).FullName;
                File.WriteAllBytes(Path.Combine(ondisk, "a.heic"), [1, 2, 3]);
                using var disk = new FolderSource(ondisk, true, Path.Combine(Root, "brak.db"));
                using (var stream = disk.Read(Scan(disk).Single()))
                    Check(Transfer.Hash(stream, default).SequenceEqual(SHA256.HashData([1, 2, 3])), "plik z dysku mimo zawieszonych pobrań");
                Throws<IOException>(() => FolderSource.Limited(() => 0, default, 50, true), "nowe pobranie czeka na wolne miejsce");
                blocked16.Set();
                Check(FolderSource.Limited(() => 1, default, 5000, true) == 1 && SpinWait.SpinUntil(() => FolderSource.Stuck == 0, 5000), "pobieranie rusza po zwolnieniu miejsca");
            }
            // Pauza zatrzymuje też przeszukiwanie archiwum.
            int waits = 0;
            var held = new Entry("a.mp4", "a.mp4", 5, null) { Guarded = true, Original = new(900, 0, false, false, false, sign) };
            Check(OriginalArchive.Match([held], folder, _ => { }, default, () => waits++) == 1 && waits >= 2, "pauza podczas szukania oryginałów");
            // Zmiana danych drugiego elementu wykryta przed usunięciem pierwszego.
            using var stale = new Simulated { ShortAt = "", StaleAt = "b.mov" };
            var pair = Scan(stale)[1..3];
            var both = new Transfer(stale, Path.Combine(Root, "Para"), pair, Logs, 1, Cleanup.AtEnd, pair);
            both.Copy(default);
            both.Clean(default);
            Check(stale.Deleted.Count == 0 && both.Kept == 1, "kontrola całej pary przed pierwszym usunięciem");
            using var partly = new Simulated { ShortAt = "", StaleAt = "b.mov" };
            var whole = Scan(partly);
            var rest = new Transfer(partly, Path.Combine(Root, "Reszta"), whole, Logs, 1, Cleanup.AtEnd, whole);
            rest.Copy(default);
            rest.Clean(default);
            Check(rest.Kept == 1 && rest.Removed == whole.Length - 2 && !partly.Deleted.Any(x => x.StartsWith("b.")), "zmieniony plik zostaje ze swoją parą, a pozostałe są usuwane");
            bool cleaning = false;
            using var swapped = new Simulated { ShortAt = "", OnRead = x => { if (cleaning && x.Name == "b.mov") throw new SourceChangedException("Inna data"); } };
            whole = Scan(swapped);
            rest = new Transfer(swapped, Path.Combine(Root, "Reszta2"), whole, Logs, 1, Cleanup.AtEnd, whole);
            rest.Copy(default);
            cleaning = true;
            rest.Clean(default);
            Check(rest.Kept == 1 && rest.Removed == whole.Length - 2 && !swapped.Deleted.Any(x => x.StartsWith("b.")), "zmiana wykryta przy odczycie pary nie wstrzymuje pozostałych");
            cleaning = false;
            using var cut = new Simulated { ShortAt = "", OnCut = x => cleaning && x.Name == "b.mov" };
            whole = Scan(cut);
            rest = new Transfer(cut, Path.Combine(Root, "Reszta3"), whole, Logs, 1, Cleanup.AtEnd, whole);
            rest.Copy(default);
            cleaning = true;
            rest.Clean(default);
            Check(rest.Kept == 1 && !cut.Deleted.Contains("c.heic"), "niepełny odczyt USB przy kontroli pary wstrzymuje dalsze usuwanie");
            using var broken = new Simulated();
            var set = Scan(broken);
            var blocked = new Transfer(broken, Path.Combine(Root, "Blokada"), set, Logs, 1, Cleanup.Immediately, set);
            blocked.Copy(default);
            Throws<InvalidOperationException>(() => blocked.Clean(default), "błąd w trybie bieżącym blokuje też końcowe usuwanie");
            using var gate = new ManualResetEventSlim();
            Throws<IOException>(() => FolderSource.Limited(() => { gate.Wait(); return 0; }, default, 100), "limit czasu odczytu z iCloud");
            gate.Set();
            using var text = new FolderSource.LimitedStream(new MemoryStream([1, 2, 3]), default);
            Check(Transfer.Hash(text, default).SequenceEqual(SHA256.HashData([1, 2, 3])), "odczyt z limitem nie zmienia danych");
            var big = RandomNumberGenerator.GetBytes(5_000_000);
            using (var wide = new FolderSource.LimitedStream(new MemoryStream(big), default))
                Check(Transfer.Hash(wide, default).SequenceEqual(SHA256.HashData(big)), "duży plik przez jeden wątek");
            using var hold = new ManualResetEventSlim();
            var slow = new Stalled(hold);
            using (var late1 = new FolderSource.LimitedStream(slow, default, 100))
                Throws<IOException>(() => _ = late1.Read(new byte[10], 0, 10), "limit czasu w trakcie odczytu");
            Check(Phone.DeleteError(unchecked((int)0x802A0002)) is System.Runtime.InteropServices.COMException { HResult: unchecked((int)0x802A0002) } &&
                Phone.DeleteError(unchecked((int)0x80070005)) is IOException, "rozłączenie podczas usuwania odróżnione od odmowy telefonu");
            Check(!slow.Closed, "zablokowany plik czeka na system");
            hold.Set();
            Check(SpinWait.SpinUntil(() => slow.Closed, 5000), "spóźniony odczyt sam zamyka plik");
            string many = Directory.CreateDirectory(Path.Combine(Root, "Zestaw")).FullName;
            foreach (string name in new[] { "IMG_1.HEIC", "IMG_E1.HEIC", "IMG_1.AAE", "IMG_10.HEIC", "INNE.HEIC" }) File.WriteAllText(Path.Combine(many, name), "x");
            using var folderSource = new FolderSource(many, false, Path.Combine(Root, "brak.db"));
            Check(folderSource.Related(Scan(folderSource).Single(x => x.Name == "IMG_E1.HEIC")).Order().SequenceEqual(["IMG_1.AAE", "IMG_1.HEIC", "IMG_E1.HEIC"]), "skład zestawu bez przeglądania folderu");
            using Simulated same1 = new() { ShortAt = "" }, same2 = new() { ShortAt = "" };
            Entry[] left1 = Scan(same1), right1 = Scan(same2);
            string common = Path.Combine(Root, "TeSame");
            Transfer job1 = new(same1, common, left1, Logs, 1), job2 = new(same2, common, right1, Logs, 1);
            Task.WaitAll(Task.Run(() => job1.Copy(default)), Task.Run(() => job2.Copy(default)));
            Check(job1.Errors + job2.Errors == 0 && Directory.GetFiles(common).Length == 4, "te same nazwy w równoległych zadaniach");
            foreach (int code in new[] { 0x80070141, 0x800701B1, 0x800703E3, 0x8007048F })
                Check(System.Runtime.InteropServices.Marshal.GetExceptionForHR(unchecked((int)code)) is System.Runtime.InteropServices.COMException, $"błąd urządzenia odróżniony od błędu dysku 0x{code:X8}");
        }
        byte[] record = [0x0A, 0x12, 0x0A, 0x10, .. "resOriginalWidth"u8, 0x12, 0x07, 0x08, 0x07, 0x20, 0x80, 0x1E, 0x68, 0x00];
        Check(PhotoLibrary.Dimension(record, "resOriginalWidth"u8) == 3840 && PhotoLibrary.Dimension(record, "resOriginalHeight"u8) == 0 &&
            PhotoLibrary.Dimension(record.AsSpan(0, 25), "resOriginalWidth"u8) == 0, "rozdzielczość oryginału z rekordu iCloud");
        Check(MediaDetails.CodecName(0x34363248) == "H.264" && MediaDetails.CodecName(0) == "", "nazwa kodeka");
        {
            // Dwa źródła zapisują w tym samym czasie do jednego archiwum.
            string shared = Path.Combine(Root, "Wspólne");
            using Simulated one = new() { ShortAt = "", Prefix = @"iPhone\" }, two = new() { ShortAt = "" };
            Entry[] first = Scan(one), second = Scan(two);
            Transfer left = new(one, shared, first, Logs, 1), right = new(two, shared, second, Logs, 1);
            Task.WaitAll(Task.Run(() => left.Copy(default)), Task.Run(() => right.Copy(default)));
            Check(left.Errors + right.Errors == 0 && Directory.GetFiles(shared, "*", SearchOption.AllDirectories).Length == 8, "równoległe zadania dwóch źródeł");
        }
        {
            string logs = Path.Combine(Root, "Dzienniki"), program = Path.Combine(logs, "OneDrive.exe");
            Check(CloudDeletion.Check(logs, program) == DeletionState.MissingOneDrive, "ostrzeżenie bez OneDrive'a i dziennika");
            Directory.CreateDirectory(logs);
            File.WriteAllText(program, "");
            Check(CloudDeletion.Check(logs, program) == DeletionState.Unknown, "brak dziennika iCloud bez ostrzeżenia o ponownym uruchomieniu");
            const string begin = "WARN\tLogICloudInfo\tRunning iCloudPhotos.exe\n";
            string old = Path.Combine(logs, "iCloudPhotos.2026-12-30_1714.log");
            File.WriteAllText(old, begin + "WARN\tOneDrive version not found. Disabling support for sync-up-deletes\n");
            using (new FileStream(old, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                Check(CloudDeletion.Check(logs, program) == DeletionState.RestartCloud, "wyłączone usuwanie w otwartym dzienniku iCloud");
            File.WriteAllText(Path.Combine(logs, "iCloudPhotos.2026-12-31_0800.log"), "iCloudPhotos begins\n");
            Check(CloudDeletion.Check(logs, program) == DeletionState.RestartCloud, "dziennik bez danych startu nie ukrywa ostrzeżenia");
            string recent = Path.Combine(logs, "iCloudPhotos.2026-12-31_0900.log");
            File.WriteAllText(recent, begin);
            using (new FileStream(recent, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Check(CloudDeletion.Check(logs, program) == DeletionState.RestartCloud, "niedostępny dziennik nie ukrywa wcześniejszego ostrzeżenia");
            Check(CloudDeletion.Check(logs, program) == DeletionState.NoWarning, "nowe uruchomienie iCloud usuwa ostrzeżenie");
            File.Delete(program);
            Check(CloudDeletion.Check(logs, program) == DeletionState.MissingOneDrive, "ostrzeżenie po odinstalowaniu OneDrive'a");
        }
        Entry plain = new("a", "a.jpg", 1, null), cloudy = new("b", "b.jpg", 1, null) { Guarded = true };
        Check(SourceView.FromCloud(SourceKind.Folder, [plain, cloudy]) && !SourceView.FromCloud(SourceKind.Folder, [plain]) &&
            !SourceView.FromCloud(SourceKind.Drive, [plain]) && SourceView.FromCloud(SourceKind.Photos, []), "ostrzeżenie także dla zdjęć iCloud w zwykłym folderze");
        {
            using var mixed = new Simulated();
            Entry[] files = [new("a.heic", "a.heic", 5, null), new("c.heic", "c.heic", 5, null) { Guarded = true }];
            var job = new Transfer(mixed, Path.Combine(Root, "Mieszany"), files, Logs, 1, Cleanup.AtEnd, files);
            job.Copy(default);
            Check(job.Pending.Length == 2 && job.Deletable().Single().Item == files[0] &&
                !SourceView.FromCloud(SourceKind.Folder, job.Deletable().Select(x => x.Item)), "chronione zdjęcie nie wywołuje ostrzeżenia przy usuwaniu zwykłego pliku");
        }
        {
            string logs = Path.Combine(Root, "WieleDziennikow"), program = Path.Combine(Root, "Dzienniki", "obecny.exe");
            Directory.CreateDirectory(logs);
            File.WriteAllText(program, "");
            string filler = new('x', 200_000);
            for (int i = 10; i < 60; i++) File.WriteAllText(Path.Combine(logs, $"iCloudPhotos.2026-12-{i}.log"), filler);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var state = CloudDeletion.Check(logs, program);
            Check(state == DeletionState.Unknown && !CloudDeletion.Warns(state) && watch.ElapsedMilliseconds < 1000, $"wiele dzienników bez wpisów nie wstrzymuje okna ({watch.ElapsedMilliseconds} ms)");
        }
        using var missing = new FolderSource(input, true, Path.Combine(Root, "brak.db"));
        Check(Scan(missing).All(x => x.KeepReason != null), "brak bazy iCloud blokuje każde usunięcie");
        File.WriteAllText(Path.Combine(Root, "zla.db"), "to nie jest baza");
        Check(PhotoLibrary.Load(Path.Combine(Root, "zla.db")) == null, "uszkodzona baza iCloud");
        using var ordinary = new FolderSource(input, false, Path.Combine(Root, "brak.db"));
        Check(Scan(ordinary).All(x => x.KeepReason == null), "zwykły folder bez ograniczeń iCloud");

        // Pobranie z chmury zmienia rozmiar i datę wyłącznie dla pliku oznaczonego na liście jako niepobrany.
        var film = Scan(source).Single(x => x.Name == "konwersja.mov");
        File.WriteAllBytes(film.Id, new byte[19]);
        Throws<IOException>(() => source.Read(film).Dispose(), "zmiana pobranego pliku nadal jest błędem");
        film.MarkOffline();
        var converted = new Transfer(source, Path.Combine(Root, "Konwersja"), [film], Logs, 1);
        converted.Copy(default);
        Check(converted.Errors == 0 && converted.Total == 19 && converted.Processed == 19 && film.Size == 19 && film.KeepReason != null,
            "nowy rozmiar po pobraniu i dalsza ochrona oryginału");

        foreach (int code in new[] { unchecked((int)0x80070141), unchecked((int)0x802A0002), unchecked((int)0x800701B1), unchecked((int)0x800703E3) })
            Check(Phone.IsLostCode(code), $"utrata USB 0x{code:X8}");
        Check(!Phone.IsLostCode(unchecked((int)0x80070005)), "odmowa dostępu nie oznacza utraty USB");
        foreach (var mode in new[] { Cleanup.Never, Cleanup.Immediately })
        {
            using var phone = new Simulated { LostAt = "b.heic" };
            var files = Scan(phone);
            var job = new Transfer(phone, Path.Combine(Root, "Utrata" + mode), files, Logs, 1, mode, files);
            Exception? error = null;
            try { job.Copy(default); } catch (Exception ex) { error = ex.GetBaseException(); }
            Check(error is SourceLostException && error.Message.Contains("Gotowe kopie: 1, nieskopiowane: 3") && job.Errors == 1 &&
                files[2].State == Result.Waiting && files[3].State == Result.Waiting, $"utrata USB zatrzymuje zadanie ({mode})");
        }
        using var hollow = new Simulated { EmptyAt = "a.heic" };
        var empty = new Transfer(hollow, Path.Combine(Root, "Puste"), Scan(hollow)[..1], Logs, 1);
        empty.Copy(default);
        Check(empty.EmptyReads == 1 && empty.Errors == 1, "czytelny opis pustego odczytu");
    }

    [System.Runtime.InteropServices.DllImport("winsqlite3.dll", EntryPoint = "sqlite3_open16", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int SqlOpen(string file, out nint db);
    [System.Runtime.InteropServices.DllImport("winsqlite3.dll", EntryPoint = "sqlite3_exec")]
    static extern int SqlRun(nint db, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string sql, nint a, nint b, nint c);
    [System.Runtime.InteropServices.DllImport("winsqlite3.dll", EntryPoint = "sqlite3_close")]
    static extern int SqlClose(nint db);
    static readonly string Zeros = OriginalArchive.Signature(new MemoryStream(new byte[5]), default);
    static string Sum(string file)
    {
        using var stream = File.OpenRead(file);
        return OriginalArchive.Signature(stream, default);
    }
    static void Sql(string file, string text)
    {
        if (SqlOpen(file, out nint db) != 0 || SqlRun(db, text, 0, 0, 0) != 0) throw new IOException("Błąd bazy testowej.");
        SqlClose(db);
    }

    // Tylko na wyraźne żądanie. Pobiera jedno zdjęcie z iCloud, czyta je jak przy kopiowaniu i zwalnia miejsce. Niczego nie usuwa.
    static int ReleaseProbe(string name)
    {
        using var source = new FolderSource(Cloud.Locations(SourceKind.Photos).First(Directory.Exists), true);
        var item = Scan(source).Single(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        Console.WriteLine($"Przed: niepobrany {item.Offline}, atrybuty {(int)File.GetAttributes(item.Id):X}");
        using (var input = source.Read(item)) Transfer.Hash(input, default);
        Console.WriteLine($"Po odczycie: pobrany przez aplikację {item.Downloaded}, atrybuty {(int)File.GetAttributes(item.Id):X}, data zgodna {File.GetLastWriteTimeUtc(item.Id) == item.Modified}");
        bool released = source.Release(item);
        Console.WriteLine($"Zwolniony: {released}, atrybuty {(int)File.GetAttributes(item.Id):X}");
        return released ? 0 : 1;
    }

    // Tylko na wyraźne żądanie. Dwa razy czyta pliki, których iCloud odmawia, i mierzy przerywanie odczytu. Niczego nie usuwa.
    static int RefusalProbe(string[] names)
    {
        using var source = new FolderSource(Cloud.Locations(SourceKind.Photos).First(Directory.Exists), true);
        var items = Scan(source).Where(x => names.Contains(x.Name, StringComparer.OrdinalIgnoreCase) && x.Offline).ToArray();
        Console.WriteLine($"Plików: {items.Length}");
        var clock = Stopwatch.StartNew();
        new Thread(() => { Thread.Sleep(240_000); Console.WriteLine($"PRZERWANO po 240 s, porzucone {FolderSource.Stuck}"); Environment.Exit(3); }) { IsBackground = true }.Start();
        for (int round = 1; round <= 2; round++)
        {
            int refused = 0, other = 0, ok = 0;
            Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(items, System.Collections.Concurrent.EnumerablePartitionerOptions.NoBuffering), new ParallelOptions { MaxDegreeOfParallelism = 6 }, item =>
            {
                try { using (var input = source.Read(item)) Transfer.Hash(input, default); source.Release(item); Interlocked.Increment(ref ok); }
                catch (CloudRefusedException) { Interlocked.Increment(ref refused); }
                catch (IOException) { Interlocked.Increment(ref other); }
            });
            Console.WriteLine($"Runda {round}: {clock.Elapsed.TotalSeconds:0.0} s, odmowy {refused}, pobrane {ok}, inne {other}, porzucone {FolderSource.Stuck}");
        }
        return 0;
    }

    // Tylko na wyraźne żądanie. Mierzy pobieranie małych zdjęć przy różnej liczbie zadań. Zwalnia miejsce i niczego nie usuwa.
    static int Pace()
    {
        using var source = new FolderSource(Cloud.Locations(SourceKind.Photos).First(Directory.Exists), true);
        var items = Scan(source).Where(x => x.Offline && x.Size is > 50_000 and < 600_000 && x.Kind == Category.Picture).ToArray();
        // Losowe pliki i kolejność tam i z powrotem, aby zmiany tempa samego iCloud nie faworyzowały żadnego wariantu.
        new Random(2027).Shuffle(items);
        int at = 0;
        foreach (int workers in new[] { 6, 12, 24, 24, 12, 6 })
        {
            var part = items.Skip(at).Take(44).ToArray();
            at += 44;
            using var stop = new CancellationTokenSource(35_000);
            int done = 0, failed = 0;
            var clock = Stopwatch.StartNew();
            double last = 0;
            try
            {
                Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(part, System.Collections.Concurrent.EnumerablePartitionerOptions.NoBuffering),
                    new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = stop.Token, TaskScheduler = TaskScheduler.Default }, item =>
                {
                    try { using (var input = source.Read(item, stop.Token)) Transfer.Hash(input, stop.Token); }
                    catch (IOException) { Interlocked.Increment(ref failed); return; }
                    source.Release(item);
                    last = clock.Elapsed.TotalSeconds;
                    if (Interlocked.Increment(ref done) >= 36) stop.Cancel();
                });
            }
            catch (OperationCanceledException) { }
            Console.WriteLine($"Zadań {workers}: {done} plików w {last:0.0} s, {done / last:0.00} pliku/s, błędy {failed}, na dysku {part.Count(x => !File.GetAttributes(x.Id).HasFlag((FileAttributes)0x400000))}");
        }
        return 0;
    }

    static void StopTests()
    {
        string logs = Directory.CreateDirectory(Path.Combine(Root, "Logowanie")).FullName, log = Path.Combine(logs, "iCloudPhotos.2026-12-31_0039.log");
        var now = new DateTime(2027, 1, 1, 10, 35, 50);
        string Line(DateTime time) => $"[14460 @ {time.ToString("ddd MMM dd yyyy HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture)}]\t14808\tERROR\tCKW::iCloudAccount::RefreshBag\tAOSTransactionGetError was kAOSErrorInvalidCredentials - trying to launch control panel to show auth prompt\n";
        Check(!CloudLogin.Expired(logs, now) && !CloudLogin.Expired(Path.Combine(logs, "brak"), now), "brak dziennika nie oznacza wygasłego logowania");
        File.WriteAllText(log, Line(now.AddSeconds(-12)));
        Check(!CloudLogin.Expired(logs, now), "pojedyncza odmowa to jeszcze nie wygasłe logowanie");
        File.WriteAllText(log, new string('x', 400_000) + "\n" + Line(now.AddSeconds(-72)) + Line(now.AddSeconds(-12)));
        using (new FileStream(log, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            Check(CloudLogin.Expired(logs, now), "wygasłe logowanie w otwartym dzienniku iCloud");
        File.WriteAllText(Path.Combine(logs, "iCloudPhotos.2027-01-01_1104.log"), "iCloudPhotos begins\n");
        Check(CloudLogin.Expired(logs, now), "nowszy dziennik polecenia pomocniczego nie ukrywa wygasłego logowania");
        Check(!CloudLogin.Expired(logs, now.AddMinutes(10)), "dawne odmowy nie blokują po ponownym logowaniu");

        Entry[] Files(int count, CloudOriginal? original = null) => Enumerable.Range(0, count).Select(i =>
        {
            var item = new Entry($"{i}", $"IMG_{i:000}.heic", 5, null) { Guarded = true, Original = original };
            item.MarkOffline();
            return item;
        }).ToArray();
        static Exception? Run(Transfer job) { try { job.Copy(default); return null; } catch (Exception ex) { return ex; } }

        foreach (int workers in new[] { 1, 4 })
        {
            var files = Files(200);
            using var dead = new Flaky(_ => true);
            var job = new Transfer(dead, Path.Combine(Root, "Martwy" + workers), files, Logs, workers);
            var error = Run(job);
            Check(error is CloudStoppedException && dead.Reads is >= Transfer.StallLimit and < Transfer.StallLimit + 4 && job.Errors == job.Completed &&
                job.Errors >= Transfer.StallLimit && files.Count(x => x.State == Result.Waiting) == 200 - job.Errors &&
                File.ReadAllLines(job.Report).Length == job.Errors, $"martwy iCloud zatrzymuje zadanie po {dead.Reads} plikach z 200 ({workers} wątki)");
        }
        {
            using var dead = new Flaky(_ => true);
            var job = new Transfer(dead, Path.Combine(Root, "Odmowa"), Files(50), Logs, 1, signedOut: () => true);
            Check(Run(job) is CloudStoppedException ex && ex.Message.Contains("zaloguj się") && dead.Reads == 1, "wygasłe logowanie zatrzymuje po pierwszym pliku");
        }
        {
            var files = Files(30);
            using var brief = new Flaky(n => n is > 3 and <= 9);
            var job = new Transfer(brief, Path.Combine(Root, "Przerwa"), files, Logs, 1);
            Check(Run(job) == null && job.Errors == 0 && job.Completed == 30 && brief.Reads == 36 && job.Processed == job.Total &&
                files.All(x => x.State == Result.Copied), "pliki po krótkiej przerwie skopiowane w drugiej próbie");
        }
        {
            var files = Files(60, new(5, 0, true, false, false, Zeros));
            using var gaps = new Flaky(n => n % 3 == 0 || n > 60);
            var job = new Transfer(gaps, Path.Combine(Root, "Braki"), files, Logs, 2, Cleanup.AtEnd, files);
            Check(Run(job) == null && job.Errors == 20 && job.Completed == 60 && job.Removable() == 40, "20 niedostępnych plików w powtórce nie przerywa zadania ani usuwania pozostałych");
        }
        {
            var files = Files(40);
            using var refusing = new Flaky(n => n <= 20, true);
            var job = new Transfer(refusing, Path.Combine(Root, "Odmowy"), files, Logs, 1);
            Check(Run(job) == null && job.Errors == 0 && refusing.Reads == 60, "odmowa serwera nie zatrzymuje zadania, a powtórka kopiuje pliki");
            using var never = new Flaky(_ => true, true);
            files = Files(10);
            job = new Transfer(never, Path.Combine(Root, "Odmowy2"), files, Logs, 2);
            Check(Run(job) == null && job.Errors == 10 && never.Reads == 20 && files.All(x => x.State == Result.Failed), "trwała odmowa kończy się błędem po dwóch próbach");
            files = Files(5);
            foreach (var x in files) x.Refused = true;
            using var known = new Flaky(_ => true, true);
            job = new Transfer(known, Path.Combine(Root, "Odmowy3"), files, Logs, 2);
            Check(Run(job) == null && job.Errors == 5 && known.Reads == 5 && Files(5).All(x => x.Refused), "plik odrzucony wcześniej dostaje jedną próbę, także po odświeżeniu listy");
            using var silent = new Flaky(_ => true, true, false);
            files = Files(5);
            job = new Transfer(silent, Path.Combine(Root, "Odmowy4"), files, Logs, 1, signedOut: () => true);
            Check(Run(job) is CloudStoppedException && silent.Reads == 1, "milczenie przy dawnej odmowie nie ukrywa wygasłego logowania");
            foreach (var x in files) x.Refused = false;
            Check(!files[0].Refused, "udane pobranie usuwa pamięć o odmowie");
        }
        {
            string folder = Directory.CreateDirectory(Path.Combine(Root, "Odmowy iCloud")).FullName, path = Path.Combine(folder, "iCloudPhotos.2027-01-01_1113.log");
            string Refusal(string id, string name) => $"[1 @ x]\t1\tERROR\tWP::Daemon::HandleGKItemError\tGK item error 102, message - Record not found, for: {id}\n[1 @ x]\t1\tWARN\tWP::Downloader::RunDownloadTask\tFile download deferred or failed: {id}, {name}!\n";
            const string first = "11111111-1111-4111-8111-111111111111", second = "22222222-2222-4222-8222-222222222222";
            File.WriteAllText(path, Refusal(first, "stary.jpg"));
            var watch = new CloudRefusals(folder);
            long mark = watch.Mark();
            using (var open = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)))
            {
                open.Write(Refusal(second, "a(1).jpg") + $"[1 @ x]\t1\tWARN\tWP::Downloader::RunDownloadTask\tFile download deferred or failed: {first[..35]}D, inny.jpg!\n");
                open.Flush();
                Check(watch.Since("A(1).jpg", mark, 0) && !watch.Since("stary.jpg", mark, 0) && !watch.Since("inny.jpg", mark, 0) && !watch.Since("a(1).jpg", watch.Mark(), 0),
                    "odmowa serwera w dzienniku iCloud dotyczy tylko właściwego pliku i żądania");
            }
            mark = watch.Mark();
            File.AppendAllText(path, $"[1 @ x]\t1\tWARN\tWP::Downloader::RunDownloadTask\tFile download deferred or failed: {second}, a(1).jpg!\n");
            Check(!watch.Since("a(1).jpg", mark, 0), "zwykły błąd pobrania po dawnej odmowie nie jest nową odmową");
            File.WriteAllText(Path.Combine(folder, "iCloudPhotos.2027-01-01_1300.log"), Refusal(first, "nowy.jpg"));
            Check(watch.Since("nowy.jpg", mark, 0) && !new CloudRefusals(Path.Combine(folder, "brak")).Since("x", 0, 0), "odmowa w dzienniku po restarcie iCloud");
            bool refused = false;
            try { FolderSource.Limited(() => { Thread.Sleep(3000); return 1; }, default, 20_000, refused: () => true); }
            catch (CloudRefusedException) { refused = true; }
            Check(refused, "odmowa kończy oczekiwanie przed limitem czasu");
        }
        {
            var files = Files(Transfer.StallLimit);
            using var dead = new Flaky(_ => true);
            var job = new Transfer(dead, Path.Combine(Root, "Ostatni"), files, Logs, 1, Cleanup.Immediately, files);
            Check(Run(job) is CloudStoppedException, "zatrzymanie na ostatnim pliku jest zgłaszane");
            files = Files(5);
            using var late = new Flaky(_ => true);
            job = new Transfer(late, Path.Combine(Root, "Powtorka"), files, Logs, 1, signedOut: () => late.Reads > 5);
            Check(Run(job) is CloudStoppedException && late.Reads == 6 && job.Errors == 5 && files.All(x => x.State == Result.Failed), "przerwana powtórka oznacza wszystkie odłożone pliki");
        }
        {
            // Na dwa pobrania naraz nie ma miejsca, ale kolejno mieszczą się oba.
            var files = Files(6);
            int running = 0, most = 0;
            using var tight = new Flaky(_ => false) { OnRead = () => { int n = Interlocked.Increment(ref running); lock (files) most = Math.Max(most, n); Thread.Sleep(50); Interlocked.Decrement(ref running); } };
            var job = new Transfer(tight, Path.Combine(Root, "Ciasno"), files, Logs, 4) { Space = _ => 1_000_000_013 };
            Check(Run(job) == null && job.Errors == 0 && most == 1, "pobrania czekają na wspólne miejsce na dysku");
            job = new Transfer(tight, Path.Combine(Root, "Pelno"), Files(3), Logs, 2) { Space = _ => 1_000_000_009 };
            Check(Run(job) is CloudStoppedException, "brak miejsca na plik i jego kopię zatrzymuje zadanie");
            // Pobrany plik zajmuje miejsce aż do zwolnienia, dlatego następny czeka zamiast przerwać zadanie.
            long room = 1_000_000_012;
            using var held = new Flaky(_ => false) { OnRead = () => Interlocked.Add(ref room, -5), OnRelease = () => { Thread.Sleep(50); Interlocked.Add(ref room, 5); } };
            job = new Transfer(held, Path.Combine(Root, "Zajete"), Files(6), Logs, 4) { Space = _ => Interlocked.Read(ref room) };
            Check(Run(job) == null && job.Errors == 0 && job.Completed == 6 && room == 1_000_000_012, "pobranie czeka na zwolnienie poprzedniego pliku");
            foreach (var (content, fits) in new[] { (new byte[5], true), (new byte[] { 1, 2, 3, 4, 5 }, false) })
            {
                string old = Directory.CreateDirectory(Path.Combine(Root, "Gotowa" + fits)).FullName;
                var single = Files(1, new(5, 0, true, false, false, Zeros));
                File.WriteAllBytes(Path.Combine(old, single[0].Name), content);
                room = 1_000_000_007;
                job = new Transfer(held, old, single, Logs, 1, Cleanup.AtEnd, single) { Space = _ => Interlocked.Read(ref room) };
                Check(Run(job) == null && job.Errors == (fits ? 0 : 1) && Directory.GetFiles(old).Length == 1, $"miejsce na nową kopię potrzebne tylko przy innej treści ({fits})");
            }
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            string dest = Path.Combine(Root, "Zajete");
            var ready = Files(2, new(5, 0, true, false, false, Zeros));
            Throws<OperationCanceledException>(() => new Transfer(held, dest, ready, Logs, 1).Staging(dest, cancelled.Token), "zatrzymanie podczas sprawdzania gotowych kopii");
        }
        {
            var films = Files(20, new(9, 0, true, false));
            using var slow = new Flaky(_ => true);
            var job = new Transfer(slow, Path.Combine(Root, "Filmy"), films, Logs, 2);
            Check(Run(job) == null && job.Errors == 20 && slow.Reads == 40, "niedostępne konwersje filmów nie zatrzymują reszty");
        }
        {
            var files = Files(20);
            using var dead = new Flaky(_ => true);
            var job = new Transfer(dead, Path.Combine(Root, "Usuwanie"), files, Logs, 1, Cleanup.Immediately, files);
            Check(Run(job) is CloudStoppedException && dead.Reads == Transfer.StallLimit && job.Removed == 0, "martwy iCloud przy usuwaniu na bieżąco niczego nie usuwa");
        }
        {
            string dest = Path.Combine(Root, "Podpis");
            var files = Files(3, new(5, 0, true, false, false, Zeros));
            using var cloud = new Flaky(_ => false);
            Check(Run(new Transfer(cloud, dest, files, Logs, 1)) == null && cloud.Reads == 3, "pierwsza kopia pobiera pliki");
            foreach (var x in files) x.MarkOffline();
            File.WriteAllBytes(Path.Combine(dest, files[1].Name), [1, 2, 3, 4, 5]);
            var again = new Transfer(cloud, dest, files, Logs, 1);
            Check(Run(again) == null && cloud.Reads > 3 && again.Skipped == 2 && again.Errors == 0 && cloud.Names.Skip(3).All(x => x == files[1].Name),
                "wznowienie pobiera tylko plik, którego kopia ma inną treść");
            foreach (var x in files) x.MarkOffline();
            Check(new Transfer(cloud, dest, files, Logs, 1).Staging(dest) == 0 && new Transfer(cloud, Path.Combine(Root, "Podpis2"), files, Logs, 1).Staging(Root) == 5, "gotowa kopia nie wymaga miejsca na pobranie");
            int reads = cloud.Reads;
            cloud.Changed = true;
            Check(Run(new Transfer(cloud, dest, [files[0]], Logs, 1)) == null && cloud.Reads > reads, "kopia zdjęcia zmienionego po odczycie listy nie jest uznana za aktualną");
        }
        {
            string input = Directory.CreateDirectory(Path.Combine(Root, "Miejsce")).FullName;
            using var source = new FolderSource(input);
            var files = Enumerable.Range(1, 10).Select(i => { var x = new Entry($"{i}", $"{i}.jpg", i, null); x.MarkOffline(); return x; }).ToArray();
            long Need(Cleanup mode) => new Transfer(source, Root, files, Logs, 4, mode).Staging(Root);
            Check(Need(Cleanup.Never) == 34 && Need(Cleanup.Immediately) == 34 && Need(Cleanup.AtEnd) == 55 &&
                new Transfer(source, @"\\NAS\x", files, Logs, 4).Staging(@"\\NAS\x") == 0, "miejsce na pobrane pliki zależne od trybu i dysku");
        }
    }

    // Prawdziwy plik chmurowy Windows w katalogu tymczasowym, bez udziału iCloud.
    static void PlaceholderTests()
    {
        string cloud = Directory.CreateDirectory(Path.Combine(Root, "Dostawca")).FullName;
        var id = Guid.NewGuid();
        nint name = System.Runtime.InteropServices.Marshal.StringToHGlobalUni("CopyMyICloude-testy"), version = System.Runtime.InteropServices.Marshal.StringToHGlobalUni("1");
        var registration = new SyncRegistration { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<SyncRegistration>(), Name = name, Version = version, Root = version, RootLength = 2, Id = id };
        // Pełne pobieranie (2) i katalog zawsze pełny (3), jak w folderze Zdjęć iCloud 15.11. Modyfikator 0xC zezwala na zwalnianie miejsca.
        var policies = new SyncPolicies { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<SyncPolicies>(), Hydration = 2, HydrationModifier = 0xC, Population = 3 };
        int code = CfRegisterSyncRoot(cloud, ref registration, ref policies, 2);
        // System odmawia rejestracji w niektórych miejscach, np. w AppData. Próbę uruchamia wtedy zmiana TMP na inny katalog.
        if (code == unchecked((int)0x80070001)) { Console.WriteLine("POMINIĘTO próby pliku chmurowego: katalog tymczasowy nie obsługuje chmury."); return; }
        if (code != 0) throw new Exception($"CfRegisterSyncRoot 0x{code:X8}");
        long connection = 0;
        try
        {
            code = CfConnectSyncRoot(cloud, [new() { Type = uint.MaxValue }], 0, 0, out connection);
            if (code != 0) throw new Exception($"CfConnectSyncRoot 0x{code:X8}");
            // Bez identyfikatora pliku system nie pozwala zwolnić jego zawartości.
            string Make(string file, bool synced)
            {
                string path = Path.Combine(cloud, file);
                File.WriteAllBytes(path, RandomNumberGenerator.GetBytes(3_000_000));
                using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite);
                int result = CfConvertToPlaceholder(handle, version, 2, synced ? 1 : 0, 0, 0);
                if (result != 0) throw new Exception($"CfConvertToPlaceholder 0x{result:X8}");
                return path;
            }
            static bool Remote(string path) => ((int)File.GetAttributes(path) & 0x00400000) != 0;
            string good = Make("dobry.jpg", true), dirty = Make("niewyslany.jpg", false), own = Make("wlasny.jpg", true), busy = Make("zajety.jpg", true);
            using var source = new FolderSource(cloud, true, Path.Combine(Root, "brak.db"));
            var items = Scan(source).ToDictionary(x => x.Name);
            foreach (var item in items.Values) if (item.Name != "wlasny.jpg") item.Downloaded = true;
            byte[] before = File.ReadAllBytes(good);
            var job = new Transfer(source, Path.Combine(Root, "Zwolnione"), [items["dobry.jpg"], items["niewyslany.jpg"], items["wlasny.jpg"]], Logs, 2);
            job.Copy(default);
            Check(job.Errors == 0 && Remote(good) && items["dobry.jpg"].Offline && File.ReadAllBytes(items["dobry.jpg"].Detail!).SequenceEqual(before),
                "zawartość pobrana przez aplikację zwolniona po sprawdzeniu kopii");
            Check(new FileInfo(good).Length == 3_000_000 && File.GetLastWriteTimeUtc(good) == items["dobry.jpg"].Modified, "plik w iCloud zachowuje rozmiar i datę");
            Check(!Remote(dirty) && job.Unreleased == 1, "plik niewysłany do chmury pozostaje na dysku");
            Check(!Remote(own), "plik pobrany wcześniej przez użytkownika pozostaje na dysku");
            string plain = Path.Combine(Root, "zwykly.jpg");
            File.WriteAllText(plain, "x");
            Check(Paths.Dehydrate(plain, 1, File.GetLastWriteTimeUtc(plain)) != 0 && File.ReadAllText(plain) == "x", "zwykły plik nie jest zwalniany");
            using (File.OpenRead(busy)) Check(!source.Release(items["zajety.jpg"]) && !Remote(busy), "używany plik pozostaje na dysku");
            Check(source.Release(items["zajety.jpg"]) && Remote(busy), "zwolnienie po zamknięciu pliku");
        }
        finally
        {
            if (connection != 0) CfDisconnectSyncRoot(connection);
            CfUnregisterSyncRoot(cloud);
            System.Runtime.InteropServices.Marshal.FreeHGlobal(name);
            System.Runtime.InteropServices.Marshal.FreeHGlobal(version);
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct SyncRegistration { public uint Size; public nint Name, Version, Root; public uint RootLength; public nint Identity; public uint IdentityLength; public Guid Id; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct SyncPolicies { public uint Size; public ushort Hydration, HydrationModifier, Population, PopulationModifier; public uint InSync, HardLink, Management; }
    [System.Runtime.InteropServices.DllImport("cldapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int CfRegisterSyncRoot(string path, ref SyncRegistration registration, ref SyncPolicies policies, int flags);
    [System.Runtime.InteropServices.DllImport("cldapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int CfUnregisterSyncRoot(string path);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct SyncCallback { public uint Type; public nint Function; }
    [System.Runtime.InteropServices.DllImport("cldapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int CfConnectSyncRoot(string path, SyncCallback[] callbacks, nint context, int flags, out long key);
    [System.Runtime.InteropServices.DllImport("cldapi.dll")]
    static extern int CfDisconnectSyncRoot(long key);
    [System.Runtime.InteropServices.DllImport("cldapi.dll")]
    static extern int CfConvertToPlaceholder(Microsoft.Win32.SafeHandles.SafeFileHandle file, nint identity, uint length, int flags, nint usn, nint overlapped);

    // Źródło, które dla wybranych odczytów zachowuje się jak iCloud bez odpowiedzi.
    sealed class Flaky(Func<int, bool> fails, bool refuses = false, bool fresh = true) : ISource
    {
        public bool Changed { get; set; }
        public Action? OnRead { get; init; }
        public Action? OnRelease { get; init; }
        public bool Release(Entry item) { OnRelease?.Invoke(); return true; }
        public bool Unchanged(Entry item) => !Changed;
        int reads;
        public int Reads => Volatile.Read(ref reads);
        public System.Collections.Concurrent.ConcurrentQueue<string> Names { get; } = new();
        public string Key => "flaky";
        public string? Root { get; } = Directory.CreateDirectory(Path.Combine(Program.Root, "Flaky")).FullName;
        public void Scan(Action<Entry> add, Action<string> warning, CancellationToken token) { }
        public Stream Read(Entry item, CancellationToken token = default)
        {
            Names.Enqueue(item.Name);
            if (fails(Interlocked.Increment(ref reads))) { Thread.Sleep(5); throw refuses ? new CloudRefusedException(fresh) : new CloudTimeoutException("iCloud nie odpowiedział"); }
            OnRead?.Invoke();
            item.Downloaded = OnRelease != null;
            item.Adopt(5, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            return new MemoryStream(new byte[5]);
        }
        public void Remove(Entry item, byte[] digest, CancellationToken token, Action beforeDelete) => throw new InvalidOperationException();
        public void Dispose() { }
    }

    static void UsbTests()
    {
        Task.Run(() =>
        {
            Phone.TestInterop();
            Check(true, "systemowe obiekty COM, klucze i identyfikatory WPD");
            try { Console.WriteLine($"Wykryte urządzenia Apple: {Phone.Detect().Length}"); }
            catch (Exception e) { Console.WriteLine($"Nie wykonano wykrywania USB: {e.Message}"); }
        }).GetAwaiter().GetResult();
    }

    static Entry[] Catalog() => Enumerable.Range(1, 38000).Select(i =>
        new Entry(i.ToString(), $@"DCIM\{100 + i / 1000}APPLE\IMG_{i:0000}." + (i % 3 == 0 ? "MOV" : "HEIC"),
            5_263_158, null)).ToArray();

    sealed class Stalled(ManualResetEventSlim gate) : MemoryStream(new byte[10])
    {
        public volatile bool Closed;
        public override int Read(byte[] buffer, int offset, int count) { gate.Wait(); return base.Read(buffer, offset, count); }
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
    }

    sealed class Simulated : ISource
    {
        public string Key => "test";
        public string? Root => null;
        public List<string> Deleted { get; } = [];
        public void Scan(Action<Entry> add, Action<string> warning, CancellationToken token)
        {
            foreach (string name in new[] { "a.heic", "b.heic", "b.mov", "c.heic" }) add(new(name, Prefix + name, 5, null));
        }
        public Action<Entry>? OnRead { get; init; }
        public Func<Entry, bool>? OnCut { get; init; }
        public string? Extra { get; init; }
        public string? StaleAt { get; init; }
        public IEnumerable<string> Related(Entry item) => (asked++ > 0 ? LateExtra ?? Extra : Extra) is { } name ? [name] : [];
        public string? LostOnRemove { get; init; }
        public string? LateExtra { get; init; }
        int asked;
        public void Verify(Entry item) { if (item.Name == StaleAt) throw new SourceChangedException("Zmiana danych"); }
        public Stream Read(Entry item, CancellationToken token = default)
        {
            OnRead?.Invoke(item);
            return Open(item);
        }
        Stream Open(Entry item) =>
            item.Name == LostAt ? throw new System.Runtime.InteropServices.COMException("Rozłączono", unchecked((int)0x802A0002)) :
            item.Name == FailAt ? throw new IOException("Błąd próby") :
            new MemoryStream(new byte[OnCut?.Invoke(item) == true ? 2 : item.Name == EmptyAt ? 0 : item.Name == ShortAt ? 2 : 5]);
        public string? LostAt { get; init; }
        public string ShortAt { get; init; } = "b.mov";
        public string Prefix { get; init; } = "";
        public string? FailAt { get; init; }
        public string? EmptyAt { get; init; }
        public bool IsLost(Exception error) => Phone.IsLostCode(error.HResult);
        public void Remove(Entry item, byte[] digest, CancellationToken token, Action beforeDelete)
        {
            if (item.Name == LostOnRemove) throw new System.Runtime.InteropServices.COMException("Rozłączono", unchecked((int)0x802A0002));
            beforeDelete();
            Deleted.Add(item.Id);
        }
        public void Dispose() { }
    }

    static void Render()
    {
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        var app = new App();
        app.InitializeComponent();
        var shell = new MainWindow();
        var window = shell.Current;
        void Capture(string name)
        {
            var surface = (FrameworkElement)shell.Content;
            surface.Measure(new Size(shell.Width, shell.Height));
            surface.Arrange(new Rect(0, 0, shell.Width, shell.Height));
            surface.UpdateLayout();
            var target = new RenderTargetBitmap((int)shell.Width, (int)shell.Height, 96, 96, PixelFormats.Pbgra32);
            target.Render(surface);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(target));
            using var file = File.Create(name);
            png.Save(file);
        }
        window.Target.Text = @"\\NAS\Archiwum\iPhone";
        Capture("start.png");
        window.DrawPhone(StorageInfo.FromDevice(256_000_000_000, 32_000_000_000), 0);
        window.Files.ItemsSource = Catalog();
        window.Empty.Visibility = Visibility.Collapsed;
        window.Tools.IsEnabled = true;
        window.Start.IsEnabled = false;
        window.Delete.IsEnabled = true;
        window.Heading.Text = "iPhone przez USB";
        window.Subtitle.Text = "Widoczne pliki: 38 000 z 38 000   •   Łącznie 200 GB";
        window.Selected.Text = "Zaznaczono: 0   •   0 B";
        Capture("lista.png");
        window.Files.ItemsSource = new[]
        {
            new Entry("1", @"Photos\IMG_0001.HEIC", 2_400_000, null) { Guarded = true, Original = new(2_400_000, 0, true, false) },
            new Entry("2", @"Photos\IMG_0002.HEIC", 2_600_000, null) { Guarded = true, Original = new(2_600_000, 4_100_000, true, false) },
            new Entry("3", @"Photos\IMG_0003.MOV", 789_200_000, null) { Guarded = true, Original = new(343_100_000, 0, true, false) },
            new Entry("4", @"Photos\film.mp4", 2_156_000_000, null) { Guarded = true, Original = new(17_126_000_000, 0, false, false) }
        };
        Check(window.CloudWarning.Visibility == Visibility.Collapsed, "ostrzeżenie o usuwaniu tylko dla iCloud");
        window.DrawCloudWarning(DeletionState.MissingOneDrive);
        Capture("icloud.png");
        shell.Width = 1000;
        shell.Height = 635;
        window.DrawPhone(StorageInfo.FromDevice(256_000_000_000, 16_000_000_000), 2_500_000_000);
        window.When.Visibility = Visibility.Visible;
        window.Delete.IsChecked = true;
        window.Safety.Text = "Uwaga! Usunięcie może objąć iCloud i wszystkie połączone urządzenia.";
        window.Safety.Foreground = Brushes.Firebrick;
        window.Cancel.Visibility = Visibility.Visible;
        window.Start.Content = "Pauza";
        Capture("male.png");
        window.DrawCloudWarning(DeletionState.NoWarning);
        shell.Show(SourceKind.Folder);
        window.ShowActivity(SourceKind.Photos, "45%");
        shell.Current.ShowActivity(SourceKind.Photos, "45%");
        shell.Current.ShowActivity(SourceKind.Usb, "pauza");
        Capture("rownolegle.png");
        // W trakcie zadania lista się przewija, ale zaznaczenia nie można zmienić.
        var view = shell.Current;
        view.Files.ItemsSource = Catalog();
        view.Empty.Visibility = Visibility.Collapsed;
        ((Window)shell).Show();
        view.Begin();
        Capture("wtrakcie.png");
        static IEnumerable<T> Inside<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T match) yield return match;
                foreach (var x in Inside<T>(child)) yield return x;
            }
        }
        var middle = new Point(view.Files.ActualWidth / 2, view.Files.ActualHeight / 2);
        var scroller = Inside<System.Windows.Controls.ScrollViewer>(view.Files).First();
        Check(view.Files.InputHitTest(middle) is UIElement, "lista reaguje na mysz podczas zadania");
        ((UIElement)view.Files.InputHitTest(middle)).RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(
            System.Windows.Input.Mouse.PrimaryDevice, 0, -1200) { RoutedEvent = UIElement.MouseWheelEvent });
        Capture("przewinieta.png");
        Check(scroller.VerticalOffset > 0, "kółko myszy przewija listę podczas zadania");
        var boxes = Inside<System.Windows.Controls.CheckBox>(view.Files).ToArray();
        Check(boxes.Length > 0 && boxes.All(x => !x.IsEnabled), "zaznaczenie zablokowane podczas zadania");
        view.Finish();
        Check(Inside<System.Windows.Controls.CheckBox>(view.Files).All(x => x.IsEnabled), "zaznaczenie odblokowane po zadaniu");
        CloudOriginal Cloud(long size, long motion, bool exact) => new(size, motion, exact, false, false, Zeros);
        Entry[] files =
        [
            new("1", "film.mp4", 5, null) { Guarded = true, Original = Cloud(17_126_000_000, 0, false) },
            new("2", "IMG_0002.HEIC", 5, null) { Guarded = true, Original = Cloud(5, 4_100_000, true) },
            new("3", "IMG_0003.MOV", 5, null) { Guarded = true, Original = Cloud(343_100_000, 0, true) },
            new("4", "IMG_0004.HEIC", 5, null) { Guarded = true, Original = Cloud(5, 0, true) },
            new("5", "IMG_0003.HEIC", 5, null) { Guarded = true, Original = Cloud(5, 0, true) }
        ];
        using var demo = new Simulated { ShortAt = "" };
        var job = new Transfer(demo, Path.Combine(Root, "Podglad"), files, Logs, 1, Cleanup.AtEnd, files);
        job.Copy(default);
        var review = new ReviewWindow(job, new() { ["1"] = new(3840, 2160, "HEVC", 100), ["2"] = new(4032, 3024, "", 0), ["3"] = new(1920, 1080, "HEVC", 30) }, "", CloudDeletion.Warning(DeletionState.MissingOneDrive));
        review.Items[0].Fill(new(1280, 720, "H.264", 100));
        review.Choose(review.Items.Where(x => x.Group == "Bez filmu Live"), true);
        Check(review.Accept.Content.ToString() == "Usuń z iCloud: 2" && files[1].Approved && !files[0].Approved, "okno decyzji liczy tylko zaznaczone");
        var movie = review.Items.Where(x => x.Receipt.Item == files[2]);
        Check(!review.Summary.Text.Contains("Powiązane"), "powiązany plik nie jest liczony bez zaznaczenia jego zestawu");
        review.Choose(movie, true);
        Check(review.Accept.Content.ToString() == "Usuń z iCloud: 4" && review.Summary.Text.Contains("razem z nimi: 1."), "zaznaczenie filmu dolicza jego zdjęcie");
        review.Choose(movie, false);
        var live = review.Groups.Children.OfType<System.Windows.Controls.CheckBox>().First(x => x.Content.ToString()!.StartsWith("Bez filmu Live"));
        void Toggle() => ((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.CheckBoxAutomationPeer(live)).Toggle();
        Toggle();
        Check(live.IsChecked == false && files.All(x => !x.Approved), "odznaczenie grupy przez czytnik ekranu cofa zgodę");
        Toggle();
        Check(live.IsChecked == true && review.Accept.Content.ToString() == "Usuń z iCloud: 2" && files[1].Approved && !files[0].Approved, "zaznaczenie grupy przez czytnik ekranu obejmuje tylko tę grupę");
        review.Show();
        review.UpdateLayout();
        Check(AboutWindow.Releases[0].Version == AboutWindow.Version, "historia zawiera bieżącą wersję");
        Save(review, "decyzja.png");
        review.Close();
        var guide = new OneDriveWindow(DeletionState.RestartCloud);
        guide.Show();
        Save(guide, "onedrive.png");
        Check(guide.ActualHeight <= SystemParameters.WorkArea.Height, "instrukcja mieści się na ekranie");
        guide.MaxHeight = 480;
        guide.UpdateLayout();
        Save(guide, "onedrive-niski.png");
        Check(guide.Steps.ScrollableHeight > 0, "instrukcja przewija się na niskim ekranie");
        guide.Close();
        var about = new AboutWindow();
        about.Show();
        Save(about, "oaplikacji.png");
        about.Close();
        shell.Close();

        static void Save(Window owner, string name)
        {
            owner.UpdateLayout();
            var picture = new RenderTargetBitmap((int)owner.ActualWidth, (int)owner.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            picture.Render((FrameworkElement)owner.Content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(picture));
            using var file = File.Create(name);
            encoder.Save(file);
        }
    }
}
