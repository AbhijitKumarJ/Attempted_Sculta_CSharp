namespace Sculta.Language.Pipe;

internal enum PipeTokenKind : byte
{
    Eof = 0,
    Newline,
    Ident,
    Number,
    String,
    LParen,
    RParen,
    LBracket,
    RBracket,
    Comma,
    Equals,
    Pipe,
    Plus,
    Minus,
    Star,
    Slash,
    SlashSlash,
    Percent,
    Colon,
    EqEq,
    BangEq,
    Less,
    LessEq,
    Greater,
    GreaterEq,
}

internal readonly record struct PipeToken(
    PipeTokenKind Kind,
    string Text,
    double NumericValue,
    int Line);

