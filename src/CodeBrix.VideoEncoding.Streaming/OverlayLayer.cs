using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using CodeBrix.Imaging;
using CodeBrix.Imaging.PixelFormats;
using CodeBrix.VideoEncoding.Streaming.Overlay;

namespace CodeBrix.VideoEncoding.Streaming;

/// <summary>
/// One bitmap, still or animated, that an <see cref="OverlayCompositor" /> puts over the pictures of a stream. Made
/// with <see cref="OverlayCompositor.AddLayer" />.
/// </summary>
/// <remarks>
/// <para>
/// THREADS. Every member may be used from any thread at any time, also while a picture is being composed. A picture
/// gets either the old bitmap or the new one, never a part of each.
/// </para>
/// <para>
/// COST. A bitmap is prepared once, by the thread that calls <see cref="Update(ReadOnlySpan{byte}, int, int)" />.
/// Composing a picture then only touches the pixels it covers. Position, opacity and visibility are applied while
/// composing and cost nothing to change.
/// </para>
/// </remarks>
public sealed class OverlayLayer
{
    // One being shown, one being prepared, and one that a slow composing thread may still hold.
    private const int MaxSpares = 2;

    private const int MaxSide = 16384;

    private readonly object sync = new object();
    private readonly OverlayCompositor compositor;
    private readonly Stack<PreparedBitmap> spares = new Stack<PreparedBitmap>();

    private PreparedBitmap current;
    private OverlayAnimator animator;
    private bool isRemoved;
    private long position;
    private float opacity = 1;
    private volatile bool isVisible = true;
    private int order;
    private Exception lastDrawError;

    internal OverlayLayer(OverlayCompositor compositor, int order, long number)
    {
        this.compositor = compositor;
        this.order = order;
        Number = number;
    }

    /// <summary>
    /// The callback given to <see cref="Animate" /> threw an exception. The last finished frame stays on the
    /// pictures, and the callback is called again for the next one. Raised on the thread the callback runs on; an
    /// exception from a handler is ignored.
    /// </summary>
    public event EventHandler<OverlayDrawFailedEventArgs> DrawFailed;

    /// <summary>
    /// The column of the picture at which the bitmap's left edge lies. May be negative, or beyond the right edge;
    /// only what lies inside the picture is drawn. Default 0.
    /// </summary>
    public int X
    {
        get => (int)(Interlocked.Read(ref position) >> 32);
        set => ChangePosition(value, null);
    }

    /// <summary>The row of the picture at which the bitmap's top edge lies. May be negative, as <see cref="X" />. Default 0.</summary>
    public int Y
    {
        get => (int)Interlocked.Read(ref position);
        set => ChangePosition(null, value);
    }

    /// <summary>How strongly the bitmap covers the picture, from 0 (not at all) to 1 (as its own alpha says, the default).</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not between 0 and 1.</exception>
    public float Opacity
    {
        get => Volatile.Read(ref opacity);
        set
        {
            if (!(value >= 0 && value <= 1)) throw new ArgumentOutOfRangeException(nameof(value), value, "The opacity must be 0 to 1.");
            Volatile.Write(ref opacity, value);
        }
    }

    /// <summary>Whether the layer is drawn. Default true. A hidden layer does not call its animation either.</summary>
    public bool IsVisible
    {
        get => isVisible;
        set => isVisible = value;
    }

    /// <summary>
    /// Layers with a higher order lie on top of those with a lower one. Of two with the same order, the one that was
    /// added later is on top.
    /// </summary>
    public int Order
    {
        get => Volatile.Read(ref order);
        set
        {
            Volatile.Write(ref order, value);
            compositor.Sort();
        }
    }

    /// <summary>The width of the bitmap that is shown now; 0 when there is none yet.</summary>
    public int Width
    {
        get
        {
            lock (sync) return current == null ? 0 : current.BitmapWidth;
        }
    }

    /// <summary>The height of the bitmap that is shown now; 0 when there is none yet.</summary>
    public int Height
    {
        get
        {
            lock (sync) return current == null ? 0 : current.BitmapHeight;
        }
    }

