using System.Threading;
using Microsoft.Win32;

namespace StickyNotes;

internal sealed class ObsidianSetupWindow : Window
{
    private readonly App app;
    private readonly Settings? previous;
    private readonly TextBox cli = new(), target = new(), relative = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox destination = new();
    private readonly Expander options = new() { Header = L10n.Text("Setup.Options") };
    private readonly Button save = new() { Content = L10n.Text("Setup.Save"), IsEnabled = false };
    private readonly Button detect = new() { Content = L10n.Text("Setup.Check") };
    private readonly DockPanel folderRow;
    private CancellationTokenSource? lookup;
    private (string Root, string Name)? vault;

    internal ObsidianSetupWindow(App app, Settings? previous = null)
    {
        this.app = app;
        this.previous = previous;
        Title = L10n.Text("Setup.Title");
        Width = 580; SizeToContent = SizeToContent.Height; MaxHeight = SystemParameters.WorkArea.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var panel = new StackPanel { Margin = new Thickness(20) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        static TextBlock Label(string key) => new() {
            Text = L10n.Text(key), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 2) };
        panel.Children.Add(Label("Setup.Guide"));
        var summary = Label("Setup.Help");
        panel.Children.Add(summary);
        status.Margin = new Thickness(0, 8, 0, 8);
        panel.Children.Add(status);
        var details = new StackPanel();
        options.Content = details;
        panel.Children.Add(options);
        options.Expanded += (_, _) => detect.Visibility = Visibility.Visible;
        options.Collapsed += (_, _) => { if (vault.HasValue) detect.Visibility = Visibility.Collapsed; };
        details.Children.Add(Label("TasksPreview.Cli"));
        cli.Text = previous?.ObsidianCli ?? app.Config.ObsidianCli;
        details.Children.Add(BrowseRow(cli, () =>
        {
            var picker = new OpenFileDialog { Filter = "Obsidian CLI|Obsidian.com" };
            if (picker.ShowDialog(this) == true) cli.Text = picker.FileName;
        }));
        details.Children.Add(Label("TasksPreview.VaultId"));
        target.Text = previous is null ? "" : ObsidianTasksClient.VaultName(previous);
        details.Children.Add(target);
        details.Children.Add(Label("StickyFolder.Title"));
        destination.ItemsSource = new[] { L10n.Text("CliDaily.Default"), L10n.Text("Setup.Root"), L10n.Text("Setup.Subfolder") };
        destination.SelectedIndex = 0;
        destination.IsEnabled = false;
        details.Children.Add(destination);
        folderRow = BrowseRow(relative, () =>
        {
            if (vault is not { } found) return;
            var picker = new OpenFolderDialog { InitialDirectory = found.Root };
            if (picker.ShowDialog(this) == true) relative.Text = StickyFolderPath.Relative(found.Root, picker.FolderName);
        });
        folderRow.Visibility = Visibility.Collapsed;
        details.Children.Add(folderRow);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        actions.Children.Add(new Button { Content = L10n.Text("Setup.Later"), IsCancel = true });
        actions.Children.Add(detect);
        actions.Children.Add(save);
        panel.Children.Add(actions);
        void UpdateDestination()
        {
            folderRow.Visibility = destination.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
            summary.Text = destination.SelectedIndex switch
            {
                1 => L10n.Format("StickyFolder.Current", L10n.Text("Setup.Root")),
                2 => L10n.Format("StickyFolder.Current", string.IsNullOrWhiteSpace(relative.Text) ? L10n.Text("Setup.Subfolder") : relative.Text),
                _ => L10n.Text("Setup.Help")
            };
        }
        destination.SelectionChanged += (_, _) => UpdateDestination();
        relative.TextChanged += (_, _) => UpdateDestination();
        cli.TextChanged += (_, _) => ResetLookup();
        target.TextChanged += (_, _) => ResetLookup();
        Closed += (_, _) => ResetLookup();
        Loaded += OnFirstLoad;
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
            App.SaveSetup(settings, previous);
            DialogResult = true;
        });
    }

    private async void OnFirstLoad(object sender, RoutedEventArgs args)
    {
        Loaded -= OnFirstLoad;
        await Fetch();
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
        detect.Visibility = Visibility.Visible;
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
        detect.Visibility = options.IsExpanded ? Visibility.Visible : Visibility.Collapsed;
        status.Text = L10n.Text("Vault.DiscoveryPending");
        try
        {
            var settings = new Settings { ObsidianCli = cli.Text.Trim(), ObsidianVaultId = target.Text.Trim() };
            var found = await app.NoteSources(settings).DiscoverVaultAsync(request.Token);
            if (lookup != request) return;
            vault = found;
            if (previous?.ObsidianNotesFolder is { } savedFolder &&
                string.Equals(previous.ObsidianVaultFolder.TrimEnd('\\', '/'), found.Root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                destination.SelectedIndex = savedFolder == "." ? 1 : 2;
                relative.Text = savedFolder;
            }
            status.Text = found.Name + Environment.NewLine + found.Root;
            detect.Visibility = options.IsExpanded ? Visibility.Visible : Visibility.Collapsed;
            destination.IsEnabled = save.IsEnabled = true;
        }
        catch (Exception ex)
        {
            if (lookup == request)
            {
                status.Text = L10n.Text("Setup.RetryHelp") + Environment.NewLine + ex.Message;
                detect.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            if (lookup == request) { lookup = null; detect.IsEnabled = true; }
        }
    }
}
