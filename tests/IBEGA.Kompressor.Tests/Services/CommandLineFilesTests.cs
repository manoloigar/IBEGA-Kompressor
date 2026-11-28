using IBEGA.Kompressor.Core.Services;

namespace IBEGA.Kompressor.Tests.Services;

public sealed class CommandLineFilesTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Parse_Empty_ReturnsNoPaths(string? arguments)
    {
        Assert.Empty(CommandLineFiles.Parse(arguments));
    }

    [Fact]
    public void Parse_QuotedPathAndPlainPath_SplitsOnSpacesOutsideQuotes()
    {
        var files = CommandLineFiles.Parse("\"C:\\Mis archivos\\a.ibk\" C:\\b.pdf");

        Assert.Equal(["C:\\Mis archivos\\a.ibk", "C:\\b.pdf"], files);
    }

    [Fact]
    public void Parse_SkipsSwitches()
    {
        var files = CommandLineFiles.Parse("-Embedding \"D:\\fotos\\uno.ibk\" -other");

        Assert.Equal(["D:\\fotos\\uno.ibk"], files);
    }
}
