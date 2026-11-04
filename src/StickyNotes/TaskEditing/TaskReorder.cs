using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;
using Markdig.Extensions.TaskLists;

namespace StickyNotes;

// Pure reordering rule: within each Markdown list, checked items move after the others.
// Items keep their children and continuation lines; blank lines and line endings stay in place.
internal static class TaskReorder
{
    private static readonly Regex OrderedMarker = new(@"^((?:[ \t]*>)*[ \t]*)([0-9]{1,9})(?=[.)])",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    internal static TaskTextEdit? MoveCheckedToEnd(string text)
    {
        // The menu computes availability with this too; a timeout means no reorder rather than a failure.
        try { return Reorder(text); }
        catch (RegexMatchTimeoutException) { return null; }
    }

    private static TaskTextEdit? Reorder(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++) if (text[i] == '\n') starts.Add(i + 1);
        var bodies = new string[starts.Count]; var endings = new string[starts.Count];
        for (var i = 0; i < starts.Count; i++)
        {
            var end = i + 1 < starts.Count ? starts[i + 1] - 1 : text.Length;
            var cut = end > starts[i] && end < text.Length && text[end - 1] == '\r' ? end - 1 : end;
            bodies[i] = text[starts[i]..cut]; endings[i] = text[cut..(i + 1 < starts.Count ? starts[i + 1] : text.Length)];
        }
        int LineOf(int offset) { var index = starts.BinarySearch(offset); return index >= 0 ? index : ~index - 1; }
        bool Blank(int line) => bodies[line].All(c => c is ' ' or '\t' or '>');

        var document = Markdown.Parse(text, MarkdownView.Pipeline);
        var shape = Shape(document, text);
        // Deeper lists first: their permutation stays inside one parent item, so parent ranges remain valid.
        var lists = document.Descendants<ListBlock>().OrderByDescending(l => Depth(l)).ToArray();
        string Join() => string.Concat(bodies.Select((body, i) => body + endings[i]));
        // Moving lines can change Markdown structure (lazy continuation, marker width). Accept a result
        // only when every block and item survives unchanged; an unparsable candidate counts as changed.
        bool Verified()
        {
            var candidate = Join();
            try { return Shape(Markdown.Parse(candidate, MarkdownView.Pipeline), candidate).SequenceEqual(shape); }
            catch (Exception ex) when (ex is not RegexMatchTimeoutException) { return false; }
        }
        // Usually one verification parse suffices; only on failure re-check list by list and skip offenders.
        var original = (string[])bodies.Clone();
        var changed = false;
        foreach (var list in lists) changed |= Permute(list);
        if (!changed) return null;
        if (!Verified())
        {
            bodies = original; changed = false;
            foreach (var list in lists)
            {
                var previous = (string[])bodies.Clone();
                if (!Permute(list)) continue;
                if (Verified()) changed = true; else bodies = previous;
            }
            if (!changed) return null;
        }
        var next = Join();
        if (next == text) return null;
        var prefix = 0;
        while (prefix < Math.Min(text.Length, next.Length) && text[prefix] == next[prefix]) prefix++;
        var suffix = 0;
        while (suffix < Math.Min(text.Length, next.Length) - prefix && text[^(suffix + 1)] == next[^(suffix + 1)]) suffix++;
        return new(prefix, text.Length - prefix - suffix, next[prefix..^suffix]);

        bool Permute(ListBlock list)
        {
            var items = list.OfType<ListItemBlock>().ToArray();
            if (items.Length < 2) return false;
            var ranges = new (int Start, int End)[items.Length];
            var valid = true;
            for (var i = 0; i < items.Length && valid; i++)
            {
                var marker = items[i].Span.Start;
                if (marker < 0 || marker >= text.Length) { valid = false; break; }
                var start = LineOf(marker);
                // Only whole lines can move; skip lists that share a line with a parent marker.
                if (text[starts[start]..marker].Any(c => c is not (' ' or '\t' or '>'))) { valid = false; break; }
                // Bound items by the next marker; some extension blocks (grid tables) report bogus span starts.
                var end = i + 1 < items.Length ? LineOf(Math.Max(items[i + 1].Span.Start, 0)) - 1
                    : LineOf(Math.Min(items[i].Descendants<Block>().Select(b => b.Span.End).Append(items[i].Span.End).Max(), text.Length - 1));
                while (end > start && Blank(end)) end--;
                ranges[i] = (start, end);
                valid = end >= start && (i == 0 || start > ranges[i - 1].End);
            }
            if (!valid) return false;
            var order = Enumerable.Range(0, items.Length).OrderBy(i => IsChecked(items[i]) ? 1 : 0).ToArray();
            if (order.SequenceEqual(Enumerable.Range(0, items.Length))) return false;

            var region = new List<string>(); var firsts = new int[items.Length];
            var regionStart = ranges[0].Start;
            for (var k = 0; k < order.Length; k++)
            {
                firsts[k] = regionStart + region.Count;
                var (start, end) = ranges[order[k]];
                region.AddRange(bodies[start..(end + 1)]);
                if (k + 1 < order.Length) region.AddRange(bodies[(ranges[k].End + 1)..ranges[k + 1].Start]);
            }
            if (list.IsOrdered)
            {
                // Keep the visible sequence (1. 2. 3.) by position rather than moving numbers with items.
                var numbers = ranges.Select(r => OrderedMarker.Match(bodies[r.Start])).ToArray();
                // A wider or narrower number shifts the indentation that continuation lines rely on.
                if (Enumerable.Range(0, order.Length).Any(k => numbers[k].Success && numbers[order[k]].Success &&
                    ranges[order[k]].End > ranges[order[k]].Start && numbers[k].Groups[2].Length != numbers[order[k]].Groups[2].Length)) return false;
                for (var k = 0; k < order.Length && numbers.All(m => m.Success); k++)
                {
                    var index = firsts[k] - regionStart;
                    var match = OrderedMarker.Match(region[index]);
                    if (!match.Success) break;
                    region[index] = match.Groups[1].Value + numbers[k].Groups[2].Value + region[index][match.Length..];
                }
            }
            region.CopyTo(bodies, regionStart);
            return true;
        }
    }

