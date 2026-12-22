namespace ReLunacy.Utility.CodeEditor;

/// <summary>Colours ActionScript 2 for the code editor with the same theme as Lua, redone when the text changes.</summary>
public sealed class As2SyntaxHighlighter(TextDocument document)
{
    private static readonly HashSet<string> Keywords =
    [
        "break", "case", "class", "continue", "default", "delete", "do", "dynamic", "else", "extends", "for", "function", "get", "if", "in",
        "instanceof", "new", "private", "public", "return", "set", "static", "super", "switch", "this", "typeof", "var", "void", "while", "with",
        "true", "false", "null", "undefined",
    ];
    private static readonly HashSet<string> Classes =
    [
        "Array", "Boolean", "Color", "Date", "Function", "Key", "Math", "Mouse", "MovieClip", "Number", "Object", "Stage", "String", "TextField", "TextFormat",
    ];

    private readonly Dictionary<int, List<TextSpan>> _lines = [];
    private int _version = -1;
    private LuaEditorTheme? _theme;

    public IReadOnlyList<TextSpan> ForLine(int line, LuaEditorTheme theme)
    {
        if (_version != document.Version || !ReferenceEquals(theme, _theme)) Rebuild(theme);
        return _lines.TryGetValue(line, out var spans) ? spans : [];
    }

    private void Rebuild(LuaEditorTheme theme)
    {
        _version = document.Version;
        _theme = theme;
        _lines.Clear();
        bool comment = false;
        for (int n = 0; n < document.LineCount; n++)
        {
            string s = document[n];
            var spans = new List<TextSpan>();
            void Add(int start, int end, LuaEditorThemeRole role) { if (end > start) spans.Add(new TextSpan(start, end - start, theme.ColourFor(role))); }
            int i = 0;
            while (i < s.Length)
            {
                if (comment)
                {
                    int close = s.IndexOf("*/", i, StringComparison.Ordinal), end = close < 0 ? s.Length : close + 2;
                    Add(i, end, LuaEditorThemeRole.Comment);
                    comment = close < 0;
                    i = end;
                    continue;
                }
                char c = s[i];
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { Add(i, s.Length, LuaEditorThemeRole.Comment); break; }
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '*') { comment = true; Add(i, i + 2, LuaEditorThemeRole.Comment); i += 2; continue; }
                int from = i;
                if (c is '"' or '\'')
                {
                    for (i++; i < s.Length && s[i] != c; i++) if (s[i] == '\\') i++;
                    i = Math.Min(s.Length, i + 1);
                    Add(from, i, LuaEditorThemeRole.String);
                }
                else if (char.IsDigit(c))
                {
                    while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '.')) i++;
                    Add(from, i, LuaEditorThemeRole.Number);
                }
                else if (char.IsLetter(c) || c is '_' or '$')
                {
                    while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '_' or '$')) i++;
                    string word = s[from..i];
                    bool member = from > 0 && s[from - 1] == '.';
                    int after = i;
                    while (after < s.Length && s[after] == ' ') after++;
                    bool called = after < s.Length && s[after] == '(';
                    if (!member && Keywords.Contains(word)) Add(from, i, LuaEditorThemeRole.Keyword);
                    else if (!member && (Classes.Contains(word) || !called && word.Length > 1 && char.IsUpper(c) && word.Any(char.IsLower))) Add(from, i, LuaEditorThemeRole.Class);
                    else if (called) Add(from, i, member ? LuaEditorThemeRole.Method : LuaEditorThemeRole.Function);
                    else if (member) Add(from, i, LuaEditorThemeRole.Field);
                }
                else
                {
                    i++;
                    if (!char.IsWhiteSpace(c)) Add(from, i, LuaEditorThemeRole.Operator);
                }
            }
            if (spans.Count > 0) _lines[n] = spans;
        }
    }
}
