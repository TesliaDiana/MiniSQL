using FluentAssertions;
using MiniSQL.Core.Binding;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Parsing.Ast;
using MiniSQL.Core.Storage;
using MiniSQL.Tests.Fuzzing;
using MiniSQL.Tests.Binding;
using Xunit;

namespace MiniSQL.Tests.Mutation;

public sealed class BinderTypingAndValidationTests
{
    private readonly Binder _binder;

    public BinderTypingAndValidationTests()
    {
        var catalog = new FakeCatalog();
        _binder = new Binder(catalog);

        catalog.Add("users", new Schema(
        [
            new ColumnDef("id", DataType.Int32, IsNullable: false),
            new ColumnDef("name", DataType.String, IsNullable: false),
            new ColumnDef("balance", DataType.Double, IsNullable: true),
            new ColumnDef("is_active", DataType.Boolean, IsNullable: false)
        ]));

        catalog.Add("orders", new Schema(
        [
            new ColumnDef("id", DataType.Int32, IsNullable: false),
            new ColumnDef("user_id", DataType.Int32, IsNullable: false)
        ]));

        catalog.Add("items", new Schema(
        [
            new ColumnDef("id", DataType.Int32, IsNullable: false),
            new ColumnDef("order_id", DataType.Int32, IsNullable: false)
        ]));
    }

    // ---------- Хелпери ----------

    private static ColumnReferenceExpression Col(string name) => new(null, name);
    private static LiteralExpression Int(long value) => new(LiteralKind.Integer, value);
    private static LiteralExpression Dbl(double value) => new(LiteralKind.Float, value);
    private static LiteralExpression Str(string value) => new(LiteralKind.String, value);
    private static LiteralExpression Bool(bool value) => new(LiteralKind.Boolean, value);
    private static LiteralExpression Null() => new(LiteralKind.Null, null);

    private static SelectStatement SelectWhere(ExpressionNode where) =>
        new([new StarSelectItem()], "users", where);

    private static SelectStatement SelectItems(params ExpressionNode[] items) =>
        new(items.Select(item => (SelectItemNode)new ExpressionSelectItem(item)).ToList(), "users");

    private static InsertStatement InsertRow(params ExpressionNode[] values) => new("users", null, [values]);

    private BoundSelectStatement BindSelect(SelectStatement statement) =>
        Assert.IsType<BoundSelectStatement>(_binder.Bind(statement));

    private static ColumnDefinitionNode IntColumn(string name = "id") => new(name, SqlTypeKind.Int, null, true);

    // ---------- Вузли та значення, яких Binder не знає (публічні AST-записи можна успадкувати) ----------

    private sealed record UnknownStatement : StatementNode;
    private sealed record UnknownSelectItem : SelectItemNode;
    private sealed record UnknownExpression : ExpressionNode;

    [Fact]
    public void Bind_UnknownNodeKinds_ShouldThrowNamingTheNode()
    {
        Action statement = () => _binder.Bind(new UnknownStatement());
        Action selectItem = () => _binder.Bind(new SelectStatement([new UnknownSelectItem()], "users"));
        Action expression = () => _binder.Bind(SelectItems(new UnknownExpression()));

        statement.Should().Throw<ExecutionException>().WithMessage("*Unsupported statement type: UnknownStatement*");
        selectItem.Should().Throw<ExecutionException>().WithMessage("*Unsupported SELECT item: UnknownSelectItem*");
        expression.Should().Throw<ExecutionException>().WithMessage("*Unsupported expression type: UnknownExpression*");
    }

