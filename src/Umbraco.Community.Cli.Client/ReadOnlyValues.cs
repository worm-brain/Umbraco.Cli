using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Umbraco.Community.Cli.Client;

/// <summary>
/// Refuses an update body whose read-only keys differ from the item (#491, ADR 0017). The update
/// does not write them, so a changed one would report a change that never happened. Values are
/// compared by meaning, not text, so what <c>get</c> printed still matches after another tool has
/// reformatted it.
/// </summary>
internal static class ReadOnlyValues
{
    private const string SetByUmbraco =
        "set by Umbraco; if the item was saved after the body was read, read the item again";

    /// <summary>Throws when a value in <paramref name="given"/> differs from the item's.</summary>
    /// <param name="given">The body's read-only keys; a key it leaves out is not compared.</param>
    /// <param name="current">The item as <c>get</c> prints it. A key it lacks counts as null.</param>
    /// <param name="remedies">What to do instead, per key; any other key is one Umbraco sets.</param>
    /// <exception cref="InvalidArgumentException">Names each differing key's path and its remedy.</exception>
    public static void Check(
        JsonObject given,
        JsonObject current,
        IReadOnlyDictionary<string, string> remedies
    )
    {
        var changed = given
            .Where(g => !Same(g.Key, g.Value, current[g.Key]))
            .Select(g => $"$.{g.Key} ({remedies.GetValueOrDefault(g.Key, SetByUmbraco)})")
            .ToList();
        if (changed.Count > 0)
            throw new InvalidArgumentException(
                $"--json-body changes {(changed.Count == 1 ? "a read-only key" : "read-only keys")}, "
                    + $"which an update does not write: {string.Join(", ", changed)}. Nothing was "
                    + "changed. Leave such a key out, or give the value 'get' prints."
            );
    }

    /// <summary>Whether two values of a key mean the same.</summary>
    /// <param name="key">The key, which decides how its text is compared.</param>
    /// <param name="given">The body's value.</param>
    /// <param name="current">The item's value.</param>
    /// <returns>
    /// True when they match. An object matches when every key the body gives does: a body may name
    /// a type by its id or alias alone. An array matches in any order.
    /// </returns>
    private static bool Same(string key, JsonNode? given, JsonNode? current)
    {
        switch (given, current)
        {
            case (null, null):
                return true;
            case (JsonObject g, null):
                return g.All(p => p.Value is null);
            case (JsonObject g, JsonObject c):
                return g.All(p => Same(p.Key, p.Value, c[p.Key]));
            case (JsonArray g, JsonArray c):
                var unmatched = c.ToList();
                return g.Count == c.Count
                    && g.All(item =>
                    {
                        var at = unmatched.FindIndex(u => Same(key, item, u));
                        if (at >= 0)
                            unmatched.RemoveAt(at);
                        return at >= 0;
                    });
            case (JsonValue g, JsonValue c)
                when g.GetValueKind() == JsonValueKind.String
                    && c.GetValueKind() == JsonValueKind.String:
                return SameText(key, g.GetValue<string>(), c.GetValue<string>());
            default:
                return JsonNode.DeepEquals(given, current);
        }
    }

    /// <summary>Whether two strings mean the same for their key.</summary>
    private static bool SameText(string key, string given, string current)
    {
        if (given == current)
            return true;
        if (key.EndsWith("Date", StringComparison.Ordinal))
            // Less than a millisecond apart is the same instant: JavaScript's dates, for one,
            // drop the finer digits Umbraco returns.
            return TryDate(given, out var g)
                && TryDate(current, out var c)
                && (g - c).Duration() < TimeSpan.FromMilliseconds(1);
        // Umbraco resolves an alias in any case, so the case is not a change of type.
        if (key == "alias")
            return string.Equals(given, current, StringComparison.OrdinalIgnoreCase);
        return key == "id"
            && Guid.TryParse(given, out var left)
            && Guid.TryParse(current, out var right)
            && left == right;
    }

    private static bool TryDate(string text, out DateTimeOffset date) =>
        DateTimeOffset.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal,
            out date
        );
}
