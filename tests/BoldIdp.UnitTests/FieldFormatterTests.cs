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
}
