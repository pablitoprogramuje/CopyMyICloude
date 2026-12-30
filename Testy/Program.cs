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
                .First(Directory.Exists));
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
        Check(faulty.Errors == 1 && fake.Deleted.Count == 0, "niepełny odczyt USB");
        Throws<InvalidOperationException>(() => faulty.Clean(default), "błąd blokuje końcowe usuwanie");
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

    sealed class Simulated : ISource
    {
        public string Key => "test";
        public string? Root => null;
        public List<string> Deleted { get; } = [];
        public void Scan(Action<Entry> add, Action<string> warning, CancellationToken token)
        {
            foreach (string name in new[] { "a.heic", "b.heic", "b.mov", "c.heic" }) add(new(name, name, 5, null));
        }
        public Stream Read(Entry item) => new MemoryStream(new byte[item.Name == "b.mov" ? 2 : 5]);
        public void Remove(Entry item, byte[] digest, CancellationToken token, Action beforeDelete)
        {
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
        var window = new MainWindow();
        void Capture(string name)
        {
            var surface = (FrameworkElement)window.Content;
            surface.Measure(new Size(window.Width, window.Height));
            surface.Arrange(new Rect(0, 0, window.Width, window.Height));
            surface.UpdateLayout();
            var target = new RenderTargetBitmap((int)window.Width, (int)window.Height, 96, 96, PixelFormats.Pbgra32);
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
        window.Width = 1000;
        window.Height = 635;
        window.DrawPhone(StorageInfo.FromDevice(256_000_000_000, 16_000_000_000), 2_500_000_000);
        window.When.Visibility = Visibility.Visible;
        window.Delete.IsChecked = true;
        window.Safety.Text = "Uwaga! Usunięcie może objąć iCloud i wszystkie połączone urządzenia.";
        window.Safety.Foreground = Brushes.Firebrick;
        window.Cancel.Visibility = Visibility.Visible;
        window.Start.Content = "Pauza";
        Capture("male.png");
        window.Close();
    }
}