    [Fact]
    public void BindLiteral_WithValueOfWrongClrType_ShouldThrowNamingTheValue()
    {
        Action integer = () => _binder.Bind(SelectItems(new LiteralExpression(LiteralKind.Integer, "x")));
        Action number = () => _binder.Bind(SelectItems(new LiteralExpression(LiteralKind.Float, "x")));
        Action text = () => _binder.Bind(SelectItems(new LiteralExpression(LiteralKind.String, 5)));
        Action boolean = () => _binder.Bind(SelectItems(new LiteralExpression(LiteralKind.Boolean, 1)));
        Action kind = () => _binder.Bind(SelectItems(new LiteralExpression((LiteralKind)99, null)));

        integer.Should().Throw<ExecutionException>().WithMessage("*Invalid integer literal value: 'x'*");
        number.Should().Throw<ExecutionException>().WithMessage("*Invalid float literal value: 'x'*");
        text.Should().Throw<ExecutionException>().WithMessage("*Invalid string literal value: '5'*");
        boolean.Should().Throw<ExecutionException>().WithMessage("*Invalid boolean literal value: '1'*");
        kind.Should().Throw<ExecutionException>().WithMessage("*Unsupported literal kind: 99*");
    }

    [Fact]
    public void Bind_UnknownOperatorsAndSqlTypes_ShouldThrowNamingThem()
    {
        Action unary = () => _binder.Bind(SelectItems(new UnaryExpression((UnaryOperator)99, Int(1))));
        Action binary = () => _binder.Bind(SelectItems(new BinaryExpression(Int(1), (BinaryOperator)99, Int(2))));
        Action type = () => _binder.Bind(new CreateTableStatement("fresh",
            [new ColumnDefinitionNode("c", (SqlTypeKind)99, null, true)]));

        unary.Should().Throw<ExecutionException>().WithMessage("*Unsupported unary operator: 99*");
        binary.Should().Throw<ExecutionException>().WithMessage("*Unsupported binary operator: 99*");
        type.Should().Throw<ExecutionException>().WithMessage("*Unsupported SQL type: 99*");
    }

    [Fact]
    public void Bind_ConditionAndUnaryErrors_ShouldNameTheClauseAndTheOperator()
    {
        Action where = () => _binder.Bind(SelectWhere(Col("id")));
        Action negateText = () => _binder.Bind(SelectItems(new UnaryExpression(UnaryOperator.Negate, Col("name"))));

        where.Should().Throw<ExecutionException>()
            .WithMessage("WHERE clause must evaluate to Boolean, but got Int32.");
        negateText.Should().Throw<ExecutionException>()
            .WithMessage("Unary operator 'Negate' requires a numeric operand, but got String.");
    }

    // ---------- Аргументи ----------

    [Fact]
    public void Binder_ShouldRejectNullCatalogAndNullStatement()
    {
        Action ctor = () => new Binder(null!);
        Action bind = () => _binder.Bind(null!);

        ctor.Should().Throw<ArgumentNullException>();
        bind.Should().Throw<ArgumentNullException>();
    }

    // ---------- CREATE TABLE ----------

    [Fact]
    public void BindCreateTable_ShouldRejectBlankNamesAndEmptyColumnLists()
    {
        Action blankTable = () => _binder.Bind(new CreateTableStatement("  ", [IntColumn()]));
        Action noColumns = () => _binder.Bind(new CreateTableStatement("fresh", []));
        Action blankColumn = () => _binder.Bind(new CreateTableStatement("fresh", [IntColumn("  ")]));

        blankTable.Should().Throw<ExecutionException>().WithMessage("*Table name cannot be empty*");
        noColumns.Should().Throw<ExecutionException>().WithMessage("*must have at least one column*");
        blankColumn.Should().Throw<ExecutionException>().WithMessage("*Column name cannot be empty*");
    }

    [Fact]
    public void BindCreateTable_VarcharLength_ShouldRequirePositiveValueOnStringsOnly()
    {
        Action zero = () => _binder.Bind(
            new CreateTableStatement("fresh", [new ColumnDefinitionNode("c", SqlTypeKind.String, 0, true)]));
        Action onInt = () => _binder.Bind(
            new CreateTableStatement("fresh", [new ColumnDefinitionNode("c", SqlTypeKind.Int, 5, true)]));
        Action valid = () => _binder.Bind(
            new CreateTableStatement("fresh", [new ColumnDefinitionNode("c", SqlTypeKind.String, 1, true)]));

        zero.Should().Throw<ExecutionException>().WithMessage("*length must be greater than zero*");
        onInt.Should().Throw<ExecutionException>().WithMessage("*Length specifier is not supported*");
        valid.Should().NotThrow();
    }

