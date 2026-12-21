using Backend.Features.FileManagement.Endpoints.Files;

namespace Backend.Tests.Features.FileManagement.Endpoints.Files;

/// <summary>
/// The file routes accept a bare stored file name only, and refuse a separator of either kind on
/// every OS, so a request is answered the same wherever the API runs.
/// </summary>
public class FileNameValidationTests
{
    [Theory]
    [InlineData("3f2b1c9e-0000-4000-8000-000000000000.png", true)]
    [InlineData("folder/file.txt", false)]
    [InlineData("folder\\file.txt", false)]
    [InlineData("..\\outside.txt", false)]
    [InlineData("", false)]
    public void FileRoutes_AcceptOnlyABareFileName(string fileName, bool valid)
    {
        new FileGetValidator().Validate(new FileGetRequest { FileName = fileName }).IsValid.Should().Be(valid);
        new FileDeleteValidator().Validate(new FileDeleteRequest { FileName = fileName }).IsValid.Should().Be(valid);
    }
}
