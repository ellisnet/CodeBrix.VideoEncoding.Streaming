using System;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>The ways in which an RTSP player may send its user name and password.</summary>
[Flags]
public enum RtspLoginMethods
{
    /// <summary>
    /// The password travels readably, so use it with <c>rtsps://</c>. It is the only way in which a token can be given as
    /// the password.
    /// </summary>
    Basic = 1,

    /// <summary>Only a checksum of the password travels. The server must know the password itself, not just a hash of it.</summary>
    Digest = 2
}
