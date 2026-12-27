using System;
using System.Collections.Generic;
using CodeBrix.VideoEncoding.Streaming.Overlay;
using CodeBrix.VideoProcessing.Core.Frames;
using CodeBrix.VideoProcessing.Core.Media;

namespace CodeBrix.VideoEncoding.Streaming;

/// <summary>
/// Puts bitmaps - logos, banners, animated captions - over the pictures of a stream before they are encoded.
/// </summary>
/// <remarks>
/// <para>
/// Add a layer per bitmap with <see cref="AddLayer" />, give it pixels from any drawing library, and pass every
/// picture through <see cref="Compose(in VideoFrameData, TimeSpan)" /> on its way to the encoder. Layers are changed
/// from any thread while the stream runs.
/// </para>
/// <para>
/// PICTURES are 8-bit I420 in limited range, which is what VP8 encoders take. Composing allocates nothing once the
/// layers have been shown for a moment, and never waits for an animation.
/// </para>
/// <para>
/// One compositor belongs to one stream. Disposing it ends its animations; it holds nothing else that needs it.
/// </para>
/// </remarks>
public sealed class OverlayCompositor : IDisposable
{
    private readonly object sync = new object();
    private readonly List<OverlayLayer> layers = new List<OverlayLayer>();

    private volatile OverlayLayer[] drawingOrder = Array.Empty<OverlayLayer>();
    private long layersAdded;
    private bool isDisposed;
    private byte[] yCopy = Array.Empty<byte>();
    private byte[] uCopy = Array.Empty<byte>();
    private byte[] vCopy = Array.Empty<byte>();

    /// <summary>Creates a compositor without layers.</summary>
    /// <param name="colorMatrix">
    /// The matrix of the pictures, so that the bitmaps get the right colours: <see cref="VideoColorMatrix.Bt601" />
    /// (the default, and the only one VP8 knows) or <see cref="VideoColorMatrix.Bt709" />.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="colorMatrix" /> is another matrix.</exception>
    public OverlayCompositor(VideoColorMatrix colorMatrix = VideoColorMatrix.Bt601)
    {
        if (!RgbWeights.IsSupported(colorMatrix))
            throw new ArgumentOutOfRangeException(nameof(colorMatrix), colorMatrix, "The overlay needs VideoColorMatrix.Bt601 or VideoColorMatrix.Bt709.");
        ColorMatrix = colorMatrix;
        Weights = RgbWeights.For(colorMatrix);
    }

    /// <summary>The matrix of the pictures, as given to the constructor.</summary>
    public VideoColorMatrix ColorMatrix { get; }

    /// <summary>The layers at this moment, the lowest first. The list does not change afterwards.</summary>
    public IReadOnlyList<OverlayLayer> Layers => Array.AsReadOnly(drawingOrder);

    internal RgbWeights Weights { get; }

