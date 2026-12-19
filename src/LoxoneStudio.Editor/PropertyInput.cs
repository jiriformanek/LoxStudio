using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LoxoneStudio.Loxone;

namespace LoxoneStudio.Editor;

// Shared by the room inspector, Config defaults, function arguments and tables.
// Empty is inheritance, including when the current Config value is zero.
internal static class PropertyInput
{
    internal static string Read(Control input) => input is ComboBox pick ? pick.SelectedValue as string ?? "" :
        ((TextBox)input).Text.Trim();

    internal static Control Create(string key, BlockProperty field, string initial, Action<string> changed,
        string? inherited = null, IEnumerable<string>? parameters = null, string emptyLabel = "Inherit")
    {
        Control input;
        if (field.Options is { } options)
        {
            var choices = new Dictionary<string, string>
            {
                [""] = string.IsNullOrEmpty(inherited) ? emptyLabel : emptyLabel + " · " + field.Format(inherited)
            };
            foreach (var (code, label) in options) choices.Add(code.ToString(CultureInfo.InvariantCulture), label);
            foreach (var name in parameters ?? []) choices[name] = name;
            var value = initial;
            if (decimal.TryParse(initial, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                value = number.ToString("G29", CultureInfo.InvariantCulture);
            choices.TryAdd(value, value);
            var pick = new ComboBox { ItemsSource = choices, DisplayMemberPath = "Value", SelectedValuePath = "Key",
                SelectedValue = value };
            pick.SetResourceReference(FrameworkElement.StyleProperty, "HousePicker");
            pick.SelectionChanged += (_, _) => { if (pick.SelectedValue is string code) changed(code); };
            input = pick;
        }
        else
        {
            var box = new TextBox { Text = initial, VerticalContentAlignment = VerticalAlignment.Center };
            box.TextChanged += (_, _) => changed(box.Text.Trim());
            input = box;
        }
        input.Tag = key;
        input.ToolTip = field.Hint(key);
        input.MinHeight = 30;
        return input;
    }

    internal static void BindParameter(ComboBox pick, string reference)
    {
        var items = new Dictionary<string, string>((Dictionary<string, string>)pick.ItemsSource) { [reference] = reference };
        pick.ItemsSource = items;
        pick.SelectedValue = reference;
    }
}
