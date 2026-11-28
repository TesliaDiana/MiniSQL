using FluentAssertions;
using FsCheck.Xunit;
using MiniSQL.Core.Binding;
using MiniSQL.Core.Common;
using MiniSQL.Core.Execution;
using MiniSQL.Core.Parsing.Ast;
using MiniSQL.Tests.Execution;

namespace MiniSQL.Tests.Properties;

public class OperatorProperties
{
    // Кожне третє число стає NULL, решта потрапляє в малий діапазон, щоб збігів було багато
    private static DataValue Key(int x) => x % 3 == 0 ? DataValue.Null : DataValue.FromInt32(x % 4);

    private static ListOperator ToRows(int[] values) =>
        new(values.Select(v => new Tuple(new[] { Key(v) })).ToList());

    // Об'єднаний рядок: [ключ лівої таблиці, ключ правої таблиці]
    private static BoundExpression KeysEqual() => new BoundBinaryExpression(
        new BoundColumnExpression(0, "l", DataType.Int32),
        BinaryOperator.Equal,
        new BoundColumnExpression(1, "r", DataType.Int32),
        DataType.Boolean);

    private static int CountMatchingPairs(int[] left, int[] right)
    {
        int count = 0;
        foreach (int l in left)
        {
            foreach (int r in right)
            {
                var kl = Key(l);
                if (!kl.IsNull && kl.Equals(Key(r)))
                {
                    count++;
                }
            }
        }

        return count;
    }

    /// <summary>Інваріант потужності JOIN з дизайн-документа: |A ⋈ B| ≤ |A| * |B|; тут навіть точна рівність.</summary>
    [Property(MaxTest = 300, QuietOnSuccess = true)]
    public void InnerJoin_RowCountEqualsMatchingPairsAndNeverExceedsCartesianProduct(int[] left, int[] right)
    {
        var joined = new NestedLoopJoinOperator(ToRows(left), ToRows(right), KeysEqual()).ReadAll();

        joined.Count.Should().Be(CountMatchingPairs(left, right));
        joined.Count.Should().BeLessThanOrEqualTo(left.Length * right.Length);

        foreach (var row in joined)
        {
            row.Length.Should().Be(2);
            row[0].IsNull.Should().BeFalse();
            row[0].Equals(row[1]).Should().BeTrue();
        }
    }

    [Property(MaxTest = 200, QuietOnSuccess = true)]
    public void CrossJoin_WithoutCondition_ReturnsExactlyProductOfInputSizes(int[] left, int[] right)
    {
        var joined = new NestedLoopJoinOperator(ToRows(left), ToRows(right), null).ReadAll();

        joined.Count.Should().Be(left.Length * right.Length);
    }

    [Property(MaxTest = 200, QuietOnSuccess = true)]
    public void InnerJoin_RowCountIsSameWhenTablesAreSwapped(int[] left, int[] right)
    {
        int forward = new NestedLoopJoinOperator(ToRows(left), ToRows(right), KeysEqual()).ReadAll().Count;
        int swapped = new NestedLoopJoinOperator(ToRows(right), ToRows(left), KeysEqual()).ReadAll().Count;

        swapped.Should().Be(forward);
    }

    /// <summary>Результат сортування є впорядкованою перестановкою входу, а рівні ключі зберігають початковий порядок.</summary>
    [Property(MaxTest = 300, QuietOnSuccess = true)]
    public void Sort_ProducesOrderedStablePermutation(int[] values, bool descending)
    {
        // Колонка 0: ключ сортування (з NULL), колонка 1: початкова позиція рядка
        var rows = values
            .Select((v, index) => new Tuple(new[] { Key(v), DataValue.FromInt32(index) }))
            .ToList();

        var sort = new SortOperator(
            new ListOperator(rows),
            [new BoundOrderByItem(new BoundColumnExpression(0, "k", DataType.Int32), descending)]);

        var sorted = sort.ReadAll();

        sorted.Should().HaveCount(values.Length);
        sorted.Select(r => r[1].AsInt32).OrderBy(i => i).Should().Equal(Enumerable.Range(0, values.Length));

        for (int i = 1; i < sorted.Count; i++)
        {
            int cmp = sorted[i - 1][0].CompareTo(sorted[i][0]);
            if (descending)
            {
                cmp = -cmp;
            }

            cmp.Should().BeLessThanOrEqualTo(0, $"rows {i - 1} and {i} are out of order");

            if (cmp == 0)
            {
                sorted[i - 1][1].AsInt32.Should().BeLessThan(sorted[i][1].AsInt32, "equal keys must keep original order");
            }
        }
    }

    [Property(MaxTest = 300, QuietOnSuccess = true)]
    public void Limit_BehavesLikeSkipTake(int[] values, byte limit, byte offset, bool hasLimit)
    {
        var rows = values.Select(v => new Tuple(new[] { DataValue.FromInt32(v) })).ToList();

        var result = new LimitOperator(new ListOperator(rows), hasLimit ? limit : (int?)null, offset).ReadAll();

        var expected = values.Skip(offset).Take(hasLimit ? limit : int.MaxValue);
        result.Select(r => r[0].AsInt32).Should().Equal(expected);
    }
}