    /// <summary>What the animation callback threw last, or null when its last frame was drawn without an exception.</summary>
    public Exception LastDrawError => Volatile.Read(ref lastDrawError);

    internal long Number { get; }

    /// <summary>
    /// Shows a bitmap instead of what the layer showed before. When this returns, the bitmap has been prepared and
    /// the buffer is the caller's again. An animation is ended.
    /// </summary>
    /// <param name="rgba">
    /// The pixels: four bytes each in the order red, green, blue, alpha, with straight (not premultiplied) alpha;
    /// rows from top to bottom, nothing between them. More bytes than needed are ignored.
    /// </param>
    /// <param name="width">The width in pixels, up to 16384.</param>
    /// <param name="height">The height in pixels, up to 16384.</param>
    /// <exception cref="ArgumentOutOfRangeException">A size is out of range.</exception>
    /// <exception cref="ArgumentException"><paramref name="rgba" /> is too short for the size.</exception>
    public void Update(ReadOnlySpan<byte> rgba, int width, int height)
    {
        CheckSize(width, height);
        long required = 4L * width * height;
        if (rgba.Length < required)
            throw new ArgumentException($"The bitmap has {rgba.Length} bytes; {width} x {height} pixels need {required}.", nameof(rgba));

        StopAnimation();
        Show(null, rgba, width, height);
    }

    /// <summary>
    /// Shows an image instead of what the layer showed before. When this returns, the image is the caller's again
    /// and may be changed or disposed. An animation is ended.
    /// </summary>
    /// <param name="image">The image.</param>
    /// <exception cref="ArgumentNullException"><paramref name="image" /> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The image is wider or higher than 16384 pixels.</exception>
    public void Update(Image<Rgba32> image)
    {
        ArgumentNullException.ThrowIfNull(image);
        CheckSize(image.Width, image.Height);
        if (image.DangerousTryGetSinglePixelMemory(out Memory<Rgba32> pixels))
        {
            Update(MemoryMarshal.AsBytes(pixels.Span), image.Width, image.Height);
            return;
        }

        // Large images are kept in several pieces.
        byte[] rgba = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(rgba);
        Update(rgba, image.Width, image.Height);
    }

    /// <summary>
    /// Lets a callback draw the layer anew for every picture. It runs on a thread of its own, always the same one,
    /// never on the thread that composes the pictures.
    /// </summary>
    /// <remarks>
    /// Every composed picture asks for a frame, which appears on the picture after it is finished: normally the next
    /// one. While the callback is slower than the pictures follow each other, the last finished frame stays, and the
    /// times in between are left out. What the layer showed before stays until the first frame is finished. When the
    /// callback throws, see <see cref="DrawFailed" />.
    /// </remarks>
    /// <param name="width">The width of the frames in pixels, up to 16384.</param>
    /// <param name="height">The height of the frames in pixels, up to 16384.</param>
    /// <param name="draw">The callback.</param>
    /// <exception cref="ArgumentNullException"><paramref name="draw" /> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A size is out of range.</exception>
    /// <exception cref="InvalidOperationException">The layer has been removed from its compositor.</exception>
    public void Animate(int width, int height, OverlayDraw draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        CheckSize(width, height);

        OverlayAnimator previous;
        lock (sync)
        {
            if (isRemoved) throw new InvalidOperationException("The layer has been removed from its compositor.");
            previous = animator;
            animator = new OverlayAnimator(this, width, height, draw);
            lastDrawError = null;
        }

        previous?.Stop();
    }

    /// <summary>
    /// Shows nothing any more and ends an animation. A callback that is running is waited for, so what it draws with
    /// may be disposed afterwards.
    /// </summary>
    public void Clear()
    {
        StopAnimation();
        lock (sync)
        {
            PreparedBitmap previous = current;
            current = null;
            Recycle(previous);
        }
    }

