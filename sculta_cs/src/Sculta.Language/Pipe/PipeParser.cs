using System;
using System.Collections.Generic;

namespace Sculta.Language.Pipe;

internal sealed class PipeParser
{
    private readonly List<PipeToken> _tokens;
    private int _pos;

    public PipeParser(List<PipeToken> tokens) => _tokens = tokens;

    private PipeToken Current => _tokens[_pos];
    private PipeToken Peek(int offset) => _pos + offset < _tokens.Count ? _tokens[_pos + offset] : _tokens[^1];

    public List<PipeStmt> ParseProgram()
    {
        var stmts = new List<PipeStmt>();
        SkipNewlines();

        while (Current.Kind != PipeTokenKind.Eof)
        {
            stmts.Add(ParseStatement());
            if (Current.Kind == PipeTokenKind.Newline)
            {
                SkipNewlines();
            }
            else if (Current.Kind != PipeTokenKind.Eof)
            {
                throw new FormatException(
                    $"Line {Current.Line}: unexpected token '{Current.Text}' after statement.");
            }
        }

        return stmts;
    }

    private PipeStmt ParseStatement()
    {
        int line = Current.Line;

        // def name(p1, p2=default) = expr
        if (Current.Kind == PipeTokenKind.Ident && string.Equals(Current.Text, "def", StringComparison.Ordinal))
        {
            _pos++;
            PipeToken nameTok = Expect(PipeTokenKind.Ident, "macro name after 'def'");
            Expect(PipeTokenKind.LParen, "'(' after macro name");

            var parameters = new List<MacroParam>();
            if (Current.Kind != PipeTokenKind.RParen)
            {
                while (true)
                {
                    PipeToken pName = Expect(PipeTokenKind.Ident, "parameter name");
                    PipeExpr? defVal = null;
                    if (Current.Kind == PipeTokenKind.Equals)
                    {
                        _pos++;
                        defVal = ParseExpr();
                    }

                    parameters.Add(new MacroParam(pName.Text, defVal));
                    if (Current.Kind == PipeTokenKind.Comma)
                    {
                        _pos++;
                        if (Current.Kind == PipeTokenKind.RParen) break;
                        continue;
                    }

                    break;
                }
            }

            Expect(PipeTokenKind.RParen, "')' closing macro parameter list");
            Expect(PipeTokenKind.Equals, "'=' after macro signature");
            PipeExpr body = ParseExpr();
            return new DefMacroStmt(nameTok.Text, parameters, body, line);
        }

        // assert expr [, msg]
        if (Current.Kind == PipeTokenKind.Ident && string.Equals(Current.Text, "assert", StringComparison.Ordinal))
        {
            _pos++;
            PipeExpr cond = ParseExpr();
            PipeExpr? msg = null;
            if (Current.Kind == PipeTokenKind.Comma)
            {
                _pos++;
                msg = ParseExpr();
            }

            return new AssertStmt(cond, msg, line);
        }

        // name = expr
        if (Current.Kind == PipeTokenKind.Ident && Peek(1).Kind == PipeTokenKind.Equals)
        {
            string target = Current.Text;
            _pos += 2;
            PipeExpr value = ParseExpr();
            return new AssignStmt(target, value, line);
        }

        return new ExprStmt(ParseExpr(), line);
    }

    private PipeExpr ParseExpr()
    {
        int line = Current.Line;
        PipeExpr thenExpr = ParsePipeExpr();

        if (Current.Kind == PipeTokenKind.Ident && string.Equals(Current.Text, "if", StringComparison.Ordinal))
        {
            _pos++;
            PipeExpr cond = ParseOrExpr();
            ExpectIdent("else");
            PipeExpr elseExpr = ParseExpr();
            return new TernaryExpr(thenExpr, cond, elseExpr, line);
        }

        return thenExpr;
    }

