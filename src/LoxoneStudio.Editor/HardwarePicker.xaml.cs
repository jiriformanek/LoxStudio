using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;
using static LoxoneStudio.Editor.HardwareSelection;

namespace LoxoneStudio.Editor;

public partial class HardwarePicker : Window
{
    internal PickRow? Result => Items.SelectedItem as PickRow;
    private readonly Action refresh;
    private string filter = "All";
    internal string ActiveFilter
    {
        get => filter;
        set { filter = value; refresh(); }
    }

    internal HardwarePicker(Window? owner, string context, string title, IReadOnlyList<PickRow> rows, bool pages = false)
    {
        InitializeComponent();
        Owner = owner;
        Context.Text = context;
        Heading.Text = title;
        refresh = Refresh;
        if (pages)
        {
            Placeholder.Text = "Search Config pages";
            Choose.Content = "Use page";
        }
        else
        {
            foreach (var name in FiltersForChannels)
            {
                var tab = new Button { Content = name, Margin = new(0, 0, 5, 0), Padding = new(12, 6, 12, 6) };
                tab.Click += (_, _) => ActiveFilter = name;
                Filters.Children.Add(tab);
            }
        }
        void Refresh()
        {
            foreach (Button b in Filters.Children)
            {
                bool on = b.Content.ToString() == filter;
                b.Background = Ink(on ? "25413F" : "222A36");
                b.Foreground = Ink(on ? "79F1D1" : "CCD6E4");
            }
            string text = Search.Text.Trim();
            Placeholder.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var subset = Filter(rows, filter, text);
            Counter.Text = $"{subset.Count(r => r.Enabled)} available   /   {subset.Length} shown";
            Empty.Visibility = subset.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Items.ItemsSource = subset;
            Items.SelectedItem = subset.FirstOrDefault(r => r.Enabled && r.Option?.Selected == true);
            if (subset.Length > 0) Items.ScrollIntoView(subset[0]);
            UpdateHint();
        }
        void UpdateHint()
        {
            Choose.IsEnabled = Result?.Enabled == true;
            Hint.Text = Result?.Option switch
            {
                { Channel.Analog: true } => "Analog channel. Use only a 0/1 signal here. RoomLight does not convert values or apply a threshold.",
                { Selected: true } => "Currently bound to this port.",
                { Channel.Input: false } => "Replaces this port’s destination in the export. The original project stays unchanged.",
                _ => pages ? "Changing pages clears the instance’s hardware bindings. Its parameter overrides are retained." :
                    "Select a channel. Occupied outputs cannot be reassigned."
            };
        }
        Items.SelectionChanged += (_, _) => UpdateHint();
        Search.TextChanged += (_, _) => Refresh();
        Search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Down) return;
            Items.SelectedItem = Items.Items.Cast<PickRow>().FirstOrDefault(r => r.Enabled);
            if (Result != null) Items.Focus();
            e.Handled = true;
        };
        Choose.Click += (_, _) => DialogResult = true;
        Items.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject hit &&
                ItemsControl.ContainerFromElement(Items, hit) is ListBoxItem { IsSelected: true, IsEnabled: true })
                DialogResult = true;
        };
        Loaded += (_, _) => Search.Focus();
        Refresh();
    }
}

public partial class MainWindow
{

    private void HardwareFields(PageCall call)
    {
        var source = original!;
        if (call.Anchor == null)
            Btn(Inspector, "Choose Config page", ChoosePage, Mint, "26333C", "\uE7C3").Margin = new(0, 7, 0, 0);
        else Explain("Matched block   ·   " + call.Anchor.Name);
        Heading(Inspector, "Hardware bindings");
        if (source.Index.Pages.Count(p => p.Title == call.Page) != 1)
        {
            Explain("Choose an existing Config page to select inputs and outputs.");
            return;
        }

        void Port(string name, bool input)
        {
            var current = (input ? call.Inputs : call.Outputs).GetValueOrDefault(name);
            var active = source.Hardware.Choices(call.Page, input, current).FirstOrDefault(c => c.Selected);
            var button = Btn(Inspector, "", () => PickHardware(name, input), bg: "232C39",
                tip: active == null ? "Choose hardware" : $"{active.Channel.Title} · {active.Channel.Type}\n{active.Channel.Id}");
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Margin = new(0, 0, 0, 6);
            var panel = new StackPanel();
            var header = new DockPanel();
            var glyph = Label("\uE76C", Gray, 11);
            glyph.FontFamily = new("Segoe MDL2 Assets");
            DockPanel.SetDock(glyph, Dock.Right);
            header.Children.Add(glyph);
            header.Children.Add(Label((input ? "IN    " : "OUT   ") + name, Mint, 12));
            panel.Children.Add(header);
            var caption = Label(active == null ? "Select channel…" : DisplayName(active.Channel), "EFF4FC", 14);
            caption.Margin = new(0, 3, 0, 2);
            panel.Children.Add(caption);
            if (active != null)
                panel.Children.Add(Label($"{active.Channel.Type}   ·   {active.Binding.Pin}" +
                    (active.Channel.Analog ? "   ·   Analog" : $"   ·   {ShortId(active.Channel.Id)}"),
                    active.Channel.Virtual ? "C3ACFF" : Gray, 12));
            else if (current != null) panel.Children.Add(Label("Unresolved  ·  " + current.Type, "FFBF70", 12));
            button.Content = panel;
        }
        foreach (string key in doc.Graph.Inputs.Keys)
            if (call.Inputs.ContainsKey(key) || !PublishedInputs.IsDefault(doc.Graph, key, call.PublishedOverrides)) Port(key, true);
        foreach (string key in doc.Graph.Outputs.Keys) Port(key, false);
    }


    private void ChoosePage()
    {
        Flush();
        var rows = original!.Index.Pages.GroupBy(p => p.Title).Where(g => g.Count() == 1 &&
            !doc.Program.Instances.Where((_, i) => i != page).Any(p => p.Page == g.Key))
            .Select(g => new PickRow(g.Key, "Config page", "", "", g.Key)).ToArray();
        var dialog = new HardwarePicker(this, doc.Active, "Choose a page", rows, true);
        if (dialog.ShowDialog() != true || dialog.Result == null) return;
        var call = doc.Program.Instances[page];
        if (dialog.Result.Name == call.Page) return;
        Edit(() => doc.SetPage(page, call with { Page = dialog.Result.Name, Inputs = [], Outputs = [] }));
    }

    private void PickHardware(string name, bool input)
    {
        Flush();
        var call = doc.Program.Instances[page];
        var rows = Channels(original!, doc.Program, call, name, input);
        var picker = new HardwarePicker(this, $"{doc.Active}    /    Page {call.Page}",
            $"Choose {(input ? "input" : "output")}   ·   {name}", rows);
        if (picker.ShowDialog() != true || picker.Result?.Option is not { Unavailable: null } result) return;
        Edit(() => Apply(original!.Hardware, call, name, input, result));
        Say($"Page {call.Page}   ·   {name}   →   {DisplayName(result.Channel)}   ·   Validate to check native wiring.", Mint);
    }
}
