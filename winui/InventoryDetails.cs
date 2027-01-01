using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private sealed record Metadata(string Id, string Type, string ResourceGroup, string SubscriptionId,
        string Location, Dictionary<string, string> Tags);
    private sealed record Identity(string Id, string Name, string Kind, string Provider, string Group,
        string Subscription, string Parent, bool? InFile, int Depth, int? Ordinal, int? Page);
    private sealed record Group(string Value, int Count, double Percent);
    private sealed record Breakdown(int Count, int Page, int Pages, Group[] Rows);
    private string grouping = "Type";
    private int groupsVersion, inspectionVersion;

    private Task CopyLocalAsync(string value, string message = "Copied the selected value.")
    {
        if (value.Contains('\0')) throw new ArgumentException("The clipboard cannot store a NUL character.");
        var data = new DataPackage();
        data.SetText(value);
        if (!Clipboard.SetContentWithOptions(data, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false }))
            throw new InvalidOperationException("Clipboard unavailable. Try copying again.");
        Notify(message, InfoBarSeverity.Success);
        return Task.CompletedTask;
    }

    private Grid Field(string label, string value)
    {
        var text = new TextBlock
        {
            Text = value.Length == 0 ? "(empty)" : value.Replace('\0', '␀'), TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        var key = Note(label.Replace('\0', '␀'));
        key.IsTextSelectionEnabled = true;
        var field = new StackPanel { Spacing = 3, Children = { key, text } };
        var copy = IconButton("\uE8C8", $"Copy {key.Text}");
        copy.VerticalAlignment = VerticalAlignment.Top;
        copy.IsEnabled = value.Length > 0;
        copy.Click += async (_, _) => await GuardAsync(() => CopyLocalAsync(value));
        return WithAction(field, copy);
    }

    private async Task ShowDetailsAsync(Snapshot source, Entry row)
    {
        details.Content = Caption("Reading local metadata…");
        var item = await ReadAsync<Metadata>(new { op = "detail", revision = source.Revision, ordinal = row.Ordinal });
        if (snapshot != source || selected != row) return;
        var name = Heading(row.Name);
        name.TextWrapping = TextWrapping.Wrap;
        name.IsTextSelectionEnabled = true;
        var content = new StackPanel { Spacing = 12, Children =
        {
            WithAction(name, ActionButton("Inspect ID", () => UseInventoryIdAsync(item.Id), true)),
            Field("Type", item.Type)
        }};
        var placement = new List<FrameworkElement>();
        if (item.Location.Length != 0) placement.Add(Field("Location", item.Location));
        if (item.ResourceGroup.Length != 0) placement.Add(Field("Resource group", item.ResourceGroup));
        if (placement.Count != 0) content.Children.Add(RustyUi.Tiles(placement, 175, 2));
        if (item.SubscriptionId.Length != 0) content.Children.Add(Field("Subscription", item.SubscriptionId));
        content.Children.Add(Field("Resource ID", item.Id));
        content.Children.Add(WithAction(Heading("Tags"), RustyUi.Badge($"{item.Tags.Count:N0}")));
        content.Children.Add(item.Tags.Count == 0
            ? Note("No tags recorded in this file.")
            : RustyUi.Tiles(item.Tags.Select(tag => Field(tag.Key, tag.Value)), 220, 2));
        details.Content = Card(content);
        details.ChangeView(null, 0, null, true);
    }

    private static Grid GroupColumns(FrameworkElement name, FrameworkElement count, FrameworkElement share, FrameworkElement arrow)
    {
        var columns = RustyUi.Cells((name, 3), (count, .7), (share, 1.65));
        columns.ColumnDefinitions[1].MinWidth = 68;
        columns.ColumnDefinitions[1].MaxWidth = 100;
        columns.ColumnDefinitions[2].MinWidth = 120;
        return WithAction(columns, arrow);
    }

    private async Task ShowGroupsAsync(Snapshot source, int page)
    {
        int version = ++groupsVersion;
        string dimension = grouping;
        groupResults.Content = Caption("Counting the current selection…");
        var totals = await ReadAsync<Breakdown>(new { op = "breakdown", revision = source.Revision, dimension, page });
        if (version != groupsVersion || snapshot != source) return;
        var select = new ComboBox
        {
            Width = 165, ItemsSource = new[] { "Type", "Region", "Group name", "Subscription" }, SelectedItem = dimension
        };
        AutomationProperties.SetName(select, "Break down matching resources by");
        select.SelectionChanged += async (_, _) =>
        {
            if (select.SelectedItem is not string value || value == grouping) return;
            grouping = value;
            await GuardAsync(() => ShowGroupsAsync(source, 0));
        };
        var controls = RustyUi.Toolbar(Note("Group by"), select, RustyUi.Badge($"{totals.Count:N0} groups"));
        if (totals.Count == 0)
        {
            groupResults.Content = WithHeader(controls, EmptyMatches(source));
            return;
        }
        string hint = "Select a group to filter the inventory. This replaces any previous group and keeps search and tag filters.";
        if (dimension == "Group name") hint += " Equal names across subscriptions are combined.";
        var intro = RustyUi.Pair(controls, Note(hint), 715, .92);
        var titles = TableHeader(GroupColumns(RustyUi.Cell(dimension, muted: true),
            RustyUi.Cell("Resources", numeric: true, muted: true),
            RustyUi.Cell("Share of matches", numeric: true, muted: true), new Grid { Width = 12 }));
        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, ItemContainerStyle = StyleFor("ResultItem")
        };
        AutomationProperties.SetName(list, $"Resource counts by {dimension}");
        foreach (var group in totals.Rows)
        {
            string label = Display(group.Value);
            var bar = new ProgressBar { Value = group.Percent, Minimum = 0, Maximum = 100, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(bar, $"Share of matching resources in {label}");
            var fraction = WithAction(bar, RustyUi.Cell($"{group.Percent:N1}%", numeric: true));
            fraction.ColumnDefinitions[1].MinWidth = 60;
            var cells = GroupColumns(RustyUi.Cell(label), RustyUi.Cell($"{group.Count:N0}", numeric: true), fraction,
                new FontIcon { Glyph = "\uE76C", FontSize = 12, Width = 12 });
            cells.Tag = group;
            AutomationProperties.SetName(cells, $"{label} · {group.Count:N0} resources · {group.Percent:N1}%. Show these resources.");
            list.Items.Add(cells);
        }
        list.ItemClick += async (_, e) =>
        {
            if (snapshot == source && e.ClickedItem is FrameworkElement { Tag: Group group })
                await GuardAsync(() => FilterAsync(new Scope(dimension, group.Value), showInventory: true));
        };
        var pager = Pager(totals.Page, totals.Pages, target => ShowGroupsAsync(source, target));
        groupResults.Content = WithHeader(intro, WithFooter(WithHeader(titles, list), pager));
    }
}