    // One parse: some list has a checked item before an unchecked one. The menu uses this
    // so that opening it stays cheap; MoveCheckedToEnd may still decline to change the text.
    internal static bool HasCandidates(string text) =>
        Markdown.Parse(text, MarkdownView.Pipeline).Descendants<ListBlock>().Any(list =>
        {
            var seenChecked = false;
            foreach (var item in list.OfType<ListItemBlock>())
            {
                if (IsChecked(item)) seenChecked = true;
                else if (seenChecked) return true;
            }
            return false;
        });

    // Order-insensitive structure: blocks outside lists in document order, plus each item's
    // depth, state, child block types and marker-line text (ordered numbers removed).
    private static string[] Shape(MarkdownDocument document, string text)
    {
        var outside = document.Descendants<Block>().Where(b => !InsideItem(b))
            .Select(b => b.GetType().Name);
        var items = document.Descendants<ListItemBlock>().Select(item =>
        {
            var start = Math.Clamp(item.Span.Start, 0, text.Length);
            var end = text.IndexOfAny(['\r', '\n'], start); if (end < 0) end = text.Length;
            var line = Regex.Replace(text[start..end], @"^[0-9]{1,9}", "", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            return $"{Depth(item)}|{IsChecked(item)}|{string.Join(",", item.Select(b => b.GetType().Name))}|{item.Descendants<Block>().Count()}|{line}";
        }).Order(StringComparer.Ordinal);
        return outside.Append("--").Concat(items).ToArray();
    }

    private static bool InsideItem(Block block)
    {
        for (Block? current = block; current is not null; current = current.Parent) if (current is ListItemBlock) return true;
        return false;
    }

    private static int Depth(Block block)
    {
        var depth = 0;
        for (var parent = block.Parent; parent is not null; parent = parent.Parent) depth++;
        return depth;
    }

    private static bool IsChecked(ListItemBlock item) =>
        item.FirstOrDefault() is ParagraphBlock { Inline.FirstChild: TaskList { Checked: true } };
}
