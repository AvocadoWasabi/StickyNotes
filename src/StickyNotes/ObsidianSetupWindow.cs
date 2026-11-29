using System.Threading;
using System.Windows.Threading;
using Microsoft.Win32;

namespace StickyNotes;

internal sealed class ObsidianSetupWindow : Window
{
    private readonly App app;
    private readonly Settings? previous;
    private readonly TextBox cli = new(), target = new(), relative = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox destination = new();
    private readonly Button save = new() { Content = L10n.Text("Setup.Save"), IsEnabled = false };
    private readonly DispatcherTimer lookupTimer = new();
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
        var section = Label("Setup.Options");
        section.FontWeight = FontWeights.SemiBold;
        panel.Children.Add(section);
        panel.Children.Add(Label("TasksPreview.Cli"));
        cli.Text = previous?.ObsidianCli ?? app.Config.ObsidianCli;
        panel.Children.Add(BrowseRow(cli, () =>
        {
            var picker = new OpenFileDialog { Filter = "Obsidian CLI|Obsidian.com" };
            if (picker.ShowDialog(this) == true) cli.Text = picker.FileName;
        }));
        panel.Children.Add(Label("TasksPreview.VaultId"));
        target.Text = previous is null ? "" : ObsidianTasksClient.VaultName(previous);
        panel.Children.Add(target);
        panel.Children.Add(Label("StickyFolder.Title"));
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
        folderRow.IsEnabled = false;
        panel.Children.Add(folderRow);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        actions.Children.Add(new Button { Content = L10n.Text("Setup.Later"), IsCancel = true });
        actions.Children.Add(save);
        panel.Children.Add(actions);
        void UpdateDestination()
        {
            folderRow.IsEnabled = destination.IsEnabled && destination.SelectedIndex == 2;
            summary.Text = destination.SelectedIndex switch
            {
                1 => L10n.Format("StickyFolder.Current", L10n.Text("Setup.Root")),
                2 => L10n.Format("StickyFolder.Current", string.IsNullOrWhiteSpace(relative.Text) ? L10n.Text("Setup.Subfolder") : relative.Text),
                _ => L10n.Text("Setup.Help")
            };
        }
        destination.SelectionChanged += (_, _) => UpdateDestination();
        relative.TextChanged += (_, _) => UpdateDestination();
        cli.TextChanged += ConnectionChanged;
        target.TextChanged += ConnectionChanged;
        CancellationTokenSource? saving = null;
        Closed += (_, _) => { ResetLookup(); saving?.Cancel(); };
        Loaded += OnFirstLoad;
        lookupTimer.Tick += async (_, _) => await Fetch();
        save.Click += async (_, _) =>
        {
            if (vault is not { } found || saving is not null) return;
            using var operation = new CancellationTokenSource();
            saving = operation;
            try
            {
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
                panel.IsEnabled = false;
                bool ConfirmExit() => MessageBox.Show(this, L10n.Text("Setup.ExitToSave"), Title,
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
                if (await App.SaveSetupAsync(settings, previous, ConfirmExit, operation.Token) && !operation.IsCancellationRequested)
                    DialogResult = true;
            }
            catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
            catch (Exception ex) { if (!operation.IsCancellationRequested) status.Text = ex.Message; }
            finally { saving = null; panel.IsEnabled = true; }
        };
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
        lookupTimer.Stop();
        var pending = lookup;
        lookup = null;
        pending?.Cancel();
        vault = null;
        status.Text = "";
        destination.IsEnabled = save.IsEnabled = false;
        destination.SelectedIndex = 0;
        relative.Clear();
    }

    private void ConnectionChanged(object sender, TextChangedEventArgs e)
    {
        ResetLookup();
        ScheduleLookup(TimeSpan.FromMilliseconds(500));
    }

    private void ScheduleLookup(TimeSpan delay)
    {
        lookupTimer.Interval = delay;
        lookupTimer.Start();
    }

    private async Task Fetch()
    {
        ResetLookup();
        using var request = new CancellationTokenSource();
        lookup = request;
        status.Text = L10n.Text("Vault.DiscoveryPending");
        try
        {
            var settings = new Settings { ObsidianCli = cli.Text.Trim(), ObsidianVaultId = target.Text.Trim() };
            var found = await app.NoteSources(settings).DiscoverVaultAsync(request.Token);
            if (lookup != request) return;
            vault = found;
            destination.IsEnabled = save.IsEnabled = true;
            if (previous?.ObsidianNotesFolder is { } savedFolder &&
                string.Equals(previous.ObsidianVaultFolder.TrimEnd('\\', '/'), found.Root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                destination.SelectedIndex = savedFolder == "." ? 1 : 2;
                relative.Text = savedFolder;
            }
            status.Text = found.Name + Environment.NewLine + found.Root;
        }
        catch (Exception ex)
        {
            if (lookup == request)
            {
                status.Text = L10n.Text("Setup.RetryHelp") + Environment.NewLine + ex.Message;
                ScheduleLookup(TimeSpan.FromSeconds(3));
            }
        }
        finally
        {
            if (lookup == request) lookup = null;
        }
    }
}