    private PipeExpr ParsePipeExpr()
    {
        int line = Current.Line;
        PipeExpr seed = ParseOrExpr();

        if (Current.Kind != PipeTokenKind.Pipe)
        {
            return seed;
        }

        var stages = new List<CallExpr>();
        while (Current.Kind == PipeTokenKind.Pipe)
        {
            _pos++;
            PipeExpr stageExpr = ParsePrimary();
            if (stageExpr is CallExpr call)
            {
                stages.Add(call);
            }
            else if (stageExpr is IdentExpr bare)
            {
                // Allow zero-arg bare stage shorthand like `| flat`
                stages.Add(new CallExpr(bare.Name, [], bare.Line));
            }
            else
            {
                throw new FormatException(
                    $"Line {stageExpr.Line}: expected operator call after '|'.");
            }
        }

        return new PipeChainExpr(seed, stages, line);
    }

    private PipeExpr ParseOrExpr()
    {
        PipeExpr left = ParseAndExpr();
        while (Current.Kind == PipeTokenKind.Ident && string.Equals(Current.Text, "or", StringComparison.Ordinal))
        {
            int opLine = Current.Line;
            _pos++;
            left = new LogicExpr("or", left, ParseAndExpr(), opLine);
        }

        return left;
    }

    private PipeExpr ParseAndExpr()
    {
        PipeExpr left = ParseNotExpr();
        while (Current.Kind == PipeTokenKind.Ident && string.Equals(Current.Text, "and", StringComparison.Ordinal))
        {
            int opLine = Current.Line;
            _pos++;
            left = new LogicExpr("and", left, ParseNotExpr(), opLine);
        }

        return left;
    }

    private PipeExpr ParseNotExpr()
    {
        if (Current.Kind == PipeTokenKind.Ident && string.Equals(Current.Text, "not", StringComparison.Ordinal))
        {
            int opLine = Current.Line;
            _pos++;
            if (Current.Kind == PipeTokenKind.LParen)
            {
                _pos++;
                PipeExpr inner = ParseExpr();
                Expect(PipeTokenKind.RParen, "')'");
                return new NotExpr(inner, opLine);
            }

            return new NotExpr(ParseNotExpr(), opLine);
        }

        return ParseCmpExpr();
    }

    private PipeExpr ParseCmpExpr()
    {
        PipeExpr left = ParseAddExpr();
        while (Current.Kind is PipeTokenKind.EqEq or PipeTokenKind.BangEq
            or PipeTokenKind.Less or PipeTokenKind.LessEq
            or PipeTokenKind.Greater or PipeTokenKind.GreaterEq)
        {
            PipeToken op = _tokens[_pos++];
            PipeExpr right = ParseAddExpr();
            left = new BinaryExpr(op.Kind, left, right, op.Line);
        }

        return left;
    }

    private PipeExpr ParseAddExpr()
    {
        PipeExpr left = ParseMulExpr();
        while (Current.Kind is PipeTokenKind.Plus or PipeTokenKind.Minus)
        {
            PipeToken op = _tokens[_pos++];
            PipeExpr right = ParseMulExpr();
            left = new BinaryExpr(op.Kind, left, right, op.Line);
        }

        return left;
    }

    private PipeExpr ParseMulExpr()
    {
        PipeExpr left = ParseUnaryExpr();
        while (Current.Kind is PipeTokenKind.Star or PipeTokenKind.Slash
            or PipeTokenKind.SlashSlash or PipeTokenKind.Percent)
        {
            PipeToken op = _tokens[_pos++];
            PipeExpr right = ParseUnaryExpr();
            left = new BinaryExpr(op.Kind, left, right, op.Line);
        }

        return left;
    }

    private PipeExpr ParseUnaryExpr()
    {
        if (Current.Kind is PipeTokenKind.Plus or PipeTokenKind.Minus)
        {
            PipeToken op = _tokens[_pos++];
            return new UnaryExpr(op.Kind, ParseUnaryExpr(), op.Line);
        }

        return ParsePostfixExpr();
    }

