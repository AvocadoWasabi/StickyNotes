using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using StickyNotes;
using StickyNotes.Core;

internal static partial class Program
{
    private static void InstallerSetupTests(string root)
    {
        var app = App.Current;
        var originalSource = app.NoteSources;
        var originalDirectory = App.DataDirectory;
        var dataDirectory = typeof(App).GetProperty(nameof(App.DataDirectory))!;
        var vault = Path.Combine(root, "setup-vault");
        var envelope = "STICKY_TASKS_PREVIEW:" + JsonSerializer.Serialize(new { root = vault, name = "My Vault" });
        List<string>? closedTargets = null;
        try
        {
            foreach (var mode in new[] { -1, 0, 1, 2 })
            {
                var directory = Directory.CreateDirectory(Path.Combine(root, "setup-" + mode)).FullName;
                dataDirectory.SetValue(null, directory);
                var path = Path.Combine(directory, "settings.json");
                var response = new TaskCompletionSource<string>();
                var targets = new List<string>();
                app.NoteSources = settings => new NoteSource(settings, true, (_, _, _) =>
                {
                    targets.Add(settings.ObsidianVaultId);
                    return response.Task;
                });
                var window = new ObsidianSetupWindow(app);
                var controls = LogicalDescendants(window).ToArray();
                Check(controls.OfType<Button>().Count(b => !Equals(b.Content, "+")) == 2,
                    "installer: the only actions besides browsing are save and set up later");
                var save = controls.OfType<Button>().Single(b => Equals(b.Content, L10n.Text("Setup.Save")));
                var inputs = controls.OfType<TextBox>().ToArray();
                var target = inputs[1];
                var choice = controls.OfType<ComboBox>().Single();
                void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!controls.OfType<Expander>().Any() && inputs.All(t => t.Visibility == Visibility.Visible),
                    "installer: setup fields are displayed without an expander");
                window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                Check(!inputs.Last().IsEnabled && targets.Count == 1 && !save.IsEnabled, "installer: first display looks up the vault before enabling save");
                if (mode == 0)
                {
                    response.SetResult(envelope);
                    WaitFor(() => save.IsEnabled, "installer: automatic lookup enables confirmation without input");
                    Check(!inputs.Last().IsEnabled && !File.Exists(path),
                        "installer: default vault only needs confirmation");
                }
                else
                {
                    inputs[0].Text += " ";
                    target.Text = "unfinished";
                    target.Text = "changed";
                    response.SetResult(envelope);
                    Check(!save.IsEnabled && !File.Exists(path), "installer: changing the target invalidates the pending lookup");
                    response = new TaskCompletionSource<string>();
                    WaitFor(() => targets.Count == 2, "installer: a burst of edits triggers one automatic lookup");
                    Check(targets.Last() == "changed", "installer: lookup uses the final name");
                    response.SetException(new IOException("offline"));
                    WaitFor(() => !save.IsEnabled && controls.OfType<TextBlock>().Any(t => t.Text.Contains("offline")),
                        "installer: failed lookup explains the automatic retry");
                    if (mode < 0)
                    {
                        window.Close();
                        closedTargets = targets;
                        Check(!File.Exists(path), "installer: closing during retry leaves settings untouched");
                        continue;
                    }
                    if (mode == 2) target.Text = "explicit-id";
                    else inputs[0].Text = inputs[0].Text.Trim();
                    response = new TaskCompletionSource<string>();
                    WaitFor(() => targets.Count == 3, "installer: CLI or target edits automatically verify the connection");
                    if (mode == 1)
                    {
                        response.SetException(new IOException("still offline"));
                        WaitFor(() => controls.OfType<TextBlock>().Any(t => t.Text.Contains("still offline")), "installer: second failure is visible");
                        response = new TaskCompletionSource<string>();
                        WaitFor(() => targets.Count == 4, "installer: retries automatically with no user input");
                    }
                    response.SetResult(envelope);
                    WaitFor(() => save.IsEnabled, "installer: confirmed vault enables save");
                }
                Check(!File.Exists(path) && !Directory.Exists(vault), "installer: lookup is read-only");
                choice.SelectedIndex = mode;
                if (mode == 2)
                {
                    Check(inputs.Last().IsEnabled, "installer: custom folder selection enables its path field");
                    inputs.Last().Text = "Work/Sticky";
                    Check(controls.OfType<TextBlock>().Any(t => t.Text == L10n.Format("StickyFolder.Current", "Work/Sticky")),
                        "installer: form identifies the selected custom folder");
                    Click(save);
                    Check(!Directory.Exists(vault) && !File.Exists(path), "installer: a missing custom folder can be corrected without creating files");
                    Directory.CreateDirectory(Path.Combine(vault, "Work", "Sticky"));
                }
                window.Dispatcher.BeginInvoke(new Action(() => Click(save)));
                window.ShowDialog();
                var saved = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path))!;
                Check(saved.MainVaultName == "My Vault" && saved.ObsidianVaultFolder == vault &&
                    saved.DefaultDailyVaultId == Settings.MainVaultId && saved.ObsidianVaultId == (mode == 2 ? "explicit-id" : mode == 1 ? "changed" : "My Vault") &&
                    saved.ObsidianNotesFolder == (mode == 0 ? null : mode == 1 ? "." : "Work/Sticky"),
                    "installer: persists confirmed main vault and folder choice " + mode);
                var before = File.ReadAllBytes(path);
                try { App.WriteSettings(new Settings(), overwrite: false); } catch (IOException) { }
                Check(File.ReadAllBytes(path).SequenceEqual(before) && (!Directory.Exists(vault) || !Directory.EnumerateFiles(vault, "*", SearchOption.AllDirectories).Any()),
                    "installer: protects existing profile and vault contents");
            }
            Check(closedTargets?.Count == 2, "installer: closing cancels scheduled retries");
            var existing = new Settings {
                MainVaultName = "Work", ObsidianVaultId = "work-id", ObsidianVaultFolder = vault,
                ObsidianNotesFolder = "Work/Sticky", ShowInTaskbar = true, Language = "ja",
                Windows = [new() { Path = "note.md" }], RecentlyClosedWindows = [new() { Daily = true }],
                AdditionalVaults = [new() { Id = "other", Name = "Other", Folder = Path.Combine(root, "other") }],
                DefaultDailyVaultId = "other"
            };
            App.WriteSettings(existing, overwrite: true);
            var configPath = Path.Combine(App.DataDirectory, "settings.json");
            var original = File.ReadAllBytes(configPath);
            var manual = new ObsidianSetupWindow(app, existing);
            manual.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            var fields = LogicalDescendants(manual).ToArray();
            WaitFor(() => fields.OfType<ComboBox>().Single().IsEnabled, "manual setup: lookup completes");
            Check(fields.OfType<TextBox>().Any(t => t.Text == "work-id") &&
                fields.OfType<ComboBox>().Single().SelectedIndex == 2 && fields.OfType<TextBox>().Any(t => t.Text == "Work/Sticky"),
                "manual setup: current target and note folder are prefilled");
            manual.Close();
            Check(File.ReadAllBytes(configPath).SequenceEqual(original), "manual setup: preview leaves the existing file byte-for-byte intact");
            var edit = new Settings { MainVaultName = "My Vault", ObsidianVaultFolder = vault, ObsidianVaultId = "work-id", ObsidianNotesFolder = "." };
            using var acquired = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var running = Task.Run(() =>
            {
                using var mutex = new Mutex(true, App.DesktopMutexName);
                acquired.Set(); release.Wait(); mutex.ReleaseMutex();
            });
            acquired.Wait();
            try
            {
                Check(App.TrySaveSetup(existing, existing) && File.ReadAllBytes(configPath).SequenceEqual(original),
                    "manual setup: confirming unchanged settings succeeds while another instance owns the lock");
                Check(!App.TrySaveSetup(edit, existing), "manual setup: changed settings still need exclusive access");
                var sent = 0;
                using var pipe = new AppCommandPipe(App.CommandPipeName, command =>
                {
                    if (command.Id == "exit") { Interlocked.Increment(ref sent); release.Set(); }
                });
                var declined = Task.Run(() => App.SaveSetupAsync(edit, existing, () => false, CancellationToken.None)).GetAwaiter().GetResult();
                Check(!declined && sent == 0 && File.ReadAllBytes(configPath).SequenceEqual(original), "manual setup: declining exit does not write or request shutdown");
                var completed = Task.Run(() => App.SaveSetupAsync(edit, existing, () => true, CancellationToken.None)).GetAwaiter().GetResult();
                Check(completed && sent == 1, "manual setup: saves after the background instance exits on request");
            }
            finally { release.Set(); running.GetAwaiter().GetResult(); }
            var updated = JsonSerializer.Deserialize<Settings>(File.ReadAllText(configPath))!;
            Check(updated.MainVaultName == "Work" && updated.ShowInTaskbar && updated.Language == "ja" &&
                updated.DefaultDailyVaultId == "other" && updated.AdditionalVaults.Single().Id == "other" &&
                updated.ObsidianNotesFolder == "." && updated.Windows.Single().Path == "note.md" &&
                updated.RecentlyClosedWindows.Single().Daily, "manual setup: saving preserves unrelated preferences, windows and history");
            edit.ObsidianNotesFolder = null;
            try { App.TrySaveSetup(edit, existing); throw new Exception("Expected a stale settings error"); }
            catch (InvalidOperationException) { }
            edit.ObsidianVaultFolder = Path.Combine(root, "new-vault"); edit.ObsidianVaultId = "new-id";
            Check(App.TrySaveSetup(edit, updated), "manual setup: independent setup can save a vault change");
            var switched = JsonSerializer.Deserialize<Settings>(File.ReadAllText(configPath))!;
            Check(switched.ForVault(switched.Windows.Single().VaultId).ObsidianVaultFolder == vault &&
                switched.ForVault(switched.RecentlyClosedWindows.Single().VaultId).ObsidianVaultId == "work-id",
                "manual setup: existing note links keep their original vault after switching");
        }
        finally { dataDirectory.SetValue(null, originalDirectory); app.NoteSources = originalSource; }
    }
}
