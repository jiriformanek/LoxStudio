using System.IO;
using System.Windows;
using System.Windows.Controls;
using static LoxoneStudio.Editor.StudioDialog;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private void CategoryDialog(bool functions)
    {
        Flush();
        var rooms = new Dictionary<string, string>(RoomSections.Categories(doc.Program));
        var functionNames = (doc.Program.FunctionCategories ?? [])
            .Concat(doc.Program.Functions.Values.Select(f => f.Category?.Trim() ?? ""))
            .Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var labels = functions ? functionNames.ToDictionary(s => s, s => s) : rooms;
        var originalLabels = new Dictionary<string, string>(labels);
        var dialog = new StudioDialog(this, functions ? "Function categories" : "Room sections",
            "Add categories or rename their labels. Changes are saved with the workspace.", 610, 520);
        var panel = new StackPanel();
        dialog.Body.Child = panel;
        var list = new ListBox { MinHeight = 210, Background = Ink("202A35"), Foreground = Ink("E2EBF5") };
        panel.Children.Add(list);
        var name = new TextBox { Margin = new(0, 10, 0, 5), ToolTip = "Category name" };
        panel.Children.Add(name);
        var buttons = new WrapPanel();
        panel.Children.Add(buttons);
        void Refresh(string? select = null)
        {
            list.ItemsSource = null;
            list.DisplayMemberPath = nameof(CategoryRow.Label);
            list.ItemsSource = labels.Select(p => new CategoryRow(p.Key, p.Value)).ToArray();
            list.SelectedItem = list.Items.Cast<CategoryRow>().FirstOrDefault(r => r.Id == select);
        }
        string? SelectedId() => (list.SelectedItem as CategoryRow)?.Id;
        list.SelectionChanged += (_, _) => name.Text = SelectedId() is { } id ? labels[id] : "";
        string ReadName(string? except)
        {
            string value = name.Text.Trim();
            if (value.Length == 0 || value.Any(char.IsControl) ||
                labels.Any(p => p.Key != except && string.Equals(p.Value, value, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Enter a unique, single-line category name.");
            return value;
        }
        dialog.ActionButton(buttons, "Add", () =>
        {
            string value = ReadName(null);
            string id = Guid.NewGuid().ToString("N");
            labels.Add(id, value);
            Refresh(id);
        });
        dialog.ActionButton(buttons, "Rename", () =>
        {
            string id = SelectedId() ?? throw new InvalidDataException("Select a category.");
            labels[id] = ReadName(id);
            Refresh(id);
        });
        dialog.ActionButton(buttons, "Remove", () =>
        {
            string id = SelectedId() ?? throw new InvalidDataException("Select a category.");
            if (!functions && RoomSections.Names.Contains(id))
                throw new InvalidDataException("Built-in sections can be renamed.");
            labels.Remove(id);
            Refresh();
        });
        dialog.ActionButton(dialog.Actions, "Save categories", () =>
        {
            doc.Change(() =>
            {
                if (functions)
                {
                    foreach (var (key, graph) in doc.Program.Functions.ToArray())
                    {
                        var old = originalLabels.FirstOrDefault(p => string.Equals(p.Value, graph.Category, StringComparison.OrdinalIgnoreCase));
                        if (old.Key != null)
                            doc.Program.Functions[key] = graph with { Category = labels.GetValueOrDefault(old.Key) };
                    }
                    doc.SetCategories(rooms, labels.Values.ToArray());
                }
                else
                {
                    foreach (var room in doc.Program.StudioPages ?? [])
                        if (room.BlockSections != null)
                            foreach (var key in room.BlockSections.Keys.ToArray())
                                if (!labels.ContainsKey(room.BlockSections[key])) room.BlockSections[key] = "Others";
                    doc.SetCategories(labels, doc.Program.FunctionCategories ?? []);
                }
            });
            dialog.Close();
            if (nativePage != null && NativeSurface.PageEditable) ShowBlueprint(nativePage, null, false);
            else Render();
            RefreshExplorer();
        }, true);
        Refresh(labels.Keys.FirstOrDefault());
        dialog.ShowDialog();
    }

    private sealed record CategoryRow(string Id, string Label);
}
