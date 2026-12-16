using System.IO;
using System.Windows;
using System.Windows.Controls;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

internal sealed class AddPages : Window
{
    internal AddPages(Window owner, InstanceBatch batch)
    {
        Owner = owner;
        Background = Ink("171C24");
        Foreground = Ink("E6EEF9");
        Title = "Add pages";
        Width = 540;
        Height = 580;
        MinHeight = 400;
        MinWidth = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var panel = new DockPanel { Margin = new(20) };
        Content = panel;
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        header.Children.Add(new TextBlock { Text = $"Add pages to {batch.Function}", FontWeight = FontWeights.SemiBold,
            FontSize = 20, TextTrimming = TextTrimming.CharacterEllipsis });
        bool offline = batch.Source == null;
        header.Children.Add(new TextBlock { Foreground = Ink("ADBBD0"), Margin = new(0, 7, 0, 12), TextWrapping = TextWrapping.Wrap,
            Text = offline ? "Type one page title per line. Load a Config project to choose from its existing pages." :
            "Only unmapped pages with unique titles are listed. Hardware bindings start empty." });
        var footer = new DockPanel { Margin = new(0, 14, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(footer);
        var apply = new Button { Content = "Add pages", Background = Ink("69E6C6"), Foreground = Ink("112D28") };
        var cancel = new Button { IsCancel = true, Content = "Cancel", Margin = new(4, 0, 8, 0) };
        foreach (var b in new[] { apply, cancel })
        {
            DockPanel.SetDock(b, Dock.Right);
            footer.Children.Add(b);
        }
        var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        footer.Children.Add(status);
        var text = new TextBox { AcceptsReturn = offline, VerticalScrollBarVisibility = offline ?
            ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled, FontSize = 14 };
        Loaded += (_, _) => text.Focus();
        var rows = new List<(InstanceBatch.Destination Page, CheckBox Box)>();
        if (offline) panel.Children.Add(text);
        else
        {
            header.Children.Add(new TextBlock { Text = "Search pages", Margin = new(0, 0, 0, 4) });
            header.Children.Add(text);
            var list = new StackPanel();
            panel.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Margin = new(0, 10, 0, 0) });
            void Count()
            {
                int selected = rows.Count(r => r.Box.IsChecked == true);
                status.Text = $"{selected} selected   ·   {rows.Count(r => r.Box.Visibility == Visibility.Visible)} shown";
                apply.IsEnabled = selected > 0;
            }
            foreach (var page in batch.AvailablePages)
            {
                var label = new StackPanel { Margin = new(6, 0, 0, 0) };
                label.Children.Add(new TextBlock { Text = page.Title, FontWeight = FontWeights.SemiBold, FontSize = 14 });
                label.Children.Add(new TextBlock { Foreground = Ink("A5B5CC"),
                    Text = $"Inputs  {page.Inputs}     Outputs  {page.Outputs}     Lighting controllers  {page.Controllers}" });
                var box = new CheckBox { Content = label, Foreground = Ink("E2EAF6"), Margin = new(6, 8, 6, 8),
                    VerticalContentAlignment = VerticalAlignment.Center };
                box.Click += (_, _) => Count();
                list.Children.Add(box);
                rows.Add((page, box));
            }
            text.TextChanged += (_, _) =>
            {
                foreach (var (page, box) in rows)
                    box.Visibility = page.Title.Contains(text.Text.Trim(), StringComparison.OrdinalIgnoreCase)
                        ? Visibility.Visible : Visibility.Collapsed;
                Count();
            };
            Count();
        }
        apply.Click += (_, _) =>
        {
            try
            {
                batch.Add(offline ? text.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries |
                    StringSplitOptions.TrimEntries) : rows.Where(r => r.Box.IsChecked == true).Select(r => r.Page.Title));
                DialogResult = true;
            }
            catch (InvalidDataException ex) { status.Text = ex.Message; }
        };
    }
}
