using FerretSharp.Core.ClrModel;
using FerretSharp.Testing;

namespace FerretSharp.Core.Tests.ClrModel;

/// <summary>The project a C# file of the work clone belongs to (WP-41; review 3.70.0, B5).</summary>
public sealed class CodeProjectTests : IDisposable
{
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private string Write(string relative, string text = "")
    {
        var path = _folder.Combine(relative.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void The_nearest_folder_with_project_files_decides_and_several_there_stay_unknown()
    {
        var app = Write("src/App/App.csproj");
        Directory.CreateDirectory(_folder.Combine("src", "App", "Entities"));
        Write("src/Two/A.csproj");
        Write("src/Two/B.csproj");
        Directory.CreateDirectory(_folder.Combine("loose"));

        Assert.Equal([app], CodeProject.Of(_folder.Path, _folder.Combine("src", "App", "Entities")));
        Assert.Equal(2, CodeProject.Of(_folder.Path, _folder.Combine("src", "Two"))!.Count); // the first in no fixed order before
        Assert.Empty(CodeProject.Of(_folder.Path, _folder.Combine("loose"))!);
    }

    /// <summary>
    /// Deep review 3.84.0 code-write, GG7: the scan skips links so that nothing outside the clone is read; a project file or
    /// Directory.Build.props that is one was opened. Not read now: what it says is not known.
    /// </summary>
    [Theory]
    [InlineData("App.csproj")]
    [InlineData("Directory.Build.props")]
    public void A_project_file_that_is_a_link_is_not_read(string name)
    {
        var target = Write("outside.xml", "<Project><PropertyGroup><Nullable>enable</Nullable></PropertyGroup></Project>");
        Directory.CreateDirectory(_folder.Combine("clone"));
        try
        {
            File.CreateSymbolicLink(_folder.Combine("clone", name), target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Creating a symbolic link needs developer mode or admin rights on Windows.");
        }

        Assert.Null(CodeProject.Nullable(_folder.Combine("clone"), _folder.Combine("clone")));
        if (name == "App.csproj")
        {
            Assert.Null(CodeProject.Of(_folder.Combine("clone"), _folder.Combine("clone")));
        }
    }

    /// <summary>An old project lists its files: a new file needs an entry. Found by a text search before, a comment counted.</summary>
    [Theory]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"></Project>", true)]
    [InlineData("<Project><Sdk Name=\"Microsoft.NET.Sdk\" /></Project>", true)]
    [InlineData("<Project><Import Project=\"Sdk.props\" Sdk=\"Microsoft.NET.Sdk\" /></Project>", true)]
    [InlineData("<Project ToolsVersion=\"15.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\"><!-- Sdk=\"x\" --></Project>", false)]
    [InlineData("not xml", true)] // no warning on a guess
    public void An_sdk_project_is_read_as_xml(string text, bool sdk) => Assert.Equal(sdk, CodeProject.IsSdk(Write("App.csproj", text)));
}
