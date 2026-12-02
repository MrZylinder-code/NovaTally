using NovaTally.Core;

namespace NovaTally.Tests;

/// <summary>Referenzwerte: posixpath/ntpath.normpath und normcase aus CPython 3.12.</summary>
public class PyPathTests
{
    [Theory]
    [InlineData("", ".")]
    [InlineData("/", "/")]
    [InlineData("//", "//")]
    [InlineData("///a//b/", "/a/b")]
    [InlineData("/spiele/./Hades II/../Factorio/", "/spiele/Factorio")]
    [InlineData("a/../../b", "../b")]
    [InlineData("/../x", "/x")]
    [InlineData("//srv/x", "//srv/x")]
    public void Posix(string input, string expected) => Assert.Equal(expected, PyPath.NormPath(input, windows: false));

    [Theory]
    [InlineData(@"C:\Games\Hades II\Hades.exe", @"c:\games\hades ii\hades.exe")]
    [InlineData("C:/Games//X/./y/../Spiel.EXE", @"c:\games\x\spiel.exe")]
    [InlineData(@"\\Server\Freigabe\Ordner\..\a.exe", @"\\server\freigabe\a.exe")]
    [InlineData(@"C:..\x", @"c:..\x")]
    [InlineData(@"\..\x", @"\x")]
    [InlineData("", ".")]
    public void Windows(string input, string expected) => Assert.Equal(expected, PyPath.NormPath(input, windows: true));
}
