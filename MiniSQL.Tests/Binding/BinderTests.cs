using MiniSQL.Core.Binding;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Parsing.Ast;
using MiniSQL.Core.Storage;
using Xunit;

namespace MiniSQL.Tests.Binding;

public sealed class BinderTests : IDisposable
{
    private readonly string _dbPath;
    private readonly DiskStorageManager _diskManager;
    private readonly BufferPoolManager _bufferPool;
    private readonly CatalogManager _catalog;
    private readonly Binder _binder;

    public BinderTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"minisql_binder_{Guid.NewGuid():N}.db");
        _diskManager = new DiskStorageManager(_dbPath);
        _bufferPool = new BufferPoolManager(_diskManager, 16);
        _catalog = CatalogManager.CreateNew(_bufferPool);
        _binder = new Binder(_catalog);

        _catalog.CreateTable("users", new Schema(
        [
            new ColumnDef("id", DataType.Int32, IsNullable: false),
            new ColumnDef("name", DataType.String, IsNullable: false),
            new ColumnDef("balance", DataType.Double, IsNullable: true),
            new ColumnDef("is_active", DataType.Boolean, IsNullable: false)
        ]));
    }

    public void Dispose()
    {
        _bufferPool.FlushAllPages();
        _diskManager.Dispose();
        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }

    private void AssertBindFails(StatementNode statement, string messageFragment)
    {
        var ex = Assert.Throws<ExecutionException>(() => _binder.Bind(statement));
        Assert.Contains(messageFragment, ex.Message);
    }

    [Fact]
    public void BindCreateTable_ValidDefinition_MapsTypesToSchema()
    {
        var stmt = new CreateTableStatement("products",
        [
            new ColumnDefinitionNode("id", SqlTypeKind.Int, null, IsNullable: false),
            new ColumnDefinitionNode("title", SqlTypeKind.String, 100, IsNullable: false),
            new ColumnDefinitionNode("price", SqlTypeKind.Double, null, IsNullable: true),
            new ColumnDefinitionNode("in_stock", SqlTypeKind.Bool, null, IsNullable: false)
        ]);

        var bound = Assert.IsType<BoundCreateTableStatement>(_binder.Bind(stmt));

        Assert.Equal("products", bound.TableName);
        Assert.Equal(4, bound.Schema.Count);
        Assert.Equal(DataType.Int32, bound.Schema[0].Type);
        Assert.Equal(DataType.String, bound.Schema[1].Type);
        Assert.Equal(DataType.Double, bound.Schema[2].Type);
        Assert.Equal(DataType.Boolean, bound.Schema[3].Type);
    }

    [Fact]
    public void BindCreateTable_ExistingTable_ThrowsExecutionException()
    {
        var stmt = new CreateTableStatement("users",
        [
            new ColumnDefinitionNode("id", SqlTypeKind.Int, null, IsNullable: false)
        ]);

        AssertBindFails(stmt, "already exists");
    }

    [Fact]
    public void BindCreateTable_MaxLengthOnInt_ThrowsExecutionException()
    {
        var stmt = new CreateTableStatement("bad_table",
        [
            new ColumnDefinitionNode("id", SqlTypeKind.Int, 10, IsNullable: false)
        ]);

        AssertBindFails(stmt, "Length specifier is not supported");
    }

    [Fact]
    public void BindDropTable_UnknownTable_ThrowsExecutionException()
    {
        AssertBindFails(new DropTableStatement("missing"), "does not exist");
    }

    [Fact]
    public void BindInsert_PartialColumnsAndIntToDoubleCoercion_AlignsRowToSchema()
    {
        var stmt = new InsertStatement(
            "users",
            ["is_active", "name", "id"],
            [[
                new LiteralExpression(LiteralKind.Boolean, true),
                new LiteralExpression(LiteralKind.String, "Alice"),
                new LiteralExpression(LiteralKind.Integer, 1)
            ]]);

        var bound = Assert.IsType<BoundInsertStatement>(_binder.Bind(stmt));

        Assert.Single(bound.Rows);
        var row = bound.Rows[0];
        Assert.Equal(4, row.Count);
        Assert.Equal(DataValue.FromInt32(1), Assert.IsType<BoundLiteralExpression>(row[0]).Value);
        Assert.Equal(DataValue.FromString("Alice"), Assert.IsType<BoundLiteralExpression>(row[1]).Value);
        Assert.True(Assert.IsType<BoundLiteralExpression>(row[2]).Value.IsNull); // пропущена nullable колонка balance
        Assert.Equal(DataValue.FromBoolean(true), Assert.IsType<BoundLiteralExpression>(row[3]).Value);
    }

    [Fact]
    public void BindInsert_IntLiteralIntoDoubleColumn_WrapsInCastExpression()
    {
        var stmt = new InsertStatement(
            "users",
            null,
            [[
                new LiteralExpression(LiteralKind.Integer, 1),
                new LiteralExpression(LiteralKind.String, "Bob"),
                new LiteralExpression(LiteralKind.Integer, 500),
                new LiteralExpression(LiteralKind.Boolean, false)
            ]]);

        var bound = Assert.IsType<BoundInsertStatement>(_binder.Bind(stmt));
        var cast = Assert.IsType<BoundCastExpression>(bound.Rows[0][2]);

        Assert.Equal(DataType.Double, cast.TargetType);
        Assert.Equal(DataType.Int32, cast.Operand.ResultType);
    }

    [Fact]
    public void BindInsert_MissingNotNullColumn_ThrowsExecutionException()
    {
        var stmt = new InsertStatement(
            "users",
            ["id", "balance"], // пропущено name та is_active (NOT NULL)
            [[
                new LiteralExpression(LiteralKind.Integer, 1),
                new LiteralExpression(LiteralKind.Float, 10.5)
            ]]);

        AssertBindFails(stmt, "is NOT NULL and must be specified");
    }

    [Fact]
    public void BindInsert_NullIntoNotNullColumn_ThrowsExecutionException()
    {
        var stmt = new InsertStatement(
            "users",
            null,
            [[
                new LiteralExpression(LiteralKind.Integer, 1),
                new LiteralExpression(LiteralKind.Null, null),
                new LiteralExpression(LiteralKind.Null, null),
                new LiteralExpression(LiteralKind.Boolean, true)
            ]]);

        AssertBindFails(stmt, "cannot be NULL");
    }

    [Fact]
    public void BindSelect_StarWhereNumericPromotionAndOrderByAlias_ResolvesCorrectly()
    {
        var stmt = new SelectStatement(
            Columns:
            [
                new ExpressionSelectItem(new ColumnReferenceExpression("users", "id")),
                new ExpressionSelectItem(
                    new BinaryExpression(
                        new ColumnReferenceExpression(null, "balance"),
                        BinaryOperator.Multiply,
                        new LiteralExpression(LiteralKind.Integer, 2)),
                    Alias: "doubled_balance")
            ],
            TableName: "users",
            WhereClause: new BinaryExpression(
                new ColumnReferenceExpression(null, "balance"),
                BinaryOperator.Greater,
                new LiteralExpression(LiteralKind.Integer, 100)),
            OrderBy: [new OrderByItem(new ColumnReferenceExpression(null, "doubled_balance"), IsDescending: true)],
            Limit: 10,
            Offset: 5);

        var bound = Assert.IsType<BoundSelectStatement>(_binder.Bind(stmt));

        Assert.Equal(2, bound.OutputSchema.Count);
        Assert.Equal("id", bound.OutputSchema[0].Name);
        Assert.Equal(DataType.Int32, bound.OutputSchema[0].Type);
        Assert.Equal("doubled_balance", bound.OutputSchema[1].Name);
        Assert.Equal(DataType.Double, bound.OutputSchema[1].Type);

        // WHERE balance > 100 має перетворити 100 на Double
        var whereBinary = Assert.IsType<BoundBinaryExpression>(bound.WhereClause);
        Assert.Equal(DataType.Boolean, whereBinary.ResultType);
        Assert.IsType<BoundCastExpression>(whereBinary.Right);

        // ORDER BY doubled_balance має резолвитись у вираз balance * 2
        Assert.Single(bound.OrderBy);
        Assert.True(bound.OrderBy[0].IsDescending);
        Assert.IsType<BoundBinaryExpression>(bound.OrderBy[0].Expression);
    }

    [Fact]
    public void BindSelect_StarExpandsAllColumns()
    {
        var stmt = new SelectStatement([new StarSelectItem()], "users");
        var bound = Assert.IsType<BoundSelectStatement>(_binder.Bind(stmt));

        Assert.Equal(4, bound.Columns.Count);
        Assert.Equal(bound.Table.Schema, bound.OutputSchema);
    }

    [Fact]
    public void BindSelect_NonBooleanWhere_ThrowsExecutionException()
    {
        var stmt = new SelectStatement(
            [new StarSelectItem()],
            "users",
            WhereClause: new ColumnReferenceExpression(null, "id"));

        AssertBindFails(stmt, "must evaluate to Boolean");
    }

    [Fact]
    public void BindSelect_IncompatibleComparisonTypes_ThrowsExecutionException()
    {
        var stmt = new SelectStatement(
            [new StarSelectItem()],
            "users",
            WhereClause: new BinaryExpression(
                new ColumnReferenceExpression(null, "name"),
                BinaryOperator.Equal,
                new LiteralExpression(LiteralKind.Integer, 42)));

        AssertBindFails(stmt, "Cannot apply operator");
    }

    [Fact]
    public void BindUpdate_ValidAssignmentAndWhere_BindsSuccessfully()
    {
        var stmt = new UpdateStatement(
            "users",
            [
                new AssignmentNode("balance", new BinaryExpression(
                    new ColumnReferenceExpression(null, "balance"),
                    BinaryOperator.Add,
                    new LiteralExpression(LiteralKind.Integer, 50)))
            ],
            WhereClause: new BinaryExpression(
                new ColumnReferenceExpression(null, "is_active"),
                BinaryOperator.Equal,
                new LiteralExpression(LiteralKind.Boolean, true)));

        var bound = Assert.IsType<BoundUpdateStatement>(_binder.Bind(stmt));

        Assert.Single(bound.Assignments);
        Assert.Equal(2, bound.Assignments[0].ColumnIndex);
        Assert.Equal(DataType.Double, bound.Assignments[0].Value.ResultType);
        Assert.NotNull(bound.WhereClause);
    }

    [Fact]
    public void BindUpdate_DuplicateColumnAssignment_ThrowsExecutionException()
    {
        var stmt = new UpdateStatement(
            "users",
            [
                new AssignmentNode("name", new LiteralExpression(LiteralKind.String, "A")),
                new AssignmentNode("NAME", new LiteralExpression(LiteralKind.String, "B"))
            ]);

        AssertBindFails(stmt, "assigned more than once");
    }

    [Fact]
    public void BindDelete_WithIsNullWhere_BindsSuccessfully()
    {
        var stmt = new DeleteStatement(
            "users",
            WhereClause: new IsNullExpression(new ColumnReferenceExpression(null, "balance"), IsNegated: false));

        var bound = Assert.IsType<BoundDeleteStatement>(_binder.Bind(stmt));
        var isNull = Assert.IsType<BoundIsNullExpression>(bound.WhereClause);

        Assert.False(isNull.IsNegated);
        Assert.Equal(DataType.Boolean, isNull.ResultType);
    }

    private void CreateOrdersTable()
    {
        _catalog.CreateTable("orders", new Schema(
        [
            new ColumnDef("id", DataType.Int32, IsNullable: false),
            new ColumnDef("user_id", DataType.Int32, IsNullable: false),
            new ColumnDef("total", DataType.Double, IsNullable: true)
        ]));
    }

    private static JoinClause UsersOrdersJoin() => new(
        "orders",
        new BinaryExpression(
            new ColumnReferenceExpression("users", "id"),
            BinaryOperator.Equal,
            new ColumnReferenceExpression("orders", "user_id")));

    [Fact]
    public void BindSelect_InnerJoin_ResolvesColumnsToCombinedRowIndices()
    {
        CreateOrdersTable();
        // Об'єднаний рядок: users(id=0, name=1, balance=2, is_active=3) + orders(id=4, user_id=5, total=6)

        var stmt = new SelectStatement(
            [
                new ExpressionSelectItem(new ColumnReferenceExpression("users", "name")),
                new ExpressionSelectItem(new ColumnReferenceExpression("orders", "id"), "order_id"),
                new ExpressionSelectItem(new ColumnReferenceExpression(null, "total"))
            ],
            "users",
            WhereClause: new BinaryExpression(
                new ColumnReferenceExpression("orders", "total"),
                BinaryOperator.Greater,
                new LiteralExpression(LiteralKind.Integer, 10)),
            Joins: [UsersOrdersJoin()]);

        var bound = Assert.IsType<BoundSelectStatement>(_binder.Bind(stmt));

        var join = Assert.Single(bound.Joins);
        Assert.Equal("orders", join.Table.Name);
        var condition = Assert.IsType<BoundBinaryExpression>(join.Condition);
        Assert.Equal(0, Assert.IsType<BoundColumnExpression>(condition.Left).ColumnIndex);
        Assert.Equal(5, Assert.IsType<BoundColumnExpression>(condition.Right).ColumnIndex);

        Assert.Equal(1, Assert.IsType<BoundColumnExpression>(bound.Columns[0].Expression).ColumnIndex);
        Assert.Equal(4, Assert.IsType<BoundColumnExpression>(bound.Columns[1].Expression).ColumnIndex);
        Assert.Equal(6, Assert.IsType<BoundColumnExpression>(bound.Columns[2].Expression).ColumnIndex);

        Assert.Equal("name", bound.OutputSchema[0].Name);
        Assert.Equal("order_id", bound.OutputSchema[1].Name);
        Assert.Equal("total", bound.OutputSchema[2].Name);
        Assert.Equal(DataType.Double, bound.OutputSchema[2].Type);

        // total > 10 -> 10 приводиться до Double
        var where = Assert.IsType<BoundBinaryExpression>(bound.WhereClause);
        Assert.IsType<BoundCastExpression>(where.Right);
    }

    [Fact]
    public void BindSelect_InnerJoin_StarExpandsAllTablesAndQualifiedStarExpandsOne()
    {
        CreateOrdersTable();

        var all = Assert.IsType<BoundSelectStatement>(_binder.Bind(
            new SelectStatement([new StarSelectItem()], "users", Joins: [UsersOrdersJoin()])));
        Assert.Equal(7, all.Columns.Count);
        Assert.Equal(7, all.OutputSchema.Count);

        var ordersOnly = Assert.IsType<BoundSelectStatement>(_binder.Bind(
            new SelectStatement([new StarSelectItem("orders")], "users", Joins: [UsersOrdersJoin()])));
        Assert.Equal(3, ordersOnly.Columns.Count);
        Assert.Equal(4, Assert.IsType<BoundColumnExpression>(ordersOnly.Columns[0].Expression).ColumnIndex);
        Assert.Equal("user_id", ordersOnly.OutputSchema[1].Name);
    }

    [Fact]
    public void BindSelect_InnerJoin_AllowsSameColumnNameFromBothTablesInOutput()
    {
        CreateOrdersTable();

        var stmt = new SelectStatement(
            [
                new ExpressionSelectItem(new ColumnReferenceExpression("users", "id")),
                new ExpressionSelectItem(new ColumnReferenceExpression("orders", "id"))
            ],
            "users",
            Joins: [UsersOrdersJoin()]);

        var bound = Assert.IsType<BoundSelectStatement>(_binder.Bind(stmt));

        Assert.Equal(2, bound.OutputSchema.Count);
        Assert.Equal("id", bound.OutputSchema[0].Name);
        Assert.Equal("id", bound.OutputSchema[1].Name);
    }

    [Fact]
    public void BindSelect_InnerJoin_UnqualifiedColumnPresentInBothTables_ThrowsAmbiguous()
    {
        CreateOrdersTable();

        var stmt = new SelectStatement(
            [new ExpressionSelectItem(new ColumnReferenceExpression(null, "id"))],
            "users",
            Joins: [UsersOrdersJoin()]);

        var ex = Assert.Throws<ExecutionException>(() => _binder.Bind(stmt));
        Assert.Contains("Ambiguous", ex.Message);
    }

    [Fact]
    public void BindSelect_InvalidJoins_ThrowExecutionException()
    {
        CreateOrdersTable();

        // Невідома таблиця в JOIN
        AssertBindFails(new SelectStatement(
            [new StarSelectItem()], "users",
            Joins: [new JoinClause("missing", new LiteralExpression(LiteralKind.Boolean, true))]),
            "does not exist");

        // Та сама таблиця двічі (аліасів немає)
        AssertBindFails(new SelectStatement(
            [new StarSelectItem()], "users",
            Joins: [new JoinClause("users", new LiteralExpression(LiteralKind.Boolean, true))]),
            "referenced more than once");

        // Умова ON не Boolean
        AssertBindFails(new SelectStatement(
            [new StarSelectItem()], "users",
            Joins: [new JoinClause("orders", new ColumnReferenceExpression("users", "id"))]),
            "ON clause must evaluate to Boolean");

        // Невідомий префікс таблиці у WHERE
        AssertBindFails(new SelectStatement(
            [new StarSelectItem()], "users",
            WhereClause: new BinaryExpression(
                new ColumnReferenceExpression("ghost", "id"),
                BinaryOperator.Equal,
                new LiteralExpression(LiteralKind.Integer, 1)),
            Joins: [UsersOrdersJoin()]),
            "Unknown table qualifier 'ghost'");
    }
}
