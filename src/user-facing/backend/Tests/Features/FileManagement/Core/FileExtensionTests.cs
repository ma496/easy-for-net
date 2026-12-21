using Backend.Features.FileManagement.Core;

namespace Backend.Tests.Features.FileManagement.Core;

/// <summary>
/// The stored name of an upload is a new identifier plus the original name's extension, read the
/// same on every OS, so it never carries a separator that storage would refuse.
/// </summary>
public class FileExtensionTests
{
    [Theory]
    [InlineData("report.pdf", ".pdf")]
    [InlineData("archive.tar.gz", ".gz")]
    [InlineData("README", "")]
    [InlineData("C:\\Users\\me\\photo.png", ".png")]
    [InlineData("folder/photo.jpeg", ".jpeg")]
    [InlineData("a.b\\c", "")]
    [InlineData("a.b/c", "")]
    [InlineData("name.", "")]
    [InlineData("photo.JPEG", ".JPEG")]
    [InlineData("x.png:evil", "")]
    [InlineData("a.b?c", "")]
    [InlineData("a.tar gz", "")]
    [InlineData("a.ñ", "")]
    [InlineData("a.abcdefghijklmnop", ".abcdefghijklmnop")]
    [InlineData("a.abcdefghijklmnopq", "")]
    public void ExtensionOf_ReadsOnlyTheLastSegment(string fileName, string expected)
    {
        FileService.ExtensionOf(fileName).Should().Be(expected);
    }
}
