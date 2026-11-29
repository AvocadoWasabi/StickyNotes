using System.Threading;
using Microsoft.Win32;

namespace StickyNotes;

internal sealed class ObsidianSetupWindow : Window
{
    private readonly App app;
    private readonly TextBox cli = new(), target = new(), relative = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox destination = new();
    private readonly Button save = new() { Content = L10n.Text("Setup.Save"), IsEnabled = false };
    private readonly Button detect = new() { Content = L10n.Text("CliDaily.Detect") };
    private readonly DockPanel folderRow;
    private CancellationTokenSource? lookup;
    private (string Root, string Name)? vault;

    internal ObsidianSetupWindow(App app)
    {
        this.app = app;
        Title = L10n.Text("Setup.Title");
        Width = 580; Height = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var panel = new StackPanel { Margin = new Thickness(20) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        void Label(string key) => panel.Children.Add(new TextBlock {
            Text = L10n.Text(key), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 2) });
        Label("Setup.Help");
        Label("TasksPreview.Cli");
        cli.Text = app.Config.ObsidianCli;
        panel.Children.Add(BrowseRow(cli, () =>
        {
            var picker = new OpenFileDialog { Filter = "Obsidian CLI|Obsidian.com" };
            if (picker.ShowDialog(this) == true) cli.Text = picker.FileName;
        }));
        Label("TasksPreview.VaultId");
        panel.Children.Add(target);
        panel.Children.Add(detect);
        panel.Children.Add(status);
        Label("StickyFolder.Title");
        destination.ItemsSource = new[] { L10n.Text("CliDaily.Default"), L10n.Text("Setup.Root"), L10n.Text("Setup.Subfolder") };
        destination.SelectedIndex = 0;
        destination.IsEnabled = false;
        panel.Children.Add(destination);
        folderRow = BrowseRow(relative, () =>
        {
            if (vault is not { } found) return;
            var picker = new OpenFolderDialog { InitialDirectory = found.Root };
            if (picker.ShowDialog(this) == true) relative.Text = StickyFolderPath.Relative(found.Root, picker.FolderName);
        });
        folderRow.Visibility = Visibility.Collapsed;
        panel.Children.Add(folderRow);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        actions.Children.Add(new Button { Content = L10n.Text("Setup.Later"), IsCancel = true });
        actions.Children.Add(save);
        panel.Children.Add(actions);
        destination.SelectionChanged += (_, _) => folderRow.Visibility = destination.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        cli.TextChanged += (_, _) => ResetLookup();
        target.TextChanged += (_, _) => ResetLookup();
        Closed += (_, _) => ResetLookup();
        detect.Click += async (_, _) => await Fetch();
        save.Click += (_, _) => app.Safe(() =>
        {
            if (vault is not { } found) return;
            var folder = destination.SelectedIndex switch {
                0 => null, 1 => ".", _ => StickyFolderPath.Normalize(relative.Text) };
            if (destination.SelectedIndex == 2 && folder == ".")
                throw new InvalidOperationException(L10n.Text("StickyFolder.Invalid"));
            if (destination.SelectedIndex == 2 && !Directory.Exists(StickyFolderPath.Absolute(found.Root, folder!)))
            {
                status.Text = found.Name + Environment.NewLine + found.Root + Environment.NewLine + L10n.Text("Setup.Existing");
                relative.Focus();
                return;
            }
            var settings = new Settings {
                NotesFolder = app.Config.NotesFolder, ObsidianCli = cli.Text.Trim(), MainVaultName = found.Name,
                ObsidianVaultFolder = found.Root, ObsidianNotesFolder = folder,
                ObsidianVaultId = string.IsNullOrWhiteSpace(target.Text) ? found.Name : target.Text.Trim()
            };
            App.WriteSettings(settings, overwrite: false);
            DialogResult = true;
        });
    }

    private static DockPanel BrowseRow(TextBox input, Action choose)
    {
        var row = new DockPanel();
        var button = Ui.Button("+", choose, L10n.Text("SettingsWindow.Text09"));
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(button);
        row.Children.Add(input);
        return row;
    }

    private void ResetLookup()
    {
        lookup?.Cancel();
        lookup = null;
        vault = null;
        status.Text = "";
        detect.IsEnabled = true;
        destination.IsEnabled = save.IsEnabled = false;
        destination.SelectedIndex = 0;
        relative.Clear();
    }

    private async Task Fetch()
    {
        ResetLookup();
        using var request = new CancellationTokenSource();
        lookup = request;
        detect.IsEnabled = false;
        status.Text = L10n.Text("Vault.DiscoveryPending");
        try
        {
            var settings = new Settings { ObsidianCli = cli.Text.Trim(), ObsidianVaultId = target.Text.Trim() };
            var found = await app.NoteSources(settings).DiscoverVaultAsync(request.Token);
            if (lookup != request) return;
            vault = found;
            status.Text = found.Name + Environment.NewLine + found.Root;
            destination.IsEnabled = save.IsEnabled = true;
        }
        catch (Exception ex)
        {
            if (lookup == request) status.Text = L10n.Format("Vault.DiscoveryFailed", ex.Message);
        }
        finally
        {
            if (lookup == request) { lookup = null; detect.IsEnabled = true; }
        }
    }
}
