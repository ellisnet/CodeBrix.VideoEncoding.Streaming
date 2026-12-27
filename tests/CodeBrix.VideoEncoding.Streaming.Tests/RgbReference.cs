using System;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

/// <summary>The textbook formulas in floating point, to compare the fast whole-number code with.</summary>
internal static class RgbReference
{
    public static (double Y, double U, double V) ToLimited(double red, double green, double blue, bool isBt709 = false)
    {
        (double kr, double kb) = isBt709 ? (0.2126, 0.0722) : (0.299, 0.114);
        double r = red / 255;
        double g = green / 255;
        double b = blue / 255;
        double y = (kr * r) + ((1 - kr - kb) * g) + (kb * b);
        return (16 + (219 * y), 128 + (224 * (b - y) / (2 * (1 - kb))), 128 + (224 * (r - y) / (2 * (1 - kr))));
    }

    /// <summary>Whether two samples are as good as equal.</summary>
    public static bool IsNear(double actual, double expected, double tolerance) => Math.Abs(actual - expected) <= tolerance;
}
