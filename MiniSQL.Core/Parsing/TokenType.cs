namespace MiniSQL.Core.Parsing;

public enum TokenType
{
    // Службові
    EndOfFile,

    // Ідентифікатори та літерали
    Identifier,
    IntegerLiteral,
    FloatLiteral,
    StringLiteral,

    // Ключові слова DDL
    Create,
    Table,
    Drop,
    Not,
    Null,
    Int,
    Text,
    Varchar,
    Bool,
    Double,

    // Ключові слова DML та кляуз
    Insert,
    Into,
    Values,
    Select,
    From,
    Where,
    Update,
    Set,
    Delete,
    Order,
    By,
    Asc,
    Desc,
    Limit,
    Offset,
    As,
    Inner,
    Join,
    On,

    // Логічні оператори та булеві літерали
    And,
    Or,
    Is,
    True,
    False,

    // Символи та пунктуація
    LeftParen,      // (
    RightParen,     // )
    Comma,          // ,
    Semicolon,      // ;
    Dot,            // .

    // Арифметичні та порівняльні оператори
    Plus,           // +
    Minus,          // -
    Star,           // *
    Slash,          // /
    Equal,          // =
    NotEqual,       // != або <>
    Less,           // <
    LessOrEqual,    // <=
    Greater,        // >
    GreaterOrEqual  // >=
}
