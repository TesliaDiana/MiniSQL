using FluentAssertions;
using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Parsing;
using MiniSQL.Core.Storage;
using Xunit;

namespace MiniSQL.Tests.Common;

public class ValueSemanticsTests
{
    // ---------- DataValue ----------

    [Fact]
    public void DataValue_ToString_ShouldRenderEveryType()
    {
        DataValue.FromInt32(-5).ToString().Should().Be("-5");
        DataValue.FromString("ab").ToString().Should().Be("'ab'");
        DataValue.FromBoolean(true).ToString().Should().Be("TRUE");
        DataValue.FromBoolean(false).ToString().Should().Be("FALSE");
        DataValue.FromDouble(2.5).ToString().Should().Be("2.5");
        DataValue.FromDouble(-0.5).ToString().Should().Be("-0.5");
        DataValue.Null.ToString().Should().Be("NULL");
    }

    [Fact]
    public void DataValue_Equality_ShouldDependOnTypeAndValue()
    {
        (DataValue.FromInt32(1) == DataValue.FromInt32(1)).Should().BeTrue();
        (DataValue.FromInt32(1) != DataValue.FromInt32(2)).Should().BeTrue();
        (DataValue.FromInt32(1) == DataValue.FromDouble(1)).Should().BeFalse();
        (DataValue.FromString("a") == DataValue.FromString("A")).Should().BeFalse();
        (DataValue.FromBoolean(true) == DataValue.FromBoolean(false)).Should().BeFalse();
        (DataValue.FromDouble(double.NaN) == DataValue.FromDouble(double.NaN)).Should().BeTrue();
        (DataValue.Null == DataValue.Null).Should().BeTrue();
        (DataValue.Null == DataValue.FromInt32(0)).Should().BeFalse();

        DataValue.FromString(null).IsNull.Should().BeTrue();
        DataValue.FromInt32(1).Equals((object)DataValue.FromInt32(1)).Should().BeTrue();
        DataValue.FromInt32(1).Equals((object)"1").Should().BeFalse();
        DataValue.FromInt32(1).Equals(null).Should().BeFalse();
    }

    [Fact]
    public void DataValue_GetHashCode_ShouldBeConsistentWithEquals()
    {
        DataValue.FromInt32(7).GetHashCode().Should().Be(DataValue.FromInt32(7).GetHashCode());
        DataValue.FromString("x").GetHashCode().Should().Be(DataValue.FromString("x").GetHashCode());
        DataValue.FromBoolean(true).GetHashCode().Should().Be(DataValue.FromBoolean(true).GetHashCode());
        DataValue.FromDouble(1.5).GetHashCode().Should().Be(DataValue.FromDouble(1.5).GetHashCode());
        DataValue.Null.GetHashCode().Should().Be(0);

        var set = new HashSet<DataValue> { 1, 1, "a", "a", DataValue.Null, DataValue.Null };
        set.Should().HaveCount(3);
    }

    [Fact]
    public void DataValue_CompareTo_ShouldOrderEachType()
    {
        DataValue.FromDouble(1.5).CompareTo(DataValue.FromDouble(2.5)).Should().BeLessThan(0);
        DataValue.FromDouble(2.5).CompareTo(DataValue.FromDouble(1.5)).Should().BeGreaterThan(0);
        DataValue.FromDouble(1.5).CompareTo(DataValue.FromDouble(1.5)).Should().Be(0);
        DataValue.FromInt32(5).CompareTo(DataValue.FromInt32(5)).Should().Be(0);
        DataValue.FromInt32(9).CompareTo(DataValue.FromInt32(5)).Should().BeGreaterThan(0);
        DataValue.FromString("B").CompareTo(DataValue.FromString("a")).Should().BeLessThan(0); // порядкове порівняння
        DataValue.FromBoolean(true).CompareTo(DataValue.FromBoolean(false)).Should().BeGreaterThan(0);
        DataValue.FromInt32(0).CompareTo(DataValue.Null).Should().BeGreaterThan(0);
    }

