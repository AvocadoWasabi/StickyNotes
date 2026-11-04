using System.IO;
using System.Windows.Controls;
using StickyNotes;
using StickyNotes.Core;

internal static partial class Program
{
    private static string? Reordered(string text) =>
        TaskReorder.MoveCheckedToEnd(text) is { } edit ? text[..edit.Start] + edit.Text + text[(edit.Start + edit.Length)..] : null;

    private static void TaskReorderTests(string root)
    {
        Check(Reordered("- [x] a\n- [ ] b\n- [X] c\n- [ ] d\n") == "- [ ] b\n- [ ] d\n- [x] a\n- [X] c\n",
            "Reorder: checked tasks move to the end in stable order");
        Check(Reordered("- [ ] a\n- [ ] b\n- [x] c\n") is null && Reordered("plain text\n") is null && Reordered("") is null,
            "Reorder: no change returns null");
        Check(Reordered("- [x] a\n- note\n- [-] cancelled\n- [ ] b") == "- note\n- [-] cancelled\n- [ ] b\n- [x] a",
            "Reorder: plain bullets and custom statuses stay; missing final newline is preserved");
        Check(Reordered("- [x] parent\n  - [ ] child\n  continuation\n- [ ] next\n") == "- [ ] next\n- [x] parent\n  - [ ] child\n  continuation\n",
            "Reorder: checked item moves with children and continuation lines");
        Check(Reordered("- [ ] parent\n  - [x] done\n  - [ ] open\n- [ ] next\n") == "- [ ] parent\n  - [ ] open\n  - [x] done\n- [ ] next\n",
            "Reorder: nested lists are reordered inside their parent");
        Check(Reordered("- [x] a\n\n- [ ] b\n\n- [ ] c\n") == "- [ ] b\n\n- [ ] c\n\n- [x] a\n",
            "Reorder: blank lines between items keep their positions");
        Check(Reordered("- [x] a\n- [ ] b\n\n# Next\n\n* [x] c\n* [ ] d\n") == "- [ ] b\n- [x] a\n\n# Next\n\n* [ ] d\n* [x] c\n",
            "Reorder: each list is handled independently");
        Check(Reordered("1. [x] a\n2. [ ] b\n3. [ ] c\n") == "1. [ ] b\n2. [ ] c\n3. [x] a\n",
            "Reorder: ordered list numbers stay in position");
        Check(Reordered("> - [x] a\n> - [ ] b\n") == "> - [ ] b\n> - [x] a\n", "Reorder: lists inside quotes");
        const string code = "```\n- [x] a\n- [ ] b\n```\n```tasks\n- [x] q\n- [ ] r\n```\n";
        Check(Reordered(code) is null, "Reorder: code and query blocks are unchanged");
        Check(Reordered("- [x] a\n  ```\n  - [ ] not a task\n  ```\n- [ ] b\n") == "- [ ] b\n- [x] a\n  ```\n  - [ ] not a task\n  ```\n",
            "Reorder: code inside an item moves with it");
        Check(Reordered("- [x] a\r\n- [ ] b 📅 2026-10-10\r\n") == "- [ ] b 📅 2026-10-10\r\n- [x] a\r\n", "Reorder: CRLF and Unicode preserved");
        Check(Reordered("- - [x] a\n  - [ ] b\n") is null, "Reorder: lists sharing a parent marker line are skipped");
        const string grid = "# Title\n\nSome paragraph.\n\n- [ ] keep\n\n## Tasks\n\n- [x] a\n  +---+\n  | z |\n  +---+\n- [ ] b\n";
        Check(Reordered(grid) == "# Title\n\nSome paragraph.\n\n- [ ] keep\n\n## Tasks\n\n- [ ] b\n- [x] a\n  +---+\n  | z |\n  +---+\n",
            "Reorder: grid table spans do not pull earlier content into an item");
        var nestedGrid = Reordered("intro\n\n- [ ] p\n  - [x] c\n    +---+\n    | z |\n    +---+\n  - [ ] d\n- [ ] q\n");
        Check(nestedGrid is null || nestedGrid.StartsWith("intro\n\n- [ ] p\n  - [ ] d\n"), "Reorder: nested grid table stays inside its parent");
        Check(Reordered("9. [x] a\n   - [ ] child\n10. [ ] b\n") is null && Reordered("98. [x] a\n    - c\n99. [ ] b\n100. [ ] c\n") is null,
            "Reorder: lists whose renumbering would detach children are left unchanged");
        Check(Reordered("9. [x] a\n10. [ ] b\n\n        code\n") is null, "Reorder: number width changes never shift item content");
        Check(TaskReorder.HasCandidates("- [x] a\n- [ ] b\n") && !TaskReorder.HasCandidates("- [ ] a\n- [x] b\n"), "Reorder: menu availability check");
        Check(Reordered("9. [x] a\n10. [ ] b\n") == "9. [ ] b\n10. [x] a\n", "Reorder: single-line items renumber across widths");
        Check(Reordered("- [x] a\n- [ ] b\n  ```\n  code\n  ```\ntext after\n") is null &&
            Reordered("> - [x] a\n> - [ ] b\n>   ```\n>   c\n>   ```\n> after\n") is null,
            "Reorder: following text is never absorbed into a moved item");

        var app = App.Current; var previous = app.Config;
        var path = Path.Combine(root, "reorder.md");
        const string original = "---\r\ntitle: Reorder\r\n---\r\n# Other\r\n- [x] keep\r\n- [ ] here\r\n# Tasks\r\n- [x] done\r\n- [ ] open\r\n";
        File.WriteAllText(path, original);
        app.ApplySettings(new Settings { ObsidianTasksEnabled = false, NotesFolder = previous.NotesFolder,
            DailyFolder = root, TaskCompletion = TaskCompletionMode.Off }, false);
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var section = new NoteWindow(new NotePlacement { Path = path, Heading = "Tasks" });
        var backups = Path.Combine(App.DataDirectory, "backups");
        int Backups() => Directory.Exists(backups) ? Directory.GetFiles(backups, "*", SearchOption.AllDirectories).Length : 0;
        try
        {
            section.Show();
            var backupCount = Backups();
            section.MoveCheckedTasksToEnd();
            Check(File.ReadAllText(path) == original.Replace("- [x] done\r\n- [ ] open", "- [ ] open\r\n- [x] done"),
                "Reorder: linked section saves only its own list, keeping frontmatter and CRLF");
            Check(Backups() > backupCount, "Reorder: save creates a backup");
        }
        finally { section.Close(); }

        File.WriteAllText(path, original);
        var window = new NoteWindow(new NotePlacement { Path = path });
        var editor = (TextBox)typeof(NoteWindow).GetField("editor", flags)!.GetValue(window)!;
        try
        {
            window.Show(); window.Activate();
            typeof(NoteWindow).GetMethod("BeginEdit", flags)!.Invoke(window, null);
            WaitFor(() => editor.IsKeyboardFocusWithin, "Reorder: note editor focused");
            var before = editor.Text;
            window.MoveCheckedTasksToEnd();
            Check(editor.Text.Contains("- [ ] here\r\n- [x] keep") && editor.Text.Contains("- [ ] open\r\n- [x] done") &&
                File.ReadAllText(path) == original, "Reorder: editing changes only the draft");
            editor.Undo(); Check(editor.Text == before, "Reorder: one undo restores the draft");
        }
        finally { window.Close(); app.ApplySettings(previous, false); }
    }
}
