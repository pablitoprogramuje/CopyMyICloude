using System.ComponentModel;
using System.Windows;

namespace CopyMyICloude;

// Każde źródło ma własny widok, listę i zadanie. Przełączenie widoku nie przerywa pracy pozostałych.
public partial class MainWindow : Window
{
    readonly Dictionary<SourceKind, SourceView> views = [];
    bool closing;
    internal SourceView Current { get; private set; } = null!;

    public MainWindow()
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Show(SourceKind.Usb);
    }

    internal void Show(SourceKind kind)
    {
        if (!views.TryGetValue(kind, out var view))
        {
            views[kind] = view = new SourceView(this, kind, Current?.Target.Text);
            Host.Children.Add(view);
        }
        foreach (var other in views.Values) other.Visibility = other == view ? Visibility.Visible : Visibility.Collapsed;
        Current = view;
        RefreshActivity();
    }

    internal void RefreshActivity()
    {
        foreach (var view in views.Values)
            foreach (var kind in Enum.GetValues<SourceKind>())
                view.ShowActivity(kind, views.GetValueOrDefault(kind)?.Activity);
    }

    internal void Finished()
    {
        RefreshActivity();
        if (closing && !views.Values.Any(x => x.Busy)) Close();
    }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        var busy = views.Values.Where(x => x.Busy).ToArray();
        if (busy.Length == 0) { foreach (var view in views.Values) view.Release(); return; }
        e.Cancel = true;
        if (closing || MessageBox.Show(this, $"Trwające zadania: {busy.Length}. Zatrzymać je i zamknąć okno? Ukończone kopie pozostaną na dysku.",
            "CopyMyICloude", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        closing = true;
        foreach (var view in busy) view.Stop();
        // Zadanie mogło się skończyć, gdy pytanie było na ekranie.
        if (!views.Values.Any(x => x.Busy)) Dispatcher.InvokeAsync(Close);
    }
}
