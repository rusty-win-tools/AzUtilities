using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private readonly TextBox resourcePath = new()
    {
        Header = "Azure resource path", AcceptsReturn = true, MinHeight = 142, MaxHeight = 246,
        PlaceholderText = "/subscriptions/…/resourceGroups/…/providers/…", TextWrapping = TextWrapping.Wrap,
        IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, FontFamily = new FontFamily("Cascadia Mono, Consolas")
    };
    private readonly Button useSelected = new() { Content = "Use inventory selection", Visibility = Visibility.Collapsed };
    private readonly TextBox subscription = new()
    {
        Header = "Subscription ID", AcceptsReturn = true, MinHeight = 64, MaxHeight = 110, TextWrapping = TextWrapping.Wrap,
        PlaceholderText = "00000000-0000-0000-0000-000000000000",
        IsSpellCheckEnabled = false, IsTextPredictionEnabled = false
    };
    private readonly NumberBox pageSize = new()
    {
        Header = "Rows per page", Minimum = 1, Maximum = 1000, Value = 1000,
        SmallChange = 1, LargeChange = 50, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        Width = 180, HorizontalAlignment = HorizontalAlignment.Left
    };
    private readonly ContentControl idOutput = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ContentControl queryOutput = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly DispatcherTimer inspectDelay = new() { Interval = TimeSpan.FromMilliseconds(310) };
    private readonly DispatcherTimer queryDelay = new() { Interval = TimeSpan.FromMilliseconds(310) };
    private int inspectionDepth, queryVersion;

    private static ScrollViewer ToolWorkspace(FrameworkElement editor, ContentControl output)
    {
        editor.VerticalAlignment = output.VerticalAlignment = VerticalAlignment.Top;
        return new ScrollViewer
        {
            Padding = new(0, 0, 8, 10),
            Content = RustyUi.Pair(editor, output, 735, .88)
        };
    }

    private void ResetInspectionOutput()
    {
        idOutput.Content = string.IsNullOrWhiteSpace(resourcePath.Text)
            ? RustyUi.Empty("\uE71B", "Inspect a resource path", "Paste an ID or use a selected resource to find its components, follow parent IDs and check for a match in the open file.")
            : null;
    }

    private void InstallInventoryDrop()
    {
        Root.AllowDrop = true;
        Root.DragOver += (_, args) =>
        {
            if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            args.AcceptedOperation = busy || hostDialog ? DataPackageOperation.None : DataPackageOperation.Copy;
            args.Handled = true;
        };
        Root.Drop += async (_, args) =>
        {
            if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            args.Handled = true;
            if (busy || hostDialog) return;
            string[]? paths = null;
            var deferral = args.GetDeferral();
            try
            {
                await GuardAsync(async () =>
                {
                    var items = await args.DataView.GetStorageItemsAsync();
                    if (items.Count != 1) throw new ArgumentException("Drop one local inventory JSON file at a time.");
                    paths = items.Select(item => item.Path).ToArray();
                });
            }
            finally { deferral.Complete(); }
            if (paths != null) await GuardAsync(() => ReviewInventoryAsync(paths));
        };
    }

    private void BuildOfflineTools()
    {
        ScrollViewer.SetVerticalScrollBarVisibility(resourcePath, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(subscription, ScrollBarVisibility.Auto);
        resourcePath.BeforeTextChanging += (_, args) =>
        {
            if (args.NewText.Length <= 4096 && !args.NewText.Contains('\0')) return;
            args.Cancel = true;
            Notify("Paste one resource ID without NUL characters, not a full response.", InfoBarSeverity.Warning);
        };
        resourcePath.TextChanging += (_, _) =>
        {
            inspectDelay.Stop();
            inspectionVersion++;
            inspectionDepth = 0;
            ResetInspectionOutput();
            if (activeView == 2 && resourcePath.Text.Trim().Length > 0) inspectDelay.Start();
        };
        inspectDelay.Tick += async (_, _) =>
        {
            inspectDelay.Stop();
            if (activeView == 2 && !busy) await GuardAsync(() => InspectPathAsync(0));
        };
        useSelected.Click += async (_, _) => await GuardAsync(async () =>
        {
            if (snapshot is not { } source || selected is not { } row) return;
            var item = await ReadAsync<Identity>(new { op = "inspect", revision = source.Revision, ordinal = row.Ordinal });
            if (snapshot == source && selected == row) await UseInventoryIdAsync(item.Id);
        });
        var clearId = ActionButton("Clear", async () =>
        {
            if (resourcePath.Text.Length > 0 && await ConfirmAsync("Clear this resource ID?", "The inventory and query will not change.", "Clear"))
                resourcePath.Text = "";
        });
        var inspect = ActionButton("Inspect", () => InspectPathAsync(0), true);
        ToolTipService.SetToolTip(inspect, "Check the ID structure (Ctrl+Enter)");
        var pathCard = Card(new StackPanel { Spacing = 12, Children =
        {
            resourcePath,
            Note("Enter one ID, not a portal URL (up to 2,048 UTF-8 bytes). Only the structure is checked, never permissions or live status."),
            RustyUi.Toolbar(inspect, useSelected, clearId)
        }});
        ResetInspectionOutput();
        views[2].Content = ToolWorkspace(pathCard, idOutput);

        void ResetCommand()
        {
            queryDelay.Stop();
            queryVersion++;
            queryOutput.Content = string.IsNullOrWhiteSpace(subscription.Text)
                ? RustyUi.Empty("\uE756", "No command prepared", "Enter a subscription GUID or use one from Resource ID. Review the generated Azure CLI command here before copying it.")
                : null;
            if (activeView == 3 && subscription.Text.Trim().Length > 0) queryDelay.Start();
        }
        subscription.BeforeTextChanging += (_, args) =>
        {
            if (args.NewText.Length <= 256 && !args.NewText.Contains('\0')) return;
            args.Cancel = true;
            Notify("Enter one subscription GUID.", InfoBarSeverity.Warning);
        };
        subscription.TextChanging += (_, _) => ResetCommand();
        pageSize.ValueChanged += (_, _) => ResetCommand();
        queryDelay.Tick += async (_, _) =>
        {
            queryDelay.Stop();
            if (activeView == 3) await GuardAsync(PrepareQueryAsync);
        };
        var clearQuery = ActionButton("Clear", async () =>
        {
            if (subscription.Text.Length != 0 && !await ConfirmAsync("Clear this query?", "The resource ID and inventory will not change.", "Clear")) return;
            subscription.Text = "";
            pageSize.Value = 1000;
            ResetCommand();
        });
        var prepare = ActionButton("Prepare command", PrepareQueryAsync, true);
        ToolTipService.SetToolTip(prepare, "Prepare a read-only command (Ctrl+Enter)");
        var inputs = new StackPanel { Spacing = 12, Children =
        {
            Card(new StackPanel { Spacing = 12, Children =
            {
                RustyUi.Toolbar(Heading("Azure Resource Graph"), RustyUi.Badge("Copy only")),
                RustyUi.Pair(subscription, pageSize, 535, 1.8),
                Note("Read-only query for 1–1,000 rows in one subscription. The app never signs in or runs a command."),
                RustyUi.Toolbar(prepare, clearQuery)
            }}),
            RustyUi.Inset(new StackPanel { Spacing = 8, Children =
            {
                Heading("Review a saved response"),
                Note("Open the full UTF-8 JSON response, not just the data array, to detect more pages. Counts cover only the file you open."),
                ActionButton("Open saved JSON…", OpenInventoryAsync)
            }})
        }};
        ResetCommand();
        views[3].Content = ToolWorkspace(inputs, queryOutput);
    }

    private async Task UseInventoryIdAsync(string id)
    {
        if (resourcePath.Text.Length > 0 && id != resourcePath.Text &&
            !await ConfirmAsync("Replace this resource ID?", "Use the selected inventory ID instead of your current input?", "Replace")) return;
        resourcePath.Text = id;
        inspectionDepth = 0;
        idOutput.Content = null;
        if (activeView == 2) await InspectPathAsync(0);
        else GoTo(2);
    }

    private async Task InspectPathAsync(int depth)
    {
        inspectDelay.Stop();
        int version = ++inspectionVersion;
        string path = resourcePath.Text;
        var source = snapshot;
        if (path.Trim().Length == 0)
        {
            ResetInspectionOutput();
            return;
        }
        Identity id;
        try { id = await ReadAsync<Identity>(new { op = "parseId", id = path, depth }); }
        catch (PreviewException error) when (!error.Disconnected)
        {
            if (version == inspectionVersion)
                idOutput.Content = new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning, Message = error.Message };
            return;
        }
        if (version != inspectionVersion || source != snapshot || path != resourcePath.Text) return;
        inspectionDepth = id.Depth;
        string status = id.InFile switch
        {
            true when id.Ordinal == null => "Listed outside the current filters",
            true => "Listed in the open inventory",
            false => "Not listed in the open inventory",
            null => "No inventory open"
        };
        var fields = new StackPanel { Spacing = 10, Children =
        {
            Heading(depth == 0 ? "Components" : $"Parent level {depth:N0}"), Note(status)
        }};
        var controls = RustyUi.Toolbar();
        if (depth > 0) controls.Children.Add(ActionButton("Back to child", () => InspectPathAsync(depth - 1)));
        if (id.Parent.Length != 0) controls.Children.Add(ActionButton("Inspect parent", () => InspectPathAsync(depth + 1), true));
        if (id.Ordinal is int ordinal && id.Page is int page && source != null)
        {
            controls.Children.Add(ActionButton("Show in inventory", () => RunAsync(async () =>
            {
                if (source != snapshot || PendingFilters) return;
                var target = await ReadAsync<Snapshot>(new { op = "list", revision = source.Revision, page });
                await PresentAsync(target, ordinal);
            })));
        }
        if (controls.Children.Count != 0) fields.Children.Add(controls);
        var components = new List<FrameworkElement> { Field("Name", id.Name), Field("Type", id.Kind) };
        if (id.Provider.Length != 0) components.Add(Field("Provider", id.Provider));
        if (id.Group.Length != 0) components.Add(Field("Resource group", id.Group));
        fields.Children.Add(RustyUi.Tiles(components, 210, 2));
        if (id.Subscription.Length != 0)
        {
            fields.Children.Add(Field("Subscription", id.Subscription));
            fields.Children.Add(ActionButton("Use subscription in query", async () =>
            {
                if (subscription.Text.Length > 0 && subscription.Text != id.Subscription &&
                    !await ConfirmAsync("Replace the query subscription?", "The previous command preview will be cleared.", "Replace")) return;
                subscription.Text = id.Subscription;
                GoTo(3);
            }));
        }
        fields.Children.Add(Field("Full ID", id.Id));
        if (id.Parent.Length != 0) fields.Children.Add(Field("Parent", id.Parent));
        idOutput.Content = Card(fields);
    }

    private async Task PrepareQueryAsync()
    {
        queryDelay.Stop();
        int version = ++queryVersion;
        void InvalidInput(string message)
        {
            if (version == queryVersion)
                queryOutput.Content = new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning, Message = message };
        }
        double count = pageSize.Value;
        if (!double.IsFinite(count) || count != Math.Truncate(count) || count is < 1 or > 1000)
        {
            InvalidInput("Choose a whole page size from 1 to 1,000.");
            return;
        }
        string command;
        try
        {
            var response = await CallAsync(new { op = "query", subscription = subscription.Text, limit = (int)count });
            command = response.GetString() ?? throw new InvalidDataException("No command was returned.");
        }
        catch (PreviewException error) when (!error.Disconnected)
        {
            InvalidInput(error.Message);
            return;
        }
        if (version != queryVersion) return;
        var preview = new TextBlock
        {
            Text = command, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas")
        };
        AutomationProperties.SetName(preview, "Command preview. Not executed.");
        var copy = ActionButton("Copy command", () => CopyLocalAsync(command, "Copied the query. Nothing was run."), true);
        queryOutput.Content = Card(new StackPanel { Spacing = 12, Children =
        {
            WithAction(Heading("Command preview"), copy),
            RustyUi.Inset(preview),
            Note("Review the subscription and page size before using the command outside this app. A single page may not include the whole inventory.")
        }});
    }

    partial void OnPreviewClosed()
    {
        inspectDelay.Stop();
        queryDelay.Stop();
        filterDelay.Stop();
    }
}
