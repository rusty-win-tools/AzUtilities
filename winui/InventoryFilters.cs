using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private sealed class InventoryPane
    {
        public ScrollViewer Body { get; } = new();
        public Grid Status { get; } = new();
        public TextBox Search { get; } = new()
        {
            PlaceholderText = "Name, type, location, group, ID or tag=value",
            IsTextPredictionEnabled = false, IsSpellCheckEnabled = false, Padding = new(34, 5, 10, 6)
        };
        public CheckBox Untagged { get; } = new() { Content = "Untagged only" };
        public Button Reset { get; } = new() { Content = "Reset" };
    }

    private readonly InventoryPane[] panes = [new(), new()];
    private readonly DispatcherTimer filterDelay = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool writingFilters;
    private bool PendingFilters => snapshot is { } source &&
        (panes[0].Search.Text.Trim() != source.Query || panes[0].Untagged.IsChecked != source.Untagged);

    private void BuildInventoryFilters(Grid resourceTable)
    {
        filterDelay.Tick += async (_, _) =>
        {
            if (busy || hostDialog || hostCheckingClose) return;
            filterDelay.Stop();
            if (PendingFilters) await GuardAsync(ApplySearchAsync);
        };
        foreach (var pane in panes)
        {
            FrameworkElement content = pane == panes[0] ? results : groupResults;
            AutomationProperties.SetName(pane.Search, "Search inventory");
            ToolTipService.SetToolTip(pane.Search, "Search by name, type, location, group, ID or tag=value (Ctrl+F)");
            ToolTipService.SetToolTip(pane.Untagged, "No tags in this file. The original resource may still have tags.");
            pane.Search.BeforeTextChanging += (_, args) =>
            {
                if (Encoding.UTF8.GetByteCount(args.NewText) <= 4096 && !args.NewText.Contains('\0')) return;
                args.Cancel = true;
                Notify("Search up to 4 KiB of text without NUL characters.", InfoBarSeverity.Warning);
            };
            pane.Search.TextChanging += (_, _) =>
            {
                if (writingFilters) return;
                SetFilterInputs(pane.Search.Text, pane.Untagged.IsChecked == true);
                filterDelay.Stop();
                filterDelay.Start();
                UpdateMatchActions();
            };
            pane.Search.KeyDown += async (_, e) =>
            {
                if (e.Key is not (VirtualKey.Enter or VirtualKey.Escape)) return;
                e.Handled = true;
                if (e.Key == VirtualKey.Escape) pane.Search.Text = "";
                await GuardAsync(ApplySearchAsync);
            };
            pane.Untagged.Click += async (_, _) =>
            {
                SetFilterInputs(pane.Search.Text, pane.Untagged.IsChecked == true);
                await GuardAsync(ApplySearchAsync);
            };
            pane.Reset.Click += async (_, _) =>
            {
                SetFilterInputs("", false);
                await GuardAsync(() => FilterAsync(null));
            };
            var search = new Grid { Children =
            {
                pane.Search,
                new FontIcon { Glyph = "\uE721", FontSize = 14, Margin = new(11, 0, 0, 0),
                    IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left }
            }};
            var actions = RustyUi.Toolbar(ActionButton("Find", ApplySearchAsync), pane.Untagged, pane.Reset);
            actions.HorizontalAlignment = HorizontalAlignment.Right;
            var bar = RustyUi.Pair(search, actions, 610, 1.28);
            var body = new StackPanel { Spacing = 10, Padding = new(0, 0, 6, 4), Children = { bar, pane.Status, content } };
            pane.Body.Content = body;
            void Fit()
            {
                double room = Math.Floor(pane.Body.ActualHeight - bar.ActualHeight - pane.Status.ActualHeight
                    - body.Spacing * 2 - body.Padding.Bottom);
                if (content == groupResults)
                {
                    groupResults.Height = Math.Max(320, room);
                    return;
                }
                bool stack = pane.Body.ActualWidth - body.Padding.Right < InventoryBreakpoint;
                resourceTable.Height = Math.Max(230, stack ? (room - 12) * .48 : room);
                details.MaxHeight = Math.Max(260, stack ? (room - 12) * .52 : room);
            }
            pane.Body.SizeChanged += (_, _) => Fit();
            bar.SizeChanged += (_, _) => Fit();
            pane.Status.SizeChanged += (_, _) => Fit();
            Fit();
        }
    }

    private void SetFilterInputs(string query, bool untagged)
    {
        writingFilters = true;
        try
        {
            foreach (var pane in panes)
            {
                if (pane.Search.Text != query) pane.Search.Text = query;
                pane.Untagged.IsChecked = untagged;
            }
        }
        finally { writingFilters = false; }
    }

    private void UpdateMatchActions()
    {
        bool current = !busy && !PendingFilters;
        export.IsEnabled = current && snapshot is { Matches: > 0 };
        resources.IsEnabled = details.IsEnabled = listPager.IsHitTestVisible = groupResults.IsEnabled = current;
        foreach (var pane in panes)
        {
            pane.Status.IsHitTestVisible = !busy;
            pane.Reset.IsEnabled = !busy && (PendingFilters || pane.Search.Text.Length != 0 ||
                pane.Untagged.IsChecked == true || snapshot?.Scope != null);
        }
    }

    private Task ApplySearchAsync() => FilterAsync(snapshot?.Scope);

    private Task FilterAsync(Scope? group, bool showInventory = false)
    {
        if (busy)
        {
            filterDelay.Start();
            return Task.CompletedTask;
        }
        filterDelay.Stop();
        return RunAsync(async () =>
        {
            if (snapshot is not { } source) return;
            var result = await ReadAsync<Snapshot>(new
            {
                op = "filter", revision = source.Revision, query = panes[0].Search.Text,
                untagged = panes[0].Untagged.IsChecked == true, dimension = group?.Dimension, value = group?.Value
            });
            // Keep both search boxes in place: typing may have continued while Rust was filtering.
            await PresentAsync(result, filtering: true, showInventory: showInventory);
        }, filtering: true);
    }

    private StackPanel FilterSummary(Snapshot source)
    {
        static StackPanel Count(string name, int count) => new()
        {
            Spacing = 2, Children = { RustyUi.Cell(name, numeric: true, muted: true), RustyUi.Cell($"{count:N0}", numeric: true) }
        };
        var counts = RustyUi.Cells((Count("In file", source.Total), .8), (Count("Matching", source.Matches), 1),
            (Count("Untagged matches", source.WithoutTags), 1.55));
        var file = Heading(source.File);
        file.IsTextSelectionEnabled = true;
        ToolTipService.SetToolTip(file, Selection(source));
        FrameworkElement identity = file;
        if (source.Scope is { } scope)
        {
            var group = RustyUi.Cell($"{scope.Dimension}: {Display(scope.Value)}", muted: true);
            var info = new StackPanel { Spacing = 2, Children = { file, group } };
            identity = WithAction(info, ActionButton("Clear group", () => FilterAsync(null)));
        }
        var status = new StackPanel { Spacing = 6, Children = { RustyUi.Pair(identity, counts, 635, 1.05) } };
        if (source.Partial)
            status.Children.Add(Row(RustyUi.Badge("Partial export"),
                Note("More results were indicated. Counts apply only to the resources in this file."), new Grid()));
        return status;
    }
}
