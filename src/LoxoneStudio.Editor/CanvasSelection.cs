using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace LoxoneStudio.Editor;

internal sealed partial class BlueprintCanvas
{
    private HashSet<string>? beforeBox;
    private Rect selectionBox = Rect.Empty;
    internal Action<string[]>? MovePageGroup { get; set; }
    internal Action<string[]>? InspectPageGroup { get; set; }
    internal Action? InspectFunctionGroup { get; set; }

    private bool CanSelect(string id) => PageEditable || doc.Graph.Nodes.ContainsKey(id);

    private HashSet<string> CurrentSelection()
    {
        var ids = new HashSet<string>(Selection);
        if (ids.Count == 0 && Selected is { } single && CanSelect(single)) ids.Add(single);
        return ids;
    }

    private void ClearFocus()
    {
        Selection.Clear();
        SelectedTarget = null;
        PageWire = null;
        if (PageEditable) InspectNative?.Invoke(null);
        else Select(null);
        Selected = null;
        hover = null;
        hoveredWire = null;
    }

    internal void ToggleSelection(string id)
    {
        var ids = CurrentSelection();
        if (!ids.Add(id)) ids.Remove(id);
        ClearFocus();
        Selection.UnionWith(ids);
        ShowSelection();
    }

    internal void StartBox(Point start, bool additive)
    {
        var keep = additive ? CurrentSelection() : [];
        ClearFocus();
        anchor = start;
        beforeBox = keep;
        Selection.UnionWith(keep);
        selectionBox = Rect.Empty;
        InvalidateVisual();
    }

    internal void UpdateBox(Point end)
    {
        if (beforeBox == null) return;
        selectionBox = (end - anchor).Length * scale < 3 ? Rect.Empty : new Rect(anchor, end);
        Selection.Clear();
        Selection.UnionWith(beforeBox);
        foreach (var card in cards)
            if (CanSelect(card.Id) && selectionBox.IntersectsWith(card.Box)) Selection.Add(card.Id);
        InvalidateVisual();
    }

    internal void FinishBox()
    {
        beforeBox = null;
        selectionBox = Rect.Empty;
        ShowSelection();
    }

    internal void ShowSelection()
    {
        if (Selection.Count == 1)
        {
            string only = Selection.First();
            Selection.Clear();
            if (PageEditable) InspectNative?.Invoke(only);
            else Select(only);
            Selected = only;
        }
        else if (Selection.Count > 1)
        {
            if (PageEditable) InspectPageGroup?.Invoke(Selection.ToArray());
            else InspectFunctionGroup?.Invoke();
            Hint($"{Selection.Count} selected   ·   Drag a block to move all   ·   Shift-click to toggle   ·   Esc to clear");
        }
        InvalidateVisual();
    }

    private void DrawSelectionBox(DrawingContext dc)
    {
        if (!selectionBox.IsEmpty)
            dc.DrawRectangle(Palette.Ink("2269F3CF"), new(Palette.Ink("89F5D9"), 1.4 / scale), selectionBox);
    }

    private bool SelectBlocks(Point at, Card? card, bool additive)
    {
        if (card == null)
        {
            if (!additive && WireAt(at) != null) return false;
            StartBox(at, additive);
            if (CaptureMouse()) Cursor = Cursors.Cross;
            else FinishBox();
            return true;
        }
        if (additive && CanSelect(card.Id))
        {
            ToggleSelection(card.Id);
            return true;
        }
        if (Selection.Count > 1 && Selection.Contains(card.Id))
        {
            BeginGroupMove();
            return true;
        }
        Selection.Clear();
        return false;
    }
}
