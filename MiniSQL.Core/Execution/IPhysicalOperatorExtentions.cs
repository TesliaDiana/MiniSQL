namespace MiniSQL.Core.Execution;

public static class PhysicalOperatorExtensions
{
    /// <summary>
    /// Відкриває оператор, вичитує всі рядки й гарантовано закриває його.
    /// </summary>
    public static List<Tuple> ReadAll(this IPhysicalOperator op)
    {
        ArgumentNullException.ThrowIfNull(op);

        var rows = new List<Tuple>();
        op.Open();
        try
        {
            Tuple? row;
            while ((row = op.Next()) is not null)
            {
                rows.Add(row);
            }
        }
        finally
        {
            op.Close();
        }

        return rows;
    }
}
