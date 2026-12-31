using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace CopyMyICloude;

public partial class SourceView
{
    Task deviceWork = Task.CompletedTask;
    int meterVersion;
    long scannedBytes, deletedSinceScan;
    StorageInfo? lastPhone;
    FileSystemWatcher? watcher;
    int watchGeneration, changed;
    bool stale;

    void Watch(string path)
    {
        int version = watchGeneration;
        try
        {
            watcher = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
            };
            watcher.Created += Flag;
            watcher.Deleted += Flag;
            watcher.Renamed += Flag;
            watcher.Error += Flag;
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            StopWatching();
            stale = true;
        }

        void Flag(object sender, EventArgs args)
        {
            if (Interlocked.Exchange(ref changed, version) == version) return;
            Dispatcher.InvokeAsync(() =>
            {
                if (version != watchGeneration) return;
                stale = true;
                DrawFolder(job?.RemovedBytes ?? 0);
            });
        }
    }

    void StopWatching()
    {
        watchGeneration++;
        watcher?.Dispose();
        watcher = null;
        stale = false;
    }

    void ClearMeter()
    {
        meterVersion++;
        scannedBytes = deletedSinceScan = 0;
        lastPhone = null;
        Meter.Visibility = kind == SourceKind.Folder ? Visibility.Collapsed : Visibility.Visible;
        MeterAction.Content = kind == SourceKind.Usb ? "Odśwież pamięć" : "Miejsce w iCloud  ↗";
        MeterAction.IsEnabled = true;
        if (kind == SourceKind.Usb) DrawPhone(null, 0);
        else DrawFolder(0);
    }

    // Odczyt stanu, wyszukiwanie i zamknięcie nigdy nie używają tego samego portu równolegle.
    void ReleaseAfterReading(ISource? old)
    {
        meterVersion++;
        if (old == null) return;
        var previous = deviceWork;
        deviceWork = Task.Run(async () =>
        {
            await previous;
            try { old.Dispose(); } catch (Exception ex) { Debug.WriteLine(ex.GetType().Name); }
        });
    }

    async void RefreshDevice()
    {
        if (kind != SourceKind.Usb || active != null) return;
        int version = ++meterVersion;
        var previous = deviceWork;
        var phone = source as Phone;
        MeterAction.IsEnabled = false;
        if (lastPhone == null) MeterDetail.Text = "Sprawdzam pamięć telefonu…";
        Task<StorageInfo?> query = Task.Run(async () =>
        {
            await previous;
            try
            {
                if (phone != null) return phone.TrySpace();
                using var temporary = Phone.Connect();
                return temporary.TrySpace();
            }
            catch (Exception) { return null; }
        });
        deviceWork = query;
        var result = await query;
        if (version != meterVersion || active != null || !IsLoaded) return;
        MeterAction.IsEnabled = true;
        DrawPhone(result, deletedSinceScan);
        if (result != null && source == null)
        {
            EmptyTitle.Text = "iPhone jest podłączony";
            EmptyHelp.Text = "Odczytaj listę, aby wybrać zdjęcia i filmy do skopiowania. " + KeepOriginals;
            Connect.Content = "Pokaż pliki z iPhone’a";
        }
        else if (result == null && source == null)
        {
            EmptyTitle.Text = "Podłącz i odblokuj iPhone’a";
            EmptyHelp.Text = "Sprawdź połączenie USB i potwierdź zaufanie na telefonie. " + KeepOriginals;
            Connect.Content = "Połącz z iPhone’em";
        }
    }

    internal void DrawPhone(StorageInfo? info, long removed)
    {
        lastPhone = info;
        MeterLabel.Text = "Pamięć iPhone’a";
        MeterValue.Text = info == null ? "—" :
            $"{StorageInfo.Gb(info.Used)} z {StorageInfo.Gb(info.Total)}   •   {info.Percent:0.#}%";
        MeterBar.Value = info?.Percent ?? 0;
        MeterBar.Foreground = info?.Percent >= 90 ? Brushes.DarkOrange : (Brush)FindResource("Blue");
        string free = info == null ? "Odblokuj telefon i odśwież odczyt." : $"Wolne wg telefonu: {StorageInfo.Gb(info.Free)}";
        MeterDetail.Text = removed > 0 ? $"{free}   •   Usunięte pliki: {Format.Bytes(removed)}" : free;
    }

    void DrawFolder(long currentRemoved)
    {
        if (kind is not (SourceKind.Photos or SourceKind.Drive)) return;
        var info = StorageInfo.Folder(scannedBytes, deletedSinceScan + currentRemoved);
        MeterLabel.Text = kind == SourceKind.Photos ? "Pliki z listy dostępne w Windows" : "Pliki pozostałe z odczytanej listy";
        MeterBar.Value = info?.Percent ?? 0;
        MeterBar.Foreground = (Brush)FindResource("Blue");
        MeterValue.Text = info == null ? "—" : $"{Format.Bytes(info.Used)} z {Format.Bytes(info.Total)}";
        MeterDetail.Text = stale ? $"Usunięto: {Format.Bytes(deletedSinceScan + currentRemoved)}   •   Odśwież listę po synchronizacji iCloud." :
            info == null ? "Rozmiar plików pojawi się po odczytaniu listy." :
            CloudSummary() ?? $"Usunięte pliki: {Format.Bytes(info.Free)}   •   Pełne użycie konta sprawdzisz w iCloud.";
    }

    string? CloudSummary()
    {
        var known = all.Where(x => x.Original != null && x.State != Result.Removed).ToArray();
        if (kind != SourceKind.Photos || known.Length == 0) return null;
        long motion = known.Sum(x => x.Original!.MotionSize);
        int other = known.Count(x => x.OriginalSize.Length > 0);
        int unknown = all.Count(x => x.Original == null);
        return $"Oryginały w iCloud: {Format.Bytes(known.Sum(x => x.Original!.Size))}" +
            (motion > 0 ? $" i filmy Live Photo: {Format.Bytes(motion)}" : "") +
            (other > 0 ? $"   •   W Windows w innej wersji: {other:N0}" : "") +
            (unknown > 0 ? $"   •   Bez danych: {unknown:N0}" : "");
    }

    void MeterClick(object sender, RoutedEventArgs args)
    {
        if (kind == SourceKind.Usb) { RefreshDevice(); return; }
        try
        {
            Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), @"shell:AppsFolder\AppleInc.iCloud_nzyj5cx40ttqa!iCloud")
                { UseShellExecute = false });
        }
        catch (Exception) { Notice("Otwórz iCloud dla Windows i sprawdź wykres wykorzystania miejsca."); }
    }
}
