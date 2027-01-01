using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace CopyMyICloude;

public partial class OneDriveWindow : Window
{
    internal OneDriveWindow(DeletionState state)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        CommandText.Text = CloudDeletion.Command;
        Draw(state);
    }

    void Draw(DeletionState state)
    {
        bool warn = CloudDeletion.Warns(state);
        State.Text = warn ? CloudDeletion.Warning(state) + (state == DeletionState.RestartCloud ? " Przejdź do punktu 2." : "") :
            state == DeletionState.Unknown ? "OneDrive jest zainstalowany, ale nie udało się sprawdzić, czy iCloud wysyła usunięcia. Uruchom iCloud albo wykonaj próbę z punktu 4." :
            "OneDrive jest zainstalowany, a iCloud nie zgłasza wyłączonego usuwania. Wykonaj próbę z punktu 4.";
        State.Foreground = new SolidColorBrush(state == DeletionState.Unknown ? Color.FromRgb(0x4B, 0x55, 0x63) : warn ? Color.FromRgb(0xA3, 0x5A, 0x00) : Color.FromRgb(0x07, 0x7B, 0x6C));
    }

    void CheckClick(object sender, RoutedEventArgs e) => Draw(CloudDeletion.Check());

    void CopyClick(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(CloudDeletion.Command); Copy.Content = "Skopiowano"; }
        catch (ExternalException) { CommandText.Focus(); CommandText.SelectAll(); }
    }

    void LinkClick(object sender, RoutedEventArgs e)
    {
        string address = (string)((FrameworkElement)sender).Tag;
        try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        { MessageBox.Show(this, $"Nie udało się otworzyć przeglądarki. Adres: {address}", Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
