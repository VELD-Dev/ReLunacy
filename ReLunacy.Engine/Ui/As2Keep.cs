using System.Text.RegularExpressions;

namespace ReLunacy.Engine.Ui;

/// <summary>Carries a change made to a script's code over to its source as written, comments and layout included.</summary>
public static partial class As2Keep
{
    private enum K { Word, Number, Text, Sign }
    private readonly record struct Tok(K Kind, string Text, double Value, int Start, int End);

    private static List<Tok> Read(string s)
    {
        var list = new List<Tok>();
        foreach (Match m in Lexer().Matches(s))
        {
            if (m.Groups["skip"].Success) continue;
            var kind = m.Groups["word"].Success ? K.Word : m.Groups["num"].Success ? K.Number : m.Groups["text"].Success ? K.Text : K.Sign;
            double value = kind != K.Number ? 0 : m.Value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToInt64(m.Value[2..], 16)
                : double.TryParse(m.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : double.NaN;
            // Either quote says the same.
            list.Add(new Tok(kind, kind == K.Text ? m.Value[1..^1].Replace("\\'", "'").Replace("\\\"", "\"") : m.Value, value, m.Index, m.Index + m.Length));
        }
        return list;
    }

    [GeneratedRegex("""(?<skip>\s+|//[^\n]*|/\*.*?\*/)|(?<text>"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*')|(?<num>0[xX][0-9a-fA-F]+|(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?)|(?<word>[A-Za-z_$][\w$]*)|(?<sign>>>>=|===|!==|>>>|<<=|>>=|&&|\|\||[-+*/%&|^=!<>]=|\+\+|--|<<|>>|.)""", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex Lexer();

    private static bool Unnamed(Tok t) => t.Kind == K.Word && t.Text.Length > 3 && t.Text.StartsWith("loc", StringComparison.Ordinal) && t.Text[3..].All(char.IsAsciiDigit);

    /// <summary>A local that lost its name (loc1) stands for any.</summary>
    private static bool Equal(Tok a, Tok b) => Exact(a, b) || a.Kind == K.Word && b.Kind == K.Word && (Unnamed(a) && Named(b) || Unnamed(b) && Named(a));
    private static bool Exact(Tok a, Tok b) => a.Kind == b.Kind && (a.Kind == K.Number ? a.Value.Equals(b.Value) : a.Text == b.Text);
    private static bool Named(Tok t) => !As2Builtins.Keywords.Contains(t.Text) && t.Text is not ("_root" or "_global" or "_parent");

    /// <summary>Whether two scripts are the same but for layout, comments and the names of locals.</summary>
    public static bool Same(string a, string b)
    {
        var (x, y) = (Read(a), Read(b));
        return x.Count == y.Count && !x.Where((t, i) => !Equal(t, y[i])).Any();
    }

    /// <summary>For each token of one text, the same token of the other; -1 for none.</summary>
    private static int[] Align(List<Tok> a, List<Tok> b, Func<Tok, Tok, bool> equal)
    {
        var to = new int[a.Count];
        Array.Fill(to, -1);
        for (int i = 0, j = 0; i < a.Count && j < b.Count;)
        {
            if (equal(a[i], b[j])) { to[i++] = j++; continue; }
            // The nearest place where both go on alike.
            bool found = false;
            for (int far = 1; far < 600 && !found; far++)
                for (int skip = 0; skip <= far && !found; skip++)
                {
                    int x = i + skip, y = j + far - skip, n = 0;
                    while (n < 4 && x + n < a.Count && y + n < b.Count && equal(a[x + n], b[y + n])) n++;
                    if (n < 4 && !(n > 0 && x + n == a.Count && y + n == b.Count)) continue;
                    (i, j, found) = (x, y, true);
                }
            if (!found) break;
        }
        return to;
    }

    /// <param name="written">The source as written.</param>
    /// <param name="before">The same script read back from its code.</param>
    /// <param name="after">The changed script, read back from its code.</param>
    /// <returns>Null when what changed can't be found in the source.</returns>
    public static string? Carry(string written, string before, string after)
    {
        var (w, b, a) = (Read(written), Read(before), Read(after));
        int[] inWritten = Align(b, w, Equal), inAfter = Align(b, a, Exact);
        var edits = new List<(int From, int To, string Text)>();
        for (int i = 0, k = 0; i < b.Count || k < a.Count;)
        {
            if (i < b.Count && inAfter[i] == k) { i++; k++; continue; }
            int from = i, start = k;
            while (i < b.Count && inAfter[i] < 0) i++;
            k = i < b.Count ? inAfter[i] : a.Count;
            // The new words, their locals under the names written nearby.
            int at = start < k ? a[start].Start : 0, end = start < k ? a[k - 1].End : 0;
            bool adds = from == i;
            if (adds) { if (from == 0 || start == 0) return null; at = a[start - 1].End; }
            string text = after[at..end];
            for (int t = k - 1; t >= start; t--)
                if (Unnamed(a[t]) && NameOf(a[t].Text, from) is { } name) text = text[..(a[t].Start - at)] + name + text[(a[t].End - at)..];
            if (adds)
            {
                if (inWritten[from - 1] is not (>= 0 and var last)) return null;
                int place = w[last].End;
                // A comment at the end of the line stays with it.
                if (text.StartsWith('\n') && written.IndexOf('\n', place) is var line && (line < 0 ? written[place..] : written[place..line]).TrimStart().StartsWith("//", StringComparison.Ordinal)) place = line < 0 ? written.Length : line;
                edits.Add((place, place, text));
                continue;
            }
            if (inWritten[from] is not (>= 0 and var first) || inWritten[i - 1] is not (>= 0 and var final) || final < first) return null;
            int cut = w[first].Start;
            // Nothing in their place: the space ahead goes too.
            if (text.Length == 0 && first > 0 && string.IsNullOrWhiteSpace(written[w[first - 1].End..cut])) cut = w[first - 1].End;
            edits.Add((cut, w[final].End, text));
        }
        for (int e = 1; e < edits.Count; e++) if (edits[e].From < edits[e - 1].To) return null;
        for (int e = edits.Count - 1; e >= 0; e--) written = written[..edits[e].From] + edits[e].Text + written[edits[e].To..];
        return written;

        string? NameOf(string unnamed, int near)
        {
            for (int far = 0; far < b.Count; far++)
                foreach (int i in (int[])[near - far, near + far])
                    if (i >= 0 && i < b.Count && b[i].Text == unnamed && b[i].Kind == K.Word && inWritten[i] >= 0) return w[inWritten[i]].Text;
            return null;
        }
    }

    /// <summary>The line in the source as written of a line in the script read back, and the written names of its locals.</summary>
    public static int LineIn(string written, string read, int line, Dictionary<string, string>? names = null)
    {
        if (line <= 0 || written == read) return line;
        var (w, r) = (Read(written), Read(read));
        int[] to = Align(r, w, Equal);
        int start = 0;
        for (int n = 1; n < line && start >= 0; n++) start = read.IndexOf('\n', start) + 1 is > 0 and var next ? next : -1;
        if (start < 0) return 1;
        int end = read.IndexOf('\n', start) is >= 0 and var e ? e : read.Length, found = -1;
        for (int i = 0; i < r.Count && r[i].Start < end; i++)
        {
            if (to[i] < 0) continue;
            if (r[i].Start < start) { found = w[to[i]].Start; continue; }
            if (names == null || !Unnamed(r[i])) { if (names == null) { found = w[to[i]].Start; break; } }
            else names[r[i].Text] = w[to[i]].Text;
            if (found < 0 || names != null && !names.ContainsKey("")) { found = w[to[i]].Start; names?.TryAdd("", ""); }
        }
        names?.Remove("");
        return found < 0 ? 1 : written.AsSpan(0, found).Count('\n') + 1;
    }
}