    /// <summary>Moves the bitmap in both directions at once, so that no picture shows only half of the move.</summary>
    /// <param name="x">The new <see cref="X" />.</param>
    /// <param name="y">The new <see cref="Y" />.</param>
    public void MoveTo(int x, int y) => Interlocked.Exchange(ref position, Pack(x, y));

    /// <summary>Called for every picture. True when the layer will change it.</summary>
    internal bool BeginPicture(TimeSpan streamTime)
    {
        if (!IsVisible) return false;

        lock (sync)
        {
            animator?.Request(streamTime);
            return current != null && !current.IsEmpty && OpacityFactor() > 0;
        }
    }

    internal void Blend(in WritablePicture picture)
    {
        int factor = OpacityFactor();
        if (!IsVisible || factor == 0) return;

        PreparedBitmap bitmap;
        lock (sync)
        {
            bitmap = current;
            if (bitmap == null) return;
            bitmap.Users++;
        }

        long at = Interlocked.Read(ref position);
        try
        {
            bitmap.Blend(picture, (int)(at >> 32), (int)at, factor);
        }
        finally
        {
            lock (sync)
            {
                bitmap.Users--;
                Recycle(bitmap);
            }
        }
    }

    internal void FinishFrame(OverlayAnimator source, ReadOnlySpan<byte> rgba, int width, int height)
    {
        Show(source, rgba, width, height);
    }

    internal void ReportFailure(OverlayAnimator source, OverlayDrawFailedEventArgs failure)
    {
        lock (sync)
        {
            // Nobody waits for the frames of an animation that has been replaced or ended.
            if (source != animator) return;
            lastDrawError = failure.Error;
        }

        EventHandler<OverlayDrawFailedEventArgs> handlers = DrawFailed;
        if (handlers == null) return;

        foreach (EventHandler<OverlayDrawFailedEventArgs> handler in Delegate.EnumerateInvocationList(handlers))
        {
            try
            {
                handler(this, failure);
            }
            catch (Exception)
            {
                // A handler's problem must not end the animation.
            }
        }
    }

    internal void Remove()
    {
        lock (sync) isRemoved = true;
        StopAnimation();
    }

    private void Show(OverlayAnimator source, ReadOnlySpan<byte> rgba, int width, int height)
    {
        PreparedBitmap bitmap;
        lock (sync) bitmap = spares.Count > 0 ? spares.Pop() : new PreparedBitmap();
        bitmap.Prepare(rgba, width, height, compositor.Weights);

        lock (sync)
        {
            // A frame that was finished after its animation had been replaced or ended.
            if (source != null && source != animator)
            {
                Recycle(bitmap);
                return;
            }

            PreparedBitmap previous = current;
            current = bitmap;
            Recycle(previous);
            lastDrawError = null;
        }
    }

    // Called under the lock.
    private void Recycle(PreparedBitmap bitmap)
    {
        if (bitmap != null && bitmap != current && bitmap.Users == 0 && spares.Count < MaxSpares) spares.Push(bitmap);
    }

    private void StopAnimation()
    {
        OverlayAnimator previous;
        lock (sync)
        {
            previous = animator;
            animator = null;
        }

        previous?.Stop();
    }

    private void ChangePosition(int? x, int? y)
    {
        long before = Interlocked.Read(ref position);
        while (true)
        {
            long after = Pack(x ?? (int)(before >> 32), y ?? (int)before);
            long found = Interlocked.CompareExchange(ref position, after, before);
            if (found == before) return;
            before = found;
        }
    }

    private int OpacityFactor() => (int)MathF.Round(Opacity * BlendRows.FullOpacity);

    private static long Pack(int x, int y) => ((long)x << 32) | (uint)y;

    private static void CheckSize(int width, int height)
    {
        if (width < 1 || width > MaxSide) throw new ArgumentOutOfRangeException(nameof(width), width, $"The width must be 1 to {MaxSide}.");
        if (height < 1 || height > MaxSide) throw new ArgumentOutOfRangeException(nameof(height), height, $"The height must be 1 to {MaxSide}.");
    }
}
