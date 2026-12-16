using System.IO;
using System.Windows;
using System.Windows.Controls;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

public partial class FindPages : Window
{
    private PageMatch[] results = [], visible = [];
    private MatchState? filter;
    internal PageMatch[] Selection => results.Where(r => r.Ready && r.Selected).ToArray();

    internal FindPages(Window? owner, PageDiscovery scan)
    {
        InitializeComponent();
        Owner = owner;
        FunctionName.Text = "FUNCTION    /    " + scan.Function;
        Search.TextChanged += (_, _) => Refresh();
        Pages.SelectionChanged += (_, _) => Inspect();
        Import.Click += (_, _) => DialogResult = true;
        SelectReady.Click += (_, _) =>
        {
            bool select = visible.Any(r => r.Ready && !r.Selected);
            foreach (var row in visible.Where(r => r.Ready)) row.Selected = select;
            Pages.Items.Refresh();
            UpdateCount();
        };
        Search.IsEnabled = false;
        var stop = new CancellationTokenSource();
        Closed += (_, _) => { stop.Cancel(); stop.Dispose(); };
        Loaded += async (_, _) =>
        {
            var token = stop.Token;
            try
            {
                var matches = await Task.Run(() => scan.Scan(token), token);
                if (token.IsCancellationRequested) return;
                ShowResults(matches);
                Search.Focus();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or ArgumentException)
            {
                Search.IsEnabled = false;
                Empty.Text = "Scan unavailable";
                Hint.Foreground = Ink("FF989E");
                Hint.Text = ex.Message;
            }
        };
    }

    internal void ShowResults(PageMatch[] matches)
    {
        results = matches;
        Search.IsEnabled = true;
        Counter.Text = $"{results.Count(r => r.Ready)} ready   ·   {results.Length} checked";
        Empty.Text = "No matching entries";
        void Tab(MatchState? state, string title, int count)
        {
            var tab = new Button { Content = $"{title}   {count}", Tag = state, Margin = new(0, 0, 5, 0) };
            tab.Click += (_, _) => { filter = state; Refresh(); };
            Filters.Children.Add(tab);
        }
        Tab(null, "All", results.Length);
        foreach (var group in results.GroupBy(r => r.State))
            Tab(group.Key, group.First().Status, group.Count());
        Refresh();
    }

    private void Refresh()
    {
        foreach (Button b in Filters.Children)
        {
            bool active = Equals(b.Tag, filter);
            b.Background = Ink(active ? "25413F" : "222A36");
            b.Foreground = Ink(active ? "79F1D1" : "CCD6E4");
        }
        string query = Search.Text.Trim();
        Placeholder.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        visible = results.Where(r => (filter == null || r.State == filter) &&
            (r.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             r.Detail.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        Empty.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Pages.ItemsSource = visible;
        Pages.SelectedIndex = visible.Length == 0 ? -1 : 0;
        if (visible.Length > 0) Pages.ScrollIntoView(visible[0]);
        Inspect();
        UpdateCount();
    }

    private void SelectPage(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        var row = (PageMatch)box.DataContext;
        row.Selected = box.IsChecked == true;
        Pages.SelectedItem = row;
        UpdateCount();
    }

    private void UpdateCount()
    {
        int count = Selection.Length;
        int hidden = count - visible.Count(r => r.Selected);
        SelectReady.IsEnabled = visible.Any(r => r.Ready);
        SelectReady.Content = SelectReady.IsEnabled && !visible.Any(r => r.Ready && !r.Selected)
            ? "Clear visible" : "Select ready";
        Import.IsEnabled = count > 0;
        Import.Content = count > 0 ? $"Import selected ({count})" : "Import selected";
        Hint.Text = hidden > 0 ? $"{hidden} selected outside this filter. Clear filters to review all selections."
            : "Import adds checked instances to the draft. Review them before applying changes.";
    }

    private void Inspect()
    {
        var row = Pages.SelectedItem as PageMatch;
        PageTitle.Text = row?.Title ?? "";
        Status.Foreground = Ink(row?.Color.TrimStart('#') ?? "ADBCD0");
        Status.Text = row?.Ready == true ? "READY    /    CONFIG SETTINGS" : row?.Status.ToUpperInvariant() ?? "";
        Detail.Text = row?.Detail ?? "";
    }
}
