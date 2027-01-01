using System.Buffers;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace CopyMyICloude;

internal enum Cleanup { Never, AtEnd, Immediately }
internal sealed record Receipt(Entry Item, string Path, byte[] Hash, bool Existing);
internal sealed record LogLine(DateTimeOffset Time, string File, string Status, string? Target, string? Sha256, string? Error, string? Note);
internal sealed class EmptySourceException(string message) : IOException(message);
internal sealed class SourceLostException(string message) : IOException(message);
internal sealed class CloudTimeoutException(string message) : IOException(message);
// Serwer odpowiedział, że nie ma tej zawartości. Czasem ustępuje to po chwili.
// Fresh oznacza odmowę potwierdzoną teraz. Bez niej plik odrzucony wcześniej po prostu nie odpowiedział.
internal sealed class CloudRefusedException(bool fresh = true) : IOException("Serwer iCloud nie znalazł zawartości tego pliku. Sprawdź, czy otwiera się na iPhonie lub na iCloud.com, i spróbuj ponownie później.")
{
    internal bool Fresh => fresh;
}
internal sealed class CloudStoppedException(string message) : IOException(message);
internal sealed class Transfer(ISource source, string destination, Entry[] items, string logDirectory, int workers,
    Cleanup mode = Cleanup.Never, IReadOnlyList<Entry>? catalog = null, Func<bool>? signedOut = null)
{
    const int BufferSize = 1024 * 1024;
    // Tyle kolejnych plików bez odpowiedzi oznacza awarię iCloud, a nie problem z pojedynczym plikiem.
    internal const int StallLimit = 8;
    const long Reserve = 1_000_000_000;
    readonly ConcurrentQueue<Entry> postponed = new();
    internal Func<string, long?> Space { get; init; } = Paths.Available;
    // Miejsce zajmowane przez trwające pobrania i ich kopie, aż do zwolnienia zawartości.
    readonly Dictionary<Entry, long> booked = [];
    bool sameDisk;
    int stalled, unreleased;
    volatile bool retrying;
    volatile Exception? halted;
    // Pliki pobrane z iCloud, których zawartości nie udało się zwolnić po skopiowaniu.
    public int Unreleased => Volatile.Read(ref unreleased);
    readonly ConcurrentQueue<Receipt> ready = new();
    readonly object logLock = new();
    readonly ConcurrentDictionary<Entry, long> partial = new();
    readonly ManualResetEventSlim gate = new(true);
    int completed, errors, skipped, removed, kept, guarded, partialSets, empty, blocking;
    long total = items.Sum(i => Math.Max(i.Size, 0));
    long processed, written, removedBytes;
    long nextSpaceCheck;
    public long RemovedBytes => Interlocked.Read(ref removedBytes);
    public volatile StorageInfo? DeviceSpace;
    public string Report { get; } = Path.Combine(logDirectory, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.jsonl");
    public int Completed => Volatile.Read(ref completed);
    public int Skipped => Volatile.Read(ref skipped);
    public int Errors => Volatile.Read(ref errors);
    // Błąd pozycji, która i tak zostaje w iCloud, nie wstrzymuje usuwania pozostałych sprawdzonych plików.
    public int BlockingErrors => Volatile.Read(ref blocking);
    public int Removed => Volatile.Read(ref removed);
    public int Kept => Volatile.Read(ref kept);
    // Pozycje celowo zachowane, bo Windows nie udostępnia ich oryginału.
    public int Guarded => Volatile.Read(ref guarded);
    // Poprawne kopie, których oryginał zostaje, bo innego pliku z zestawu nie skopiowano.
    public int Partial => Volatile.Read(ref partialSets);
    public int EmptyReads => Volatile.Read(ref empty);
    public long Processed => Interlocked.Read(ref processed) + partial.Values.Sum();
    public long Written => Interlocked.Read(ref written);
    public long Total => Interlocked.Read(ref total);
    public bool UnknownSizes { get; } = items.Any(i => i.Size < 0);
    public int Count => items.Length;
    public volatile string Current = "";
    public volatile bool Cleaning;
    public bool Paused => !gate.IsSet;
    public void Pause(bool pause) { if (pause) gate.Reset(); else gate.Set(); }

    static string Family(Entry e) => Family(e.Relative);
    static string Family(string relative)
    {
        var stem = Path.GetFileNameWithoutExtension(relative);
        if (stem.StartsWith("IMG_E", StringComparison.OrdinalIgnoreCase)) stem = "IMG_" + stem[5..];
        return Path.Combine(Path.GetDirectoryName(relative) ?? "", stem);
    }

    public static void CheckGroups(IEnumerable<Entry> all, Entry[] selected)
    {
        var chosen = selected.ToHashSet();
        var families = selected.Select(Family).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = all.FirstOrDefault(e => !chosen.Contains(e) && families.Contains(Family(e)));
        if (missing != null)
            throw new IOException($"Brakuje powiązanego pliku {missing.Relative}. Zaznacz cały zestaw (np. zdjęcie i film Live Photo) albo wyłącz usuwanie.");
        if (selected.Any(i => i.Size <= 0))
            throw new IOException("Wyłącz usuwanie lub pomiń pliki puste i pliki o nieznanym rozmiarze.");
    }

    // Liczba pozycji, które wolno usunąć. Jedna niepewna chroni cały zestaw.
    public static int Removable(IEnumerable<Entry> selected) => Deletable(selected).Count();
    internal static IEnumerable<Entry> Deletable(IEnumerable<Entry> selected) => selected
        .GroupBy(Family, StringComparer.OrdinalIgnoreCase)
        .Where(group => group.All(x => x.KeepReason == null)).SelectMany(group => group);

    public void Copy(CancellationToken outer)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(outer);
        var token = stop.Token;
        if (mode != Cleanup.Never) CheckGroups(catalog ?? throw new InvalidOperationException("Brak pełnej listy."), items);
        var root = Paths.Prepare(source.Root, destination);
        Directory.CreateDirectory(logDirectory);
        using var report = new StreamWriter(new FileStream(Report, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
        var directories = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
            if (!seen.Add(item.Relative)) throw new IOException($"Nazwa występuje dwa razy: {item.Relative}. Zaznacz jeden plik.");
        sameDisk = SameDisk(root);
        long staging = Staging(root, token);
        if (Paths.Available(root) is long free && Total + staging > free)
        {
            long required = staging;
            foreach (var item in items)
            {
                token.ThrowIfCancellationRequested();
                var target = new FileInfo(Paths.Under(root, item.Relative));
                // Przy zajętej nazwie może już istnieć zgodny wariant z dopiskiem SHA.
                if (!target.Exists) required += Math.Max(0, item.Size);
            }
            if (required > free)
                throw new IOException($"Brakuje ok. {Format.Bytes(required - free)} miejsca. Zmniejsz zaznaczenie lub zmień dysk.");
        }
        try
        {
        if (mode == Cleanup.Immediately)
        {
            // Jeden zapis naraz, aby awaria zatrzymała usuwanie przed kolejną grupą.
            var waiting = new List<Receipt>();
            // Pobranie może zmienić ocenę pliku. Bez pytania usuwamy tylko to, co obejmowała zgoda przed startem.
            var agreed = items.Where(x => x.KeepReason == null).ToHashSet();
            foreach (var group in items.GroupBy(Family, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var entry in group) CopyItem(entry);
                var copies = ready.ToArray();
                ready.Clear();
                // Pozycje wymagające decyzji czekają na pytanie po zakończeniu kopiowania.
                if (BlockingErrors != 0 || Kept != 0 || copies.Length != group.Count() || copies.Any(x => x.Item.Protected || !agreed.Contains(x.Item))) waiting.AddRange(copies);
                else RemoveGroup(copies, report, token, true);
            }
            foreach (var copy in waiting) ready.Enqueue(copy);
        }
        else
        {
            var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = source.Root == null ? 1 : Math.Clamp(workers, 1, 6) };
            // Zwykły podział tablicy przydziela stałe zakresy i końcówkę pobiera wtedy jeden wątek. Tu każdy wolny wątek bierze następny plik.
            Parallel.ForEach(Partitioner.Create(items, EnumerablePartitionerOptions.NoBuffering), options, CopyItem);
            // Chwilowa przerwa w iCloud mogła objąć wiele plików. Każdy dostaje jeszcze jedną próbę.
            retrying = true;
            Interlocked.Exchange(ref stalled, 0);
            // Lista zostaje do końca, aby po przerwaniu powtórki oznaczyć także pliki, które nie doczekały swojej kolejki.
            Parallel.ForEach(Partitioner.Create(postponed.ToArray(), EnumerablePartitionerOptions.NoBuffering), options, CopyItem);
        }
        // Zatrzymanie na ostatnim pliku nie ma już następnego, który by je zauważył.
        token.ThrowIfCancellationRequested();
        }
        catch (Exception) when (halted != null && !outer.IsCancellationRequested)
        {
            // Odłożone pliki oznaczamy jako błędne, aby można je było zaznaczyć i ponowić.
            foreach (var item in postponed.Where(x => x.State == Result.Waiting)) Fail(item, item.Detail ?? halted.Message);
            throw halted;
        }

        void CopyItem(Entry item)
        {
            Wait(token);
            bool remote = item.Offline, refused = item.Refused;
            Current = item.Name;
            item.Detail = null;
            item.Content = null;
            item.State = Result.Reading;
            try
            {
                string target = Paths.Under(root, item.Relative);
                directories.GetOrAdd(Path.GetDirectoryName(target)!, folder =>
                {
                    if (folder != root)
                    {
                        for (var p = folder; p != null && p != root; p = Path.GetDirectoryName(p))
                            if (Directory.Exists(p)) { Paths.CheckTree(p, false); break; }
                        Directory.CreateDirectory(folder);
                        Paths.CheckTree(folder, false);
                    }
                    return true;
                });
                var receipt = CopyOne(item, target, token);
                item.State = receipt.Existing ? Result.Existing : Result.Copied;
                item.Detail = receipt.Path;
                Log(report, item, receipt);
                ready.Enqueue(receipt);
                if (receipt.Existing) Interlocked.Increment(ref skipped);
                if (remote && !item.Offline) Interlocked.Exchange(ref stalled, 0);
                // Usuwanie ponownie odczytuje źródło, dlatego wtedy zawartość musi pozostać na dysku.
                if (mode == Cleanup.Never && item.Downloaded && !source.Release(item)) Interlocked.Increment(ref unreleased);
            }
            catch (OperationCanceledException) { item.State = Result.Waiting; throw; }
            catch (CloudStoppedException ex)
            {
                Fail(item, ex.Message);
                Halt(ex);
                throw;
            }
            catch (CloudRefusedException ex)
            {
                // Odmowa dowodzi, że iCloud działa. Samo milczenie może oznaczać wygasłe logowanie.
                if (ex.Fresh) Interlocked.Exchange(ref stalled, 0);
                else if (signedOut?.Invoke() == true)
                {
                    Fail(item, ex.Message);
                    Halt(new CloudStoppedException($"Zatrzymano kopiowanie. {CloudLogin.Help}"));
                    return;
                }
                if (mode == Cleanup.Immediately || retrying || refused) { Fail(item, ex.Message); return; }
                item.State = Result.Waiting;
                item.Detail = ex.Message;
                postponed.Enqueue(item);
                return;
            }
            catch (CloudTimeoutException ex)
            {
                bool expired = signedOut?.Invoke() == true;
                int row = item.Converts ? 0 : Interlocked.Increment(ref stalled);
                if (mode != Cleanup.Immediately && !retrying)
                {
                    item.State = Result.Waiting;
                    item.Detail = ex.Message;
                    postponed.Enqueue(item);
                }
                else Fail(item, ex.Message);
                if (expired) Halt(new CloudStoppedException($"Zatrzymano kopiowanie. {CloudLogin.Help}"));
                // W powtórce zostały same trudne pliki. Ich brak nie może unieważnić gotowych kopii.
                else if (row >= StallLimit && !retrying)
                    Halt(new CloudStoppedException($"Zatrzymano kopiowanie, bo iCloud nie odpowiedział dla {row} kolejnych plików. " +
                        "Sprawdź logowanie w aplikacji iCloud i połączenie z internetem. Jeśli są w porządku, uruchom ponownie komputer, bo iCloud mógł się zawiesić. Potem uruchom kopiowanie do tego samego folderu."));
                return;
            }
            // Błędy dysku docelowego mają te same kody, ale nie pochodzą z interfejsu urządzenia.
            catch (Exception ex) when (ex is not (IOException or UnauthorizedAccessException) && source.IsLost(ex))
            {
                item.State = Result.Failed;
                Interlocked.Increment(ref blocking);
                item.Detail = "Utracono połączenie z iPhone’em w trakcie kopiowania.";
                Interlocked.Increment(ref errors);
                Interlocked.Increment(ref completed);
                Log(report, item, null, $"{item.Detail} {ex.Message}");
                throw new SourceLostException($"Utracono połączenie z iPhone’em. Gotowe kopie: {Completed - Errors:N0}, nieskopiowane: {Count - Completed + Errors:N0}.\n\n" +
                    "Podłącz i odblokuj telefon, odśwież listę i uruchom kopiowanie do tego samego folderu. Gotowe kopie zostaną pominięte.");
            }
            catch (Exception ex)
            {
                if (ex is EmptySourceException) Interlocked.Increment(ref empty);
                if (item.KeepReason == null) Interlocked.Increment(ref blocking);
                item.State = Result.Failed;
                item.Detail = ex.Message;
                Interlocked.Increment(ref errors);
                Log(report, item, null, ex.Message);
            }
            finally
            {
                partial.TryRemove(item, out _);
                lock (booked) booked.Remove(item);
            }
            Interlocked.Add(ref processed, Math.Max(item.Size, 0));
            Interlocked.Increment(ref completed);
        }

        void Halt(Exception reason)
        {
            Interlocked.CompareExchange(ref halted, reason, null);
            stop.Cancel();
        }

        void Fail(Entry item, string message)
        {
            if (item.KeepReason == null) Interlocked.Increment(ref blocking);
            item.State = Result.Failed;
            item.Detail = message;
            Interlocked.Increment(ref errors);
            Log(report, item, null, message);
            Interlocked.Add(ref processed, Math.Max(item.Size, 0));
            Interlocked.Increment(ref completed);
        }
    }

    // Miejsce na zawartość pobraną z iCloud, potrzebne oprócz kopii, gdy oba foldery są na tym samym dysku.
    internal long Staging(string root, CancellationToken token = default)
    {
        if (!SameDisk(root)) return 0;
        // Pliki z gotową kopią zwykle nie wymagają pobrania. Gdyby jednak wymagały, miejsca pilnuje Open.
        bool Copied(Entry item)
        {
            if (!Checkable(item)) return false;
            Wait(token);
            return new FileInfo(Paths.Under(root, item.Relative)) is { Exists: true } copy && copy.Length == item.Size;
        }
        var sizes = items.Where(x => x.Offline && !Copied(x)).Select(x => Math.Max(x.Size, 0));
        // Przy usuwaniu na końcu pobrane pliki zostają do potwierdzenia. W pozostałych trybach są zwalniane na bieżąco.
        return mode == Cleanup.AtEnd ? sizes.Sum() : sizes.OrderDescending().Take(Math.Clamp(workers, 1, 6)).Sum();
    }

    bool SameDisk(string root) => source.Root != null &&
        string.Equals(Path.GetPathRoot(source.Root), Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase);

    bool Checkable(Entry item) => mode == Cleanup.Never && item.Offline && item.Original is { Exact: true, Ambiguous: false } cloud &&
        cloud.Size == item.Size && OriginalArchive.Supported(cloud.Signature);

    // Kopię pliku, którego nie ma na dysku, sprawdzamy podpisem z iCloud. Wznowienie nie pobiera go wtedy drugi raz.
    Receipt? Known(Entry item, string target, CancellationToken token)
    {
        // Zdjęcie mogło zmienić się w iCloud po odczytaniu listy. Kopia poprzedniej wersji nie jest wtedy aktualna.
        if (!Checkable(item) || new FileInfo(target).Length != item.Size ||
            File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint) || !source.Unchanged(item)) return null;
        using var copy = OpenCopy(target);
        if (!OriginalArchive.Same(OriginalArchive.Signature(copy, token, () => Wait(token)), item.Original!.Signature)) return null;
        copy.Position = 0;
        return new(item, target, Hash(copy, token), true);
    }

    Receipt CopyOne(Entry item, string target, CancellationToken token)
    {
        // Przy wznowieniu sprawdzamy treść, także przy identycznej dacie i długości.
        byte[]? expected = null;
        if (File.Exists(target))
        {
            if (Known(item, target, token) is { } known) return known;
            using (var original = Open(item, false, token))
                expected = Digest(original, item, token);
            if (Matches(target, expected, token)) return new(item, target, expected, true);
            target = Path.Combine(Path.GetDirectoryName(target)!,
                $"{Path.GetFileNameWithoutExtension(target)} ({Convert.ToHexString(expected)[..12]}){Path.GetExtension(target)}");
            if (File.Exists(target))
            {
                if (Matches(target, expected, token)) return new(item, target, expected, true);
                throw new IOException("Obie nazwy są zajęte przez różne pliki. Wybierz inny folder.");
            }
        }
        string temp = Path.Combine(Path.GetDirectoryName(target)!, $".cmic-{Guid.NewGuid():N}.partial");
        bool owned = false;
        try
        {
            byte[] calculated;
            using (var original = Open(item, true, token))
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.SequentialScan))
            {
                owned = true;
                calculated = Digest(original, item, token, output);
                output.Flush(true);
            }
            if (expected != null && !expected.SequenceEqual(calculated)) throw new IOException("Treść źródła się zmieniła.");
            if (item.Modified is DateTime modified) File.SetLastWriteTimeUtc(temp, modified);
            item.State = Result.Checking;
            if (!Matches(temp, calculated, token)) throw new IOException("Kopia ma inną sumę SHA-256.");
            Wait(token);
            // Równoległe zadanie mogło w międzyczasie zająć nazwę.
            string variant = Path.Combine(Path.GetDirectoryName(target)!,
                $"{Path.GetFileNameWithoutExtension(item.Name)} ({Convert.ToHexString(calculated)[..12]}){Path.GetExtension(item.Name)}");
            foreach (string name in new[] { target, variant }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    File.Move(temp, name, false);
                    owned = false;
                    return new(item, name, calculated, false);
                }
                catch (IOException) when (File.Exists(name))
                {
                    if (Matches(name, calculated, token)) return new(item, name, calculated, true);
                }
            }
            throw new IOException("Obie nazwy są zajęte przez różne pliki. Wybierz inny folder.");
        }
        finally
        {
            if (owned)
                try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    Stream Open(Entry item, bool writes, CancellationToken token)
    {
        long before = Math.Max(item.Size, 0);
        // Zwolnienie miejsca może się nie udać, dlatego pilnujemy dysku także w trakcie zadania.
        long copySize = writes && sameDisk ? before : 0;
        if (item.Offline && source.Root != null) Book(item, before + copySize, token);
        else if (copySize > 0 && Holds(item) && Space(source.Root!) is long left && left < copySize + Reserve)
            // Istniejąca kopia okazała się inna. Ten plik zajmuje już miejsce, więc czekanie na pozostałe mogłoby się nie skończyć.
            throw new IOException($"Brakuje miejsca na nową kopię. Na dysku zostało {Format.Bytes(left)}.");
        var stream = source.Read(item, token);
        // Folder Zdjęć iCloud pobiera cały plik przed pierwszym odczytem, więc zawartość jest już widoczna w wolnym miejscu.
        // Kopię na tym samym dysku dopiero zapiszemy.
        lock (booked) if (booked.ContainsKey(item)) booked[item] = copySize > 0 ? Math.Max(item.Size, 0) : 0;
        Interlocked.Add(ref total, Math.Max(item.Size, 0) - before);
        return stream;
    }

    // Równoległe pobrania widzą to samo wolne miejsce, dlatego każde rezerwuje swój rozmiar.
    // Gdy brakuje go tylko przez pliki w trakcie kopiowania, czekamy na ich zwolnienie. Zatrzymujemy dopiero, gdy nie mieści się sam plik.
    bool Holds(Entry item) { lock (booked) return booked.ContainsKey(item); }
    void Book(Entry item, long need, CancellationToken token)
    {
        while (true)
        {
            Wait(token);
            lock (booked)
            {
                long? free = Space(source.Root!);
                if (free is not long left || left >= booked.Values.Sum() + need + Reserve)
                {
                    booked[item] = need;
                    return;
                }
                if (booked.Count == 0)
                    throw new CloudStoppedException($"Zatrzymano kopiowanie, bo na dysku z folderem iCloud zostało {Format.Bytes(left)}. Zwolnij miejsce i uruchom kopiowanie ponownie.");
            }
            token.WaitHandle.WaitOne(200);
            token.ThrowIfCancellationRequested();
        }
    }

    static bool Matches(string path, byte[] expected, CancellationToken token)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Plik docelowy jest łączem lub plikiem synchronizowanym.");
        using var stream = OpenCopy(path);
        return Hash(stream, token).SequenceEqual(expected);
    }

    internal static FileStream OpenCopy(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);

    public void Clean(CancellationToken token)
    {
        if (mode == Cleanup.Never || Kept != 0 || Completed != Count || ready.Count + Errors + Removed != Count || Cleaning || items.Any(i => i.Size <= 0))
            throw new InvalidOperationException("Usuwanie wymaga kompletu poprawnych kopii.");
        if (mode == Cleanup.Immediately && BlockingErrors != 0)
            throw new InvalidOperationException("Błąd kopiowania zablokował dalsze usuwanie w tym trybie.");
        Cleaning = true;
        using var report = new StreamWriter(Report, true);
        foreach (var (group, complete) in Groups())
            if (!RemoveGroup(group, report, token, complete)) break;
    }

    // Skopiowane i sprawdzone pozycje, które wciąż są w źródle.
    public Receipt[] Pending => ready.ToArray();
    // Zestaw jest kompletny tylko wtedy, gdy udało się skopiować każdy jego element.
    (Receipt[] Group, bool Complete)[] Groups()
    {
        sizes ??= items.GroupBy(Family, StringComparer.OrdinalIgnoreCase).ToDictionary(x => x.Key, x => x.Count(), StringComparer.OrdinalIgnoreCase);
        return ready.GroupBy(x => Family(x.Item), StringComparer.OrdinalIgnoreCase)
            .Select(x => (x.ToArray(), x.Count() == sizes[x.Key])).ToArray();
    }
    Dictionary<string, int>? sizes;
    internal IEnumerable<Receipt> Deletable() => Groups().Where(x => x.Complete && x.Group.All(y => !y.Item.Protected)).SelectMany(x => x.Group);
    public int Removable() => Deletable().Count();
    // Pozycje, które zgoda użytkownika naprawdę odblokuje. Niepełny lub niepewny zestaw i tak zostaje w źródle.
    public Receipt[] Decisions() => Undecided().Where(x => x.Item.Protected).ToArray();
    // Pełne kopie, które czekają na zgodę dotyczącą innego pliku z ich zestawu i zostaną usunięte razem z nim.
    public int Companions() => Undecided().Count(x => !x.Item.Protected);
    IEnumerable<Receipt> Undecided() => Groups().Where(x => x.Complete && x.Group.Any(y => y.Item.Protected) &&
        x.Group.All(y => !y.Item.Protected || y.Item.CanApprove)).SelectMany(x => x.Group);
    public long RemovableCloudBytes() => Deletable().Sum(x => x.Item.Original is { } cloud ? cloud.Size + cloud.MotionSize + cloud.AlternativeSize : x.Item.Guarded ? Math.Max(x.Item.Size, 0) : 0);

    bool RemoveGroup(Receipt[] group, TextWriter report, CancellationToken token, bool complete)
    {
        // Jedna niepewna pozycja chroni cały zestaw. Nie jest to błąd, więc pozostałe zestawy można usunąć.
        if (!complete || group.Any(x => x.Item.Protected))
        {
            bool cloudOnly = group.Any(x => x.Item.Protected);
            foreach (var copy in group)
            {
                copy.Item.State = Result.Kept;
                if (cloudOnly) Interlocked.Increment(ref guarded); else Interlocked.Increment(ref partialSets);
                Log(report, copy.Item, copy, null, copy.Item.KeepReason ?? (cloudOnly ? "Zachowano razem z powiązanym plikiem." : "Nie skopiowano innego pliku z tego zestawu."));
            }
            return true;
        }
        var locks = new List<FileStream>();
        Receipt current = group[0];
        try
        {
            CheckAdded();
            // Apple może powiązać zdjęcie i film. Blokady obejmują cały zestaw.
            foreach (var copy in group)
            {
                Wait(token);
                current = copy;
                Current = copy.Item.Name;
                source.Verify(copy.Item);
                Paths.CheckTree(copy.Path, false);
                var archive = OpenCopy(copy.Path);
                locks.Add(archive);
                if (archive.Length != copy.Item.Size || !Hash(archive, token).SequenceEqual(copy.Hash))
                    throw new IOException("Plik w archiwum zmienił się. Przerwano usuwanie.");
                // Zgodny rozmiar nie wystarcza, aby uznać plik z Windows za oryginał z iCloud.
                if (copy.Item is { Guarded: true, Original: { Exact: true } cloud } && cloud.Size == copy.Item.Size)
                {
                    archive.Position = 0;
                    bool original = OriginalArchive.Supported(cloud.Signature) &&
                        OriginalArchive.Same(OriginalArchive.Signature(archive, token), cloud.Signature);
                    // Inną treść wolno usunąć tylko za osobną zgodą albo z oryginałem znalezionym w archiwum.
                    if (!original && !copy.Item.Approved && copy.Item.Archive == null)
                        throw new IOException("Treść pliku nie zgadza się z podpisem oryginału w iCloud. Plik pozostawiono.");
                }
                if (copy.Item.KeepReason != null && !copy.Item.Approved)
                    foreach (var part in copy.Item.Archive!)
                    {
                        // Oryginał w archiwum sprawdzamy ponownie i blokujemy do końca usuwania.
                        Paths.CheckTree(part.Path, false);
                        var original = OpenCopy(part.Path);
                        locks.Add(original);
                        if (!OriginalArchive.Same(OriginalArchive.Signature(original, token), part.Signature))
                            throw new IOException("Oryginał w archiwum zmienił się. Przerwano usuwanie.");
                    }
                if (group.Length > 1)
                {
                    using var original = source.Read(copy.Item, token);
                    // Niepełny odczyt to błąd urządzenia, a nie zmiana pliku, więc przerywa usuwanie.
                    if (!Compute(original, token, copy.Item.Size, null).SequenceEqual(copy.Hash))
                        throw new SourceChangedException("Zmieniono plik należący do zestawu. Zestaw pozostawiono.");
                }
            }
            foreach (var copy in group)
            {
                Wait(token);
                current = copy;
                Current = copy.Item.Name;
                source.Remove(copy.Item, copy.Hash, token, () =>
                {
                    Wait(token);
                    // Odczyt i pauza mogły trwać długo, a synchronizacja działa cały czas.
                    CheckAdded();
                    foreach (var other in group) if (other.Item.State != Result.Removed) source.Verify(other.Item);
                });
                copy.Item.State = Result.Removed;
                Interlocked.Add(ref removedBytes, copy.Item.Size);
                Interlocked.Increment(ref removed);
                Log(report, copy.Item, copy, null, copy.Item is { KeepReason: not null, Approved: false, Archive: { } parts }
                    ? "Oryginał w archiwum: " + string.Join("; ", parts.Select(x => x.Path)) : null);
                if (source is Phone phone && Environment.TickCount64 >= nextSpaceCheck)
                {
                    // Używamy istniejącego połączenia pomiędzy operacjami na urządzeniu.
                    DeviceSpace = phone.TrySpace();
                    nextSpaceCheck = Environment.TickCount64 + 5000;
                }
            }
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (current.Item.State != Result.Removed && ex is not (IOException or UnauthorizedAccessException) && source.IsLost(ex))
        {
            // Nie wiadomo, czy telefon zdążył wykonać ostatnie polecenie.
            current.Item.Detail = "Utracono połączenie z iPhone’em podczas usuwania.";
            current.Item.State = Result.Kept;
            Interlocked.Increment(ref kept);
            Log(report, current.Item, current, $"{current.Item.Detail} {ex.Message}");
            throw new SourceLostException($"Utracono połączenie z iPhone’em podczas usuwania. Potwierdzone usunięcia: {Removed:N0}.\n\n" +
                "Kopie pozostają w archiwum. Podłącz i odblokuj telefon, a potem odśwież listę.");
        }
        catch (Exception ex)
        {
            if (current.Item.State == Result.Removed) throw;
            current.Item.Detail = ex.Message;
            current.Item.State = Result.Kept;
            Interlocked.Increment(ref kept);
            Log(report, current.Item, current, ex.Message);
            // iCloud potrafi poprawić datę filmu tuż po pobraniu. Jeden taki plik nie wstrzymuje reszty.
            return mode == Cleanup.AtEnd && ex is SourceChangedException;
        }
        finally { foreach (var file in locks) file.Dispose(); }

        // Synchronizacja mogła dodać do zestawu plik, którego nie ma na liście ani w archiwum.
        void CheckAdded()
        {
            var known = group.Select(x => x.Item.Relative).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string family = Family(group[0].Item);
            if (source.Related(group[0].Item).FirstOrDefault(x => !known.Contains(x) && Family(x).Equals(family, StringComparison.OrdinalIgnoreCase)) is { } added)
                throw new IOException($"W źródle pojawił się powiązany plik {Path.GetFileName(added)}. Odśwież listę.");
        }
    }

    void Log(TextWriter report, Entry item, Receipt? receipt, string? error = null, string? note = null)
    {
        var line = new LogLine(DateTimeOffset.Now, item.Relative, item.Status, receipt?.Path,
            receipt == null ? null : Convert.ToHexString(receipt.Hash), error, note ?? item.KeepReason);
        lock (logLock)
        {
            report.WriteLine(JsonSerializer.Serialize(line));
            report.Flush();
        }
    }

    internal void Wait(CancellationToken token) { token.ThrowIfCancellationRequested(); gate.Wait(token); }

    byte[] Digest(Stream input, Entry item, CancellationToken token, FileStream? output = null)
    {
        // Ten sam odczyt daje podpis iCloud, więc kopię o innej treści wykrywamy przed pytaniem o usunięcie.
        using var content = item.Guarded ? OriginalArchive.Begin() : null;
        var result = Compute(input, token, item.Size, (buffer, count, sum) =>
        {
            Wait(token);
            content?.AppendData(buffer, 0, count);
            if (output != null)
            {
                output.Write(buffer, 0, count);
                Interlocked.Add(ref written, count);
            }
            partial[item] = sum;
        });
        if (content != null) item.Content = OriginalArchive.End(content);
        return result;
    }

    public static byte[] Hash(Stream file, CancellationToken token) => Compute(file, token, -1, null);

    static byte[] Compute(Stream input, CancellationToken token, long expected, Action<byte[], int, long>? onBlock)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long length = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var read = input.Read(buffer, 0, BufferSize);
                if (read == 0) break;
                length += read;
                hash.AppendData(buffer, 0, read);
                onBlock?.Invoke(buffer, read, length);
            }
            if (expected > 0 && length == 0)
                throw new EmptySourceException("Źródło zwróciło pusty plik. Oryginał może być tylko w iCloud albo iPhone nie przygotował zgodnej wersji. " +
                    "W ustawieniach Zdjęć na iPhonie wybierz „Zachowaj oryginały” przy przenoszeniu na Maca lub PC, podłącz telefon ponownie i odśwież listę.");
            if ((expected >= 0 && length != expected) || (expected < 0 && onBlock != null && length == 0))
                throw new IOException($"Rozmiar danych nie zgadza się z listą. Odczytano {Format.Bytes(length)}.");
            return hash.GetHashAndReset();
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
