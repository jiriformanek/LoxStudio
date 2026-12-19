using System.Windows;
using System.Windows.Controls;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    private sealed record EditorTab(string Key, string Title, string? Function, string? Room, string? Page,
        string? Section, bool Original, (double Scale, Vector Offset)? View = null);
    private readonly List<EditorTab> editorTabs = [];
    private string? currentTab;

    private EditorTab CurrentEditorTab()
    {
        if (nativePage?.Id is { } id)
        {
            var room = CurrentRoom;
            return new(room == null ? "page/" + id : "room/" + room.Id, room?.Name ?? nativePage.Title,
                null, room?.Id, id, activeSection, Scene == null && PreviewFailure.Visibility != Visibility.Visible, NativeSurface.ViewPosition);
        }
        return new("function/" + doc.Active, doc.Active, doc.Active, null, null, null, false, Surface.ViewPosition);
    }

    private void CaptureEditorTab()
    {
        if (currentTab == null) return;
        var index = editorTabs.FindIndex(t => t.Key == currentTab);
        if (index >= 0 && CurrentEditorTab() is { } view && view.Key == currentTab) editorTabs[index] = view;
    }

    private void UpdateEditorTabs()
    {
        if (MainTabs == null) return;
        var tab = CurrentEditorTab();
        editorTabs.RemoveAll(t => t.Function != null && !doc.Program.Functions.ContainsKey(t.Function) ||
            t.Room != null && !Rooms.Any(r => r.Id == t.Room) || t.Page != null && !entries.Any(e => e.Id == t.Page));
        int index = editorTabs.FindIndex(t => t.Key == tab.Key);
        if (index < 0) editorTabs.Add(tab);
        else editorTabs[index] = tab;
        currentTab = tab.Key;
        MainTabs.Children.Clear();
        foreach (var item in editorTabs.ToArray())
        {
            bool active = item.Key == currentTab;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 3, 0), Background = Ink(active ? "263C3B" : "1C2430") };
            var open = Btn(row, (item.Function != null ? "ƒ  " : "▦  ") + item.Title, () => ActivateEditorTab(item.Key),
                active ? Mint : "BACBDD", active ? "263C3B" : "1C2430", tip: item.Title);
            open.MaxWidth = 210;
            open.Padding = new(10, 4, 6, 4);
            if (editorTabs.Count > 1)
            {
                var close = Btn(row, "×", () => CloseEditorTab(item.Key), "A8B9CF", active ? "263C3B" : "1C2430", tip: "Close " + item.Title);
                close.Padding = new(5, 4, 7, 4);
            }
            MainTabs.Children.Add(row);
        }
    }

    private void ActivateEditorTab(string key)
    {
        if (key == currentTab) return;
        Flush();
        CaptureEditorTab();
        var tab = editorTabs.SingleOrDefault(t => t.Key == key);
        if (tab == null) return;
        if (tab.Function is string function) Switch(function);
        else if (tab.Page is string pageId && entries.FirstOrDefault(e => e.Id == pageId) is { } entry)
        {
            if (tab.Room != null && Rooms.FirstOrDefault(r => r.Id == tab.Room) is { } room) OpenRoom(room, pageId);
            else OpenPage(entry);
            if (tab.Original) ShowNative(entry);
            else if (tab.Section != null && Scene?.Captions.ContainsKey(tab.Section) == true) FocusSection(tab.Section);
        }
        if (tab.View is { } view)
            (nativePage != null ? NativeSurface : Surface).RestoreView(view);
        UpdateEditorTabs();
    }

    private void CloseEditorTab(string key)
    {
        Flush();
        int index = editorTabs.FindIndex(t => t.Key == key);
        if (index < 0 || editorTabs.Count <= 1) return;
        if (currentTab == key)
        {
            string next = editorTabs[index == 0 ? 1 : index - 1].Key;
            ActivateEditorTab(next);
        }
        editorTabs.RemoveAll(t => t.Key == key);
        UpdateEditorTabs();
    }

    private void ResetEditorTabs()
    {
        editorTabs.Clear();
        currentTab = null;
    }
}
