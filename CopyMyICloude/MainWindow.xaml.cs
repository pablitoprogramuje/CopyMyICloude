using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CopyMyICloude;

public partial class MainWindow : Window
{
    static readonly string Settings = Paths.Settings;
    static readonly string LogDir = Path.Combine(Settings, "Raporty");
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(240) };
    readonly Stopwatch clock = new();
    readonly Queue<(double Time, long Bytes)> samples = new();
    readonly Dictionary<SourceKind, string> sourcePaths = [];
    readonly List<Entry> all = [];
    Entry[] visible = [];
    ISource? source;
    SourceKind kind;
    CancellationTokenSource? active;
    Transfer? job;
    long selectedBytes;
    int scanned, chosen, generation;
    bool batching, closeAfter, incomplete;
    string defaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Archiwum iPhone");

    public MainWindow()
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        try { Target.Text = File.ReadAllText(Path.Combine(Settings, "cel.txt")); }
        catch { Target.Text = defaultFolder; }
        timer.Tick += (_, _) => Tick();
        debounce.Tick += (_, _) => { debounce.Stop(); ApplyFilter(); };
        Loaded += (_, _) => RefreshDevice();
        Filter.SelectedIndex = 0;
        Usb.IsChecked = true;
    }

    void ChooseSource(object sender, RoutedEventArgs args)
    {
        kind = sender == Usb ? SourceKind.Usb : sender == Photos ? SourceKind.Photos :
            sender == Drive ? SourceKind.Drive : SourceKind.Folder;
        SourcePicker.Visibility = kind == SourceKind.Usb ? Visibility.Collapsed : Visibility.Visible;
        if (kind is SourceKind.Photos or SourceKind.Drive && !Directory.Exists(sourcePaths.GetValueOrDefault(kind)))
        {
            try { sourcePaths[kind] = Cloud.Locations(kind).FirstOrDefault(Directory.Exists) ?? ""; }
            catch { sourcePaths[kind] = ""; }
        }
        SourcePath.Text = sourcePaths.GetValueOrDefault(kind, "");
        Heading.Text = ((RadioButton)sender).Content.ToString();
        BigIcon.Text = ((RadioButton)sender).Tag.ToString();
        ResetList();
        if (IsLoaded && kind == SourceKind.Usb) RefreshDevice();
        if (IsLoaded && kind is SourceKind.Photos or SourceKind.Drive && SourcePath.Text.Length > 0)
            ScanClick(sender, args);
    }

    void ResetList()
    {
        StopWatching();
        var old = source;
        source = null;
        ReleaseAfterReading(old);
        ClearMeter();
        all.Clear();
        incomplete = false;
        selectedBytes = chosen = scanned = 0;
        Delete.IsChecked = false;
        UpdateDeletion();
        Filter.SelectedIndex = 0;
        Search.Text = "";
        ApplyFilter();
        ScanLabel.Text = "Odczytaj pliki";
        Status.Text = "Oczekiwanie na pliki";
        Percent.Text = "0%";
        Bar.Value = 0;
        Speed.Text = "— MB/s";
        Eta.Text = "—";
        Count.Text = "0 / 0";
        Empty.Visibility = Visibility.Visible;
        Connect.Visibility = Visibility.Visible;
        Subtitle.Text = kind switch
        {
            SourceKind.Usb => "Zdjęcia i filmy udostępnione przez telefon",
            SourceKind.Photos or SourceKind.Drive => "iCloud dla Windows  •  Pobieranie na żądanie wymaga miejsca na komputerze",
            _ => "Wszystkie pliki z wybranego folderu i jego podfolderów"
        };
        EmptyTitle.Text = kind switch
        {
            SourceKind.Usb => "Podłącz i odblokuj iPhone’a",
            SourceKind.Folder => "Wybierz folder źródłowy",
            _ => "Otwórz bibliotekę iCloud"
        };
        EmptyHelp.Text = kind switch
        {
            SourceKind.Usb => "Użyj kabla do transmisji danych. Gdy na telefonie pojawi się pytanie o zaufanie, wybierz „Zaufaj”.",
            SourceKind.Folder => "Możesz najpierw sprawdzić kopiowanie na kilku lokalnych plikach. Struktura katalogów zostanie zachowana.",
            _ => "Zaloguj się w aplikacji iCloud dla Windows i włącz synchronizację. Jeśli folder nie został wykryty, wskaż go ręcznie."
        };
        Connect.Content = kind == SourceKind.Usb ? "Połącz z iPhone’em" :
            string.IsNullOrEmpty(SourcePath.Text) ? "Wskaż folder" : "Odczytaj pliki";
    }

    string? Browse(string title)
    {
        var dialog = new OpenFolderDialog { Title = title, Multiselect = false };
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    void BrowseSource(object sender, RoutedEventArgs e)
    {
        if (Browse("Wybierz źródło plików") is not string path) return;
        SourcePath.Text = sourcePaths[kind] = path;
        ScanClick(sender, e);
    }

    void BrowseTarget(object sender, RoutedEventArgs e)
    {
        if (Browse("Wybierz miejsce zapisu kopii") is string path) Target.Text = path;
    }

    void TargetChanged(object sender, TextChangedEventArgs e) => _ = UpdateSpace();
    async Task UpdateSpace()
    {
        var path = Target.Text.Trim();
        int version = ++generation;
        if (Start == null) return;
        RefreshSelection();
        await Task.Delay(350);
        if (generation != version) return;
        var available = await Task.Run(() =>
        {
            try
            {
                string? parent = Paths.Normal(path);
                while (parent != null && !Directory.Exists(parent)) parent = Path.GetDirectoryName(parent);
                return parent == null ? null : Paths.Available(parent);
            }
            catch { return (long?)null; }
        });
        if (version == generation)
            Space.Text = available is long free ? $"Wolne miejsce  •  {Format.Bytes(free)}" : "Wskaż dostępny dysk lub udział sieciowy.";
    }

    async void ScanClick(object sender, RoutedEventArgs args)
    {
        if (active != null) return;
        if (kind != SourceKind.Usb && SourcePath.Text.Length == 0) { BrowseSource(sender, args); return; }
        ResetList();
        string path = SourcePath.Text;
        Begin();
        EmptyTitle.Text = "Odczytuję listę plików…";
        EmptyHelp.Text = "Pobieram nazwy i rozmiary. Kopiowanie zacznie się dopiero po Twoim wyborze.";
        Connect.Visibility = Visibility.Collapsed;
        var token = active!.Token;
        int warnings = 0;
        string? first = null;
        try
        {
            var list = new List<Entry>();
            await deviceWork;
            token.ThrowIfCancellationRequested();
            if (kind is SourceKind.Photos or SourceKind.Drive) Watch(path);
            await Task.Run(() =>
            {
                source = kind == SourceKind.Usb ? Phone.Connect() : new FolderSource(path, kind == SourceKind.Photos);
                if (source is Phone phone)
                {
                    var reading = phone.TrySpace();
                    Dispatcher.InvokeAsync(() => { if (!token.IsCancellationRequested && source == phone) DrawPhone(reading, 0); });
                }
                source.Scan(x => { list.Add(x); Interlocked.Increment(ref scanned); },
                    warning => { first ??= warning; warnings++; }, token);
                list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Relative, b.Relative));
            }, token);
            token.ThrowIfCancellationRequested();
            incomplete = warnings != 0;
            all.AddRange(list);
            scannedBytes = all.Sum(x => Math.Max(x.Size, 0));
            DrawFolder(0);
            UpdateDeletion();
            foreach (var item in all) item.PropertyChanged += SelectionChanged;
            ApplyFilter();
            ScanLabel.Text = "Odśwież";
            Status.Text = all.Count > 0 ? "Zaznacz pliki do skopiowania" : "Brak dostępnych plików";
            if (all.Count == 0)
            {
                EmptyTitle.Text = "Nie znaleziono plików";
                EmptyHelp.Text = kind == SourceKind.Usb ? "Sprawdź odblokowanie telefonu, zaufanie i dostępność oryginałów na urządzeniu." : "Sprawdź folder i synchronizację.";
                Connect.Content = "Spróbuj ponownie";
                Connect.Visibility = Visibility.Visible;
            }
            if (incomplete) Notice($"Pominięte elementy: {warnings}. Usuwanie wyłączono.\n\n{first}");
        }
        catch (OperationCanceledException) { ResetList(); Status.Text = "Zatrzymano odczyt listy"; }
        catch (Exception ex) { ResetList(); Notice(ex.GetBaseException().Message); }
        finally { Finish(); }
    }

    void ApplyFilter()
    {
        var text = Search.Text.Trim();
        var type = (Category)Math.Max(0, Filter.SelectedIndex);
        visible = all.Where(x => (type == Category.All || x.Kind == type) &&
            x.Relative.Contains(text, StringComparison.OrdinalIgnoreCase)).ToArray();
        Files.ItemsSource = visible;
        Tools.IsEnabled = all.Count > 0 && active == null;
        if (all.Count > 0)
        {
            Subtitle.Text = $"Widoczne pliki: {visible.Length:N0} z {all.Count:N0}   •   Łącznie {Format.Bytes(all.Sum(x => Math.Max(x.Size, 0)))}"
                + (incomplete ? "   •   Niepełna lista" : "");
            Empty.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyTitle.Text = "Brak pasujących plików";
            EmptyHelp.Text = "Zmień filtr lub wyszukiwane słowa.";
            Connect.Visibility = Visibility.Collapsed;
        }
        RefreshSelection();
    }

    void FilterChanged(object sender, SelectionChangedEventArgs args) { if (Files != null) ApplyFilter(); }
    void SearchChanged(object sender, TextChangedEventArgs args)
    {
        Watermark.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        debounce.Stop();
        debounce.Start();
    }

    void SelectionChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(Entry.Chosen) || sender is not Entry item) return;
        int delta = item.Chosen ? 1 : -1;
        chosen += delta;
        selectedBytes += delta * Math.Max(item.Size, 0);
        if (!batching) RefreshSelection();
    }

    void RefreshSelection()
    {
        Selected.Text = $"Zaznaczono: {chosen:N0}   •   {Format.Bytes(selectedBytes)}";
        ClearSelection.IsEnabled = active == null && chosen > 0;
        Delete.IsEnabled = !incomplete && all.Count != 0;
        if (active == null)
        {
            Start.IsEnabled = chosen > 0 && !string.IsNullOrWhiteSpace(Target.Text);
            if (job == null && Bar.Value == 0) Count.Text = $"0 / {chosen:N0}";
        }
    }

    void SelectClick(object sender, RoutedEventArgs args)
    {
        SelectMenu.ContextMenu.PlacementTarget = SelectMenu;
        SelectMenu.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        SelectMenu.ContextMenu.IsOpen = true;
    }
    void PickItems(object sender, RoutedEventArgs args) => SelectItems((string)((MenuItem)sender).Tag);
    void ClearClick(object sender, RoutedEventArgs args) => SelectItems("none");
    void SelectItems(string option)
    {
        if (active != null) return;
        if (debounce.IsEnabled) { debounce.Stop(); ApplyFilter(); }
        batching = true;
        if (option != "all") foreach (var x in all) x.Chosen = false;
        IEnumerable<Entry> group = option switch
        {
            "none" => [],
            "failed" => all.Where(x => x.State == Result.Failed),
            "all" => visible,
            _ => visible.Where(x => x.State != Result.Removed).Take(int.Parse(option))
        };
        foreach (var x in group) if (x.State != Result.Removed) x.Chosen = true;
        batching = false;
        RefreshSelection();
    }

    void RowClick(object sender, MouseButtonEventArgs e)
    {
        if (active == null && ((FrameworkElement)sender).DataContext is Entry item && item.State != Result.Removed)
            item.Chosen = !item.Chosen;
    }
    void ListKey(object sender, KeyEventArgs e)
    {
        if (active != null) return;
        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control) { SelectItems("all"); e.Handled = true; }
        if (e.Key == Key.Space && Files.SelectedItem is Entry item && item.State != Result.Removed)
        { item.Chosen = !item.Chosen; e.Handled = true; }
    }

    void DeleteClick(object sender, RoutedEventArgs e) => UpdateDeletion();
    void UpdateDeletion()
    {
        bool enabled = Delete.IsChecked == true;
        When.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (!enabled) When.SelectedIndex = 0;
        Safety.Foreground = enabled ? Brushes.Firebrick : (Brush)FindResource("Hint");
        int kept = all.Count(x => x.KeepReason != null);
        Safety.Text = enabled ? "Uwaga! Usunięcie może objąć iCloud i wszystkie połączone urządzenia." +
                (kept > 0 ? $" Pliki bez pełnego oryginału w Windows ({kept:N0}) pozostaną w iCloud." : "") :
            "Oryginały pozostaną na miejscu. Każdą kopię sprawdzimy sumą SHA-256.";
    }

    bool Confirm(bool now, int number, int kept, string destination) => MessageBox.Show(this,
        (now ? "Po sprawdzeniu każdego pliku lub zestawu jego źródło zostanie usunięte. Zatrzymanie nie cofnie wcześniejszych usunięć." :
          "Wszystkie kopie sprawdzono. Usunąć teraz zaznaczone pliki źródłowe?") +
        $"\n\nDo usunięcia, ze wszystkich filtrów: {number:N0}\n" +
            (kept > 0 ? $"Pozostaną w iCloud, bo Windows nie ma pełnego oryginału: {kept:N0}\n" : "") + $"Źródło: {source?.Root ?? "iPhone przez USB"}\nArchiwum: {destination}\n\n" +
            "Dotyczy również istniejących, identycznych kopii. Usunięcia mogą objąć iCloud i pozostałe urządzenia. Po przekroczeniu limitu iCloud odzyskanie zdjęć może być niemożliwe. Windows może nie udostępniać wszystkich wersji zdjęć. Zachowaj drugą kopię cennych plików.",
        "Potwierdź usuwanie ze źródła", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    async void StartClick(object sender, RoutedEventArgs e)
    {
        if (active != null)
        {
            if (job == null) return;
            job.Pause(!job.Paused);
            Start.Content = job.Paused ? "Wznów" : "Pauza";
            if (job.Paused) clock.Stop(); else clock.Start();
            Tick();
            return;
        }
        if (source == null || chosen == 0) return;
        string dest = Target.Text.Trim();
        var items = all.Where(x => x.Chosen && x.State != Result.Removed).ToArray();
        if (items.Length == 0) return;
        var mode = Delete.IsChecked != true || incomplete ? Cleanup.Never :
            When.SelectedIndex == 1 ? Cleanup.Immediately : Cleanup.AtEnd;
        if (mode != Cleanup.Never)
        {
            if (stale)
            {
                Notice("Lista w iCloud mogła się zmienić. Odśwież ją przed usuwaniem albo wykonaj samą kopię.");
                return;
            }
            try { Transfer.CheckGroups(all, items); }
            catch (Exception ex) { Notice(ex.Message); return; }
            if (Transfer.Removable(items) == 0)
            {
                Notice("Żadnego z zaznaczonych plików nie można bezpiecznie usunąć, bo Windows nie udostępnia ich pełnych oryginałów. Wyłącz usuwanie, aby wykonać samą kopię.\n\n" +
                    items.FirstOrDefault(x => x.KeepReason != null)?.KeepReason);
                return;
            }
            int safe = Transfer.Removable(items);
            if (mode == Cleanup.Immediately && !Confirm(true, safe, items.Length - safe, dest)) return;
        }
        var task = job = new Transfer(source, dest, items, LogDir, kind is SourceKind.Photos or SourceKind.Drive ? 4 : 2, mode, all);
        Begin();
        var token = active!.Token;
        try
        {
            await deviceWork;
            token.ThrowIfCancellationRequested();
            await Task.Run(() => task.Copy(token), token);
            token.ThrowIfCancellationRequested();
            Tick();
            if (mode == Cleanup.AtEnd && task.BlockingErrors == 0 && stale)
                Notice("Lista w iCloud zmieniła się podczas kopiowania. Kopie pozostają w archiwum. Odśwież listę przed usuwaniem.");
            else if (mode == Cleanup.AtEnd && task.BlockingErrors == 0 && Transfer.Removable(items) is > 0 and var ready &&
                Confirm(false, ready, items.Length - ready, dest))
            {
                clock.Restart();
                samples.Clear();
                await Task.Run(() => task.Clean(token), token);
            }
            Tick();
            int success = task.Completed - task.Errors;
            Status.Text = $"Nowe: {success - task.Skipped:N0}   •   Identyczne: {task.Skipped:N0}   •   Błędy: {task.Errors:N0}   •   Usunięte: {task.Removed:N0}" +
                (task.Guarded > 0 ? $"   •   Zachowane w iCloud: {task.Guarded:N0}" : "");
            int other = items.Count(x => x.OriginalSize.Length > 0 && x.State is Result.Copied or Result.Existing);
            if (other > 0) Status.Text += $"   •   Kopie w innej wersji: {other:N0}";
            if (task.Errors + task.Kept > 0)
                Notice($"Błędy kopiowania: {task.Errors}. Usunięto ze źródła: {task.Removed}. Sprawdź raport." +
                    (task.EmptyReads > 0 ? $" Puste odczyty: {task.EmptyReads}." : "") + "\n\n" +
                    items.FirstOrDefault(x => x.State is Result.Kept or Result.Failed)?.Detail);
            try { Directory.CreateDirectory(Settings); File.WriteAllText(Path.Combine(Settings, "cel.txt"), dest); } catch (IOException) { }
        }
        catch (OperationCanceledException) { Status.Text = $"Zatrzymano. Ukończono: {task.Completed:N0}. Usunięto: {task.Removed:N0}. Możesz uruchomić ponownie."; }
        catch (Exception ex) { Status.Text = $"Przerwano zadanie. Usunięto: {task.Removed:N0}."; Notice(ex.GetBaseException().Message); }
        finally
        {
            batching = true;
            foreach (var item in items.Where(i => i.State == Result.Removed)) item.Chosen = false;
            batching = false;
            // Rozmiar mógł się zmienić po pobraniu z iCloud.
            selectedBytes = all.Where(x => x.Chosen).Sum(x => Math.Max(x.Size, 0));
            scannedBytes = all.Sum(x => Math.Max(x.Size, 0));
            Delete.IsChecked = false;
            UpdateDeletion();
            deletedSinceScan += task.RemovedBytes;
            Finish();
            DrawFolder(0);
            if (!closeAfter && kind == SourceKind.Usb && task.Removed > 0) RefreshDevice();
            if (IsLoaded) _ = UpdateSpace();
        }
    }

    void Begin()
    {
        active = new();
        MeterAction.IsEnabled = kind != SourceKind.Usb;
        Options.IsEnabled = Tools.IsEnabled = ScanButton.IsEnabled = ClearSelection.IsEnabled = false;
        Files.IsHitTestVisible = Files.IsEnabled = false;
        Start.Visibility = job == null ? Visibility.Collapsed : Visibility.Visible;
        Start.Content = "Pauza";
        Cancel.Visibility = Visibility.Visible;
        Cancel.IsEnabled = true;
        Bar.IsIndeterminate = job == null;
        Bar.Value = 0;
        samples.Clear();
        clock.Restart();
        timer.Start();
        Tick();
    }

    void Finish()
    {
        timer.Stop();
        if (job == null) Percent.Text = "0%";
        active?.Dispose();
        active = null;
        MeterAction.IsEnabled = true;
        job = null;
        Options.IsEnabled = ScanButton.IsEnabled = Files.IsHitTestVisible = Files.IsEnabled = true;
        Tools.IsEnabled = all.Count != 0;
        Cancel.Visibility = Visibility.Collapsed;
        Bar.IsIndeterminate = false;
        Start.Content = "Kopiuj";
        Start.Visibility = Visibility.Visible;
        Speed.Text = "— MB/s";
        Eta.Text = "—";
        RefreshSelection();
        if (closeAfter) Close();
    }

    void Tick()
    {
        if (active?.IsCancellationRequested == true) { Status.Text = "Zatrzymuję po bieżącej operacji…"; return; }
        if (job == null)
        {
            Status.Text = $"Odczytuję listę…   {Volatile.Read(ref scanned):N0} plików";
            Percent.Text = "…";
            return;
        }
        double now = clock.Elapsed.TotalSeconds;
        if (job.Removed > 0)
        {
            if (kind == SourceKind.Usb) DrawPhone(job.DeviceSpace ?? lastPhone, deletedSinceScan + job.RemovedBytes);
            else DrawFolder(job.RemovedBytes);
        }
        int done = job.Cleaning ? job.Removed + job.Guarded + job.Errors : job.Completed;
        long processed = job.Processed;
        double fraction = job.Cleaning || job.UnknownSizes || job.Total == 0 ? done / (double)job.Count : (double)processed / job.Total;
        double progress = Math.Clamp(fraction * 100, 0, done == job.Count ? 100 : 99.9);
        Bar.Value = progress;
        Percent.Text = $"{progress:0.#}%";
        Count.Text = $"{done:N0} / {job.Count:N0}";
        if (!job.Paused) samples.Enqueue((now, job.Written));
        while (samples.Count > 1 && samples.Peek().Time < now - 5) samples.Dequeue();
        var first = samples.Count == 0 ? (Time: now, Bytes: job.Written) : samples.Peek();
        Speed.Text = job.Cleaning || job.Paused ? "—" :
            $"{Format.Bytes((long)((job.Written - first.Bytes) / Math.Max(.1, now - first.Time)))}/s";
        Eta.Text = fraction > 0 && !job.Paused ? Format.Duration(now * (1 - fraction) / fraction) : "—";
        string amount = job.UnknownSizes ? $"Zapisano {Format.Bytes(job.Written)}" : $"{Format.Bytes(processed)} z {Format.Bytes(job.Total)}";
        Status.Text = job.Paused ? "Pauza po bieżącej operacji" : job.Cleaning ? $"Usuwanie po sprawdzeniu  •  {job.Current}" :
            $"{amount}  •  Błędy: {job.Errors}  •  {job.Current}";
    }

    void CancelClick(object sender, RoutedEventArgs e)
    {
        active?.Cancel();
        Start.IsEnabled = Cancel.IsEnabled = false;
        Tick();
    }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (active == null) { StopWatching(); ReleaseAfterReading(source); source = null; return; }
        e.Cancel = true;
        if (closeAfter || MessageBox.Show(this, "Zatrzymać zadanie i zamknąć okno? Ukończone kopie pozostaną na dysku.",
            "CopyMyICloude", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        closeAfter = true;
        CancelClick(this, new());
    }

    void ReportsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            Process.Start(new ProcessStartInfo(LogDir) { UseShellExecute = true });
        }
        catch (Exception ex) { Notice(ex.Message); }
    }

    void HelpClick(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "1. USB — zainstaluj Urządzenia Apple, podłącz i odblokuj telefon. Stuknij „Zaufaj”. Przy optymalizacji miejsca w telefonie wybierz iCloud lub pobierz oryginały.\n\n" +
            "2. iCloud — włącz Zdjęcia lub Drive w iCloud dla Windows i poczekaj na synchronizację. Program odczyta folder po wybraniu źródła. Pasek pokazuje rozmiar plików w Windows, a opis pod nim rozmiar oryginałów w iCloud. Pliki oznaczone na pomarańczowo nie są pełnymi oryginałami i pozostaną w iCloud. Zużycie całego konta sprawdzisz przez „Miejsce w iCloud”.\n\n" +
        "3. Wybierz archiwum poza synchronizacją, np. D:\\Archiwum lub \\\\NAS\\Zdjęcia. Zacznij od 10 plików bez usuwania. Otwórz kilka kopii.\n\n" +
        "4. Aby wznowić, odczytaj listę i wybierz ten sam cel. Zgodne kopie zostaną pominięte po porównaniu. Różne wersje dostaną osobne nazwy.\n\n" +
        "5. Zaznaczenie wszystkich widocznych dodaje je do bieżącego wyboru. Wybór pierwszych 10, 100 lub 1000 zastępuje zaznaczenie. Skrót Ctrl+A działa na liście.",
        "Jak zacząć", MessageBoxButton.OK, MessageBoxImage.Information);
    void Notice(string text) => MessageBox.Show(this, text, "CopyMyICloude", MessageBoxButton.OK, MessageBoxImage.Warning);
}
