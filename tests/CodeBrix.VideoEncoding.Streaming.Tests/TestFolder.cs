using System;
using System.IO;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

/// <summary>A folder that disappears after the test.</summary>
internal sealed class TestFolder : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("codebrix-streaming-tests-");

    public string File(string name) => Path.Combine(folder.FullName, name);

    public void Dispose() => folder.Delete(true);
}
