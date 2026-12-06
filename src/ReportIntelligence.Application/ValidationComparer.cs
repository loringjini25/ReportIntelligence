using System.Globalization;
using System.Text.Json;
using ReportIntelligence.Core;

namespace ReportIntelligence.Application;

public static class ValidationComparer
{
    public static ValidationComparison Scalar(string? expected, string? actual, ValueKind kind, decimal tolerance)
    {
        var match = Compare(expected, actual, kind, tolerance);
        return match switch
        {
            true => new(1, 0, 0, 0, 0, 0, []),
            false => new(0, 1, 0, 0, 0, 0, ["The actual value differs from the expected value or exceeds tolerance."]),
            _ => new(0, 0, 0, 0, 0, 1, ["An input cannot be compared using the selected value type."])
        };
    }

    public static ValidationComparison Table(string expectedJson, string actualJson, string[] keys,
        IReadOnlyDictionary<string, string> columns, ValueKind kind, decimal tolerance)
    {
        if (keys.Length is < 1 or > 5 || keys.Distinct(StringComparer.Ordinal).Count() != keys.Length ||
            columns.Count is < 1 or > 12 || columns.Keys.All(x => keys.Contains(x, StringComparer.Ordinal)) ||
            columns.Values.Distinct(StringComparer.Ordinal).Count() != columns.Count || keys.Any(InvalidColumn) ||
            columns.Any(x => InvalidColumn(x.Key) || InvalidColumn(x.Value)))
            throw new InvalidDataException("Select explicit business keys and value column mappings.");
        var expected = Read(expectedJson);
        var actual = Read(actualJson);
        var details = new List<string>();
        var left = Index(expected, keys, columns.Keys.ToArray(), "Expected");
        var right = Index(actual, keys.Select(x => columns.GetValueOrDefault(x, x)).ToArray(), columns.Values.ToArray(), "Actual");
        var duplicate = left.Duplicates.Count + right.Duplicates.Count;
        var matching = 0;
        var changed = 0;
        var missing = 0;
        var additional = 0;
        var incompatible = 0;
        foreach (var key in left.Rows.Keys.Union(right.Rows.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (left.Duplicates.Contains(key) || right.Duplicates.Contains(key)) continue;
            if (!left.Rows.TryGetValue(key, out var before)) { additional++; Record("Additional", key); continue; }
            if (!right.Rows.TryGetValue(key, out var after)) { missing++; Record("Missing", key); continue; }
            var values = columns.Where(pair => !keys.Contains(pair.Key, StringComparer.Ordinal))
                .Select(pair => Compare(before[pair.Key], after[pair.Value], kind, tolerance)).ToArray();
            if (values.Any(x => x is null)) { incompatible++; Record("Incompatible value", key); }
            else if (values.All(x => x == true)) matching++;
            else { changed++; Record("Changed", key); }
        }
        return new(matching, changed, missing, additional, duplicate, incompatible, details.ToArray(), left.Bad || right.Bad);

        void Record(string issue, string key)
        {
            if (details.Count < 24) details.Add(issue + " " + key);
        }
        (Dictionary<string, Dictionary<string, string?>> Rows, HashSet<string> Duplicates, bool Bad) Index(
            JsonElement[] rows, string[] keyColumns, string[] valueColumns, string side)
        {
            var result = new Dictionary<string, Dictionary<string, string?>>(StringComparer.Ordinal);
            var duplicates = new HashSet<string>(StringComparer.Ordinal);
            var bad = false;
            foreach (var row in rows)
            {
                if (row.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Each imported row must be an object.");
                var values = new Dictionary<string, string?>(StringComparer.Ordinal);
                foreach (var property in row.EnumerateObject())
                {
                    if (!keyColumns.Contains(property.Name, StringComparer.Ordinal) && !valueColumns.Contains(property.Name, StringComparer.Ordinal)) continue;
                    if (property.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False) ||
                        !values.TryAdd(property.Name, property.Value.ValueKind == JsonValueKind.Null ? null : property.Value.ToString()))
                        throw new InvalidDataException("Mapped values must be scalar and have unique column names.");
                }
                if (keyColumns.Any(column => !values.TryGetValue(column, out var value) || string.IsNullOrWhiteSpace(value)) ||
                    valueColumns.Any(column => !values.ContainsKey(column)))
                {
                    bad = true;
                    continue;
                }
                var key = JsonSerializer.Serialize(keyColumns.Select(column => values[column]));
                if (!result.TryAdd(key, values) && duplicates.Add(key)) Record("Duplicate " + side.ToLowerInvariant() + " key", key);
            }
            if (bad) Record(side, "rows missing a required key or mapped value");
            return (result, duplicates, bad);
        }
    }

    private static JsonElement[] Read(string json)
    {
        if (json.Length > 48_000) throw new InvalidDataException("Tabular results exceed the import limit.");
        using var document = JsonDocument.Parse(json, new() { MaxDepth = 5, AllowDuplicateProperties = false });
        if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() > 300)
            throw new InvalidDataException("Use up to 300 JSON row objects.");
        return document.RootElement.EnumerateArray().Select(x => x.Clone()).ToArray();
    }

    private static bool InvalidColumn(string column) => column.Length is < 1 or > 80;

    private static bool? Compare(string? left, string? right, ValueKind kind, decimal tolerance)
    {
        if (tolerance is < 0 or > 1_000_000 || !Enum.IsDefined(kind)) return null;
        if (left is null || right is null) return left == right;
        if (kind == ValueKind.Text || left.Length == 0 || right.Length == 0) return string.Equals(left, right, StringComparison.Ordinal);
        if (kind == ValueKind.Date)
            return DateOnly.TryParseExact(left, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var a) &&
                DateOnly.TryParseExact(right, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var b) ? a == b : null;
        if (!TryNumber(left, kind, out var expected) || !TryNumber(right, kind, out var actual)) return null;
        return Math.Abs(expected - actual) <= tolerance;
    }

    private static bool TryNumber(string value, ValueKind kind, out decimal number)
    {
        value = value.Trim();
        if (kind == ValueKind.Percentage) value = value.TrimEnd('%').TrimEnd();
        return decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out number) &&
            number is >= -1_000_000_000_000_000m and <= 1_000_000_000_000_000m &&
            (kind != ValueKind.Count || number >= 0 && decimal.Truncate(number) == number);
    }
}
