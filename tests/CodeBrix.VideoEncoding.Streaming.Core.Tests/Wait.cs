using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

/// <summary>Waits for something another thread does.</summary>
internal static class Wait
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    public static async Task Until(Func<bool> condition, string what)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > Limit) throw new TimeoutException($"Waited in vain for: {what}.");
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    public static Task For(Task task) => task.WaitAsync(Limit, TestContext.Current.CancellationToken);

    public static Task<T> For<T>(Task<T> task) => task.WaitAsync(Limit, TestContext.Current.CancellationToken);
}
