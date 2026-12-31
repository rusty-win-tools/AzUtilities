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
        public Grid Body { get; } = new() { RowSpacing = 10 };
        public Grid Status { get; } = new();
        public TextBox Search { get; } = new()
        {
            PlaceholderText = "Name, type, location, group, ID or tag=value",
            IsTextPredictionEnabled = false, IsSpellCheckEnabled = false
        };
        public CheckBox Untagged { get; } = new() { Content = "Untagged only" };
        public Button Reset { get; } = new() { Content = "Reset" };
    }

    private readonly InventoryPane[] panes = [new(), new()];
    private readonly DispatcherTimer filterDelay = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool writingFilters;
    private bool PendingFilters => snapshot is { } source &&
        (panes[0].Search.Text.Trim() != source.Query || panes[0].Untagged.IsChecked != source.Untagged);

    private void BuildInventoryFilters()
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
            var bar = Row(new FontIcon { Glyph = "\uE721", FontSize = 16 }, pane.Search,
                Line(ActionButton("Find", ApplySearchAsync), pane.Untagged, pane.Reset));
            pane.Body.RowDefinitions.Add(new() { Height = GridLength.Auto });
            pane.Body.RowDefinitions.Add(new() { Height = GridLength.Auto });
            pane.Body.RowDefinitions.Add(new());
            Grid.SetRow(pane.Status, 1);
            Grid.SetRow(content, 2);
            pane.Body.Children.Add(bar);
            pane.Body.Children.Add(pane.Status);
            pane.Body.Children.Add(content);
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
        foreach (var pane in panes) pane.Reset.IsEnabled = pane.Status.IsHitTestVisible = !busy;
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
        var summary = Label($"{source.Matches:N0} of {source.Total:N0}  ·  {source.WithoutTags:N0} untagged");
        var file = Caption(Selection(source));
        file.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(file, file.Text);
        var clear = ActionButton("Clear group", () => FilterAsync(null));
        clear.Visibility = ShowIf(source.Scope != null);
        var status = new StackPanel { Spacing = 4, Children = { Row(summary, file, clear) } };
        if (source.Partial)
            status.Children.Add(Note("Partial export  •  This file indicates more results. Counts apply to this page only."));
        return status;
    }
}
