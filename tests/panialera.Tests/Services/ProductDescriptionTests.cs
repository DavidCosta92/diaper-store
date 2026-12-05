using panialera.Services;

namespace panialera.Tests.Services;

public class ProductDescriptionTests
{
    [Theory]
    [InlineData("UxB: 3 | UxD: 1", "")]
    [InlineData("UxB: 8 | UxD: 1", "")]
    [InlineData("  UxB:2|UxD:1 ", "")]
    [InlineData("uxb: 2 | uxd: 12", "")]
    [InlineData("M x 68 UxB: 2 | UxD: 1", "M x 68")]
    [InlineData("UxB: 2 | UxD: 1 G x 60", "G x 60")]
    public void Clean_RemovesTheDistributorsPackingData(string description, string expected) =>
        Assert.Equal(expected, ProductDescription.Clean(description));

    [Theory]
    [InlineData("M x 68")]
    [InlineData("J  JUNIOR 6 X8U")]
    [InlineData("TUBO X 2un")]
    [InlineData("UxB sin números")]
    [InlineData("")]
    public void Clean_LeavesAnyOtherTextUntouched(string description) =>
        Assert.Equal(description, ProductDescription.Clean(description));

    [Fact]
    public void Clean_OfNothing_IsEmpty() => Assert.Equal(string.Empty, ProductDescription.Clean(null));
}
