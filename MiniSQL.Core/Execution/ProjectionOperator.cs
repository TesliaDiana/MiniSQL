using MiniSQL.Core.Binding;
using MiniSQL.Core.Common;

namespace MiniSQL.Core.Execution;

/// <summary>
/// Обчислює список виразів SELECT над кожним вхідним рядком і формує вихідний рядок.
/// </summary>
public sealed class ProjectionOperator : IPhysicalOperator
{
    private readonly IPhysicalOperator _child;
    private readonly IReadOnlyList<BoundExpression> _expressions;

    public ProjectionOperator(IPhysicalOperator child, IReadOnlyList<BoundExpression> expressions)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(expressions);

        _child = child;
        _expressions = expressions;
    }

    public void Open() => _child.Open();

    public Tuple? Next()
    {
        var row = _child.Next();
        if (row is null)
        {
            return null;
        }

        var values = new DataValue[_expressions.Count];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = ExpressionEvaluator.Evaluate(_expressions[i], row.Values);
        }

        return new Tuple(values);
    }

    public void Close() => _child.Close();

    public void Reset() => _child.Reset();
}
