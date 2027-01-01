using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;

namespace CopyMyICloude;

internal sealed record Release(string Version, string Text);

public partial class AboutWindow : Window
{
    // Numer pochodzi z pliku projektu, a skrót commitu dopisuje kompilator.
    static readonly string[] Build = (typeof(AboutWindow).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "").Split('+');
    internal static string Version => Build[0];

    internal static readonly Release[] Releases =
    [
        new("1.6.1", "Dokładniejsze zatrzymywanie po utracie telefonu lub logowania. Pełna liczba plików usuwanych razem z zestawem w oknie decyzji."),
        new("1.6.0", "Wykrywanie wygasłego logowania do iCloud. Ponawianie nieudanych pobrań i zwalnianie miejsca po skopiowaniu."),
        new("1.5.9", "Ostrzeżenie, gdy usuwanie z iCloud może nie działać, z instrukcją instalacji OneDrive’a."),
        new("1.5.8", "Instrukcja ustawienia iPhone’a „Zachowaj oryginały” i zwalniania miejsca po usunięciu zdjęć."),
        new("1.5.7", "Listę plików można przewijać podczas kopiowania."),
        new("1.5.6", "Zawieszone pobieranie filmów z iCloud nie blokuje już zdjęć, które są na dysku."),
        new("1.5.5", "Treść porównywana z podpisem iCloud już przy kopiowaniu. Czytelniejsze podsumowanie przed usunięciem."),
        new("1.5.4", "Bez podpisu treści oryginał pozostaje chroniony. Skład zestawu sprawdzany tuż przed usunięciem."),
        new("1.5.3", "Podpis treści sprawdzany dla każdego oryginału. Źródło i archiwum w oknie decyzji."),
        new("1.5.2", "Poprawne rozpoznawanie wszystkich oryginałów w archiwum. Dokładniejsza kontrola przed usunięciem."),
        new("1.5.1", "Kopiowanie zatrzymuje się także po komunikacie „Urządzenie jest nieosiągalne”."),
        new("1.5.0", "Okno „O aplikacji” z wersją i historią zmian."),
        new("1.4.0", "Rozpoznawanie w archiwum oryginałów zgranych przez USB lub z iCloud.com."),
        new("1.3.0", "Równoległe zadania dla każdego źródła. Porównanie kopii z oryginałem przed usunięciem."),
        new("1.2.2", "Błąd filmu pozostającego w iCloud nie wstrzymuje usuwania sprawdzonych plików."),
        new("1.2.1", "Bezpieczniejsze ładowanie składników systemu Windows."),
        new("1.2.0", "Ochrona oryginałów w iCloud. Zatrzymanie kopiowania po utracie USB."),
        new("1.1.0", "Pamięć iPhone’a i rozmiar listy iCloud."),
        new("1.0.0", "Kopiowanie z iPhone’a, iCloud i folderu ze sprawdzaniem SHA-256.")
    ];

    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = $"Wersja {Version}" + (Build.Length > 1 && Build[1].Length >= 7 ? $"  •  {Build[1][..7]}" : "");
        History.ItemsSource = Releases;
    }

    void LinkClick(object sender, RoutedEventArgs e)
    {
        string address = (string)((FrameworkElement)sender).Tag;
        try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        { MessageBox.Show(this, $"Nie udało się otworzyć przeglądarki. Adres: {address}", "O aplikacji", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
