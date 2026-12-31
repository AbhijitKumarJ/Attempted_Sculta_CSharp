using System.Collections.Generic;

namespace Sculta.Language.Pipe;

internal abstract record PipeStmt(int Line);

internal sealed record DefMacroStmt(
    string Name,
    IReadOnlyList<MacroParam> Parameters,
    PipeExpr Body,
    int Line) : PipeStmt(Line);

internal sealed record MacroParam(string Name, PipeExpr? DefaultValue);

internal sealed record AssignStmt(string Target, PipeExpr Value, int Line) : PipeStmt(Line);

internal sealed record AssertStmt(PipeExpr Condition, PipeExpr? Message, int Line) : PipeStmt(Line);

internal sealed record ExprStmt(PipeExpr Expression, int Line) : PipeStmt(Line);

internal abstract record PipeExpr(int Line);

internal sealed record NumberExpr(double Value, int Line) : PipeExpr(Line);

internal sealed record StringExpr(string Value, int Line) : PipeExpr(Line);

internal sealed record BoolExpr(bool Value, int Line) : PipeExpr(Line);

internal sealed record IdentExpr(string Name, int Line) : PipeExpr(Line);

internal sealed record UnaryExpr(PipeTokenKind Op, PipeExpr Operand, int Line) : PipeExpr(Line);

internal sealed record NotExpr(PipeExpr Operand, int Line) : PipeExpr(Line);

internal sealed record BinaryExpr(PipeTokenKind Op, PipeExpr Left, PipeExpr Right, int Line) : PipeExpr(Line);

internal sealed record LogicExpr(string Op, PipeExpr Left, PipeExpr Right, int Line) : PipeExpr(Line);

internal sealed record TernaryExpr(PipeExpr ThenExpr, PipeExpr Condition, PipeExpr ElseExpr, int Line) : PipeExpr(Line);

internal sealed record IndexExpr(PipeExpr Target, PipeExpr Index, int Line) : PipeExpr(Line);

internal sealed record TupleExpr(IReadOnlyList<PipeExpr> Items, int Line) : PipeExpr(Line);

internal sealed record ListExpr(IReadOnlyList<PipeExpr> Items, int Line) : PipeExpr(Line);

internal sealed record CompClause(
    IReadOnlyList<string> Targets,
    bool IsRange,
    IReadOnlyList<PipeExpr> RangeArgs,
    PipeExpr? Iterable,
    IReadOnlyList<PipeExpr> Filters);

internal sealed record ListCompExpr(
    PipeExpr ElementExpr,
    IReadOnlyList<CompClause> Clauses,
    int Line) : PipeExpr(Line);

internal sealed record CallArg(string? Name, PipeExpr Value);

internal sealed record CallExpr(
    string Callee,
    IReadOnlyList<CallArg> Args,
    int Line) : PipeExpr(Line);

internal sealed record PipeChainExpr(
    PipeExpr Seed,
    IReadOnlyList<CallExpr> Stages,
    int Line) : PipeExpr(Line);

