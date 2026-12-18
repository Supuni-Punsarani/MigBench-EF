using System.Globalization;

namespace MigBench.Runner.Bench;

/// <summary>Decides whether a stored value still means the same after a migration.</summary>
public static class Values
{
    public static bool Same(object? before, object? after)
    {
        if (before is null || after is null) return before is null && after is null;
        if (IsNumber(before) && IsNumber(after))
            return before is float or double || after is float or double
                ? Convert.ToDouble(before, CultureInfo.InvariantCulture) == Convert.ToDouble(after, CultureInfo.InvariantCulture)
                : Convert.ToDecimal(before, CultureInfo.InvariantCulture) == Convert.ToDecimal(after, CultureInfo.InvariantCulture);
        if (before.GetType() == after.GetType()) return before.Equals(after); // text is compared character by character
        // A value that changed between text and a typed form is unchanged only if the text is the standard one,
        // so '007' becoming 7 counts as a change.
        if (before is string text) return string.Equals(text, Text(after), StringComparison.Ordinal);
        if (after is string other) return string.Equals(Text(before), other, StringComparison.Ordinal);
        return string.Equals(Text(before), Text(after), StringComparison.Ordinal);
    }

    public static string Text(object value) => value switch
    {
        DateTime d => d.ToString(d.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        bool b => b ? "1" : "0",
        Guid g => g.ToString("D"),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };

    public static string Show(object? value)
    {
        if (value is null) return "NULL";
        var text = Text(value);
        return text.Length > 60 ? $"'{text[..30]}...' ({text.Length} chars)" : $"'{text}'";
    }

    private static bool IsNumber(object value) => value is byte or short or int or long or decimal or float or double;
}