    // ---------- INSERT ----------

    [Fact]
    public void BindInsert_ShouldRejectEmptyRowListEmptyColumnListDuplicatesAndWrongValueCounts()
    {
        var oneValue = new IReadOnlyList<ExpressionNode>[] { new ExpressionNode[] { Int(1) } };
        var goodThenShort = new IReadOnlyList<ExpressionNode>[]
        {
            new ExpressionNode[] { Int(1), Str("a"), Null(), Bool(true) },
            new ExpressionNode[] { Int(1) }
        };

        Action noRows = () => _binder.Bind(
            new InsertStatement("users", null, Array.Empty<IReadOnlyList<ExpressionNode>>()));
        Action noColumns = () => _binder.Bind(new InsertStatement("users", Array.Empty<string>(), oneValue));
        Action duplicate = () => _binder.Bind(new InsertStatement("users", ["id", "ID"], oneValue));
        Action firstRowShort = () => _binder.Bind(new InsertStatement("users", null, oneValue));
        Action secondRowShort = () => _binder.Bind(new InsertStatement("users", null, goodThenShort));

        noRows.Should().Throw<ExecutionException>().WithMessage("*at least one row*");
        noColumns.Should().Throw<ExecutionException>().WithMessage("*column list cannot be empty*");
        duplicate.Should().Throw<ExecutionException>().WithMessage("*Duplicate column 'ID'*");
        firstRowShort.Should().Throw<ExecutionException>().WithMessage("*INSERT row 1 has 1 value(s), expected 4*");
        secondRowShort.Should().Throw<ExecutionException>().WithMessage("*INSERT row 2 has 1 value(s), expected 4*");
    }

    [Theory]
    [InlineData(2147483647L, true)]
    [InlineData(-2147483648L, true)]
    [InlineData(2147483648L, false)]
    [InlineData(-2147483649L, false)]
    [InlineData(3000000000L, false)]
    public void BindInsert_IntegerLiteralRange_ShouldMatchInt32(long value, bool fits)
    {
        Action act = () => _binder.Bind(InsertRow(Int(value), Str("a"), Null(), Bool(true)));

        if (fits)
        {
            act.Should().NotThrow();
        }
        else
        {
            act.Should().Throw<ExecutionException>().WithMessage("*out of Int32 range*");
        }
    }

    [Fact]
    public void BindInsert_NegatedInt32MinValue_ShouldBindWhilePlusOfSameLiteralShouldNot()
    {
        var bound = Assert.IsType<BoundInsertStatement>(_binder.Bind(
            InsertRow(new UnaryExpression(UnaryOperator.Negate, Int(2147483648L)), Str("a"), Null(), Bool(true))));

        Assert.IsType<BoundLiteralExpression>(bound.Rows[0][0]).Value
            .Should().Be(DataValue.FromInt32(int.MinValue));

        Action plus = () => _binder.Bind(
            InsertRow(new UnaryExpression(UnaryOperator.Plus, Int(2147483648L)), Str("a"), Null(), Bool(true)));
        plus.Should().Throw<ExecutionException>().WithMessage("*out of Int32 range*");
    }

    [Fact]
    public void BindInsert_ShouldRejectColumnReferencesAndWrongValueTypes()
    {
        Action columnInValues = () => _binder.Bind(InsertRow(Col("id"), Str("a"), Null(), Bool(true)));
        Action textIntoDouble = () => _binder.Bind(InsertRow(Int(1), Str("a"), Str("not a number"), Bool(true)));

        columnInValues.Should().Throw<ExecutionException>().WithMessage("*cannot be referenced in this context*");
        textIntoDouble.Should().Throw<ExecutionException>().WithMessage("*Type mismatch for column 'balance'*");
    }

