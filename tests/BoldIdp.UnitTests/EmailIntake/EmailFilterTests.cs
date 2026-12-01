using BoldIdp.Domain.EmailIntake;
using Xunit;

namespace BoldIdp.UnitTests.EmailIntake;

/// <summary>S-009C §4.5, §4.6, §4.8 (AC-04 to AC-06).</summary>
public sealed class EmailFilterTests
{
    [Theory]
    [InlineData("billing@northwind.com", true)]
    [InlineData("BILLING@NorthWind.com", true)]
    [InlineData("ap@partner.com", true)]
    [InlineData("AP@Partner.com", true)]
    [InlineData("other@partner.com", false)]
    [InlineData("billing@northwind.com.evil.example", false)]
    [InlineData("", false)]
    public void Sender_Patterns_Match_Domains_And_Exact_Addresses(string from, bool expected)
    {
        var senders = EmailIntakeRules.ParseSenders(new[] { "*@northwind.com, ap@partner.com" });
        Assert.Equal(expected, EmailIntakeRules.SenderAllowed(from, senders));
    }

    [Fact]
    public void Empty_Sender_List_Accepts_Everyone() => Assert.True(EmailIntakeRules.SenderAllowed("anyone@example.com", Array.Empty<string>()));

    [Fact]
    public void At_Domain_Pattern_Works_Like_Star_At_Domain() =>
        Assert.True(EmailIntakeRules.SenderAllowed("x@fabrikam.example", new[] { "@fabrikam.example" }));

    [Theory]
    [InlineData("Invoice INV-2024", "invoice", true)]
    [InlineData("Your INVOICE is ready", "Invoice", true)]
    [InlineData("Purchase order", "invoice", false)]
    [InlineData("anything", null, true)]
    [InlineData("anything", "  ", true)]
    public void Subject_Is_A_Case_Insensitive_Substring(string subject, string? filter, bool expected) =>
        Assert.Equal(expected, EmailIntakeRules.SubjectAllowed(subject, filter));

    [Theory]
    [InlineData("a.pdf", null, true)]
    [InlineData("a.PDF", "application/octet-stream", true)]
    [InlineData("scan.jpeg", null, true)]
    [InlineData("scan.jpg", null, true)]
    [InlineData("logo.png", null, true)]
    [InlineData("noext", "application/pdf", true)]
    [InlineData("sheet.xlsx", null, false)]
    [InlineData("photo.heic", "image/heic", false)]
    [InlineData("doc.docx", null, false)]
    public void Only_Pdf_Jpg_And_Png_Are_Supported(string fileName, string? contentType, bool expected) =>
        Assert.Equal(expected, EmailIntakeRules.IsSupportedAttachment(fileName, contentType));

    [Fact]
    public void Parse_Senders_Splits_Trims_And_Drops_Duplicates() =>
        Assert.Equal(new[] { "*@a.com", "b@c.com" }, EmailIntakeRules.ParseSenders(new[] { " *@a.com ,b@c.com", "", "B@C.com" }));
}
