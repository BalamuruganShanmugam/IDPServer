using BoldIdp.Application.Integrations;
using Xunit;

namespace BoldIdp.UnitTests;

public class FieldFormatterTests
{
    [Theory]
    [InlineData("1,234.5678", "number:2", "1234.57")]
    [InlineData("10", "number:0", "10")]
    [InlineData("1250", "number:2", "1250.00")]
    [InlineData("10.5", "number:4", "10.5000")]
    public void Rounds_numbers(string input, string format, string expected) =>
        Assert.Equal(expected, ((decimal)FieldFormatter.Apply(input, format)!).ToString(System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void Formats_dates() => Assert.Equal("15/01/2026", FieldFormatter.Apply("2026-01-15", "date:dd/MM/yyyy"));

    [Fact]
    public void Leaves_unparseable_values_unchanged() => Assert.Equal("abc", FieldFormatter.Apply("abc", "number:2"));

    [Fact]
    public void Text_formats() => Assert.Equal("ABC", FieldFormatter.Apply(" abc ", "trim") is string t ? FieldFormatter.Apply(t, "upper") : null);

    [Theory]
    [InlineData("$1,250.00", "1250.00")]
    [InlineData("(30.00)", "-30.00")]
    [InlineData("30.00-", "-30.00")]
    [InlineData("1 250", "1250")]
    // Stray text after the number (from the document's extraction) does not make it unreadable.
    [InlineData("INR 1,200.00 library.", "1200.00")]
    [InlineData("INR 2,500.00 PDF", "2500.00")]
    [InlineData("Total: INR -45.50", "-45.50")]
    [InlineData("INV-2026", "2026")]
    public void Number_fields_are_written_as_numbers(string text, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), FieldFormatter.Apply(text, FieldFormatter.NumberType));

    [Theory]
    [InlineData("2026-01-15")]
    [InlineData("15/01/2026")]
    [InlineData("15.01.2026")]
    [InlineData("15 Jan 2026")]
    [InlineData("Jan 15, 2026")]
    public void Date_fields_are_written_as_dates(string text) =>
        Assert.Equal(new DateTime(2026, 1, 15), FieldFormatter.Apply(text, FieldFormatter.DateType));

    [Fact]
    public void Typed_conversions_keep_blank_as_null_and_unreadable_text_unchanged()
    {
        Assert.Null(FieldFormatter.Apply("  ", FieldFormatter.NumberType));
        Assert.Equal("n/a", FieldFormatter.Apply("n/a", FieldFormatter.DateType));
        Assert.Equal(true, FieldFormatter.Apply("Yes", FieldFormatter.BooleanType));
        Assert.Equal(false, FieldFormatter.Apply("0", FieldFormatter.BooleanType));
        Assert.Equal(1251L, FieldFormatter.Apply("1,250.5", FieldFormatter.IntegerType));
    }

    [Fact]
    public void Schema_types_choose_the_conversion_and_column_type()
    {
        Assert.Equal(FieldFormatter.NumberType, FieldFormatter.TypeFor(BoldIdp.Domain.SchemaPackages.FieldDataType.Decimal));
        Assert.Null(FieldFormatter.TypeFor(BoldIdp.Domain.SchemaPackages.FieldDataType.String));
        Assert.Equal("decimal(18,4)", FieldFormatter.SqlTypeFor(FieldFormatter.NumberType, false, "nvarchar(500)"));
        Assert.Equal("boolean", FieldFormatter.SqlTypeFor(FieldFormatter.BooleanType, true, "varchar(500)"));
        Assert.Equal("date", FieldFormatter.SqlTypeFor(FieldFormatter.DateType, false, "nvarchar(500)"));
        Assert.Equal("2026-01-15", FieldFormatter.AsText(new DateTime(2026, 1, 15)));
        Assert.Equal("1250.5", FieldFormatter.AsText(1250.5m));
    }
}
