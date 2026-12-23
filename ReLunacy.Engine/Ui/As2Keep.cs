using System.Text.RegularExpressions;

namespace ReLunacy.Engine.Ui;

/// <summary>Carries a change made to a script's code over to its source as written, comments and layout included.</summary>
public static class As2Keep
{
    /// <param name="written">The source as written.</param>
    /// <param name="before">The same script read back from its code.</param>
    /// <param name="after">The changed script, read back from its code.</param>
    /// <returns>Null when the changed lines aren't written the way the code reads.</returns>
    public static string? Carry(string written, string before, string after)
    {
        string[] was = before.Split('\n'), now = after.Split('\n');
        var text = written.Split('\n').ToList();
        // Each run of changed lines, the last first so that the lines above keep their place.
        foreach (var (from, count, with) in Hunks(was, now).AsEnumerable().Reverse())
        {
            // An added line goes after the one before it.
            bool add = count == 0;
            if (add && from == 0) return null;
            int first = add ? from - 1 : from, length = add ? 1 : count;
            var lines = Enumerable.Range(0, text.Count).Where(i => Bare(text[i]).Length > 0).ToList();
            var wanted = Enumerable.Range(first, length).Select(i => was[i].Trim()).Where(l => l.Length > 0).ToList();
            if (wanted.Count == 0) return null;
            int best = -1, most = -1;
            for (int k = 0; k + wanted.Count <= lines.Count; k++)
            {
                if (!Enumerable.Range(0, wanted.Count).All(j => Bare(text[lines[k + j]]) == wanted[j])) continue;
                int near = Alike(k - 1, first - 1, -1) + Alike(k + wanted.Count, first + length, 1);
                if (near > most) (best, most) = (k, near);
            }
            if (best < 0) return null;
            int at = lines[best], to = lines[best + wanted.Count - 1];
            if (add) text.InsertRange(to + 1, with);
            else
            {
                text.RemoveRange(at, to - at + 1);
                text.InsertRange(at, with);
            }

            // How many lines around are the same, to tell repeated ones apart.
            int Alike(int k, int i, int step)
            {
                int same = 0;
                for (; k >= 0 && k < lines.Count && i >= 0 && i < was.Length && same < 60; i += step)
                {
                    if (was[i].Trim().Length == 0) continue;
                    if (Bare(text[lines[k]]) != was[i].Trim()) break;
                    same++;
                    k += step;
                }
                return same;
            }
        }
        return string.Join('\n', text);
    }

    /// <summary>Where a line of the script read back from its code is in the source as written.</summary>
    /// <param name="names">The written names of the line's locals, by the ones they have read back (loc1, loc2...).</param>
    public static int LineIn(string written, string read, int line, Dictionary<string, string>? names = null)
    {
        if (line <= 0 || written == read) return line;
        string[] from = read.Split('\n'), to = [.. written.Split('\n').Select(Bare)];
        // The nearest line above that is written the same, and as many times before.
        for (int i = Math.Min(line, from.Length) - 1; i >= 0; i--)
        {
            string wanted = from[i].Trim();
            if (wanted.Length < 2) continue;
            var same = Written(wanted);
            int left = from.Take(i).Count(l => same.IsMatch(l.Trim()));
            for (int j = 0; j < to.Length; j++)
            {
                if (same.Match(to[j]) is not { Success: true } match || left-- > 0) continue;
                if (names != null && i == line - 1)
                    foreach (Group g in match.Groups) if (g.Name.StartsWith("loc", StringComparison.Ordinal)) names[g.Name] = g.Value;
                return j + 1;
            }
        }
        return 1;
    }

    /// <summary>Matches a line whatever its locals are called.</summary>
    private static Regex Written(string line)
    {
        var seen = new HashSet<string>();
        return new Regex("^" + Regex.Replace(Regex.Escape(line), @"\bloc\d+\b", m => seen.Add(m.Value) ? $@"(?<{m.Value}>[\w$]+)" : $@"\k<{m.Value}>") + "$", RegexOptions.CultureInvariant);
    }

    /// <summary>A line without its spaces around and the comment at its end.</summary>
    private static string Bare(string line)
    {
        char quote = '\0';
        for (int i = 0; i < line.Length; i++)
        {
            if (quote != '\0') { if (line[i] == '\\') i++; else if (line[i] == quote) quote = '\0'; }
            else if (line[i] is '"' or '\'') quote = line[i];
            else if (line[i] == '/' && i + 1 < line.Length && line[i + 1] == '/') return line[..i].Trim();
        }
        return line.Trim();
    }

    private static List<(int From, int Count, List<string> With)> Hunks(string[] a, string[] b)
    {
        int start = 0, end = 0;
        while (start < a.Length && start < b.Length && a[start] == b[start]) start++;
        while (end < a.Length - start && end < b.Length - start && a[^(end + 1)] == b[^(end + 1)]) end++;
        int n = a.Length - start - end, m = b.Length - start - end;
        if (n == 0 && m == 0) return [];
        // Too far apart to be an edit of a few lines.
        if ((long)n * m > 4_000_000) return [(start, n, [.. b[start..(b.Length - end)]])];
        var common = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--) for (int j = m - 1; j >= 0; j--) common[i, j] = a[start + i] == b[start + j] ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);
        var hunks = new List<(int, int, List<string>)>();
        for (int i = 0, j = 0; i < n || j < m;)
        {
            if (i < n && j < m && a[start + i] == b[start + j]) { i++; j++; continue; }
            int from = i;
            var with = new List<string>();
            while ((i < n || j < m) && !(i < n && j < m && a[start + i] == b[start + j]))
                if (j >= m || i < n && common[i + 1, j] >= common[i, j + 1]) i++; else with.Add(b[start + j++]);
            hunks.Add((start + from, i - from, with));
        }
        return hunks;
    }
}