    private PipeExpr ParsePostfixExpr()
    {
        PipeExpr expr = ParsePrimary();
        while (Current.Kind == PipeTokenKind.LBracket)
        {
            int idxLine = Current.Line;
            _pos++;
            PipeExpr index = ParseExpr();
            Expect(PipeTokenKind.RBracket, "']' closing index expression");
            expr = new IndexExpr(expr, index, idxLine);
        }

        return expr;
    }

    private PipeExpr ParsePrimary()
    {
        PipeToken tok = Current;
        switch (tok.Kind)
        {
            case PipeTokenKind.Number:
                _pos++;
                return new NumberExpr(tok.NumericValue, tok.Line);

            case PipeTokenKind.String:
                _pos++;
                return new StringExpr(tok.Text, tok.Line);

            case PipeTokenKind.Ident:
                _pos++;
                if (string.Equals(tok.Text, "true", StringComparison.OrdinalIgnoreCase))
                {
                    return new BoolExpr(true, tok.Line);
                }

                if (string.Equals(tok.Text, "false", StringComparison.OrdinalIgnoreCase))
                {
                    return new BoolExpr(false, tok.Line);
                }

                // Support sharp:35 selector shorthand
                if (Current.Kind == PipeTokenKind.Colon && Peek(1).Kind == PipeTokenKind.Number)
                {
                    _pos++;
                    PipeToken num = _tokens[_pos++];
                    return new StringExpr($"{tok.Text}:{num.Text}", tok.Line);
                }

                if (Current.Kind == PipeTokenKind.LParen)
                {
                    return ParseCall(tok.Text, tok.Line);
                }

                return new IdentExpr(tok.Text, tok.Line);

            case PipeTokenKind.LParen:
                return ParseParenOrTuple();

            case PipeTokenKind.LBracket:
                return ParseListOrComprehension();

            default:
                throw new FormatException(
                    $"Line {tok.Line}: unexpected token '{tok.Text}' in expression.");
        }
    }

    private CallExpr ParseCall(string callee, int line)
    {
        Expect(PipeTokenKind.LParen, "'('");
        var args = new List<CallArg>();

        if (Current.Kind != PipeTokenKind.RParen)
        {
            while (true)
            {
                string? kwName = null;
                if (Current.Kind == PipeTokenKind.Ident && Peek(1).Kind == PipeTokenKind.Equals)
                {
                    kwName = Current.Text;
                    _pos += 2;
                }

                PipeExpr val = ParseExpr();
                args.Add(new CallArg(kwName, val));

                if (Current.Kind == PipeTokenKind.Comma)
                {
                    _pos++;
                    if (Current.Kind == PipeTokenKind.RParen) break;
                    continue;
                }

                break;
            }
        }

        Expect(PipeTokenKind.RParen, $"')' closing '{callee}(...)'");
        return new CallExpr(callee, args, line);
    }

    private PipeExpr ParseParenOrTuple()
    {
        int line = Current.Line;
        Expect(PipeTokenKind.LParen, "'('");

        if (Current.Kind == PipeTokenKind.RParen)
        {
            _pos++;
            return new TupleExpr([], line);
        }

        PipeExpr first = ParseExpr();
        if (Current.Kind != PipeTokenKind.Comma)
        {
            Expect(PipeTokenKind.RParen, "')'");
            return first;
        }

        var items = new List<PipeExpr> { first };
        while (Current.Kind == PipeTokenKind.Comma)
        {
            _pos++;
            if (Current.Kind == PipeTokenKind.RParen) break;
            items.Add(ParseExpr());
        }

        Expect(PipeTokenKind.RParen, "')'");
        return new TupleExpr(items, line);
    }

