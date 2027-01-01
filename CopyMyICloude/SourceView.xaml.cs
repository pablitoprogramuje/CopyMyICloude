using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CopyMyICloude;

public partial class SourceView : UserControl
{
    readonly MainWindow shell;
    bool opened;
    volatile string? phase;
    static readonly string Settings = Paths.Settings;
    static readonly string LogDir = Path.Combine(Settings, "Raporty");
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(240) };
    readonly Stopwatch clock = new();
    readonly Queue<(double Time, long Bytes)> samples = new();
    readonly List<Entry> all = [];
    Entry[] visible = [];
    ISource? source;
    readonly SourceKind kind;
    CancellationTokenSource? active;
    Transfer? job;
    long selectedBytes;
    int scanned, chosen, generation;
    bool batching, closeAfter, incomplete;
    DeletionState deletion;
    internal const string KeepOriginals = "W ustawieniach Zdjęć na iPhonie, w części „Przenieś na Maca lub PC”, wybierz „Zachowaj oryginały”.";
    string defaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Archiwum iPhone");

    internal SourceView(MainWindow shell, SourceKind kind, string? target)
    {
        InitializeComponent();
        this.shell = shell;
        this.kind = kind;
        try { Target.Text = target ?? File.ReadAllText(Path.Combine(Settings, "cel.txt")); }
        catch { Target.Text = defaultFolder; }
        timer.Tick += (_, _) => Tick();
        debounce.Tick += (_, _) => { debounce.Stop(); ApplyFilter(); };
        Filter.SelectedIndex = 0;
        SourcePicker.Visibility = kind == SourceKind.Usb ? Visibility.Collapsed : Visibility.Visible;
        if (kind is SourceKind.Photos or SourceKind.Drive)
        {
            try { SourcePath.Text = Cloud.Locations(kind).FirstOrDefault(Directory.Exists) ?? ""; }
            catch { SourcePath.Text = ""; }
        }
        Heading.Text = Title(kind);
        About.ToolTip = $"Wersja {AboutWindow.Version}";
        BigIcon.Text = Button(kind).Tag.ToString();
        Button(kind).IsChecked = true;
        ResetList();
        Loaded += (_, _) =>
        {
            if (opened) return;
            opened = true;
            if (kind == SourceKind.Usb) RefreshDevice();
            if (kind is SourceKind.Photos or SourceKind.Drive && SourcePath.Text.Length > 0) ScanClick(this, new());
        };
    }

    static string Title(SourceKind kind) => kind switch
    {
        SourceKind.Usb => "iPhone przez USB", SourceKind.Photos => "Zdjęcia w iCloud",
        SourceKind.Drive => "iCloud Drive", _ => "Folder na dysku"
    };
    RadioButton Button(SourceKind kind) => kind switch
    {
        SourceKind.Usb => Usb, SourceKind.Photos => Photos, SourceKind.Drive => Drive, _ => Local
    };

    // Pozostałe źródła pracują dalej w tle.
    void Navigate(object sender, RoutedEventArgs args)
    {
        var next = Enum.GetValues<SourceKind>().First(x => Button(x) == sender);
        Button(kind).IsChecked = true;
        shell.Show(next);
    }

    internal bool Busy => active != null;
    internal string? Activity => active == null ? null : job == null ? "lista" : job.Paused ? "pauza" : Percent.Text;
    internal void ShowActivity(SourceKind which, string? text) =>
        Button(which).Content = Title(which) + (text == null ? "" : $"  •  {text}");
    internal void Stop() { closeAfter = true; CancelClick(this, new()); }
    internal void Release() { StopWatching(); ReleaseAfterReading(source); source = null; }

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
            SourceKind.Usb => "Użyj kabla do transmisji danych i wybierz „Zaufaj”, gdy telefon o to zapyta. " + KeepOriginals,
            SourceKind.Folder => "Możesz najpierw sprawdzić kopiowanie na kilku lokalnych plikach. Struktura katalogów zostanie zachowana.",
            _ => "Zaloguj się w aplikacji iCloud dla Windows i włącz synchronizację. Jeśli folder nie został wykryty, wskaż go ręcznie."
        };
        Connect.Content = kind == SourceKind.Usb ? "Połącz z iPhone’em" :
            string.IsNullOrEmpty(SourcePath.Text) ? "Wskaż folder" : "Odczytaj pliki";
    }

    string? Browse(string title)
    {
        var dialog = new OpenFolderDialog { Title = title, Multiselect = false };
        return dialog.ShowDialog(shell) == true ? dialog.FolderName : null;
    }

    void BrowseSource(object sender, RoutedEventArgs e)
    {
        if (Browse("Wybierz źródło plików") is not string path) return;
        SourcePath.Text = path;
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
    // Zdjęcia iCloud można wskazać także jako zwykły folder.
    internal static bool FromCloud(SourceKind kind, IEnumerable<Entry> items) => kind == SourceKind.Photos || items.Any(x => x.Guarded);
    // Stan może się zmienić po instalacji OneDrive'a lub ponownym uruchomieniu iCloud.
    void CheckCloudDeletion() => DrawCloudWarning(FromCloud(kind, all) ? CloudDeletion.Check() : DeletionState.NoWarning);
    internal void DrawCloudWarning(DeletionState state)
    {
        deletion = state;
        CloudWarningText.Text = CloudDeletion.Warning(state);
        CloudWarning.Visibility = CloudDeletion.Warns(state) ? Visibility.Visible : Visibility.Collapsed;
    }
    void CloudWarningClick(object sender, RoutedEventArgs e)
    {
        new OneDriveWindow(deletion) { Owner = shell }.ShowDialog();
        CheckCloudDeletion();
    }
    string DeletionNote(IEnumerable<Entry> items) => !CloudDeletion.Warns(deletion) || !FromCloud(kind, items) ? "" :
        CloudDeletion.Warning(deletion) + " Pliki mogą zniknąć z komputera, a pozostać w iCloud i dalej zajmować miejsce.";

    void UpdateDeletion()
    {
        CheckCloudDeletion();
        bool enabled = Delete.IsChecked == true;
        When.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (!enabled) When.SelectedIndex = 0;
        Safety.Foreground = enabled ? Brushes.Firebrick : (Brush)FindResource("Hint");
        int kept = all.Count(x => x.KeepReason != null);
        Safety.Text = enabled ? "Uwaga! Usunięcie może objąć iCloud i wszystkie połączone urządzenia." +
                (kept > 0 ? $" O pliki bez pełnego oryginału w Windows ({kept:N0}) zapytamy osobno po skopiowaniu." : "") :
            "Oryginały pozostaną na miejscu. Każdą kopię sprawdzimy sumą SHA-256.";
    }

    bool Confirm(bool now, int number, int kept, string destination, string note, int errors = 0, int guarded = 0) => MessageBox.Show(shell,
        (note.Length > 0 ? $"UWAGA: {note}\n\n" : "") + (now ? "Po sprawdzeniu każdego pliku lub zestawu jego źródło zostanie usunięte. Zatrzymanie nie cofnie wcześniejszych usunięć." :
          "Kopie sprawdzono. Usunąć teraz zaznaczone pliki źródłowe?") +
        $"\n\nDo usunięcia, ze wszystkich filtrów: {number:N0}\n" +
            (errors > 0 ? $"Pozostaną w źródle po błędzie kopiowania: {errors:N0}\n" : "") +
            (guarded > 0 ? $"Pozostaną w źródle jako niepewne lub z niepełnych zestawów: {guarded:N0}\n" : "") +
            (kept > 0 ? $"Kopie inne niż oryginał, o które zapytamy na końcu: {kept:N0}\n" : "") + $"Źródło: {source?.Root ?? "iPhone przez USB"}\nArchiwum: {destination}\n\n" +
            "Dotyczy również istniejących, identycznych kopii. Usunięcia mogą objąć iCloud i pozostałe urządzenia. Po przekroczeniu limitu iCloud odzyskanie zdjęć może być niemożliwe. Windows może nie udostępniać wszystkich wersji zdjęć. Zachowaj drugą kopię cennych plików.",
        $"Potwierdź usuwanie: {Title(kind)}", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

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
            CheckCloudDeletion();
            if (stale)
            {
                Notice("Lista w iCloud mogła się zmienić. Odśwież ją przed usuwaniem albo wykonaj samą kopię.");
                return;
            }
            try { Transfer.CheckGroups(all, items); }
            catch (Exception ex) { Notice(ex.Message); return; }
            int safe = Transfer.Removable(items);
            if (mode == Cleanup.Immediately && safe > 0 && !Confirm(true, safe, items.Length - safe, dest, DeletionNote(Transfer.Deletable(items)))) return;
        }
        if (items.Any(x => x.Offline) && CloudLogin.Expired() && MessageBox.Show(shell, CloudLogin.Help + "\n\nJeśli logowanie było przed chwilą, możesz kontynuować. Kopiować mimo to?",
            "CopyMyICloude: " + Title(kind), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var task = job = new Transfer(source, dest, items, LogDir, kind is SourceKind.Photos or SourceKind.Drive ? 6 : 2, mode, all, CloudLogin.Expired);
        Begin();
        var token = active!.Token;
        try
        {
            await deviceWork;
            token.ThrowIfCancellationRequested();
            await Task.Run(() => task.Copy(token), token);
            token.ThrowIfCancellationRequested();
            Tick();
            // W Zdjęciach każdą pozycję porównujemy z bazą iCloud tuż przed usunięciem, więc sama zmiana folderu nie wystarcza do blokady.
            if (mode != Cleanup.Never && kind != SourceKind.Photos && stale && task.Removed == 0 && task.Removable() > 0)
                Notice("Lista w iCloud zmieniła się podczas kopiowania. Kopie pozostają w archiwum. Odśwież listę przed usuwaniem.");
            else if (mode != Cleanup.Never && task.Kept == 0 && (mode != Cleanup.Immediately || task.BlockingErrors == 0) && await Approve(task, dest))
            {
                clock.Restart();
                samples.Clear();
                await Task.Run(() => task.Clean(token), token);
            }
            Tick();
            int success = task.Completed - task.Errors;
            Status.Text = $"Nowe: {success - task.Skipped:N0}   •   Identyczne: {task.Skipped:N0}   •   Błędy: {task.Errors:N0}   •   Usunięte: {task.Removed:N0}" +
                (task.Guarded > 0 ? $"   •   Zachowane w iCloud: {task.Guarded:N0}" : "") +
                (task.Partial > 0 ? $"   •   Zachowane z niepełnych zestawów: {task.Partial:N0}" : "");
            if (task.Unreleased > 0) Status.Text += $"   •   Nadal na dysku z iCloud: {task.Unreleased:N0}";
            int other = items.Count(x => x.OriginalSize.Length > 0 && x.State is Result.Copied or Result.Existing);
            if (other > 0) Status.Text += $"   •   Kopie w innej wersji: {other:N0}";
            if (task.Removed > 0 && DeletionNote(items.Where(x => x.State == Result.Removed)).Length > 0) Status.Text += "   •   Sprawdź na iCloud.com, czy pliki zniknęły";
            if (task.Errors + task.Kept > 0)
                Notice($"Błędy kopiowania: {task.Errors}. Usunięto ze źródła: {task.Removed}. Sprawdź raport." +
                    (task.EmptyReads > 0 ? $" Puste odczyty: {task.EmptyReads}." : "") + "\n\n" +
                    items.FirstOrDefault(x => x.State is Result.Kept or Result.Failed)?.Detail);
            try { Directory.CreateDirectory(Settings); File.WriteAllText(Path.Combine(Settings, "cel.txt"), dest); } catch (IOException) { }
        }
        catch (OperationCanceledException) { Status.Text = $"Zatrzymano. Ukończono: {task.Completed:N0}. Usunięto: {task.Removed:N0}. Możesz uruchomić ponownie."; }
        catch (Exception ex) { Status.Text = $"Przerwano zadanie. Skopiowano: {task.Completed - task.Errors:N0}. Usunięto: {task.Removed:N0}."; Notice(ex.GetBaseException().Message); }
        finally
        {
            batching = true;
            foreach (var item in items)
            {
                item.Approved = false;
                item.Archive = null;
                item.Content = null;
                if (item.State == Result.Removed) item.Chosen = false;
            }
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

    // Pełne kopie wymagają jednego potwierdzenia. O każdą inną wersję pytamy osobno, z porównaniem do oryginału.
    async Task<bool> Approve(Transfer task, string dest)
    {
        var token = active!.Token;
        if (task.Pending.Any(x => x.Item.Protected && x.Item.CanApprove))
        {
            try
            {
                phase = "Szukam oryginałów w archiwum";
                await Task.Run(() => OriginalArchive.Match(task.Pending.Select(x => x.Item), Paths.Normal(dest),
                    name => phase = $"Sprawdzam oryginał w archiwum  •  {name}", token, () => task.Wait(token)), token);
            }
            catch (IOException ex) { Notice("Nie udało się przeszukać archiwum. Oryginały pozostaną chronione.\n\n" + ex.Message); }
            finally { phase = null; }
        }
        if (task.Decisions().Length > 0)
        {
            var details = await Task.Run(() => PhotoLibrary.Details());
            token.ThrowIfCancellationRequested();
            clock.Stop();
            Status.Text = "Czekam na decyzję, co usunąć z iCloud";
            // Przeszukiwanie archiwum mogło trwać długo, dlatego stan iCloud sprawdzamy tuż przed pytaniem.
            CheckCloudDeletion();
            string note = DeletionNote(task.Decisions().Concat(task.Deletable()).Select(x => x.Item));
            return new ReviewWindow(task, details, $"Źródło: {source?.Root}\nArchiwum: {dest}", note) { Owner = shell }.ShowDialog() == true;
        }
        token.ThrowIfCancellationRequested();
        int ready = task.Removable();
        CheckCloudDeletion();
        return ready > 0 && Confirm(false, ready, 0, dest, DeletionNote(task.Deletable().Select(x => x.Item)), task.Errors, task.Count - task.Removed - task.Errors - ready);
    }

    internal void Begin()
    {
        active = new();
        MeterAction.IsEnabled = kind != SourceKind.Usb;
        Options.IsEnabled = Tools.IsEnabled = ScanButton.IsEnabled = ClearSelection.IsEnabled = false;
        // Listę można przewijać w trakcie zadania. Blokujemy tylko zmianę zaznaczenia.
        Files.Tag = false;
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

    internal void Finish()
    {
        timer.Stop();
        if (job == null) Percent.Text = "0%";
        active?.Dispose();
        active = null;
        MeterAction.IsEnabled = true;
        job = null;
        Options.IsEnabled = ScanButton.IsEnabled = true;
        Files.Tag = true;
        Tools.IsEnabled = all.Count != 0;
        Cancel.Visibility = Visibility.Collapsed;
        Bar.IsIndeterminate = false;
        Start.Content = "Kopiuj";
        Start.Visibility = Visibility.Visible;
        Speed.Text = "— MB/s";
        Eta.Text = "—";
        RefreshSelection();
        shell.Finished();
    }

    void Tick()
    {
        UpdateStatus();
        shell.RefreshActivity();
    }

    void UpdateStatus()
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
        int done = job.Cleaning ? job.Removed + job.Guarded + job.Partial + job.Errors : job.Completed;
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
        Status.Text = phase != null ? phase : job.Paused ? "Pauza po bieżącej operacji" : job.Cleaning ? $"Usuwanie po sprawdzeniu  •  {job.Current}" :
            $"{amount}  •  Błędy: {job.Errors}  •  {job.Current}";
    }

    void CancelClick(object sender, RoutedEventArgs e)
    {
        active?.Cancel();
        Start.IsEnabled = Cancel.IsEnabled = false;
        Tick();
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

    void AboutClick(object sender, RoutedEventArgs e) => new AboutWindow { Owner = shell }.ShowDialog();

    void HelpClick(object sender, RoutedEventArgs e) => MessageBox.Show(shell,
        "1. USB — na iPhonie otwórz Ustawienia → Aplikacje → Zdjęcia i w części „Przenieś na Maca lub PC” wybierz „Zachowaj oryginały”. Przy ustawieniu „Automatycznie” telefon konwertuje zdjęcia i może przekazać puste pliki. Zainstaluj Urządzenia Apple, podłącz i odblokuj telefon. Stuknij „Zaufaj”. Przy optymalizacji miejsca w telefonie wybierz iCloud lub pobierz oryginały.\n\n" +
            "2. iCloud — włącz Zdjęcia lub Drive w iCloud dla Windows i poczekaj na synchronizację. Program odczyta folder po wybraniu źródła. Pasek pokazuje rozmiar plików w Windows, a opis pod nim rozmiar oryginałów w iCloud. Pliki oznaczone na pomarańczowo nie są pełnymi oryginałami. O ich usunięcie aplikacja zapyta osobno po skopiowaniu. Zużycie całego konta sprawdzisz przez „Miejsce w iCloud”. Usuwanie ze Zdjęć w iCloud wymaga zainstalowanego OneDrive’a. Gdy go brakuje, nad listą pojawi się ostrzeżenie z instrukcją.\n\n" +
        "3. Wybierz archiwum poza synchronizacją, np. D:\\Archiwum lub \\\\NAS\\Zdjęcia. Zacznij od 10 plików bez usuwania. Otwórz kilka kopii.\n\n" +
        "4. Aby wznowić, odczytaj listę i wybierz ten sam cel. Zgodne kopie zostaną pominięte po porównaniu. Różne wersje dostaną osobne nazwy.\n\n" +
        "5. Zaznaczenie wszystkich widocznych dodaje je do bieżącego wyboru. Wybór pierwszych 10, 100 lub 1000 zastępuje zaznaczenie. Skrót Ctrl+A działa na liście.\n\n6. Każde źródło ma osobne zadanie. W trakcie kopiowania z iCloud możesz wybrać po lewej iPhone’a i rozpocząć kolejne.\n\n" +
        "7. Po usunięciu zdjęć miejsce w iPhonie może pozostać zajęte. Telefon trzyma je do 30 dni w albumie „Ostatnio usunięte”. Opróżnij go dopiero po sprawdzeniu kopii, bo tego nie można cofnąć.",
        "Jak zacząć", MessageBoxButton.OK, MessageBoxImage.Information);
    void Notice(string text) => MessageBox.Show(shell, text, "CopyMyICloude: " + Title(kind), MessageBoxButton.OK, MessageBoxImage.Warning);
}
