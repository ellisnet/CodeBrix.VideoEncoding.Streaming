using System;

namespace CodeBrix.VideoEncoding.Streaming;

/// <summary>Draws one frame of an animated overlay. See <see cref="OverlayLayer.Animate" />.</summary>
/// <param name="rgba">
/// The frame to fill: four bytes per pixel in the order red, green, blue, alpha, straight (not premultiplied) alpha,
/// rows from top to bottom with nothing between them. It is fully transparent when the call begins, and valid only
/// until the call returns.
/// </param>
/// <param name="width">The width of the frame in pixels.</param>
/// <param name="height">The height of the frame in pixels.</param>
/// <param name="streamTime">The time to draw the frame for: that of the newest picture of the stream.</param>
public delegate void OverlayDraw(Span<byte> rgba, int width, int height, TimeSpan streamTime);