    [Fact]
    public void DataValue_TypedAccessors_ShouldThrowForWrongTypeWithDescriptiveMessage()
    {
        Action asInt = () => _ = DataValue.FromString("x").AsInt32;
        Action asString = () => _ = DataValue.FromInt32(1).AsString;
        Action asBool = () => _ = DataValue.Null.AsBoolean;
        Action asDouble = () => _ = DataValue.FromBoolean(true).AsDouble;

        asInt.Should().Throw<ExecutionException>().WithMessage("*Expected Int32*String*");
        asString.Should().Throw<ExecutionException>().WithMessage("*Expected String*Int32*");
        asBool.Should().Throw<ExecutionException>().WithMessage("*Expected Boolean*NULL*");
        asDouble.Should().Throw<ExecutionException>().WithMessage("*Expected Double*Boolean*");
    }

    [Fact]
    public void DataValue_CompareTo_ShouldOrderStringsByCodePointNotByUtf16Unit()
    {
        // U+FF71 < U+1F600 за кодовими точками, хоча в UTF-16 емодзі починається з 0xD83D < 0xFF71
        DataValue.FromString("\uFF71").CompareTo(DataValue.FromString("\U0001F600")).Should().BeLessThan(0);
        DataValue.FromString("\U0001F600").CompareTo(DataValue.FromString("\uFF71")).Should().BeGreaterThan(0);
        DataValue.FromString("ab").CompareTo(DataValue.FromString("abc")).Should().BeLessThan(0);
    }

    // ---------- Tuple ----------

    [Fact]
    public void Tuple_ToStringEqualsAndHashCode_ShouldReflectContents()
    {
        var a = new Tuple(new DataValue[] { 1, "a", DataValue.Null });
        var b = new Tuple(new DataValue[] { 1, "a", DataValue.Null });
        var shorter = new Tuple(new DataValue[] { 1, "a" });

        a.ToString().Should().Be("(1, 'a', NULL)");
        a.Equals(b).Should().BeTrue();
        a.Equals((object)b).Should().BeTrue();
        a.GetHashCode().Should().Be(b.GetHashCode());
        a.Equals(shorter).Should().BeFalse();
        Tuple? typedNull = null;
        object? untypedNull = null;
        object text = "x";
        a.Equals(typedNull).Should().BeFalse();
        a.Equals(untypedNull).Should().BeFalse();
        a.Equals(text).Should().BeFalse();
        a.Length.Should().Be(3);
        a.Values.Should().HaveCount(3);
        a.IsNull(2).Should().BeTrue();
        a.IsNull(0).Should().BeFalse();
    }

    [Fact]
    public void Tuple_Constructors_ShouldCopyInputAndRejectNull()
    {
        var source = new DataValue[] { 1 };
        var tuple = new Tuple(source);
        source[0] = 2;

        tuple[0].AsInt32.Should().Be(1);
        new Tuple((IEnumerable<DataValue>)source).Length.Should().Be(1);

        Action nullArray = () => new Tuple((DataValue[])null!);
        Action nullEnumerable = () => new Tuple((IEnumerable<DataValue>)null!);
        nullArray.Should().Throw<ArgumentNullException>();
        nullEnumerable.Should().Throw<ArgumentNullException>().Where(e => e.ParamName == "values");
    }

    // ---------- Schema ----------

    [Fact]
    public void Schema_EqualsAndHashCode_ShouldIgnoreNameCaseButNotTypeOrNullability()
    {
        var a = new Schema([new ColumnDef("ID", DataType.Int32, false), new ColumnDef("Name", DataType.String)]);
        var b = new Schema([new ColumnDef("id", DataType.Int32, false), new ColumnDef("name", DataType.String)]);
        var otherType = new Schema([new ColumnDef("id", DataType.Double, false), new ColumnDef("name", DataType.String)]);
        var otherNull = new Schema([new ColumnDef("id", DataType.Int32, true), new ColumnDef("name", DataType.String)]);
        var otherCount = new Schema([new ColumnDef("id", DataType.Int32, false)]);

        a.Equals(b).Should().BeTrue();
        a.Equals((object)b).Should().BeTrue();
        a.GetHashCode().Should().Be(b.GetHashCode());
        a.Equals(otherType).Should().BeFalse();
        a.Equals(otherNull).Should().BeFalse();
        a.Equals(otherCount).Should().BeFalse();
        Schema? typedNull = null;
        object? untypedNull = null;
        object text = "x";
        a.Equals(typedNull).Should().BeFalse();
        a.Equals(untypedNull).Should().BeFalse();
        a.Equals(text).Should().BeFalse();
    }

