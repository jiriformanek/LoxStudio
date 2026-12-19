using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using LoxoneStudio.Loxone;
using static LoxoneStudio.Editor.Palette;
using static LoxoneStudio.Editor.StudioDialog;
using static LoxoneStudio.Loxone.SchedulePeriod;

namespace LoxoneStudio.Editor;

public partial class MainWindow
{
    internal StudioDialog ScheduleDialog(string selection, string id)
    {
        var project = Scene!.Project;
        var obj = project.Index.Objects[id];
        string pageId = obj.PageId!;
        XElement Block(NativeProject file) => file.CopyPage(pageId).Elements("C").Single(b => (string?)b.Attribute("U") == id);
        var node = Block(project);
        var schedules = WeeklySchedule.Read(node);
        var baseline = HeatingUpgrade.Materialize(original!, doc.Program);
        var sourcePage = baseline.CopyPage(pageId);
        var sourceNode = sourcePage.Elements("C").SingleOrDefault(b => (string?)b.Attribute("U") == id);
        if (sourceNode == null && obj.Type == "DayTimer")
            sourceNode = NativeEmitter.CreateConfigurable(Primitive.Get("DayTimer"), key => NativeEmitter.StableId(pageId, id, key), 0, sourcePage);
        var source = WeeklySchedule.Read(sourceNode ?? throw new InvalidDataException("This calendar has no Config baseline.")).ToDictionary(s => s.Key);
        string name = (string?)node.Attribute("Desc") ?? obj.Title;
        var dialog = new StudioDialog(this, "Weekly schedule   /   " + name,
            "Config page " + project.Index.Objects[pageId].Title + "   ·   " + BlockNames.Display(obj.Type) +
            "   ·   Only this controller will change.", 1100, 715);
        dialog.MinWidth = Math.Min(840, dialog.Width);
        var layout = new Grid();
        dialog.Body.Child = layout;
        layout.ColumnDefinitions.Add(new());
        layout.ColumnDefinitions.Add(new() { Width = new(352) });
        StackPanel Column(int index)
        {
            var stack = new StackPanel();
            var card = new Border { Background = Ink("1D2632"), CornerRadius = new(9),
                Padding = new(15, 13, 12, 12), Margin = new(0, 0, index == 0 ? 12 : 0, 0), Child = Scroll(stack) };
            Grid.SetColumn(card, index);
            layout.Children.Add(card);
            return stack;
        }
        var chart = Column(0);
        var fields = Column(1);
        var schedule = schedules[0];
        int day = 0;
        var rows = new List<(TextBox Start, TextBox End, TextBox? Value)>();
        string Accent() => schedule.Key switch { "TimerCool" => "81C4FF", "C" => Mint, _ => "FFB16E" };
        string DayName() => WeeklySchedule.Days[day];

        static int Minute(string input, bool end)
        {
            if (end && input.Trim() == "24:00") return 1440;
            if (TimeOnly.TryParseExact(input.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var time)) return time.Hour * 60 + time.Minute;
            throw new InvalidDataException("Use HH:mm, e.g. 06:30. Only the end time can be 24:00.");
        }
        SchedulePeriod[] ReadRows()
        {
            var result = rows.Select(r =>
            {
                decimal value = 1;
                if (r.Value != null && !decimal.TryParse(r.Value.Text.Replace(',', '.'), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out value)) throw new InvalidDataException("Enter a numeric timer value.");
                return new SchedulePeriod(Minute(r.Start.Text, false), Minute(r.End.Text, true), value);
            }).OrderBy(p => p.Start).ToArray();
            schedule.Validate(day, result);
            return result;
        }

        void Commit() => schedule.Week[day] = ReadRows();
        void Refresh()
        {
            DrawChart();
            DrawFields();
            dialog.Status.Text = "Apply saves this week to the Blueprint. Use Save to keep your changes.";
        }

        void DrawChart()
        {
            chart.Children.Clear();
            var tabs = new WrapPanel();
            chart.Children.Add(tabs);
            foreach (var item in schedules)
            {
                var tab = dialog.ActionButton(tabs, item.Caption, () => { Commit(); schedule = item; Refresh(); });
                if (item == schedule) { tab.Background = Ink("354357"); tab.Foreground = Ink(Accent()); }
            }
            string comfort = schedule.Key == "TimerCool" ? "TComfortC" : "TComfort";
            string? target = project.Hardware.Port(id, comfort)?.DefaultValue;
            var caption = schedule.Label + (schedule.Key != "C" && !string.IsNullOrEmpty(target) ? "   ·   " + target + " °C" : "");
            var legend = Text("■   " + caption, Accent(), 14);
            legend.Margin = new(5, 14, 0, 10);
            chart.Children.Add(legend);
            var axis = new Grid { Margin = new(91, 0, 12, 3) };
            for (int i = 0; i <= 4; i++)
            {
                var tick = Text((i * 6).ToString("00"), Gray, 12);
                tick.Margin = new(0);
                tick.HorizontalAlignment = i == 4 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                axis.ColumnDefinitions.Add(new() { Width = new(i == 4 ? 0 : 1, GridUnitType.Star) });
                Grid.SetColumn(tick, i == 4 ? 3 : i);
                axis.Children.Add(tick);
            }
            chart.Children.Add(axis);
            for (int d = 0; d < 7; d++)
            {
                int index = d;
                var button = dialog.ActionButton(chart, "", () => { Commit(); day = index; Refresh(); });
                button.Tag = "day:" + index;
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.Padding = new(8, 7, 8, 7);
                button.Margin = new(0, 2, 0, 2);
                button.Background = Ink(d == day ? "364558" : "212D3B");
                var row = new DockPanel();
                button.Content = row;
                var text = Text(WeeklySchedule.Days[d], d == day ? Accent() : "D4DFEA", 13);
                text.Width = 72;
                row.Children.Add(text);
                var strip = new Grid { Height = 26, ClipToBounds = true, Background = Ink("121A25") };
                row.Children.Add(strip);
                var periods = schedule.Week[d];
                int at = 0;
                void Segment(int until, SchedulePeriod? period)
                {
                    if (until == at) return;
                    strip.ColumnDefinitions.Add(new() { Width = new(until - at, GridUnitType.Star) });
                    at = until;
                    if (period == null) return;
                    var bar = new Border { Background = Ink(Accent()), CornerRadius = new(3), Margin = new(0, 1, 0, 1) };
                    Grid.SetColumn(bar, strip.ColumnDefinitions.Count - 1);
                    strip.Children.Add(bar);
                    if (period.End - period.Start >= 450)
                        bar.Child = new TextBlock { Text = period.Range, FontSize = 12, Foreground = Ink("172131"),
                            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                }
                foreach (var p in periods) { Segment(p.Start, null); Segment(p.End, p); }
                Segment(1440, null);
                button.ToolTip = periods.Length == 0 ? "No periods" :
                    string.Join("\n", periods.Select(p => p.Range + (schedule.Analog ? "  ·  " + p.Value : "")));
            }
            chart.Children.Add(Text("Select a day to edit its periods. Outside the coloured periods the controller uses its normal fallback.", Gray, 13));
            chart.Children.Add(Text($"{schedule.SpecialCount} special-mode entries kept in Config.", Gray, 13));
            if (obj.Type == "HeatIRoomController2" && project.Hardware.Port(id, "AMode") is { } mode &&
                mode.DefaultValue is "-1" or "3" or "4" or "5")
                chart.Children.Add(Text("This controller has an off or fixed operating mode. Check its mode before relying on the schedule.", "FFC484", 13));
        }

        void DrawFields()
        {
            rows.Clear();
            fields.Children.Clear();
            fields.Children.Add(Text(DayName(), "F0F6FF", 20));
            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 10, 0, 0) };
            fields.Children.Add(header);
            foreach (var label in schedule.Analog ? new[] { "Start", "End", "Value" } : ["Start", "End"])
            {
                var heading = Text(label, Gray, 13);
                heading.Width = schedule.Analog ? 72 : 93;
                header.Children.Add(heading);
            }
            var list = new StackPanel();
            fields.Children.Add(list);
            void Update()
            {
                try
                {
                    Commit();
                    DrawChart();
                    dialog.Status.Foreground = Ink("A9B6C8");
                    dialog.Status.Text = "Week preview updated.";
                }
                catch (InvalidDataException ex) { dialog.Status.Foreground = Ink("FF929C"); dialog.Status.Text = ex.Message; }
            }
            void AddRow(SchedulePeriod period)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 2, 0, 3) };
                list.Children.Add(row);
                TextBox Box(string text, string label)
                {
                    var box = new TextBox { Text = text, Width = schedule.Analog ? 76 : 97, Margin = new(0, 0, 6, 0),
                        ToolTip = label, Tag = label + ":" + rows.Count };
                    box.TextChanged += (_, _) => Update();
                    row.Children.Add(box);
                    return box;
                }
                var start = Box(Clock(period.Start), "Start");
                var end = Box(Clock(period.End), "End");
                var value = schedule.Analog ? Box(period.Value.ToString(CultureInfo.InvariantCulture), "Value") : null;
                rows.Add((start, end, value));
                dialog.ActionButton(row, "×", () =>
                {
                    rows.RemoveAll(r => r.Start == start);
                    list.Children.Remove(row);
                    Update();
                }).ToolTip = "Remove period";
            }
            foreach (var period in schedule.Week[day]) AddRow(period);
            dialog.ActionButton(fields, "+  Add period", () =>
            {
                var periods = ReadRows();
                int start = 0;
                foreach (var p in periods.Append(new(1440, 1440)))
                {
                    if (p.Start > start)
                    {
                        if (periods.Length == 0) start = 360;
                        AddRow(new(start, Math.Min(p.Start, start + 60)));
                        Update();
                        return;
                    }
                    start = p.End;
                }
                throw new InvalidDataException("The whole day is already covered.");
            });
            fields.Children.Add(Text("Enter times in 24-hour format. End at 24:00 and start at 00:00 on the next day to cross midnight.", Gray, 13));
            var copy = Text("Copy " + DayName() + " to", Mint, 15);
            copy.Margin = new(0, 19, 0, 6);
            fields.Children.Add(copy);
            var buttons = new WrapPanel();
            fields.Children.Add(buttons);
            void Copy(string label, int first, int count) => dialog.ActionButton(buttons, label, () =>
            {
                Commit();
                var template = schedule.Week[day];
                foreach (int d in Enumerable.Range(first, count)) schedule.Week[d] = [.. template];
                Refresh();
                dialog.Status.Text = $"{DayName()} copied to {label.ToLowerInvariant()}. Apply to keep the change.";
            });
            Copy("Mon–Fri", 0, 5);
            Copy("Sat–Sun", 5, 2);
            Copy("All days", 0, 7);
            fields.Children.Add(Text("Replaces all periods on the chosen days.", Gray, 12));
            dialog.ActionButton(fields, "Restore " + DayName() + " from Config", () =>
            {
                schedule.Week[day] = source[schedule.Key].Week[day];
                Refresh();
            });
        }

        dialog.ActionButton(dialog.Actions, "Reset week", () =>
        {
            for (int d = 0; d < 7; d++) schedule.Week[d] = source[schedule.Key].Week[d];
            Refresh();
        }).ToolTip = "Restore the selected schedule from the original project";
        dialog.ActionButton(dialog.Actions, "Apply", () =>
        {
            Commit();
            var edits = schedules.SelectMany(s => s.Week.Select((periods, d) => new ScheduleEdit(s.Key, d, periods)))
                .Where(e => !e.Periods.SequenceEqual(source[e.Timer].Week[e.Day])).ToArray();
            if (edits.Length == 0 && doc.Program.Pages?.GetValueOrDefault(pageId)?.Schedules?.ContainsKey(id) != true)
            {
                dialog.Close();
                return;
            }
            ChangePages(() =>
            {
                var design = doc.Design(pageId);
                if (edits.Length > 0) (design.Schedules ??= [])[id] = edits;
                else if (design.Schedules?.Remove(id) == true && design.Schedules.Count == 0) design.Schedules = null;
            });
            dialog.Close();
            ShowBlueprint(nativePage!, selection, false);
        }, true);
        Refresh();
        return dialog;
    }
}
