using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using System.IO;

namespace GrimDawnCompanion.App;

public partial class MainWindow
{
    private async void OpenLicenseNotice(object sender, RoutedEventArgs e)
    {
        var file = (sender as Button)?.Tag as string;
        if (file is not ("LICENSE" or "THIRD-PARTY-NOTICES.md")) return;
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file));
        if (file == "THIRD-PARTY-NOTICES.md")
        {
            text += "\n\n" + File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "MINHOOK-LICENSE.txt"));
            text += "\n\n" + File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "OFL.txt"));
        }
        var dialog = new Window
        {
            Title = file == "LICENSE" ? "GNU General Public License v3.0" : "Third-Party Notices",
            Width = 800, Height = 600,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new TextBox
                {
                    Text = text,
                    IsReadOnly = true,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(16)
                }
            }
        };
        await dialog.ShowDialog(this);
    }
}