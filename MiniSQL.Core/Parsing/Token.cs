namespace MiniSQL.Core.Parsing;

public readonly record struct Token(TokenType Type, string Lexeme, int Line, int Column)
{
    public override string ToString() => $"{Type}('{Lexeme}') at {Line}:{Column}";
}
