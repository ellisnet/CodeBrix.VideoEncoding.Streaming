using System;
using CodeBrix.GraphicsCore;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Drawing.Tests;

/// <summary>What the shared tests must know about this project's Drawing package.</summary>
internal static class DrawingPackage
{
    /// <summary>Skips the test, with the reason, where the graphics library cannot be loaded.</summary>
    public static void SkipIfUnavailable()
    {
        string reason = null;
        try
        {
            GraphicsCoreNativeLibraries.EnsureAvailable();
        }
        catch (Exception exception)
        {
            reason = exception.Message;
        }

        Assert.SkipWhen(reason != null, "GraphicsCore cannot be used here: " + reason);
    }
}
