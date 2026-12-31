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
        var key = Note(label);
        var field = new StackPanel { Spacing = 3, Children = { key, text } };
        var copy = IconButton("\uE8C8", $"Copy {label}");
        copy.IsEnabled = value.Length > 0;
        copy.Click += async (_, _) => await GuardAsync(() => CopyLocalAsync(value));
        return Row(new Grid(), field, copy);
    }

    private async Task ShowDetailsAsync(Snapshot source, Entry row)
    {
        details.Content = Caption("Reading local metadata…");
        var item = await ReadAsync<Metadata>(new { op = "detail", revision = source.Revision, ordinal = row.Ordinal });
        if (snapshot != source || selected != row) return;
        var name = Heading(row.Name);
        name.TextWrapping = TextWrapping.Wrap;
        var content = new StackPanel { Spacing = 12, Children =
        {
            name, ActionButton("Inspect resource ID", () => UseInventoryIdAsync(item.Id), true),
            Field("Type", item.Type)
        }};
        if (item.Location.Length != 0) content.Children.Add(Field("Location", item.Location));
        if (item.ResourceGroup.Length != 0) content.Children.Add(Field("Resource group", item.ResourceGroup));
        if (item.SubscriptionId.Length != 0) content.Children.Add(Field("Subscription", item.SubscriptionId));
        content.Children.Add(Field("Resource ID", item.Id));
        content.Children.Add(Heading($"Tags ({item.Tags.Count:N0})"));
        if (item.Tags.Count == 0) content.Children.Add(Note("No tags recorded in this file."));
        foreach (var (key, value) in item.Tags) content.Children.Add(Field(key, value));
        details.Content = Card(content);
        details.ChangeView(null, 0, null, true);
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
        var header = Line(select, Label($"{totals.Count:N0} groups  ·  {source.Matches:N0} resources"));
        var intro = new StackPanel { Spacing = 6, Children =
        {
            header, Note("Select a row to filter the inventory. This replaces any previous group, keeping search and tag filters.")
        }};
        if (dimension == "Group name") intro.Children.Add(Note("Equal group names across subscriptions are combined."));
        var list = new ListView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true };
        AutomationProperties.SetName(list, $"Resource counts by {dimension}");
        if (totals.Count == 0) list.Header = Note("No matching resources. Reset the filters or open a different file.");
        foreach (var group in totals.Rows)
        {
            string label = Display(group.Value);
            string total = $"{group.Count:N0}  ·  {group.Percent:N1}%";
            var bar = new ProgressBar { Value = group.Percent, Minimum = 0, Maximum = 100 };
            AutomationProperties.SetName(bar, $"Share of matching resources in {label}");
            var cells = new StackPanel
            {
                Tag = group, Spacing = 5, Padding = new(0, 8, 0, 8),
                Children = { Row(new FontIcon { Glyph = "\uE76C", FontSize = 12 }, Label(label), Caption(total)), bar }
            };
            ToolTipService.SetToolTip(cells, label);
            AutomationProperties.SetName(cells, $"{label} · {total}. Show these resources.");
            list.Items.Add(cells);
        }
        list.ItemClick += async (_, e) =>
        {
            if (snapshot == source && e.ClickedItem is FrameworkElement { Tag: Group group })
                await GuardAsync(() => FilterAsync(new Scope(dimension, group.Value), showInventory: true));
        };
        var panel = new Grid { RowSpacing = 10 };
        panel.RowDefinitions.Add(new() { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new());
        var table = WithFooter(list, Pager(totals.Page, totals.Pages, target => ShowGroupsAsync(source, target)));
        Grid.SetRow(table, 1);
        panel.Children.Add(intro);
        panel.Children.Add(table);
        groupResults.Content = panel;
    }
}