    private PipeExpr ParseListOrComprehension()
    {
        int line = Current.Line;
        Expect(PipeTokenKind.LBracket, "'['");

        if (Current.Kind == PipeTokenKind.RBracket)
        {
            _pos++;
            return new ListExpr([], line);
        }

        PipeExpr first = ParseExpr();

        // [expr for x in ... if cond ...]
        if (Current.Kind == PipeTokenKind.Ident && string.Equals(Current.Text, "for", StringComparison.Ordinal))
        {
            var clauses = new List<CompClause>();
            while (Current.Kind == PipeTokenKind.Ident && string.Equals(Current.Text, "for", StringComparison.Ordinal))
            {
                _pos++;
                var targets = new List<string>();
                if (Current.Kind == PipeTokenKind.LParen)
                {
                    _pos++;
                    while (Current.Kind != PipeTokenKind.RParen)
                    {
                        targets.Add(Expect(PipeTokenKind.Ident, "loop variable").Text);
                        if (Current.Kind == PipeTokenKind.Comma)
                        {
                            _pos++;
                            if (Current.Kind == PipeTokenKind.RParen) break;
                            continue;
                        }

                        break;
                    }

                    Expect(PipeTokenKind.RParen, "')'");
                }
                else
                {
                    targets.Add(Expect(PipeTokenKind.Ident, "loop variable after 'for'").Text);
                    while (Current.Kind == PipeTokenKind.Comma)
                    {
                        _pos++;
                        targets.Add(Expect(PipeTokenKind.Ident, "loop variable after ','").Text);
                    }
                }

                ExpectIdent("in");

                bool isRange = false;
                var rangeArgs = new List<PipeExpr>();
                PipeExpr? iterable = null;
                if (Current.Kind == PipeTokenKind.Ident &&
                    string.Equals(Current.Text, "range", StringComparison.Ordinal) &&
                    Peek(1).Kind == PipeTokenKind.LParen)
                {
                    isRange = true;
                    _pos += 2;
                    if (Current.Kind != PipeTokenKind.RParen)
                    {
                        while (true)
                        {
                            rangeArgs.Add(ParseExpr());
                            if (Current.Kind == PipeTokenKind.Comma)
                            {
                                _pos++;
                                if (Current.Kind == PipeTokenKind.RParen) break;
                                continue;
                            }

                            break;
                        }
                    }

                    Expect(PipeTokenKind.RParen, "')' closing range(...)");
                }
                else
                {
                    iterable = ParsePipeExpr();
                }

                var filters = new List<PipeExpr>();
                while (Current.Kind == PipeTokenKind.Ident && string.Equals(Current.Text, "if", StringComparison.Ordinal))
                {
                    _pos++;
                    filters.Add(ParseOrExpr());
                }

                clauses.Add(new CompClause(targets, isRange, rangeArgs, iterable, filters));
            }

            Expect(PipeTokenKind.RBracket, "']' closing list comprehension");
            return new ListCompExpr(first, clauses, line);
        }

        var items = new List<PipeExpr> { first };
        while (Current.Kind == PipeTokenKind.Comma)
        {
            _pos++;
            if (Current.Kind == PipeTokenKind.RBracket) break;
            items.Add(ParseExpr());
        }

        Expect(PipeTokenKind.RBracket, "']'");
        return new ListExpr(items, line);
    }

    private void SkipNewlines()
    {
        while (Current.Kind == PipeTokenKind.Newline) _pos++;
    }

    private PipeToken Expect(PipeTokenKind kind, string description)
    {
        if (Current.Kind != kind)
        {
            throw new FormatException(
                $"Line {Current.Line}: expected {description}, got '{Current.Text}'.");
        }

        return _tokens[_pos++];
    }

    private void ExpectIdent(string keyword)
    {
        if (Current.Kind != PipeTokenKind.Ident || !string.Equals(Current.Text, keyword, StringComparison.Ordinal))
        {
            throw new FormatException(
                $"Line {Current.Line}: expected '{keyword}', got '{Current.Text}'.");
        }

        _pos++;
    }
}