    // ---------- SELECT: структура ----------

    [Fact]
    public void BindSelect_ShouldValidateLimitOffsetAndSelectList()
    {
        Action negativeLimit = () => _binder.Bind(new SelectStatement([new StarSelectItem()], "users", Limit: -1));
        Action negativeOffset = () => _binder.Bind(new SelectStatement([new StarSelectItem()], "users", Offset: -1));
        Action zeroes = () => _binder.Bind(new SelectStatement([new StarSelectItem()], "users", Limit: 0, Offset: 0));
        Action emptyList = () => _binder.Bind(new SelectStatement([], "users"));

        negativeLimit.Should().Throw<ExecutionException>().WithMessage("*LIMIT cannot be negative*");
        negativeOffset.Should().Throw<ExecutionException>().WithMessage("*OFFSET cannot be negative*");
        zeroes.Should().NotThrow();
        emptyList.Should().Throw<ExecutionException>().WithMessage("*SELECT list cannot be empty*");
    }

    [Fact]
    public void BindSelect_ShouldRejectSameTableTwiceInLaterJoinAndUnknownStarQualifier()
    {
        var firstJoin = new JoinClause(
            "orders",
            new BinaryExpression(
                new ColumnReferenceExpression("users", "id"),
                BinaryOperator.Equal,
                new ColumnReferenceExpression("orders", "user_id")));

        var repeated = new SelectStatement(
            [new StarSelectItem()],
            "users",
            Joins: [firstJoin, new JoinClause("USERS", Bool(true))]);

        Action twice = () => _binder.Bind(repeated);
        Action ghostStar = () => _binder.Bind(new SelectStatement([new StarSelectItem("ghost")], "users"));

        twice.Should().Throw<ExecutionException>().WithMessage("*referenced more than once*");
        ghostStar.Should().Throw<ExecutionException>().WithMessage("*Unknown table qualifier 'ghost'*");
    }

    [Fact]
    public void BindSelect_ShouldRejectAmbiguousAliasInOrderBy()
    {
        var statement = new SelectStatement(
            [new ExpressionSelectItem(Col("id"), "x"), new ExpressionSelectItem(Col("balance"), "x")],
            "users",
            OrderBy: [new OrderByItem(Col("x"))]);

        Action act = () => _binder.Bind(statement);

        act.Should().Throw<ExecutionException>().WithMessage("*Ambiguous alias 'x'*");
    }

    [Fact]
    public void BindSelect_OutputColumns_ShouldCarryTypeAndNullabilityOfEachExpressionKind()
    {
        var bound = BindSelect(SelectItems(
            Col("id"),                                                     // 0: NOT NULL колонка
            Col("balance"),                                                // 1: nullable колонка
            new IsNullExpression(Col("id"), false),                        // 2: IS NULL ніколи не NULL
            new BinaryExpression(Col("id"), BinaryOperator.Add, Int(1)),   // 3: вираз може бути NULL
            Int(5),                                                        // 4: літерал не NULL
            Null()));                                                      // 5: літерал NULL

        bound.OutputSchema.Columns.Select(c => c.IsNullable)
            .Should().Equal(false, true, false, true, false, true);
        bound.OutputSchema.Columns.Select(c => c.Type)
            .Should().Equal(
                DataType.Int32, DataType.Double, DataType.Boolean, DataType.Int32, DataType.Int32, DataType.String);
    }

    // ---------- Типізація виразів ----------

