using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private sealed record Scope(string Dimension, string Value);
    private sealed record Entry(int Ordinal, string Id, string Name, string Kind, string Region, string Group, int Tags);
    private sealed record Snapshot(long Revision, string File, bool Partial, int Total, int Matches, int WithoutTags,
        string Query, bool Untagged, Scope? Scope, int Page, int Pages, Entry[] Rows);

    private const double InventoryBreakpoint = 750;
    private static readonly JsonSerializerOptions InventoryJson = new(JsonSerializerDefaults.Web);
    private readonly ContentControl[] views = [new(), new(), new(), new()];
    private readonly ProgressRing progress = new() { Width = 24, Height = 24, IsActive = false };
    private readonly ListView resources = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly ScrollViewer details = new();
    private readonly ContentControl groupResults = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
    };
    private readonly Grid results = new();
    private readonly Grid listPager = new();
    private readonly Grid empty = new();
    private readonly Button export = new() { Content = "Export matches…" };
    private readonly Panel fileActions = RustyUi.Toolbar();
    private readonly Flyout exportReview = new();
    private string exportName = "Inventory selection";
    private Snapshot? snapshot;
    private Entry? selected;
    private int activeView;
    private bool busy, updating;

    private void BuildPages()
    {
        ReceivePathsAsync = ReviewInventoryAsync;
        InstallInventoryDrop();
        BuildOfflineTools();
        CanClosePreviewAsync = async () =>
        {
            if (busy) { Notify("Wait for the current file operation to finish."); return false; }
            if (resourcePath.Text.Length > 0 || subscription.Text.Length > 0 || pageSize.Value != 1000)
                return await ConfirmAsync("Discard this workspace?",
                    "The resource ID, query settings and inventory filters are held in memory only. Local files will not change.", "Discard");
            return await CanClearAsync("Leave this filtered inventory?", "Close");
        };
        AutomationProperties.SetName(resources, "Matching resources, ordered by name");
        AutomationProperties.SetName(progress, "Processing the local file");
        resources.ItemContainerStyle = StyleFor("ResultItem");
        var header = TableHeader(ResourceColumns(RustyUi.Cell("Resource / type", muted: true),
            RustyUi.Cell("Region / group", muted: true), RustyUi.Cell("Tags", numeric: true, muted: true)));
        var table = WithFooter(WithHeader(header, resources), listPager);
        results.Children.Add(RustyUi.Pair(table, details, InventoryBreakpoint, 1.1));
        results.Children.Add(empty);
        BuildInventoryFilters(table);
        resources.SelectionChanged += async (_, _) =>
        {
            if (updating || snapshot is not { } source || resources.SelectedItem is not FrameworkElement { Tag: Entry row }) return;
            selected = row;
            await GuardAsync(() => ShowDetailsAsync(source, row));
        };
        fileActions.Children.Add(export);
        fileActions.Children.Add(ActionButton("Close file", CloseInventoryAsync));
        fileActions.Visibility = Visibility.Collapsed;
        export.Flyout = exportReview;
        ToolTipService.SetToolTip(export, "Export all matching resources (Ctrl+S)");
        exportReview.Opening += (_, _) => BuildExportReview();
        var open = ActionButton("Open JSON…", OpenInventoryAsync, true);
        ToolTipService.SetToolTip(open, "Open a saved inventory (Ctrl+O)");
        var commands = RustyUi.Toolbar(progress, fileActions, open);
        string[] titles = ["Inventory", "Breakdown", "Resource ID", "Export query"];
        string[] icons = ["\uE80F", "\uE9D2", "\uE71B", "\uE756"];
        for (int i = 0; i < views.Length; i++)
        {
            int index = i;
            views[i].HorizontalContentAlignment = HorizontalAlignment.Stretch;
            views[i].VerticalContentAlignment = VerticalAlignment.Stretch;
            AddPage(titles[i], icons[i], views[i], () => ShowViewAsync(index), commands);
        }
        AddAccelerator(VirtualKey.O, VirtualKeyModifiers.Control, async () => await GuardAsync(OpenInventoryAsync));
        AddAccelerator(VirtualKey.F, VirtualKeyModifiers.Control, () =>
        {
            if (snapshot == null || busy) return;
            if (activeView > 1) GoTo(0);
            var search = panes[activeView].Search;
            search.Focus(FocusState.Keyboard);
            search.SelectAll();
        });
        AddAccelerator(VirtualKey.S, VirtualKeyModifiers.Control, () =>
        {
            if (activeView < 2 && snapshot != null && export.IsEnabled) exportReview.ShowAt(export);
        });
        AddAccelerator(VirtualKey.Enter, VirtualKeyModifiers.Control, async () =>
        {
            if (busy) return;
            if (activeView == 2) await GuardAsync(() => InspectPathAsync(0));
            if (activeView == 3) await GuardAsync(PrepareQueryAsync);
        });
    }

    private static TextBlock Note(string text)
    {
        var description = Caption(text);
        description.TextWrapping = TextWrapping.Wrap;
        description.VerticalAlignment = VerticalAlignment.Center;
        return description;
    }

    private static Grid WithAction(FrameworkElement content, FrameworkElement action)
    {
        var grid = RustyUi.Cells((content, 1), (action, 1));
        grid.ColumnDefinitions[1].Width = GridLength.Auto;
        return grid;
    }

    private static Grid ResourceColumns(FrameworkElement resource, FrameworkElement location, FrameworkElement tags)
    {
        var columns = RustyUi.Cells((resource, 1.65), (location, 1.18), (tags, .6));
        columns.ColumnDefinitions[2].MinWidth = 62;
        columns.ColumnDefinitions[2].MaxWidth = 92;
        return columns;
    }

    private static Border TableHeader(Grid titles)
    {
        var header = RustyUi.Inset(titles);
        header.Padding = new(12, 6, 14, 6);
        return header;
    }

    private static Grid WithHeader(FrameworkElement header, FrameworkElement content)
    {
        var grid = new Grid { RowSpacing = 5 };
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new());
        Grid.SetRow(content, 1);
        grid.Children.Add(header);
        grid.Children.Add(content);
        return grid;
    }

    private static Grid WithFooter(FrameworkElement content, FrameworkElement footer)
    {
        var grid = new Grid { RowSpacing = 8 };
        grid.RowDefinitions.Add(new());
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Grid.SetRow(footer, 1);
        grid.Children.Add(content);
        grid.Children.Add(footer);
        return grid;
    }

    private Grid Pager(int page, int count, Func<int, Task> go)
    {
        var prev = ActionButton("Previous", () => go(page - 1));
        var next = ActionButton("Next", () => go(page + 1));
        prev.IsEnabled = page > 0;
        next.IsEnabled = page + 1 < count;
        var text = Caption($"Page {page + 1:N0} of {count:N0}");
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.VerticalAlignment = VerticalAlignment.Center;
        var pager = Row(prev, text, next);
        pager.Visibility = ShowIf(count > 1);
        return pager;
    }

    private async Task<T> ReadAsync<T>(object request) where T : class =>
        (await CallAsync(request)).Deserialize<T>(InventoryJson) ?? throw new InvalidDataException("The inventory response was empty.");

    private async Task RunAsync(Func<Task> operation, bool filtering = false)
    {
        if (busy) return;
        busy = progress.IsActive = true;
        if (!filtering) foreach (var view in views) view.IsEnabled = false;
        UpdateMatchActions();
        fileActions.IsHitTestVisible = false;
        try { await operation(); }
        finally
        {
            busy = progress.IsActive = false;
            fileActions.IsHitTestVisible = true;
            if (!filtering) foreach (var view in views) view.IsEnabled = true;
            UpdateMatchActions();
        }
    }

    private async Task<bool> CanClearAsync(string title, string accept) =>
        snapshot is not { } source || (source.Query.Length == 0 && !source.Untagged && source.Scope == null && panes[0].Search.Text.Length == 0 && !PendingFilters)
        || await ConfirmAsync(title, "The filter and selection will be cleared from memory. No source files will change.", accept);

    private async Task OpenInventoryAsync()
    {
        if (!busy && await OpenFileAsync(".json") is string path) await ReviewInventoryAsync([path]);
    }

    private Task ReviewInventoryAsync(string[] paths)
    {
        if (busy) throw new InvalidOperationException("Finish the current inventory operation first.");
        if (paths.Length != 1) throw new ArgumentException("Choose one inventory JSON file.");
        return RunAsync(async () =>
        {
            if (!await CanClearAsync("Replace the filtered inventory?", "Replace")) return;
            var opened = await ReadAsync<Snapshot>(new { op = "open", paths });
            exportName = "Inventory selection";
            await PresentAsync(opened);
        });
    }

    private Task CloseInventoryAsync() => RunAsync(async () =>
    {
        if (snapshot is not { } source || !await CanClearAsync("Close the filtered inventory?", "Close file")) return;
        await CallAsync(new { op = "close", revision = source.Revision });
        await PresentAsync(null);
    });

    private Task GoPageAsync(int page) => RunAsync(async () =>
    {
        if (snapshot is not { } source || PendingFilters) return;
        await PresentAsync(await ReadAsync<Snapshot>(new { op = "list", revision = source.Revision, page }));
    });

    private async Task PresentAsync(Snapshot? current, int? ordinal = null, bool filtering = false, bool showInventory = true)
    {
        snapshot = current;
        selected = current?.Rows.FirstOrDefault(row => row.Ordinal == ordinal) ?? current?.Rows.FirstOrDefault();
        fileActions.Visibility = ShowIf(current != null);
        exportReview.Hide();
        exportReview.Content = null;
        if (!filtering)
        {
            filterDelay.Stop();
            SetFilterInputs(current?.Query ?? "", current?.Untagged == true);
        }
        foreach (var pane in panes) pane.Status.Children.Clear();
        listPager.Children.Clear();
        empty.Children.Clear();
        details.Content = null;
        groupResults.Content = null;
        if (current == null) views[0].Content = views[1].Content = null;
        inspectionVersion++;
        ResetInspectionOutput();
        useSelected.Visibility = ShowIf(selected != null);
        updating = true;
        try
        {
            resources.Items.Clear();
            if (current != null) BuildInventory(current);
        }
        finally { updating = false; }
        if (showInventory && activeView != 0) GoTo(0);
        else await ShowViewAsync(activeView);
        if (current != null && selected != null) await ShowDetailsAsync(current, selected);
    }

    private Task ShowViewAsync(int index)
    {
        activeView = index;
        if (index == 2)
        {
            if (idOutput.Content == null && resourcePath.Text.Length > 0) return InspectPathAsync(inspectionDepth);
        }
        else if (index == 3)
        {
            if (queryOutput.Content == null && subscription.Text.Length > 0) return PrepareQueryAsync();
        }
        else if (snapshot is not { } source)
        {
            var prompt = index == 0
                ? RustyUi.Empty("\uE8B7", "Review a saved inventory", "Open or drop one UTF-8 JSON array, Resource Graph data page or ARM value page. Files can contain up to 25,000 resources and 16 MiB.")
                : RustyUi.Empty("\uE9D2", "Group a saved inventory", "Open a local inventory to compare resource counts and shares by type, region, group name or subscription.");
            views[index].Content = new ScrollViewer { Content = new StackPanel { Spacing = 12, Children =
            {
                prompt,
                RustyUi.Toolbar(ActionButton("Choose inventory…", OpenInventoryAsync, true),
                    ActionButton("Inspect ID", () => { GoTo(2); return Task.CompletedTask; }),
                    ActionButton("Prepare query", () => { GoTo(3); return Task.CompletedTask; })),
                Note("The inventory stays in memory until you close or replace it. No sign-in, cloud queries or automatic downloads.")
            }} };
        }
        else
        {
            if (!ReferenceEquals(views[index].Content, panes[index].Body)) views[index].Content = panes[index].Body;
            if (index == 1) return ShowGroupsAsync(source, 0);
        }
        return Task.CompletedTask;
    }

    private static string Display(string value) => value.Length == 0 ? "Not specified" : value;

    private static Border EmptyMatches(Snapshot source) => source.Total == 0
        ? RustyUi.Empty("\uE8A5", "Empty inventory", "Choose another file containing resource IDs.")
        : RustyUi.Empty("\uE721", "No matching resources", "Try a shorter search or reset the filters to see the full inventory.");

    private static string Selection(Snapshot source)
    {
        var segments = new List<string> { source.File };
        if (source.Partial) segments.Add("Partial export");
        if (source.Untagged) segments.Add("Untagged only");
        if (source.Query.Length > 0) segments.Add($"Search: {source.Query}");
        if (source.Scope is { } scope) segments.Add($"{scope.Dimension}: {Display(scope.Value)}");
        return string.Join("  ·  ", segments);
    }

    private void BuildInventory(Snapshot source)
    {
        foreach (var pane in panes) pane.Status.Children.Add(FilterSummary(source));
        results.Children[0].Visibility = ShowIf(source.Rows.Length != 0);
        empty.Visibility = ShowIf(source.Rows.Length == 0);
        if (source.Rows.Length == 0)
        {
            empty.Children.Add(EmptyMatches(source));
            return;
        }
        foreach (var entry in source.Rows)
        {
            var name = RustyUi.Cell(entry.Name);
            name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            var resource = new StackPanel { Spacing = 2, Children = { name, RustyUi.Cell(entry.Kind.Split('/')[^1], muted: true) } };
            var location = new StackPanel { Spacing = 2, Children =
            {
                RustyUi.Cell(Display(entry.Region)), RustyUi.Cell(Display(entry.Group), muted: true)
            }};
            var tags = RustyUi.Cell(entry.Tags == 0 ? "Untagged" : $"{entry.Tags:N0}", numeric: true, muted: entry.Tags == 0);
            var item = ResourceColumns(resource, location, tags);
            item.Tag = entry;
            string label = $"{entry.Name} · {entry.Kind} · Region: {Display(entry.Region)} · Group: {Display(entry.Group)} · Tags: {entry.Tags:N0}";
            AutomationProperties.SetName(item, label);
            ToolTipService.SetToolTip(item, new TextBlock { Text = entry.Id, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 });
            resources.Items.Add(item);
        }
        resources.SelectedIndex = Math.Max(0, Array.FindIndex(source.Rows, row => row == selected));
        resources.ScrollIntoView(resources.SelectedItem);
        listPager.Visibility = ShowIf(source.Pages > 1);
        listPager.Children.Add(Pager(source.Page, source.Pages, GoPageAsync));
    }

    private void BuildExportReview()
    {
        if (busy || PendingFilters || snapshot is not { Matches: > 0 } source) return;
        var name = new TextBox { Header = "New file name", Text = exportName, MaxLength = 120, IsSpellCheckEnabled = false };
        name.TextChanged += (_, _) => exportName = name.Text;
        var selection = Note(Selection(source));
        selection.IsTextSelectionEnabled = true;
        var extension = Note(".json");
        extension.VerticalAlignment = VerticalAlignment.Bottom;
        extension.Margin = new(0, 0, 0, 8);
        var form = new StackPanel { MaxWidth = 310, Spacing = 10, Children =
        {
            Heading($"Export {source.Matches:N0} matches"),
            RustyUi.Inset(new ScrollViewer { Content = selection, MaxHeight = 104 }),
            Note("Creates a new JSON array with IDs, derived fields, locations and tags. This is not a backup. Select a private, local folder."),
            WithAction(name, extension),
            ActionButton("Choose folder…", () => ExportAsync(source, name.Text), true)
        }};
        exportReview.Content = new ScrollViewer { Content = form, MaxHeight = Math.Clamp(Root.ActualHeight - 136, 210, 465) };
    }

    private Task ExportAsync(Snapshot source, string name) => RunAsync(async () =>
    {
        name = name.Trim();
        if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) name = name[..^5];
        if (name.Length == 0 || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Enter a valid file name without a folder.");
        exportReview.Hide();
        if (await OpenFolderAsync() is not string folder) return;
        string path = Path.Combine(folder, name + ".json");
        int count = (await CallAsync(new { op = "export", revision = source.Revision, path })).GetInt32();
        Notify($"Created {Path.GetFileName(path)} with {count:N0} resources.", InfoBarSeverity.Success);
    });
}
