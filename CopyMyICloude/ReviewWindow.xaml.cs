using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace CopyMyICloude;

internal sealed class ReviewItem(Receipt receipt, MediaDetails? original) : INotifyPropertyChanged
{
    public Receipt Receipt => receipt;
    // Ścieżka odróżnia pliki o tej samej nazwie z różnych folderów.
    public string Name => receipt.Item.Relative;
    public string Group => receipt.Item.ReadyLabel;
    public string Loss => receipt.Item.Loss;
    public string Copy { get; private set; } = Format.Bytes(receipt.Item.Size);
    public string Original { get; } = Describe(receipt.Item.Original!.Size, original) +
        (receipt.Item.Original.AlternativeSize > 0 ? $" + druga wersja {Format.Bytes(receipt.Item.Original.AlternativeSize)}" : "") +
        (receipt.Item.Original.MotionSize > 0 ? $" + film {Format.Bytes(receipt.Item.Original.MotionSize)}" : "");
    public bool Chosen { get; set { if (field == value) return; field = value; Notify(nameof(Chosen)); } }
    // Rozdzielczość i kodek kopii pochodzą z zapisanego pliku, nie z bazy iCloud.
    internal void Fill(MediaDetails copy) { Copy = Describe(receipt.Item.Size, copy); Notify(nameof(Copy)); }
    internal static string Describe(long size, MediaDetails? media) => string.Join(", ", new[]
    {
        Format.Bytes(size), media is { Width: > 0, Height: > 0 } ? $"{media.Width}×{media.Height}" : "",
        media?.Codec ?? "", media?.Rate > 0 ? $"{media.Rate:0.##} kl./s" : ""
    }.Where(x => x.Length > 0));
    public event PropertyChangedEventHandler? PropertyChanged;
    void Notify(string name) => PropertyChanged?.Invoke(this, new(name));
}

public partial class ReviewWindow : Window
{
    readonly Transfer job;
    readonly CancellationTokenSource reading = new();
    internal ReviewItem[] Items { get; }
    readonly string action = "Usuń z iCloud";
    bool batching, syncing;
    readonly int safe;

    internal ReviewWindow(Transfer job, Dictionary<string, MediaDetails>? details, string place = "", string note = "")
    {
        InitializeComponent();
        CloudNote.Text = note;
        if (note.Length > 0) CloudNote.Visibility = Visibility.Visible;
        this.job = job;
        Items = job.Decisions()
            .Select(x => new ReviewItem(x, details?.GetValueOrDefault(x.Item.Id)))
            .OrderByDescending(x => x.Receipt.Item.Original!.Size).ToArray();
        List.ItemsSource = Items;
        safe = job.Removable();
        int errors = job.Errors;
        // Niepewne pozycje i niepełne zestawy, na które zgoda nie ma wpływu.
        int companions = job.Companions(), fixedLeft = job.Count - job.Removed - errors - safe - Items.Length - companions;
        int archived = job.Pending.Count(x => x.Item.Archive != null);
        // Wskazany folder może zawierać jednocześnie zdjęcia z iCloud i zwykłe pliki.
        var plain = job.Pending.Where(x => !x.Item.Guarded).ToArray();
        int local = plain.Length;
        string example = plain.FirstOrDefault()?.Item.Id ?? "";
        if (local > 0) action = "Usuń ze źródła";
        Safe.Text = (place.Length > 0 ? place + "\n" : "") + $"Pełne, sprawdzone kopie oryginałów: {safe:N0}" +
            (archived > 0 ? $", w tym {archived:N0} z oryginałem znalezionym w archiwum po podpisie treści" : "") + $". Te pliki zostaną usunięte po zatwierdzeniu." +
            (local > 0 ? $" UWAGA: {local:N0} z nich to zwykłe pliki spoza Zdjęć w iCloud, w tym {example}." : "") +
            (errors > 0 ? $" Plików z błędem kopiowania: {errors:N0}. Pozostaną w iCloud." : "") +
            (companions > 0 ? $" Plików powiązanych z poniższymi: {companions:N0}. Każdy zniknie dopiero po zaznaczeniu pozycji ze swojego zestawu." : "") +
            (fixedLeft > 0 ? $" Niepewnych lub z niepełnych zestawów: {fixedLeft:N0}. Też pozostaną." : "");
        Info.Text = "Poniższe kopie różnią się od oryginałów, a w folderze docelowym nie ma pełnej wersji. Zaznacz tylko te, których oryginał chcesz usunąć na zawsze. Niezaznaczone pozostaną w iCloud.";
        foreach (var group in Items.GroupBy(x => x.Group).Prepend(null))
        {
            var target = group?.ToArray() ?? Items;
            var box = new CheckBox { Content = $"{group?.Key ?? "Wszystkie"} ({target.Length:N0})", Margin = new(0, 0, 20, 4), Tag = target };
            // Czytniki ekranu przełączają pole bez zdarzenia Click.
            box.Checked += (_, _) => { if (!syncing) Choose(target, true); };
            box.Unchecked += (_, _) => { if (!syncing) Choose(target, false); };
            Groups.Children.Add(box);
        }
        foreach (var item in Items) item.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ReviewItem.Chosen) && !batching) Update(); };
        Loaded += (_, _) => ReadCopies();
        Closed += (_, _) => reading.Cancel();
        Update();
    }

    internal void Choose(IEnumerable<ReviewItem> items, bool value)
    {
        batching = true;
        foreach (var item in items) item.Chosen = value;
        batching = false;
        Update();
    }

    void Update()
    {
        foreach (var item in Items) item.Receipt.Item.Approved = item.Chosen;
        syncing = true;
        foreach (CheckBox box in Groups.Children)
        {
            var target = (ReviewItem[])box.Tag;
            int number = target.Count(x => x.Chosen);
            box.IsChecked = number == 0 ? false : number == target.Length ? true : null;
        }
        syncing = false;
        int chosen = Items.Count(x => x.Chosen), total = job.Removable();
        // Zgoda na jedną pozycję odblokowuje też pełne kopie z jej zestawu.
        int linked = job.Deletable().Count(x => !x.Item.Approved) - safe;
        Summary.Text = $"Zaznaczone oryginały bez pełnej kopii: {chosen:N0}. " + (linked > 0 ? $"Powiązane pliki usuwane razem z nimi: {linked:N0}. " : "") + $"Usunięcie zwolni w iCloud ok. {Format.Bytes(job.RemovableCloudBytes())}.";
        Accept.Content = $"{action}: {total:N0}";
        Accept.IsEnabled = total > 0;
    }

    async void ReadCopies()
    {
        // Kopie mogą leżeć na wolnym udziale sieciowym, dlatego lista jest dostępna od razu.
        foreach (var item in Items)
        {
            if (reading.IsCancellationRequested) return;
            var media = await Task.Run(() => MediaDetails.Read(item.Receipt.Path));
            if (media != null) item.Fill(media);
        }
    }

    void ListKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || List.SelectedItem is not ReviewItem item) return;
        item.Chosen = !item.Chosen;
        e.Handled = true;
    }

    void AcceptClick(object sender, RoutedEventArgs e)
    {
        int chosen = Items.Count(x => x.Chosen);
        if (chosen > 0 && MessageBox.Show(this, $"Zaznaczono {chosen:N0} oryginałów, których pełnej wersji nie masz w archiwum. Po usunięciu zostaną tylko kopie w innej wersji. Usunięcie obejmie też iPhone’a i inne urządzenia.\n\nUsunąć?",
            "Potwierdź usunięcie oryginałów", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        DialogResult = true;
    }
}
