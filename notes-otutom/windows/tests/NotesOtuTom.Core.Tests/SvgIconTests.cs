using NotesOtuTom.Core.Plugins;
using Xunit;

namespace NotesOtuTom.Core.Tests;

/// <summary>Vlastní ikona sekce doplňku: stejná pravidla jako tests/SvgIconTest.java.</summary>
public class SvgIconTests
{
    private static SvgIcon Svg(string s) => SvgIcon.Read(System.Text.Encoding.UTF8.GetBytes(s));

    [Fact]
    public void ReadsViewBoxPathsAndFillRule()
    {
        SvgIcon i = Svg("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 -960 960 960'><path d='M0-480h960'/><path fill-rule=\"evenodd\" d='M1 1z'/></svg>");
        Assert.Equal((0f, -960f, 960f, 960f), (i.X, i.Y, i.Width, i.Height));
        Assert.Equal(new[] { "M0-480h960", "M1 1z" }, i.Paths);
        Assert.True(i.EvenOdd);
        Assert.True(Svg("<svg viewBox='0 0 9 9' style='fill-rule: evenodd'><path d='M0 0h1'/></svg>").EvenOdd);
        Assert.False(Svg("<svg viewBox='0 0 9 9'><path d='M0 0h1'/></svg>").EvenOdd);
    }

    [Theory]
    [InlineData("<svg><path d='M0 0h1'/></svg>")]
    [InlineData("<svg viewBox='0 0 0 9'><path d='M0 0h1'/></svg>")]
    [InlineData("<svg viewBox='0 0 9 9'></svg>")]
    [InlineData("<svg viewBox='0 0 9 9'><path d='M0 0 url(x)'/></svg>")]
    public void RejectsInvalid(string svg) => Assert.Throws<IOException>(() => Svg(svg));

    [Fact]
    public void RejectsMissingAndHuge()
    {
        Assert.Throws<IOException>(() => SvgIcon.Read(null));
        Assert.Throws<IOException>(() => Svg("<svg viewBox='0 0 9 9'><path d='" + string.Concat(Enumerable.Repeat("M0 0", 9000)) + "'/></svg>"));
    }
}
