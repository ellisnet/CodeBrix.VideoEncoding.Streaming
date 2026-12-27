using System;
using System.Collections.Generic;
using System.Threading;
using CodeBrix.Imaging;
using CodeBrix.Imaging.PixelFormats;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

public class OverlayLayerTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    [Fact]
    public void Update_leaves_the_buffer_to_the_caller()
    {
        //Arrange
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();
        byte[] rgba = TestPicture.Bitmap(8, 8, 255, 255, 255, 255);

        //Act
        layer.Update(rgba, 8, 8);
        rgba.AsSpan().Clear();
        TestPicture picture = new TestPicture(8, 8);
        picture.Compose(overlay);

        //Assert
        picture.LumaAt(4, 4).Should().Be(235);
    }

    [Fact]
    public void Update_takes_an_image()
    {
        //Arrange
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();
        using Image<Rgba32> image = new Image<Rgba32>(5, 3, new Rgba32(255, 255, 255, 255));

        //Act
        layer.Update(image);
        TestPicture picture = new TestPicture(8, 8);
        picture.Compose(overlay);

        //Assert
        layer.Width.Should().Be(5);
        layer.Height.Should().Be(3);
        picture.LumaAt(4, 2).Should().Be(235);
        picture.LumaAt(5, 2).Should().Be(60);
        picture.LumaAt(4, 3).Should().Be(60);
    }

    [Fact]
    public void Update_shows_nothing_of_a_larger_bitmap_before_it()
    {
        //Arrange - more swaps than there are buffers, so that a used one comes back
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();
        for (int i = 0; i < 6; i++) layer.Update(TestPicture.Bitmap(32, 32, 255, 255, 255, 255), 32, 32);
        byte[] corners = new byte[32 * 32 * 4];
        corners[3] = 255;
        corners[^1] = 255;

        //Act
        for (int i = 0; i < 6; i++) layer.Update(corners, 32, 32);
        TestPicture picture = new TestPicture(32, 32);
        picture.Compose(overlay);

        //Assert
        picture.LumaAt(0, 0).Should().Be(16);
        picture.LumaAt(31, 31).Should().Be(16);
        picture.LumaAt(1, 0).Should().Be(60);
        picture.LumaAt(16, 16).Should().Be(60);
        picture.ChromaAt(8, 8).Should().Be(((byte)128, (byte)128));
    }

    [Fact]
    public void Update_checks_its_arguments()
    {
        //Arrange
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();

        //Act
        Action tooShort = () => layer.Update(new byte[63], 4, 4);
        Action noWidth = () => layer.Update(new byte[64], 0, 4);
        Action tooHigh = () => layer.Update(new byte[64], 4, 16385);
        Action noImage = () => layer.Update(null);
        Action opacity = () => layer.Opacity = 1.1f;
        Action notANumber = () => layer.Opacity = float.NaN;

        //Assert
        tooShort.Should().Throw<ArgumentException>();
        noWidth.Should().Throw<ArgumentOutOfRangeException>();
        tooHigh.Should().Throw<ArgumentOutOfRangeException>();
        noImage.Should().Throw<ArgumentNullException>();
        opacity.Should().Throw<ArgumentOutOfRangeException>();
        notANumber.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void MoveTo_and_the_properties_agree()
    {
        //Arrange
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();

        //Act
        layer.MoveTo(-5, -7);
        layer.X = -9;

        //Assert
        layer.X.Should().Be(-9);
        layer.Y.Should().Be(-7);
    }

    [Fact]
    public void Clear_shows_nothing_any_more()
    {
        //Arrange
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();
        layer.Update(TestPicture.Bitmap(8, 8, 255, 255, 255, 255), 8, 8);

        //Act
        layer.Clear();
        TestPicture picture = new TestPicture(8, 8);
        picture.Compose(overlay);

        //Assert
        layer.Width.Should().Be(0);
        picture.LumaAt(0, 0).Should().Be(60);
    }

    [Fact]
    public void Animate_draws_for_the_stream_time_on_one_other_thread()
    {
        //Arrange
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();
        HashSet<int> threads = new HashSet<int>();
        using SemaphoreSlim drawn = new SemaphoreSlim(0);
        TimeSpan last = default;
        bool wasClear = true;
        layer.Animate(8, 8, (rgba, width, height, time) =>
        {
            threads.Add(Environment.CurrentManagedThreadId);
            wasClear &= rgba.IndexOfAnyExcept((byte)0) < 0;
            last = time;
            rgba.Fill(255);
            drawn.Release();
        });

        //Act
        for (int i = 1; i <= 5; i++)
        {
            new TestPicture(8, 8).Compose(overlay, TimeSpan.FromSeconds(i));
            drawn.Wait(Patience, TestContext.Current.CancellationToken).Should().BeTrue();
        }

        layer.Update(TestPicture.Bitmap(1, 1, 0, 0, 0, 0), 1, 1);

        //Assert
        last.Should().Be(TimeSpan.FromSeconds(5));
        wasClear.Should().BeTrue();
        threads.Should().HaveCount(1);
        threads.Should().NotContain(Environment.CurrentManagedThreadId);
    }

    [Fact]
    public void Animate_keeps_the_last_frame_while_the_next_one_is_slow_and_does_not_pile_up()
    {
        //Arrange
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();
        using ManualResetEventSlim mayFinish = new ManualResetEventSlim(true);
        using SemaphoreSlim started = new SemaphoreSlim(0);
        List<double> times = new List<double>();
        layer.Animate(8, 8, (rgba, width, height, time) =>
        {
            times.Add(time.TotalSeconds);
            started.Release();
            mayFinish.Wait(Patience);
            rgba.Fill(255);
        });
        new TestPicture(8, 8).Compose(overlay, TimeSpan.FromSeconds(1));
        SpinWait.SpinUntil(() => layer.Width > 0, Patience).Should().BeTrue();
        started.Wait(TestContext.Current.CancellationToken);

        //Act - the second frame hangs while many pictures are composed
        mayFinish.Reset();
        TestPicture picture = null;
        for (int i = 2; i <= 50; i++)
        {
            picture = new TestPicture(8, 8);
            picture.Compose(overlay, TimeSpan.FromSeconds(i));
            if (i == 2) started.Wait(Patience, TestContext.Current.CancellationToken).Should().BeTrue();
        }

        mayFinish.Set();
        started.Wait(Patience, TestContext.Current.CancellationToken).Should().BeTrue();
        layer.Clear();

        //Assert
        picture.LumaAt(4, 4).Should().Be(235);
        times.Should().Equal(1, 2, 50);
    }

    [Fact]
    public void Animate_survives_exceptions_and_reports_them()
    {
        //Arrange
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();
        InvalidOperationException problem = new InvalidOperationException("no paint left");
        bool fails = true;
        OverlayDrawFailedEventArgs reported = null;
        layer.DrawFailed += (_, _) => throw new InvalidOperationException("a bad handler");
        layer.DrawFailed += (_, e) => Volatile.Write(ref reported, e);
        layer.Animate(8, 8, (rgba, width, height, time) =>
        {
            if (Volatile.Read(ref fails)) throw problem;
            rgba.Fill(255);
        });

        //Act
        new TestPicture(8, 8).Compose(overlay, TimeSpan.FromSeconds(1));
        bool wasReported = SpinWait.SpinUntil(() => Volatile.Read(ref reported) != null, Patience);
        Exception duringFailure = layer.LastDrawError;
        Volatile.Write(ref fails, false);
        new TestPicture(8, 8).Compose(overlay, TimeSpan.FromSeconds(2));
        bool recovered = SpinWait.SpinUntil(() => layer.Width > 0, Patience);

        //Assert
        wasReported.Should().BeTrue();
        reported.Error.Should().BeSameAs(problem);
        reported.StreamTime.Should().Be(TimeSpan.FromSeconds(1));
        duringFailure.Should().BeSameAs(problem);
        recovered.Should().BeTrue();
        layer.LastDrawError.Should().BeNull();
    }

    [Fact]
    public void Animate_can_be_ended_from_its_own_callback()
    {
        //Arrange
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();
        using ManualResetEventSlim done = new ManualResetEventSlim();
        layer.Animate(8, 8, (rgba, width, height, time) =>
        {
            layer.Clear();
            done.Set();
        });

        //Act
        new TestPicture(8, 8).Compose(overlay);
        bool ended = done.Wait(Patience, TestContext.Current.CancellationToken);

        //Assert
        ended.Should().BeTrue();
    }

    [Fact]
    public void RemoveLayer_waits_for_a_running_callback()
    {
        //Arrange
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();
        using ManualResetEventSlim started = new ManualResetEventSlim();
        bool isDrawing = false;
        layer.Animate(8, 8, (rgba, width, height, time) =>
        {
            Volatile.Write(ref isDrawing, true);
            started.Set();
            Thread.Sleep(100);
            Volatile.Write(ref isDrawing, false);
        });
        new TestPicture(8, 8).Compose(overlay);
        started.Wait(Patience, TestContext.Current.CancellationToken).Should().BeTrue();

        //Act
        bool removed = overlay.RemoveLayer(layer);
        bool stillDrawing = Volatile.Read(ref isDrawing);
        Action animate = () => layer.Animate(8, 8, (rgba, width, height, time) => { });

        //Assert
        removed.Should().BeTrue();
        stillDrawing.Should().BeFalse();
        overlay.RemoveLayer(layer).Should().BeFalse();
        animate.Should().Throw<InvalidOperationException>();
    }
}
