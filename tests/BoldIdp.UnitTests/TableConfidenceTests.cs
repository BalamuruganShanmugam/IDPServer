using BoldIdp.Domain;
using Xunit;

namespace BoldIdp.UnitTests;

public sealed class TableConfidenceTests
{
    [Fact]
    public void A_Row_Is_Pulled_Down_By_Its_Weakest_Cell() =>
        Assert.Equal(0.51m, TableConfidence.Row([0.95m, 0.40m]));

    [Fact]
    public void Scores_On_A_0_To_100_Scale_Are_Accepted() =>
        Assert.Equal(0.51m, TableConfidence.Row([95m, 40m]));

    [Fact]
    public void A_Table_Takes_Its_Weakest_Row() =>
        Assert.Equal(0.51m, TableConfidence.Table([[0.95m, 0.95m], [0.95m, 0.40m]]));

    [Fact]
    public void An_Empty_Table_Scores_Zero() =>
        Assert.Equal(0m, TableConfidence.Table([]));
}
