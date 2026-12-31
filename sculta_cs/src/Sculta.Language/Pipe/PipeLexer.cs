using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Sculta.Language.Pipe;

internal static class PipeLexer
{
    public static List<PipeToken> Tokenize(string source)
    {
        var tokens = new List<PipeToken>(64);
        int i = source.Length > 0 && source[0] == '\uFEFF' ? 1 : 0;
        int n = source.Length;
        int line = 1;
        int nesting = 0; // Suppresses significant newlines inside () and []

        while (i < n)
        {
            char c = source[i];

            if (c is ' ' or '\t' or '\r')
            {
                i++;
                continue;
            }

            if (c == '#')
            {
                while (i < n && source[i] != '\n') i++;
                continue;
            }

            if (c == '\n')
            {
                line++;
                i++;
                if (nesting == 0 && tokens.Count > 0 && tokens[^1].Kind != PipeTokenKind.Newline)
                {
                    // Peek ahead: if next non-whitespace/non-comment token is '|', suppress newline for multi-line pipes
                    int look = i;
                    while (look < n)
                    {
                        char lc = source[look];
                        if (lc is ' ' or '\t' or '\r' or '\n') { look++; continue; }
                        if (lc == '#') { while (look < n && source[look] != '\n') look++; continue; }
                        break;
                    }

                    if (look < n && source[look] == '|')
                    {
                        continue;
                    }

                    tokens.Add(new PipeToken(PipeTokenKind.Newline, "\n", 0.0, line - 1));
                }

                continue;
            }

            if (c == ';')
            {
                i++;
                if (nesting == 0 && tokens.Count > 0 && tokens[^1].Kind != PipeTokenKind.Newline)
                {
                    tokens.Add(new PipeToken(PipeTokenKind.Newline, ";", 0.0, line));
                }

                continue;
            }

            switch (c)
            {
                case '(':
                    nesting++;
                    tokens.Add(new PipeToken(PipeTokenKind.LParen, "(", 0.0, line));
                    i++;
                    continue;
                case ')':
                    if (nesting > 0) nesting--;
                    tokens.Add(new PipeToken(PipeTokenKind.RParen, ")", 0.0, line));
                    i++;
                    continue;
                case '[':
                    nesting++;
                    tokens.Add(new PipeToken(PipeTokenKind.LBracket, "[", 0.0, line));
                    i++;
                    continue;
                case ']':
                    if (nesting > 0) nesting--;
                    tokens.Add(new PipeToken(PipeTokenKind.RBracket, "]", 0.0, line));
                    i++;
                    continue;
                case ',':
                    tokens.Add(new PipeToken(PipeTokenKind.Comma, ",", 0.0, line));
                    i++;
                    continue;
                case '=':
                    if (i + 1 < n && source[i + 1] == '=')
                    {
                        tokens.Add(new PipeToken(PipeTokenKind.EqEq, "==", 0.0, line));
                        i += 2;
                    }
                    else
                    {
                        tokens.Add(new PipeToken(PipeTokenKind.Equals, "=", 0.0, line));
                        i++;
                    }
                    continue;
                case '!':
                    if (i + 1 < n && source[i + 1] == '=')
                    {
                        tokens.Add(new PipeToken(PipeTokenKind.BangEq, "!=", 0.0, line));
                        i += 2;
                        continue;
                    }
                    throw new FormatException($"Line {line}: unexpected character '!'.");
                case '<':
                    if (i + 1 < n && source[i + 1] == '=')
                    {
                        tokens.Add(new PipeToken(PipeTokenKind.LessEq, "<=", 0.0, line));
                        i += 2;
                    }
                    else
                    {
                        tokens.Add(new PipeToken(PipeTokenKind.Less, "<", 0.0, line));
                        i++;
                    }
                    continue;
                case '>':
                    if (i + 1 < n && source[i + 1] == '=')
                    {
                        tokens.Add(new PipeToken(PipeTokenKind.GreaterEq, ">=", 0.0, line));
                        i += 2;
                    }
                    else
                    {
                        tokens.Add(new PipeToken(PipeTokenKind.Greater, ">", 0.0, line));
                        i++;
                    }
                    continue;
                case '|':
                    tokens.Add(new PipeToken(PipeTokenKind.Pipe, "|", 0.0, line));
                    i++;
                    continue;
                case '+':
                    tokens.Add(new PipeToken(PipeTokenKind.Plus, "+", 0.0, line));
                    i++;
                    continue;
                case '-':
                    tokens.Add(new PipeToken(PipeTokenKind.Minus, "-", 0.0, line));
                    i++;
                    continue;
                case '*':
                    tokens.Add(new PipeToken(PipeTokenKind.Star, "*", 0.0, line));
                    i++;
                    continue;
                case '/':
                    if (i + 1 < n && source[i + 1] == '/')
                    {
                        tokens.Add(new PipeToken(PipeTokenKind.SlashSlash, "//", 0.0, line));
                        i += 2;
                    }
                    else
                    {
                        tokens.Add(new PipeToken(PipeTokenKind.Slash, "/", 0.0, line));
                        i++;
                    }
                    continue;
                case '%':
                    tokens.Add(new PipeToken(PipeTokenKind.Percent, "%", 0.0, line));
                    i++;
                    continue;
                case ':':
                    tokens.Add(new PipeToken(PipeTokenKind.Colon, ":", 0.0, line));
                    i++;
                    continue;
            }

            if (c is '"' or '\'')
            {
                char quote = c;
                int startLine = line;
                i++;
                var sb = new StringBuilder();
                bool closed = false;
                while (i < n)
                {
                    char sc = source[i++];
                    if (sc == quote)
                    {
                        closed = true;
                        break;
                    }

                    if (sc == '\\' && i < n)
                    {
                        char esc = source[i++];
                        sb.Append(esc switch
                        {
                            'n' => '\n',
                            't' => '\t',
                            'r' => '\r',
                            '\\' => '\\',
                            '"' => '"',
                            '\'' => '\'',
                            _ => esc,
                        });
                    }
                    else
                    {
                        if (sc == '\n') line++;
                        sb.Append(sc);
                    }
                }

                if (!closed)
                {
                    throw new FormatException($"Line {startLine}: unterminated string literal.");
                }

                tokens.Add(new PipeToken(PipeTokenKind.String, sb.ToString(), 0.0, startLine));
                continue;
            }

            if (char.IsDigit(c) || (c == '.' && i + 1 < n && char.IsDigit(source[i + 1])))
            {
                int start = i;
                bool seenDot = c == '.';
                i++;
                while (i < n)
                {
                    char nc = source[i];
                    if (char.IsDigit(nc)) { i++; continue; }
                    if (nc == '.' && !seenDot) { seenDot = true; i++; continue; }
                    if (nc is 'e' or 'E')
                    {
                        i++;
                        if (i < n && source[i] is '+' or '-') i++;
                        continue;
                    }

                    break;
                }

                string numText = source[start..i];
                if (!double.TryParse(numText, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
                {
                    throw new FormatException($"Line {line}: invalid numeric literal '{numText}'.");
                }

                tokens.Add(new PipeToken(PipeTokenKind.Number, numText, val, line));
                continue;
            }

            if (char.IsLetter(c) || c == '_')
            {
                int start = i;
                i++;
                while (i < n && (char.IsLetterOrDigit(source[i]) || source[i] == '_'))
                {
                    i++;
                }

                string ident = source[start..i];
                tokens.Add(new PipeToken(PipeTokenKind.Ident, ident, 0.0, line));
                continue;
            }

            throw new FormatException($"Line {line}: unexpected character '{c}'.");
        }

        tokens.Add(new PipeToken(PipeTokenKind.Eof, string.Empty, 0.0, line));
        return tokens;
    }
}

