namespace MiniSQL.Core.Parsing.Ast;

public enum LiteralKind
{
    Null,
    Integer,
    Float,
    String,
    Boolean
}

public enum UnaryOperator
{
    Plus,
    Negate,
    Not
}

public enum BinaryOperator
{
    // Логічні
    Or,
    And,

    // Порівняння
    Equal,
    NotEqual,
    Less,
    LessOrEqual,
    Greater,
    GreaterOrEqual,

    // Арифметичні
    Add,
    Subtract,
    Multiply,
    Divide
}

/// <summary>
/// Базовий вузол синтаксичного дерева для будь-якого SQL-виразу.
/// </summary>
public abstract record ExpressionNode;

public sealed record LiteralExpression(LiteralKind Kind, object? Value) : ExpressionNode;

public sealed record ColumnReferenceExpression(string? TableName, string ColumnName) : ExpressionNode;

public sealed record UnaryExpression(UnaryOperator Operator, ExpressionNode Operand) : ExpressionNode;

public sealed record BinaryExpression(
    ExpressionNode Left,
    BinaryOperator Operator,
    ExpressionNode Right) : ExpressionNode;

public sealed record IsNullExpression(ExpressionNode Operand, bool IsNegated) : ExpressionNode;