    /// <summary>Adds an empty layer, on top of all layers with the same or a lower order.</summary>
    /// <param name="order">See <see cref="OverlayLayer.Order" />.</param>
    /// <returns>The layer. It shows nothing until it is given a bitmap or an animation.</returns>
    /// <exception cref="ObjectDisposedException">The compositor has been disposed.</exception>
    public OverlayLayer AddLayer(int order = 0)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(isDisposed, this);
            OverlayLayer layer = new OverlayLayer(this, order, layersAdded++);
            layers.Add(layer);
            Sort();
            return layer;
        }
    }

    /// <summary>
    /// Takes a layer away and ends its animation. A callback that is running is waited for, so what it draws with may
    /// be disposed afterwards.
    /// </summary>
    /// <param name="layer">The layer.</param>
    /// <returns>False when the layer was not one of this compositor's.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="layer" /> is null.</exception>
    public bool RemoveLayer(OverlayLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        lock (sync)
        {
            if (!layers.Remove(layer)) return false;
            Sort();
        }

        layer.Remove();
        return true;
    }

    /// <summary>
    /// Puts the layers over a picture, for an encoder: <c>encoder.Encode(overlay.Compose(frame, time), ...)</c>. The
    /// picture itself is not changed.
    /// </summary>
    /// <param name="frame">The picture: 8-bit <see cref="VideoPixelLayout.I420" />, limited range.</param>
    /// <param name="streamTime">The time given to animations, normally the picture's capture time.</param>
    /// <returns>
    /// The composed picture, which is valid until the next call; or <paramref name="frame" /> itself, not copied, when
    /// no layer shows anything. An alpha plane is not passed on in a composed picture.
    /// </returns>
    /// <remarks>One call at a time: the result lies in memory that the next call uses again.</remarks>
    /// <exception cref="ArgumentException">The picture is empty or not 8-bit I420.</exception>
    public VideoFrameData Compose(in VideoFrameData frame, TimeSpan streamTime)
    {
        if (frame.IsEmpty) throw new ArgumentException("The picture is empty.", nameof(frame));
        if (frame.Layout != VideoPixelLayout.I420 || frame.BitDepth != 8)
            throw new ArgumentException($"The overlay needs 8-bit I420 pictures; this one is {frame.BitDepth}-bit {frame.Layout}.", nameof(frame));

        OverlayLayer[] drawn = drawingOrder;
        if (!BeginPicture(drawn, streamTime)) return frame;

        VideoPlane y = Copy(frame.Y, ref yCopy);
        VideoPlane u = Copy(frame.U, ref uCopy);
        VideoPlane v = Copy(frame.V, ref vCopy);
        Blend(drawn, new WritablePicture(yCopy, y.Stride, uCopy, u.Stride, vCopy, v.Stride, frame.Width, frame.Height));
        return VideoFrameData.CreateI420(frame.Width, frame.Height, y, u, v, frame.Timestamp, frame.FrameIndex);
    }

    /// <summary>Puts the layers over a picture in the caller's own memory, without a copy.</summary>
    /// <param name="y">The luma plane of an 8-bit I420 picture in limited range.</param>
    /// <param name="yStride">The bytes from one row of <paramref name="y" /> to the next.</param>
    /// <param name="u">The Cb plane: half as wide and high, rounded up.</param>
    /// <param name="uStride">The bytes from one row of <paramref name="u" /> to the next.</param>
    /// <param name="v">The Cr plane, as large as <paramref name="u" />.</param>
    /// <param name="vStride">The bytes from one row of <paramref name="v" /> to the next.</param>
    /// <param name="width">The width of the picture in pixels. It may be odd.</param>
    /// <param name="height">The height of the picture in pixels. It may be odd.</param>
    /// <param name="streamTime">The time given to animations, normally the picture's capture time.</param>
    /// <exception cref="ArgumentException">A plane is too small for the size, or a size or stride is out of range.</exception>
    public void Compose(
        Span<byte> y, int yStride, Span<byte> u, int uStride, Span<byte> v, int vStride, int width, int height, TimeSpan streamTime)
    {
        WritablePicture picture = new WritablePicture(y, yStride, u, uStride, v, vStride, width, height);
        OverlayLayer[] drawn = drawingOrder;
        if (BeginPicture(drawn, streamTime)) Blend(drawn, picture);
    }

    /// <summary>
    /// Removes all layers and ends their animations, waiting for callbacks that are running. Pictures can still be
    /// passed through and come out unchanged.
    /// </summary>
    public void Dispose()
    {
        OverlayLayer[] removed;
        lock (sync)
        {
            isDisposed = true;
            removed = layers.ToArray();
            layers.Clear();
            Sort();
        }

        foreach (OverlayLayer layer in removed) layer.Remove();
    }

    internal void Sort()
    {
        lock (sync)
        {
            OverlayLayer[] sorted = layers.ToArray();
            Array.Sort(sorted, static (a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : a.Number.CompareTo(b.Number));
            drawingOrder = sorted;
        }
    }

    // Every layer is asked, also when an earlier one has already answered, because asking keeps animations running.
    private static bool BeginPicture(OverlayLayer[] drawn, TimeSpan streamTime)
    {
        bool changes = false;
        foreach (OverlayLayer layer in drawn) changes |= layer.BeginPicture(streamTime);
        return changes;
    }

    private static void Blend(OverlayLayer[] drawn, in WritablePicture picture)
    {
        foreach (OverlayLayer layer in drawn) layer.Blend(picture);
    }

    private static VideoPlane Copy(VideoPlane plane, ref byte[] copy)
    {
        int length = plane.RowLength * plane.Rows;
        if (copy.Length < length) copy = GC.AllocateUninitializedArray<byte>(length);
        plane.CopyTo(copy);
        return VideoPlane.FromArray(copy, plane.RowLength, plane.Rows);
    }
}