    [Fact]
    public void Schema_ResultSchema_ShouldAllowDuplicateNamesAndResolveToFirst()
    {
        var schema = Schema.CreateResultSchema([
            new ColumnDef("x", DataType.Int32),
            new ColumnDef("x", DataType.String)
        ]);

        schema.Count.Should().Be(2);
        schema.GetColumnIndex("x").Should().Be(0);
        schema.Columns.Should().HaveCount(2);
    }

    [Fact]
    public void Schema_WithTablePrefix_ShouldNotDoublePrefixAndLookupsShouldFailCleanly()
    {
        var prefixed = new Schema([new ColumnDef("t.x", DataType.Int32), new ColumnDef("y", DataType.Int32)])
            .WithTablePrefix("u");

        prefixed[0].Name.Should().Be("t.x");
        prefixed[1].Name.Should().Be("u.y");

        prefixed.TryGetColumnIndex("nope", out int unknown).Should().BeFalse();
        unknown.Should().Be(-1);
        prefixed.TryGetColumnIndex("u.nope", out int qualifiedUnknown).Should().BeFalse();
        qualifiedUnknown.Should().Be(-1);
        prefixed.TryGetColumnIndex("y", out int suffixMatch).Should().BeTrue();
        suffixMatch.Should().Be(1);

        Action missing = () => prefixed.GetColumnIndex("nope");
        missing.Should().Throw<ExecutionException>().WithMessage("*does not exist*");
    }

    [Fact]
    public void Schema_UnqualifiedLookupAfterJoin_ShouldMatchWholeNameAfterDotOnly()
    {
        var users = new Schema([new ColumnDef("id", DataType.Int32)]).WithTablePrefix("users");
        var orders = new Schema([new ColumnDef("user_id", DataType.Int32)]).WithTablePrefix("orders");

        // "id" є суфіксом "user_id", але не ".id": без точки в суфіксі виникла б двозначність
        users.Combine(orders).GetColumnIndex("id").Should().Be(0);
    }

    // ---------- RecordId, Token ----------

    [Fact]
    public void RecordIdAndToken_ToString_ShouldBeHumanReadable()
    {
        new RecordId(3, 7).ToString().Should().Be("(3:7)");
        new Token(TokenType.Select, "SELECT", 2, 5).ToString().Should().Be("Select('SELECT') at 2:5");
    }

    // ---------- NullBitmap ----------

    [Fact]
    public void NullBitmap_OutOfRangeIndexes_ShouldThrowCorruptedPage()
    {
        Action setNegative = () => NullBitmap.SetNull(new byte[1], -1, true);
        Action setTooLarge = () => NullBitmap.SetNull(new byte[1], 8, true);
        Action readNegative = () => NullBitmap.IsNull(new byte[1], -1);
        Action readTooLarge = () => NullBitmap.IsNull(new byte[1], 8);
        Action negativeLength = () => NullBitmap.GetByteLength(-1);

        setNegative.Should().Throw<CorruptedPageException>().WithMessage("*Column index -1 is out of range*");
        setTooLarge.Should().Throw<CorruptedPageException>().WithMessage("*Column index 8 is out of range*");
        readNegative.Should().Throw<CorruptedPageException>().WithMessage("*Column index -1 is out of range*");
        readTooLarge.Should().Throw<CorruptedPageException>().WithMessage("*Column index 8 is out of range*");
        negativeLength.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*cannot be negative*");
    }

    [Fact]
    public void NullBitmap_FromValues_ShouldSetOneBitPerNullColumnAcrossBytes()
    {
        NullBitmap.FromValues(new DataValue[] { 1, DataValue.Null, 2, DataValue.Null })
            .Should().Equal(new byte[] { 0b0000_1010 });

        var nine = new DataValue[9];
        for (int i = 0; i < 8; i++)
        {
            nine[i] = i;
        }

        nine[8] = DataValue.Null;
        NullBitmap.FromValues(nine).Should().Equal(new byte[] { 0x00, 0x01 });
    }
}
