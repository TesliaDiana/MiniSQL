namespace MiniSQL.Core.Execution;

/// <summary>
/// Volcano-ітератор: кожен вузол дерева виконання віддає по одному рядку за виклик Next().
/// </summary>
public interface IPhysicalOperator
{
    void Open();

    /// <summary>Повертає наступний рядок або null, коли рядки закінчилися.</summary>
    Tuple? Next();

    void Close();

    /// <summary>Повертає оператор на початок (потрібно внутрішньому циклу Nested Loop Join).</summary>
    void Reset();
}
