using IBEGA.Kompressor.Core.Services;

namespace IBEGA.Kompressor.Tests.Services;

public class ShellLaunchParserTests
{
    [Fact]
    public void Parse_CompressPrefix_ReadsQuotedPathWithSpaces()
    {
        var targets = ShellLaunchParser.ParseCompressTargets(
        [
            @"C:\Program Files\IBEGA\IBEGA.Kompressor.App.exe",
            @"--compress:C:\Documentos\informe final.pdf"
        ]);

        Assert.Equal(new[] { @"C:\Documentos\informe final.pdf" }, targets);
    }

    [Fact]
    public void Parse_CompressFlagAndFolders_KeepsEachPath()
    {
        var targets = ShellLaunchParser.ParseCompressTargets(
        [
            "IBEGA.Kompressor.App.exe",
            "--compress",
            @"D:\Fotos",
            @"--COMPRESS:E:\Notas\a.docx"
        ]);

        Assert.Equal(new[] { @"D:\Fotos", @"E:\Notas\a.docx" }, targets);
    }

    [Fact]
    public void Parse_BareIbkOpen_IsNotACompressTarget()
    {
        var targets = ShellLaunchParser.ParseCompressTargets(
        [
            "IBEGA.Kompressor.App.exe",
            @"C:\Descargas\paquete.ibk"
        ]);

        Assert.Empty(targets);
    }

    [Fact]
    public void Parse_DuplicateAndEmpty_AreDropped()
    {
        var targets = ShellLaunchParser.ParseCompressTargets(
        [
            "--compress:C:\\a.pdf",
            "--compress:",
            "--compress",
            "C:\\a.pdf"
        ]);

        Assert.Equal(new[] { @"C:\a.pdf" }, targets);
    }

    [Fact]
    public void Inbox_SecondTake_IsEmpty()
    {
        var inbox = new ShellLaunchInbox();
        IReadOnlyList<string> args = ["app.exe", "--compress:C:\\uno.pdf"];

        Assert.Equal(new[] { @"C:\uno.pdf" }, inbox.Take(args));
        Assert.Empty(inbox.Take(args));
    }
}
