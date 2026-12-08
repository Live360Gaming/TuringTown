using System.Text;

namespace TuringTown.Tests.Architecture;

/// <summary>
/// Source text split into what the boundary rules read: the code with comments and string contents blanked (so a name
/// in a comment or a message is not a reference), the code with only comments blanked (for import paths), and the
/// string literals. Blanked text keeps its newlines, so line positions still hold. Good enough for this repository's C#
/// and JavaScript, not a full parser.
/// </summary>
internal sealed record SourceText(string Code, string NoComments, IReadOnlyList<(int Position, string Text)> Literals)
{
    public static SourceText CSharp(string source) => new Lexer(source, javaScript: false).Run();

    public static SourceText JavaScript(string source) => new Lexer(source, javaScript: true).Run();

    private sealed class Lexer(string s, bool javaScript)
    {
        private readonly StringBuilder _code = new(s.Length);
        private readonly StringBuilder _noComments = new(s.Length);
        private readonly List<(int, string)> _literals = [];
        private int _i;

        public SourceText Run()
        {
            Code(stopAtBrace: false);
            return new SourceText(_code.ToString(), _noComments.ToString(), _literals);
        }

        private char At(int offset) => _i + offset < s.Length ? s[_i + offset] : '\0';

        private void Keep(char c)
        {
            _code.Append(c);
            _noComments.Append(c);
        }

        private void BlankComment(char c)
        {
            char b = c == '\n' ? '\n' : ' ';
            _code.Append(b);
            _noComments.Append(b);
        }

        private void BlankString(char c)
        {
            _code.Append(c == '\n' ? '\n' : ' ');
            _noComments.Append(c);
        }

        /// <summary>Code until the end, or until the '}' closing an interpolation hole when <paramref name="stopAtBrace"/>.</summary>
        private void Code(bool stopAtBrace)
        {
            int depth = 0;
            while (_i < s.Length)
            {
                char c = s[_i];
                if (c == '/' && At(1) == '/')
                {
                    while (_i < s.Length && s[_i] != '\n') BlankComment(s[_i++]);
                }
                else if (c == '/' && At(1) == '*')
                {
                    BlankComment(s[_i++]);
                    BlankComment(s[_i++]);
                    while (_i < s.Length && !(s[_i] == '*' && At(1) == '/')) BlankComment(s[_i++]);
                    if (_i < s.Length)
                    {
                        BlankComment(s[_i++]);
                        BlankComment(s[_i++]);
                    }
                }
                else if (javaScript && c == '/' && StartsRegex())
                {
                    Regex();
                }
                else if (c == '"' || (javaScript && c == '\''))
                {
                    bool verbatim = !javaScript && (Prev(1) == '@' || (Prev(1) == '$' && Prev(2) == '@'));
                    bool interpolated = !javaScript && (Prev(1) == '$' || (Prev(1) == '@' && Prev(2) == '$'));
                    String(c, verbatim, interpolated);
                }
                else if (javaScript && c == '`')
                {
                    String('`', verbatim: true, interpolated: true);
                }
                else if (!javaScript && c == '\'')
                {
                    // A char literal.
                    Keep(s[_i++]);
                    while (_i < s.Length && s[_i] != '\'')
                    {
                        if (s[_i] == '\\') BlankString(s[_i++]);
                        if (_i < s.Length) BlankString(s[_i++]);
                    }
                    if (_i < s.Length) Keep(s[_i++]);
                }
                else
                {
                    if (stopAtBrace && c == '{') depth++;
                    if (stopAtBrace && c == '}' && depth-- == 0) return;
                    Keep(s[_i++]);
                }
            }
        }

        private char Prev(int back) => _i - back >= 0 ? s[_i - back] : '\0';

        private void String(char quote, bool verbatim, bool interpolated)
        {
            int start = _i;
            StringBuilder text = new();
            Keep(s[_i++]);
            while (_i < s.Length)
            {
                char c = s[_i];
                bool hole = interpolated && (javaScript ? c == '$' && At(1) == '{' : c == '{' && At(1) != '{');
                if (hole)
                {
                    if (javaScript) BlankString(s[_i++]);
                    BlankString(s[_i++]);
                    Code(stopAtBrace: true);
                    if (_i < s.Length) BlankString(s[_i++]);
                    continue;
                }
                if (interpolated && !javaScript && c == '{' && At(1) == '{')
                {
                    text.Append('{');
                    BlankString(s[_i++]);
                    BlankString(s[_i++]);
                    continue;
                }
                if (c == quote && verbatim && !javaScript && At(1) == quote)
                {
                    text.Append(quote);
                    BlankString(s[_i++]);
                    BlankString(s[_i++]);
                    continue;
                }
                if (c == quote) break;
                if (c == '\\' && !(verbatim && !javaScript))
                {
                    BlankString(s[_i++]);
                    if (_i < s.Length) text.Append(s[_i]);
                    if (_i < s.Length) BlankString(s[_i++]);
                    continue;
                }
                if (c == '\n' && !verbatim) break;
                text.Append(c);
                BlankString(s[_i++]);
            }
            if (_i < s.Length && s[_i] == quote) Keep(s[_i++]);
            _literals.Add((start, text.ToString()));
        }

        /// <summary>A '/' starts a regular expression after an operator or an opening bracket, never after a value.</summary>
        private bool StartsRegex()
        {
            for (int j = _i - 1; j >= 0; j--)
            {
                char p = s[j];
                if (char.IsWhiteSpace(p)) continue;
                if ("(,=:[!&|?{};+-*%<>~^".Contains(p)) return true;
                if (char.IsLetter(p))
                {
                    int end = j;
                    while (j >= 0 && char.IsLetter(s[j])) j--;
                    string word = s[(j + 1)..(end + 1)];
                    return word is "return" or "typeof" or "case" or "in" or "of";
                }
                return false;
            }
            return true;
        }

        private void Regex()
        {
            Keep(s[_i++]);
            bool inClass = false;
            while (_i < s.Length && s[_i] != '\n')
            {
                char c = s[_i];
                if (c == '\\')
                {
                    BlankString(s[_i++]);
                    if (_i < s.Length) BlankString(s[_i++]);
                    continue;
                }
                if (c == '[') inClass = true;
                else if (c == ']') inClass = false;
                else if (c == '/' && !inClass) break;
                BlankString(s[_i++]);
            }
            if (_i < s.Length && s[_i] == '/') Keep(s[_i++]);
        }
    }
}