    [Fact]
    public void BindUnaryNot_ShouldRequireBooleanOrNullOperand()
    {
        Action notInt = () => _binder.Bind(SelectWhere(new UnaryExpression(UnaryOperator.Not, Col("id"))));
        Action notNull = () => _binder.Bind(SelectWhere(new UnaryExpression(UnaryOperator.Not, Null())));
        Action notBool = () => _binder.Bind(SelectWhere(new UnaryExpression(UnaryOperator.Not, Col("is_active"))));

        notInt.Should().Throw<ExecutionException>().WithMessage("*'NOT' requires a Boolean operand*");
        notNull.Should().NotThrow();
        notBool.Should().NotThrow();
    }

    [Fact]
    public void BindLogicalOperators_ShouldRejectNonBooleanOnEitherSideAndNameTheTypes()
    {
        Action leftBad = () => _binder.Bind(
            SelectWhere(new BinaryExpression(Col("id"), BinaryOperator.And, Col("is_active"))));
        Action rightBad = () => _binder.Bind(
            SelectWhere(new BinaryExpression(Col("is_active"), BinaryOperator.Or, Col("id"))));
        Action nullAndInt = () => _binder.Bind(
            SelectWhere(new BinaryExpression(Null(), BinaryOperator.And, Col("id"))));
        Action nullAndBool = () => _binder.Bind(
            SelectWhere(new BinaryExpression(Null(), BinaryOperator.And, Col("is_active"))));

        leftBad.Should().Throw<ExecutionException>().WithMessage("*requires Boolean operands*got Int32 and Boolean*");
        rightBad.Should().Throw<ExecutionException>().WithMessage("*got Boolean and Int32*");
        nullAndInt.Should().Throw<ExecutionException>().WithMessage("*got NULL and Int32*");
        nullAndBool.Should().NotThrow();
    }

    [Fact]
    public void BindArithmetic_ShouldRejectNonNumericOperandOnEitherSide()
    {
        Action leftText = () => _binder.Bind(
            SelectItems(new BinaryExpression(Col("name"), BinaryOperator.Add, Int(1))));
        Action rightText = () => _binder.Bind(
            SelectItems(new BinaryExpression(Int(1), BinaryOperator.Add, Col("name"))));

        leftText.Should().Throw<ExecutionException>().WithMessage("*requires numeric operands*got String and Int32*");
        rightText.Should().Throw<ExecutionException>().WithMessage("*got Int32 and String*");
    }

    [Fact]
    public void BindArithmetic_ShouldWidenIntOperandToDoubleAndTypeNullOperandsByTheOtherSide()
    {
        var bound = BindSelect(SelectItems(
            new BinaryExpression(Col("balance"), BinaryOperator.Multiply, Int(2)),   // 0: Double * Int
            new BinaryExpression(Int(2), BinaryOperator.Multiply, Col("balance")),   // 1: Int * Double
            new BinaryExpression(Col("id"), BinaryOperator.Add, Int(1)),             // 2: Int + Int
            new BinaryExpression(Null(), BinaryOperator.Add, Int(1)),                // 3: NULL + Int
            new BinaryExpression(Dbl(1.5), BinaryOperator.Add, Null()),              // 4: Double + NULL
            new BinaryExpression(Null(), BinaryOperator.Add, Null())));              // 5: NULL + NULL

        var doubleTimesInt = Assert.IsType<BoundBinaryExpression>(bound.Columns[0].Expression);
        doubleTimesInt.ResultType.Should().Be(DataType.Double);
        doubleTimesInt.Left.Should().BeOfType<BoundColumnExpression>();
        doubleTimesInt.Right.Should().BeOfType<BoundCastExpression>();

        var intTimesDouble = Assert.IsType<BoundBinaryExpression>(bound.Columns[1].Expression);
        intTimesDouble.ResultType.Should().Be(DataType.Double);
        intTimesDouble.Left.Should().BeOfType<BoundCastExpression>();
        intTimesDouble.Right.Should().BeOfType<BoundColumnExpression>();

        var intPlusInt = Assert.IsType<BoundBinaryExpression>(bound.Columns[2].Expression);
        intPlusInt.ResultType.Should().Be(DataType.Int32);
        intPlusInt.Left.Should().BeOfType<BoundColumnExpression>();
        intPlusInt.Right.Should().BeOfType<BoundLiteralExpression>();

        bound.Columns[3].Expression.ResultType.Should().Be(DataType.Int32);
        bound.Columns[4].Expression.ResultType.Should().Be(DataType.Double);
        bound.Columns[5].Expression.ResultType.Should().BeNull();
        bound.OutputSchema[5].Type.Should().Be(DataType.String);
    }

