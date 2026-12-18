namespace MigProbe.Live;

/// <summary>Plain-language wording for each rule id, so a result says what it means and what to do.</summary>
public static class Advice
{
    public sealed record Entry(string Title, string Meaning, string Action);

    private static readonly HashSet<string> SafeIds =
        ["STR.FIT", "NUM.FIT", "CONV.OK", "UNIQUE.OK", "FK.OK", "CHECK.OK", "NEWCOL.OK", "DROP.EMPTY", "RENAME.KEEP", "SCHEMA.ONLY", "NO.OPERATIONS"];

    public static Entry For(string rule, string outcome)
    {
        // A rule that can fail or change data also runs on clean data; then its answer is "nothing found".
        if (outcome == "Safe" && !SafeIds.Contains(rule))
            return new Entry("No problem found", "This check found no affected rows in the current data.", "Nothing to do.");
        return For(rule);
    }

    public static Entry For(string rule)
    {
        // A finding's rule can be a "+"-joined list only for the whole verdict; single findings carry one id.
        var key = rule.StartsWith("UNKNOWN.", StringComparison.Ordinal) ? "UNKNOWN" : rule;
        return Table.TryGetValue(key, out var e) ? e
            : new Entry(rule, "MigProbe returned a rule id that this page has no wording for.", "Read the reason text and the generated SQL.");
    }

    private static readonly Dictionary<string, Entry> Table = new()
    {
        ["STR.OVERFLOW"] = new("Text too long for the new size",
            "Some stored values are longer than the new maximum length. The database refuses to shorten them, so the migration stops with an error.",
            "Shorten or clean those rows first, or keep the old length. Do not rely on the migration to cut the text."),
        ["STR.TRAILING"] = new("Trailing spaces would be cut",
            "Values fit only if trailing spaces are counted differently; the migration can silently remove them.",
            "Decide whether trailing spaces matter. If they do, trim them deliberately before the migration."),
        ["STR.CODEPAGE"] = new("Characters lost in the new text type",
            "Changing from a Unicode type to a non-Unicode type turns characters the code page lacks into question marks, silently.",
            "Keep the Unicode type, or check which rows contain such characters before changing."),
        ["STR.PADDING"] = new("Fixed-length padding changes values",
            "A fixed-length type pads shorter values with spaces, so what you read back is not what was stored.",
            "Use a variable-length type, or accept and trim the padding in the application."),
        ["STR.FIT"] = new("Text fits the new size", "Every stored value fits in the new length.", "Nothing to do."),
        ["NUM.OVERFLOW"] = new("Number too large for the new precision",
            "Some values do not fit in the new number of digits. The migration fails.",
            "Widen the precision, or correct those values first."),
        ["NUM.ROUND"] = new("Decimals would be rounded or cut",
            "Reducing the scale makes the database round or truncate stored values. The migration succeeds, but amounts change.",
            "Check whether the lost digits matter (money, measurements). If they do, keep the scale or migrate the values on purpose."),
        ["NUM.FIT"] = new("Numbers fit the new precision", "Every stored value survives unchanged.", "Nothing to do."),
        ["NULL.FILL"] = new("Missing values would be filled in",
            "A column becomes required and has a default, so existing empty values are silently replaced by that default.",
            "Check that the default is a sensible value for every affected row, or fill them yourself first."),
        ["NULL.REJECT"] = new("Required column contains empty values",
            "A column becomes required but some rows are empty and there is no default. The migration fails.",
            "Fill those rows first, add a default in the migration, or keep the column optional."),
        ["NEWCOL.REQUIRED"] = new("New required column needs a default",
            "A required column is added to a table that already has rows and has no default, so the migration fails.",
            "Give the column a default value, or add it as optional, fill it, then make it required."),
        ["NEWCOL.OK"] = new("New column is fine", "Adding the column does not conflict with existing rows.", "Nothing to do."),
        ["CONV.NOCAST"] = new("No conversion exists between these types",
            "The database has no automatic conversion between the two types, so the migration fails even though no row is wrong.",
            "Add an explicit conversion (a USING clause or a staged copy to a new column)."),
        ["CONV.INVALID"] = new("Values cannot be converted",
            "Some values are not valid in the new type (for example text that is not a number). The migration fails.",
            "Clean or convert those rows first, or choose a type they can all become."),
        ["CONV.LOSSY"] = new("Conversion changes some values",
            "The conversion succeeds but some values come out different (truncated, rounded or re-interpreted).",
            "Compare before and after for the affected rows before applying."),
        ["CONV.OK"] = new("Conversion keeps every value", "All stored values convert without change.", "Nothing to do."),
        ["UNIQUE.DUP"] = new("Duplicate values block a unique rule",
            "A new unique index or key is added, but the same value already appears more than once. The migration fails.",
            "Remove or merge the duplicates first, or make the index non-unique."),
        ["UNIQUE.OK"] = new("No duplicates", "The new unique rule matches the current data.", "Nothing to do."),
        ["PK.NULL"] = new("Empty values in a new primary key",
            "A primary key cannot contain empty values, but the chosen columns do. The migration fails.",
            "Fill or remove those rows, or choose other columns."),
        ["FK.ORPHAN"] = new("Rows that point to nothing",
            "A new foreign key is added, but some rows refer to a parent that does not exist. The migration fails.",
            "Delete or repair those orphan rows first, or add the key without checking existing data only if your database supports it."),
        ["FK.OK"] = new("Every reference is valid", "All rows point to an existing parent.", "Nothing to do."),
        ["CHECK.VIOLATION"] = new("Rows break the new check rule",
            "A new check constraint is added, but some rows already violate it. The migration fails.",
            "Correct those rows first, or relax the rule."),
        ["CHECK.OK"] = new("Check rule holds", "Every row satisfies the new rule.", "Nothing to do."),
        ["DROP.DATA"] = new("Stored data would be deleted",
            "A column or table that contains data is removed. The data is gone once this is applied.",
            "Back it up or copy it elsewhere first, and confirm nothing still needs it."),
        ["DROP.EMPTY"] = new("Dropped column or table is empty", "Nothing stored is lost.", "Nothing to do."),
        ["RENAME.KEEP"] = new("Rename keeps the data",
            "A rename moves the data with it. If EF mistook a drop and add for a rename (or the other way round), values could still be lost; check the generated SQL.",
            "Confirm in the SQL below that this is the rename you meant."),
        ["SCHEMA.ONLY"] = new("Structure change only", "No stored value is read or changed.", "Nothing to do."),
        ["UNKNOWN"] = new("MigProbe cannot decide",
            "This operation is outside what the rules can judge (for example raw SQL, computed columns, or an unsupported type conversion). It does not guess.",
            "Review this part by hand, or test it on a copy of the database."),
        ["NO.OPERATIONS"] = new("No pending migration",
            "The database already has every migration the project contains.", "Nothing to apply."),
    };
}
