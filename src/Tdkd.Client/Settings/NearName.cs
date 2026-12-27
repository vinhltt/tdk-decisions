namespace Tdkd.Client.Settings;

/// <summary>Finds the name that somebody probably meant.</summary>
internal static class NearName
{
    private const int MaxDistance = 2;

    /// <summary>In a name this short, two changes make any other one.</summary>
    private const int ShortName = 3;

    /// <returns>The nearest name, or null when none is near or several are equally near.</returns>
    public static string? Find(string name, IEnumerable<string> known)
    {
        var typed = Simplify(name);
        var limit = typed.Length <= ShortName ? 0 : MaxDistance;
        var near = known
            .Where(candidate => candidate != name)
            .Distinct(StringComparer.Ordinal)
            .Select(candidate => (Name: candidate, Distance: DistanceBetween(typed, Simplify(candidate))))
            .Where(candidate => candidate.Distance <= limit)
            .OrderBy(candidate => candidate.Distance)
            .Take(2)
            .ToList();
        return near switch
        {
            [var only] => only.Name,
            [var first, var second] when first.Distance < second.Distance => first.Name,
            _ => null,
        };
    }

    /// <summary>Upper case and the kind of dash are what people mix up most.</summary>
    private static string Simplify(string name) =>
        name.ToLowerInvariant().Replace("-", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal);

    /// <summary>The number of characters to insert, remove or replace. Stops counting beyond the largest distance.</summary>
    private static int DistanceBetween(string left, string right)
    {
        if (Math.Abs(left.Length - right.Length) > MaxDistance)
        {
            return MaxDistance + 1;
        }

        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        for (var row = 1; row <= left.Length; row++)
        {
            var current = new int[right.Length + 1];
            current[0] = row;
            for (var column = 1; column <= right.Length; column++)
            {
                var replaced = previous[column - 1] + (left[row - 1] == right[column - 1] ? 0 : 1);
                current[column] = Math.Min(replaced, Math.Min(previous[column], current[column - 1]) + 1);
            }

            previous = current;
        }

        return previous[^1];
    }
}
