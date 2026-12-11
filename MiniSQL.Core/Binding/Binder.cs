using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Parsing.Ast;
using MiniSQL.Core.Storage;

namespace MiniSQL.Core.Binding;

public sealed class Binder
{
    private readonly ITableCatalog _catalog;

    public Binder(ITableCatalog catalog)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    }

    public BoundStatement Bind(StatementNode statement)
    {
        ArgumentNullException.ThrowIfNull(statement);

        return statement switch
        {
            CreateTableStatement create => BindCreateTable(create),
            DropTableStatement drop => BindDropTable(drop),
            InsertStatement insert => BindInsert(insert),
            SelectStatement select => BindSelect(select),
            UpdateStatement update => BindUpdate(update),
            DeleteStatement delete => BindDelete(delete),
            _ => throw new ExecutionException($"Unsupported statement type: {statement.GetType().Name}.")
        };
    }

    private BoundCreateTableStatement BindCreateTable(CreateTableStatement stmt)
    {
        if (string.IsNullOrWhiteSpace(stmt.TableName))
        {
            throw new ExecutionException("Table name cannot be empty.");
        }

        string tableName = stmt.TableName.Trim();
        if (_catalog.TableExists(tableName))
        {
            throw new ExecutionException($"Table '{tableName}' already exists.");
        }

        if (stmt.Columns.Count == 0)
        {
            throw new ExecutionException($"Table '{tableName}' must have at least one column.");
        }

        var columns = new ColumnDef[stmt.Columns.Count];
        for (int i = 0; i < stmt.Columns.Count; i++)
        {
            var colNode = stmt.Columns[i];
            if (string.IsNullOrWhiteSpace(colNode.Name))
            {
                throw new ExecutionException("Column name cannot be empty.");
            }

            if (colNode.MaxLength.HasValue)
            {
                if (colNode.TypeKind != SqlTypeKind.String)
                {
                    throw new ExecutionException(
                        $"Length specifier is not supported for type {colNode.TypeKind} in column '{colNode.Name}'.");
                }

                if (colNode.MaxLength.Value <= 0)
                {
                    throw new ExecutionException(
                        $"Column '{colNode.Name}' length must be greater than zero.");
                }
            }

            columns[i] = new ColumnDef(colNode.Name, MapDataType(colNode.TypeKind), colNode.IsNullable);
        }

        var schema = new Schema(columns);
        return new BoundCreateTableStatement(tableName, schema);
    }

    private BoundDropTableStatement BindDropTable(DropTableStatement stmt)
    {
        var table = _catalog.GetTable(stmt.TableName);
        return new BoundDropTableStatement(table.Name);
    }

    private BoundInsertStatement BindInsert(InsertStatement stmt)
    {
        var table = _catalog.GetTable(stmt.TableName);
        var schema = table.Schema;

        if (stmt.Rows.Count == 0)
        {
            throw new ExecutionException("INSERT statement must contain at least one row of values.");
        }

        int[] targetColumnIndices;
        if (stmt.ColumnNames is null)
        {
            targetColumnIndices = new int[schema.Count];
            for (int i = 0; i < schema.Count; i++)
            {
                targetColumnIndices[i] = i;
            }
        }
        else
        {
            if (stmt.ColumnNames.Count == 0)
            {
                throw new ExecutionException("INSERT column list cannot be empty.");
            }

            targetColumnIndices = new int[stmt.ColumnNames.Count];
            var specified = new HashSet<int>();

            for (int i = 0; i < stmt.ColumnNames.Count; i++)
            {
                int colIndex = schema.GetColumnIndex(stmt.ColumnNames[i]);
                if (!specified.Add(colIndex))
                {
                    throw new ExecutionException(
                        $"Duplicate column '{stmt.ColumnNames[i]}' in INSERT column list.");
                }

                targetColumnIndices[i] = colIndex;
            }

            // Перевіряємо, що всі пропущені колонки допускають NULL
            for (int i = 0; i < schema.Count; i++)
            {
                if (!specified.Contains(i) && !schema[i].IsNullable)
                {
                    throw new ExecutionException(
                        $"Column '{schema[i].Name}' is NOT NULL and must be specified in INSERT.");
                }
            }
        }

        var boundRows = new List<IReadOnlyList<BoundExpression>>(stmt.Rows.Count);
        var nullLiteral = new BoundLiteralExpression(DataValue.Null);

        for (int r = 0; r < stmt.Rows.Count; r++)
        {
            var rawRow = stmt.Rows[r];
            if (rawRow.Count != targetColumnIndices.Length)
            {
                throw new ExecutionException(
                    $"INSERT row {r + 1} has {rawRow.Count} value(s), expected {targetColumnIndices.Length}.");
            }

            var alignedRow = new BoundExpression[schema.Count];
            Array.Fill(alignedRow, nullLiteral);

            for (int i = 0; i < rawRow.Count; i++)
            {
                int targetColIndex = targetColumnIndices[i];
                var targetCol = schema[targetColIndex];

                // У VALUES заборонено посилатися на колонки таблиці
                var boundValue = BindExpression(rawRow[i], scope: null);
                alignedRow[targetColIndex] = CoerceForColumn(boundValue, targetCol);
            }

            boundRows.Add(alignedRow);
        }

        return new BoundInsertStatement(table, boundRows);
    }

    private BoundSelectStatement BindSelect(SelectStatement stmt)
    {
        var table = _catalog.GetTable(stmt.TableName);

        if (stmt.Limit is < 0)
        {
            throw new ExecutionException($"LIMIT cannot be negative: {stmt.Limit}.");
        }

        if (stmt.Offset is < 0)
        {
            throw new ExecutionException($"OFFSET cannot be negative: {stmt.Offset}.");
        }

        if (stmt.Columns.Count == 0)
        {
            throw new ExecutionException("SELECT list cannot be empty.");
        }

        // Таблиці, видимі в запиті: головна з FROM та по одній на кожен JOIN.
        // Умова ON кожного JOIN бачить лише таблиці, оголошені до нього включно.
        var scopeTables = new List<TableMetadata> { table };
        var boundJoins = new List<BoundJoin>();

        if (stmt.Joins is not null)
        {
            // Імена всіх таблиць із JOIN: потрібні лише для повідомлення, коли ON називає таблицю, приєднану пізніше
            var joinedTableNames = stmt.Joins.Select(j => j.TableName).ToArray();

            foreach (var join in stmt.Joins)
            {
                var joinTable = _catalog.GetTable(join.TableName);
                if (scopeTables.Any(t => string.Equals(t.Name, joinTable.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new ExecutionException(
                        $"Table '{joinTable.Name}' is referenced more than once in FROM/JOIN (table aliases are not supported).");
                }

                scopeTables.Add(joinTable);
                var condition = BindCondition(join.Condition, new BindScope(scopeTables, joinedTableNames), "ON");
                boundJoins.Add(new BoundJoin(joinTable, condition));
            }
        }

        var scope = new BindScope(scopeTables);

        BoundExpression? boundWhere = stmt.WhereClause is not null
            ? BindCondition(stmt.WhereClause, scope, "WHERE")
            : null;

        var boundColumns = new List<BoundSelectColumn>();
        var outputDefs = new List<ColumnDef>();
        var explicitAliases = new Dictionary<string, List<BoundExpression>>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in stmt.Columns)
        {
            switch (item)
            {
                case StarSelectItem star:
                    bool starMatched = false;
                    int columnOffset = 0;

                    foreach (var scopeTable in scope.Tables)
                    {
                        bool include = star.TableName is null ||
                            string.Equals(star.TableName, scopeTable.Name, StringComparison.OrdinalIgnoreCase);

                        if (include)
                        {
                            starMatched = true;
                            for (int i = 0; i < scopeTable.Schema.Count; i++)
                            {
                                var col = scopeTable.Schema[i];
                                var colExpr = new BoundColumnExpression(columnOffset + i, col.Name, col.Type);
                                boundColumns.Add(new BoundSelectColumn(col.Name, colExpr));
                                outputDefs.Add(col);
                            }
                        }

                        columnOffset += scopeTable.Schema.Count;
                    }

                    if (!starMatched)
                    {
                        throw new ExecutionException(
                            $"Unknown table qualifier '{star.TableName}' in '{star.TableName}.*'.");
                    }
                    break;

                case ExpressionSelectItem exprItem:
                    var boundExpr = BindExpression(exprItem.Expression, scope);
                    string outputName = ResolveSelectOutputName(exprItem, boundExpr, boundColumns.Count);

                    if (!string.IsNullOrWhiteSpace(exprItem.Alias))
                    {
                        string alias = exprItem.Alias.Trim();
                        if (!explicitAliases.TryGetValue(alias, out var list))
                        {
                            list = [];
                            explicitAliases[alias] = list;
                        }
                        list.Add(boundExpr);
                    }

                    boundColumns.Add(new BoundSelectColumn(outputName, boundExpr));

                    bool isNullable = boundExpr switch
                    {
                        BoundColumnExpression bc => scope.GetColumn(bc.ColumnIndex).IsNullable,
                        BoundLiteralExpression bl => bl.Value.IsNull,
                        BoundIsNullExpression => false,
                        _ => true
                    };

                    outputDefs.Add(new ColumnDef(
                        outputName,
                        boundExpr.ResultType ?? DataType.String,
                        isNullable));
                    break;

                default:
                    throw new ExecutionException($"Unsupported SELECT item: {item.GetType().Name}.");
            }
        }

        var outputSchema = Schema.CreateResultSchema(outputDefs);

        var boundOrderBy = new List<BoundOrderByItem>();
        if (stmt.OrderBy is not null)
        {
            foreach (var orderItem in stmt.OrderBy)
            {
                BoundExpression orderExpr;

                // ORDER BY <ціле число> це номер колонки результату (SQL-92 і SQLite)
                if (TryGetOrderByPosition(orderItem.Expression, out long position))
                {
                    if (position < 1 || position > boundColumns.Count)
                    {
                        throw new ExecutionException(
                            $"ORDER BY position {position} is not in select list (1..{boundColumns.Count}).");
                    }

                    orderExpr = boundColumns[(int)position - 1].Expression;
                }
                // Підтримуємо ORDER BY <alias> із SELECT-списку
                else if (orderItem.Expression is ColumnReferenceExpression { TableName: null } colRef &&
                    explicitAliases.TryGetValue(colRef.ColumnName, out var matchedAliases))
                {
                    if (matchedAliases.Count > 1)
                    {
                        throw new ExecutionException($"Ambiguous alias '{colRef.ColumnName}' in ORDER BY.");
                    }

                    orderExpr = matchedAliases[0];
                }
                else
                {
                    orderExpr = BindExpression(orderItem.Expression, scope);
                }

                boundOrderBy.Add(new BoundOrderByItem(orderExpr, orderItem.IsDescending));
            }
        }

        return new BoundSelectStatement(
            table,
            boundJoins,
            boundColumns,
            outputSchema,
            boundWhere,
            boundOrderBy,
            stmt.Limit,
            stmt.Offset);
    }

    private BoundUpdateStatement BindUpdate(UpdateStatement stmt)
    {
        var table = _catalog.GetTable(stmt.TableName);

        if (stmt.Assignments.Count == 0)
        {
            throw new ExecutionException("UPDATE statement must specify at least one column assignment.");
        }

        var assignedColumns = new HashSet<int>();
        var boundAssignments = new List<BoundAssignment>(stmt.Assignments.Count);
        var scope = new BindScope([table]);

        foreach (var assignment in stmt.Assignments)
        {
            int colIndex = table.Schema.GetColumnIndex(assignment.ColumnName);
            if (!assignedColumns.Add(colIndex))
            {
                throw new ExecutionException(
                    $"Column '{assignment.ColumnName}' is assigned more than once in UPDATE.");
            }

            var targetCol = table.Schema[colIndex];
            var boundValue = BindExpression(assignment.Value, scope);
            var coercedValue = CoerceForColumn(boundValue, targetCol);

            boundAssignments.Add(new BoundAssignment(colIndex, targetCol.Name, coercedValue));
        }

        BoundExpression? boundWhere = stmt.WhereClause is not null
            ? BindCondition(stmt.WhereClause, scope, "WHERE")
            : null;

        return new BoundUpdateStatement(table, boundAssignments, boundWhere);
    }

    private BoundDeleteStatement BindDelete(DeleteStatement stmt)
    {
        var table = _catalog.GetTable(stmt.TableName);
        var scope = new BindScope([table]);

        BoundExpression? boundWhere = stmt.WhereClause is not null
            ? BindCondition(stmt.WhereClause, scope, "WHERE")
            : null;

        return new BoundDeleteStatement(table, boundWhere);
    }

    /// <summary>
    /// Номер колонки в ORDER BY: ціле число, можливо зі знаком (+1 це позиція 1, -1 це позиція поза межами, як у SQLite).
    /// </summary>
    private static bool TryGetOrderByPosition(ExpressionNode expression, out long position)
    {
        if (expression is LiteralExpression { Kind: LiteralKind.Integer, Value: long literal })
        {
            position = literal;
            return true;
        }

        if (expression is UnaryExpression
            {
                Operator: UnaryOperator.Negate or UnaryOperator.Plus,
                Operand: LiteralExpression { Kind: LiteralKind.Integer, Value: long signedLiteral }
            } unary)
        {
            position = unary.Operator == UnaryOperator.Negate ? -signedLiteral : signedLiteral;
            return true;
        }

        position = 0;
        return false;
    }

    private BoundExpression BindCondition(ExpressionNode expr, BindScope scope, string clauseName)
    {
        var bound = BindExpression(expr, scope);
        if (bound.ResultType is not null && bound.ResultType != DataType.Boolean)
        {
            throw new ExecutionException(
                $"{clauseName} clause must evaluate to Boolean, but got {bound.ResultType}.");
        }

        return bound;
    }

    private BoundExpression BindExpression(ExpressionNode expr, BindScope? scope)
    {
        return expr switch
        {
            LiteralExpression literal => BindLiteral(literal),
            ColumnReferenceExpression colRef => BindColumnReference(colRef, scope),
            UnaryExpression unary => BindUnary(unary, scope),
            BinaryExpression binary => BindBinary(binary, scope),
            IsNullExpression isNull => new BoundIsNullExpression(BindExpression(isNull.Operand, scope), isNull.IsNegated),
            _ => throw new ExecutionException($"Unsupported expression type: {expr.GetType().Name}.")
        };
    }

    private static BoundLiteralExpression BindLiteral(LiteralExpression literal)
    {
        DataValue value = literal.Kind switch
        {
            LiteralKind.Null => DataValue.Null,
            LiteralKind.Integer => literal.Value switch
            {
                int i => DataValue.FromInt32(i),
                long l when l is >= int.MinValue and <= int.MaxValue => DataValue.FromInt32((int)l),
                long l => throw new ExecutionException($"Integer literal {l} is out of Int32 range."),
                _ => throw new ExecutionException($"Invalid integer literal value: '{literal.Value}'.")
            },
            LiteralKind.Float => literal.Value switch
            {
                double d => DataValue.FromDouble(d),
                float f => DataValue.FromDouble(f),
                decimal m => DataValue.FromDouble((double)m),
                int i => DataValue.FromDouble(i),
                long l => DataValue.FromDouble(l),
                _ => throw new ExecutionException($"Invalid float literal value: '{literal.Value}'.")
            },
            LiteralKind.String => literal.Value is string s
                ? DataValue.FromString(s)
                : throw new ExecutionException($"Invalid string literal value: '{literal.Value}'."),
            LiteralKind.Boolean => literal.Value is bool b
                ? DataValue.FromBoolean(b)
                : throw new ExecutionException($"Invalid boolean literal value: '{literal.Value}'."),
            _ => throw new ExecutionException($"Unsupported literal kind: {literal.Kind}.")
        };

        return new BoundLiteralExpression(value);
    }

    private static BoundColumnExpression BindColumnReference(ColumnReferenceExpression colRef, BindScope? scope)
    {
        if (scope is null)
        {
            throw new ExecutionException($"Column '{colRef.ColumnName}' cannot be referenced in this context.");
        }

        int colIndex = scope.ResolveColumn(colRef.TableName, colRef.ColumnName);
        var col = scope.GetColumn(colIndex);
        return new BoundColumnExpression(colIndex, col.Name, col.Type);
    }

    private BoundExpression BindUnary(UnaryExpression unary, BindScope? scope)
    {
        // Коректна обробка -2147483648 (int.MinValue), якщо парсер зберіг 2147483648 як long
        if (unary.Operator == UnaryOperator.Negate &&
            unary.Operand is LiteralExpression { Kind: LiteralKind.Integer, Value: long l } &&
            l == 2147483648L)
        {
            return new BoundLiteralExpression(DataValue.FromInt32(int.MinValue));
        }

        var operand = BindExpression(unary.Operand, scope);

        switch (unary.Operator)
        {
            case UnaryOperator.Plus:
            case UnaryOperator.Negate:
                if (operand.ResultType is not (null or DataType.Int32 or DataType.Double))
                {
                    throw new ExecutionException(
                        $"Unary operator '{unary.Operator}' requires a numeric operand, but got {operand.ResultType}.");
                }

                return new BoundUnaryExpression(unary.Operator, operand, operand.ResultType);

            case UnaryOperator.Not:
                if (operand.ResultType is not (null or DataType.Boolean))
                {
                    throw new ExecutionException(
                        $"Unary operator 'NOT' requires a Boolean operand, but got {operand.ResultType}.");
                }

                return new BoundUnaryExpression(unary.Operator, operand, DataType.Boolean);

            default:
                throw new ExecutionException($"Unsupported unary operator: {unary.Operator}.");
        }
    }

    private BoundExpression BindBinary(BinaryExpression binary, BindScope? scope)
    {
        var left = BindExpression(binary.Left, scope);
        var right = BindExpression(binary.Right, scope);

        switch (binary.Operator)
        {
            case BinaryOperator.And:
            case BinaryOperator.Or:
                if (left.ResultType is not (null or DataType.Boolean) ||
                    right.ResultType is not (null or DataType.Boolean))
                {
                    throw new ExecutionException(
                        $"Logical operator '{binary.Operator}' requires Boolean operands, " +
                        $"but got {FormatType(left.ResultType)} and {FormatType(right.ResultType)}.");
                }

                return new BoundBinaryExpression(left, binary.Operator, right, DataType.Boolean);

            case BinaryOperator.Add:
            case BinaryOperator.Subtract:
            case BinaryOperator.Multiply:
            case BinaryOperator.Divide:
                return BindArithmetic(left, binary.Operator, right);

            case BinaryOperator.Equal:
            case BinaryOperator.NotEqual:
            case BinaryOperator.Less:
            case BinaryOperator.LessOrEqual:
            case BinaryOperator.Greater:
            case BinaryOperator.GreaterOrEqual:
                return BindComparison(left, binary.Operator, right);

            default:
                throw new ExecutionException($"Unsupported binary operator: {binary.Operator}.");
        }
    }

    private static BoundBinaryExpression BindArithmetic(
        BoundExpression left,
        BinaryOperator op,
        BoundExpression right)
    {
        if (!IsNumericOrNull(left.ResultType) || !IsNumericOrNull(right.ResultType))
        {
            throw new ExecutionException(
                $"Arithmetic operator '{op}' requires numeric operands, " +
                $"but got {FormatType(left.ResultType)} and {FormatType(right.ResultType)}.");
        }

        if (left.ResultType is null || right.ResultType is null)
        {
            return new BoundBinaryExpression(left, op, right, left.ResultType ?? right.ResultType);
        }

        if (left.ResultType == DataType.Double && right.ResultType == DataType.Int32)
        {
            right = new BoundCastExpression(right, DataType.Double);
            return new BoundBinaryExpression(left, op, right, DataType.Double);
        }

        if (left.ResultType == DataType.Int32 && right.ResultType == DataType.Double)
        {
            left = new BoundCastExpression(left, DataType.Double);
            return new BoundBinaryExpression(left, op, right, DataType.Double);
        }

        return new BoundBinaryExpression(left, op, right, left.ResultType);
    }

    private static BoundBinaryExpression BindComparison(
        BoundExpression left,
        BinaryOperator op,
        BoundExpression right)
    {
        if (left.ResultType is null || right.ResultType is null)
        {
            return new BoundBinaryExpression(left, op, right, DataType.Boolean);
        }

        if (left.ResultType == right.ResultType)
        {
            return new BoundBinaryExpression(left, op, right, DataType.Boolean);
        }

        if (left.ResultType == DataType.Double && right.ResultType == DataType.Int32)
        {
            right = new BoundCastExpression(right, DataType.Double);
            return new BoundBinaryExpression(left, op, right, DataType.Boolean);
        }

        if (left.ResultType == DataType.Int32 && right.ResultType == DataType.Double)
        {
            left = new BoundCastExpression(left, DataType.Double);
            return new BoundBinaryExpression(left, op, right, DataType.Boolean);
        }

        throw new ExecutionException(
            $"Cannot apply operator '{op}' to operands of types {left.ResultType} and {right.ResultType}.");
    }

    private static BoundExpression CoerceForColumn(BoundExpression expr, ColumnDef column)
    {
        if (expr.ResultType is null)
        {
            if (!column.IsNullable)
            {
                throw new ExecutionException($"Column '{column.Name}' cannot be NULL.");
            }

            return expr;
        }

        if (expr.ResultType == column.Type)
        {
            return expr;
        }

        if (expr.ResultType == DataType.Int32 && column.Type == DataType.Double)
        {
            return new BoundCastExpression(expr, DataType.Double);
        }

        throw new ExecutionException(
            $"Type mismatch for column '{column.Name}': cannot assign {expr.ResultType} to {column.Type}.");
    }

    private static string ResolveSelectOutputName(
        ExpressionSelectItem item,
        BoundExpression boundExpr,
        int columnIndex)
    {
        if (!string.IsNullOrWhiteSpace(item.Alias))
        {
            return item.Alias.Trim();
        }

        if (boundExpr is BoundColumnExpression col)
        {
            return col.ColumnName;
        }

        return $"col_{columnIndex}";
    }

    private static DataType MapDataType(SqlTypeKind kind) => kind switch
    {
        SqlTypeKind.Int => DataType.Int32,
        SqlTypeKind.String => DataType.String,
        SqlTypeKind.Bool => DataType.Boolean,
        SqlTypeKind.Double => DataType.Double,
        _ => throw new ExecutionException($"Unsupported SQL type: {kind}.")
    };

    private static bool IsNumericOrNull(DataType? type) =>
        type is null or DataType.Int32 or DataType.Double;

    private static string FormatType(DataType? type) => type?.ToString() ?? "NULL";

    /// <summary>
    /// Область видимості колонок для біндингу виразів: одна таблиця (імена без префікса)
    /// або кілька таблиць після JOIN (внутрішня схема з префіксами "table.column").
    /// Індекси колонок завжди відповідають порядку "головна таблиця, потім JOIN-таблиці".
    /// </summary>
    private sealed class BindScope
    {
        private readonly TableMetadata[] _tables;
        private readonly ColumnDef[] _columns;
        private readonly Schema _lookupSchema;
        private readonly bool _isJoin;
        private readonly IReadOnlyCollection<string> _joinedTableNames;

        public BindScope(IReadOnlyList<TableMetadata> tables, IReadOnlyCollection<string>? joinedTableNames = null)
        {
            _joinedTableNames = joinedTableNames ?? Array.Empty<string>();
            _tables = [.. tables];
            _isJoin = _tables.Length > 1;
            _columns = _tables.SelectMany(t => t.Schema.Columns).ToArray();
            _lookupSchema = _isJoin
                ? _tables.Select(t => t.Schema.WithTablePrefix(t.Name)).Aggregate((acc, next) => acc.Combine(next))
                : _tables[0].Schema;
        }

        public IReadOnlyList<TableMetadata> Tables => _tables;

        /// <summary>Оригінальне визначення колонки (без префікса таблиці) за її індексом.</summary>
        public ColumnDef GetColumn(int index) => _columns[index];

        public int ResolveColumn(string? tableName, string columnName)
        {
            if (tableName is null)
            {
                return _lookupSchema.GetColumnIndex(columnName);
            }

            var owner = _tables.FirstOrDefault(t =>
                string.Equals(t.Name, tableName, StringComparison.OrdinalIgnoreCase));

            if (owner is null)
            {
                if (_joinedTableNames.Any(n => string.Equals(n, tableName, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new ExecutionException(
                        $"Table '{tableName}' is joined after this condition: an ON condition can reference only " +
                        $"the tables to its left (column reference '{tableName}.{columnName}').");
                }

                throw new ExecutionException(
                    $"Unknown table qualifier '{tableName}' in column reference '{tableName}.{columnName}'.");
            }

            return _isJoin
                ? _lookupSchema.GetColumnIndex($"{owner.Name}.{columnName}")
                : _lookupSchema.GetColumnIndex(columnName);
        }
    }
}
 