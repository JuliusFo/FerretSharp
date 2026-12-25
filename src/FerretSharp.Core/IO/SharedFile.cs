using System.Xml.Linq;

namespace FerretSharp.Core.IO;

/// <summary>
/// Reads files that belong to someone else – the linked project, its solution, a clone, build output – without getting in
/// the way (deep review 3.84.0 clr-model, MG-5): <c>File.ReadAllText</c>, <c>File.OpenRead</c> and <c>XDocument.Load</c> deny
/// writers while they read, so a save in Visual Studio, a <c>git checkout</c> or a build at that moment failed; and they fail
/// themselves while such a program has the file open.
/// </summary>
internal static class SharedFile
{
    /// <exception cref="IOException">The file could not be opened.</exception>
    /// <exception cref="UnauthorizedAccessException">The file could not be opened.</exception>
    public static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public static string ReadAllText(string path)
    {
        using var reader = new StreamReader(OpenRead(path));
        return reader.ReadToEnd();
    }

    public static IEnumerable<string> ReadLines(string path)
    {
        using var reader = new StreamReader(OpenRead(path));
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    /// <exception cref="System.Xml.XmlException">The file is no XML.</exception>
    public static XDocument LoadXml(string path)
    {
        using var stream = OpenRead(path);
        return XDocument.Load(stream);
    }
}
