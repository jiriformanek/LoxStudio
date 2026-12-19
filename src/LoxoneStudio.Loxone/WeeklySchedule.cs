using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace LoxoneStudio.Loxone;

public sealed record SchedulePeriod(int Start, int End, decimal Value = 1)
{
    internal static string Clock(int minute) => $"{minute / 60:00}:{minute % 60:00}";
    internal string Range => $"{Clock(Start)}–{Clock(End)}";
}

// Persist only changed weekdays. Native mode indices depend on the controller's
// holiday/operating modes, so they must be resolved again on every export.
public sealed record ScheduleEdit(string Timer, int Day, SchedulePeriod[] Periods);

internal sealed class WeeklySchedule
{
    internal static readonly string[] Days = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];
    private readonly XElement timer;
    private readonly int[] indices;
    internal string Key => timer.Name.LocalName;
    internal string Caption => Key switch
    {
        "TimerHeat" => "Heating", "TimerCool" => "Cooling", "Timer" => "Heating & cooling", _ => "Weekly timer"
    };
    internal bool Analog => Key == "C" && (string?)timer.Attribute("Analog") == "true";
    internal string Label => Analog ? "Value" : Key == "C" ? "On" : "Comfort";
    internal int SpecialCount => timer.Elements("Entry").Count(e => !indices.Contains(Index(e)));
    internal SchedulePeriod[][] Week { get; }
    private static int Index(XElement entry) => (int?)entry.Attribute("Ix") ?? 0;

    private WeeklySchedule(XElement timer)
    {
        this.timer = timer;
        var modes = ((string?)timer.Attribute("Modes") ?? "").Split(',');
        indices = Enumerable.Range(4, 7).Select(day =>
        {
            string key = $"00000000-0000-{day:x4}-1500000000000000";
            return Array.FindIndex(modes, s => StringComparer.OrdinalIgnoreCase.Equals(s, key));
        }).ToArray();
        if (indices.Contains(-1) || modes.Distinct(StringComparer.OrdinalIgnoreCase).Count() != modes.Length)
            throw new InvalidDataException("This timer has a different weekday format. Edit it in Config.");
        var entries = timer.Elements("Entry").ToArray();
        if (((int?)timer.Attribute("N") ?? 0) != entries.Length ||
            entries.Any(e => Index(e) < 0 || Index(e) >= modes.Length))
            throw new InvalidDataException("Check the entry count and mode indices in Config.");
        Week = indices.Select(i => entries.Where(e => Index(e) == i).Select(e =>
        {
            if (e.HasElements || e.Attributes().Any(a => a.Name.LocalName is not ("From" or "To" or "Ix" or "V")))
                throw new InvalidDataException("This schedule has additional options. Edit it in Config.");
            return new SchedulePeriod((int?)e.Attribute("From") ?? 0, (int?)e.Attribute("To") ?? 0,
                (decimal?)e.Attribute("V") ?? 0);
        }).OrderBy(p => p.Start).ToArray()).ToArray();
        for (int day = 0; day < 7; day++) Validate(day, Week[day]);
    }

    private static IEnumerable<XElement> Timers(XElement block) => (string?)block.Attribute("Type") switch
    {
        "IRoomcontrol" => block.Elements().Where(e => e.Name == "TimerHeat" || e.Name == "TimerCool"),
        "HeatIRoomController2" => block.Elements("Timer"),
        "DayTimer" => [block],
        _ => []
    };

    internal static bool Has(XElement block) => Timers(block).Any();

    internal static WeeklySchedule[] Read(XElement block)
    {
        try { return Timers(block).Select(t => new WeeklySchedule(t)).ToArray(); }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        { throw new InvalidDataException("Unrecognised timer values. Check the original schedule in Config.", ex); }
    }

    internal void Validate(int day, IEnumerable<SchedulePeriod> periods)
    {
        int end = 0;
        foreach (var p in periods.OrderBy(p => p.Start))
        {
            if (p.Start < 0 || p.End > 1440 || p.Start >= p.End)
                throw new InvalidDataException($"{Days[day]} needs a start before the end. Split overnight periods at midnight.");
            if (p.Start < end) throw new InvalidDataException($"Periods overlap on {Days[day]}.");
            if (!Analog && p.Value != 1)
                throw new InvalidDataException($"Only {Label} periods are supported here. Check {Days[day]} in Config.");
            end = p.End;
        }
    }

    internal static void Apply(XElement node, ScheduleEdit[] edits)
    {
        var schedules = Read(node);
        var seen = new HashSet<(string, int)>();
        foreach (var edit in edits)
        {
            var schedule = schedules.SingleOrDefault(s => s.Key == edit.Timer);
            if (schedule == null || edit.Day is < 0 or > 6 || !seen.Add((edit.Timer, edit.Day)) ||
                edit.Periods == null || edit.Periods.Any(p => p == null))
                throw new InvalidDataException("Choose a valid controller and one schedule per weekday.");
            schedule.Validate(edit.Day, edit.Periods);
            var timer = schedule.timer;
            int ix = schedule.indices[edit.Day];
            var old = timer.Elements("Entry").Where(e => Index(e) == ix).ToArray();
            var replacements = edit.Periods.OrderBy(p => p.Start).Select(p => new XElement("Entry",
                p.Start == 0 ? null : new XAttribute("From", p.Start), new XAttribute("To", p.End),
                ix == 0 ? null : new XAttribute("Ix", ix), p.Value == 0 ? null : new XAttribute("V", XmlConvert.ToString(p.Value)))).ToArray();
            if (old.Length > 0) old[0].AddBeforeSelf(replacements);
            else if (timer.Elements("Entry").LastOrDefault() is { } last) last.AddAfterSelf(replacements);
            else if (timer.Element("IoData") is { } io) io.AddBeforeSelf(replacements);
            else timer.Add(replacements);
            old.Remove();
            int count = timer.Elements("Entry").Count();
            timer.SetAttributeValue("N", count == 0 && schedule.Key == "C" ? null : count);
        }
    }

    internal static void Compare(XElement before, XElement after, Action<string, string?, string?> add)
    {
        if (!Has(before)) return;
        // Don't parse or reject unsupported legacy schedules during unrelated edits.
        static IEnumerable<string> Entries(XElement node) => Timers(node).SelectMany(t =>
            t.Elements("Entry").Select(e => t.Name.LocalName + e.ToString(SaveOptions.DisableFormatting)));
        if (Entries(before).SequenceEqual(Entries(after))) return;
        foreach (var (a, b) in Read(before).Zip(Read(after)))
            for (int day = 0; day < 7; day++)
            {
                string Summary(WeeklySchedule schedule) => schedule.Week[day].Length == 0 ? "—" :
                    string.Join(", ", schedule.Week[day].Select(p => p.Range +
                        (schedule.Analog ? " × " + p.Value.ToString(CultureInfo.InvariantCulture) : "")));
                add(a.Caption + " · " + Days[day], Summary(a), Summary(b));
            }
    }
}