    [Fact]
    public void BindComparison_ShouldAllowNullOperandsAndWidenIntOnTheLeft()
    {
        var nullEquals = BindSelect(SelectWhere(new BinaryExpression(Null(), BinaryOperator.Equal, Int(1))));
        nullEquals.WhereClause!.ResultType.Should().Be(DataType.Boolean);

        Action textEqualsNull = () => _binder.Bind(
            SelectWhere(new BinaryExpression(Col("name"), BinaryOperator.Equal, Null())));
        textEqualsNull.Should().NotThrow();

        var intLessThanDouble = Assert.IsType<BoundBinaryExpression>(
            BindSelect(SelectWhere(new BinaryExpression(Int(5), BinaryOperator.Less, Col("balance")))).WhereClause);
        intLessThanDouble.Left.Should().BeOfType<BoundCastExpression>();
        intLessThanDouble.Right.Should().BeOfType<BoundColumnExpression>();
    }

    [Fact]
    public void BindComparison_ShouldRejectIntVersusStringAndStringVersusDouble()
    {
        Action intText = () => _binder.Bind(
            SelectWhere(new BinaryExpression(Col("id"), BinaryOperator.Equal, Str("x"))));
        Action textDouble = () => _binder.Bind(
            SelectWhere(new BinaryExpression(Col("name"), BinaryOperator.Equal, Dbl(1.5))));

        intText.Should().Throw<ExecutionException>().WithMessage("*Cannot apply operator*Int32 and String*");
        textDouble.Should().Throw<ExecutionException>().WithMessage("*Cannot apply operator*String and Double*");
    }

    [Fact]
    public void Bind_UnknownQualifiedColumnInSingleTable_ShouldNameColumnWithoutTablePrefix()
    {
        Action act = () => _binder.Bind(SelectItems(new ColumnReferenceExpression("users", "nope")));

        act.Should().Throw<ExecutionException>().WithMessage("Column 'nope' does not exist*");
    }
    
    [Fact]
    public void BindSelect_OnConditionNamingLaterJoinedTable_ShouldSayItIsJoinedLaterNotUnknown()
    {
        static BinaryExpression Eq(string leftTable, string left, string rightTable, string right) => new(
            new ColumnReferenceExpression(leftTable, left), BinaryOperator.Equal,
            new ColumnReferenceExpression(rightTable, right));

        var laterTable = new SelectStatement(
            [new StarSelectItem()], "users",
            Joins:
            [
                new JoinClause("orders", Eq("users", "id", "items", "id")),
                new JoinClause("items", Eq("items", "order_id", "orders", "id"))
            ]);
        var ghostTable = new SelectStatement(
            [new StarSelectItem()], "users",
            Joins: [new JoinClause("orders", Eq("users", "id", "ghost", "id"))]);

        Action later = () => _binder.Bind(laterTable);
        Action ghost = () => _binder.Bind(ghostTable);

        later.Should().Throw<ExecutionException>().WithMessage(
            "*Table 'items' is joined after this condition*only the tables to its left (column reference 'items.id')*");
        ghost.Should().Throw<ExecutionException>().WithMessage("*Unknown table qualifier 'ghost'*");
    }

    // ---------- UPDATE ----------

    [Fact]
    public void BindUpdate_WithoutAssignments_ShouldThrow()
    {
        Action act = () => _binder.Bind(new UpdateStatement("users", []));

        act.Should().Throw<ExecutionException>().WithMessage("*at least one column assignment*");
    }
}
