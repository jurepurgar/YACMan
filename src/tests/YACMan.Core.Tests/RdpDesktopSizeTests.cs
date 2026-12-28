using System.Drawing;
using Xunit;
using YACMan.Rdp;

namespace YACMan.Core.Tests;

public sealed class RdpDesktopSizeTests
{
    [Fact]
    public void InitialSizeUsesSessionAreaInsteadOfHiddenHostSize()
    {
        Assert.Equal(new Size(1400, 900), RdpDesktopSize.Initial(new Size(1401, 900), new Size(150, 150)));
    }

    [Theory]
    [InlineData(0, 900)]
    [InlineData(1400, 0)]
    public void InitialSizeFallsBackToHostWhenSessionAreaIsUnavailable(int width, int height)
    {
        Assert.Equal(new Size(1000, 700), RdpDesktopSize.Initial(new Size(width, height), new Size(1001, 700)));
    }

    [Theory]
    [InlineData(0, 0, 200, 200)]
    [InlineData(10000, 10000, 8192, 8192)]
    [InlineData(801, 601, 800, 601)]
    public void NormalizeAppliesRdpBoundsAndEvenWidth(int width, int height, int expectedWidth, int expectedHeight)
    {
        Assert.Equal(new Size(expectedWidth, expectedHeight), RdpDesktopSize.Normalize(new Size(width, height)));
    }
}
