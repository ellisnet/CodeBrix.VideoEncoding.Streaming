using System.Threading;
using System.Threading.Tasks;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>
/// Decides, request by request, what an <see cref="HttpLiveServer" /> or <see cref="RtspLiveServer" /> does. Use it
/// instead of <c>AddStream</c> when paths come and go, when users have different rights, or when streams are sent in
/// from outside.
/// </summary>
public interface ILiveServerHandler
{
    /// <summary>
    /// Answers a request. Called on a background thread, several at a time. It may take a while, for example until a
    /// stream has been fetched from elsewhere: only the one client waits.
    /// </summary>
    /// <remarks>
    /// Over RTSP it is asked once per connection and path, when the player first asks about the stream, and again after
    /// each answer to the log-in question. An exception counts as a refusal with status 500.
    /// </remarks>
    /// <param name="request">What the client wants, and what it says about itself.</param>
    /// <param name="cancellationToken">Cancelled when the server closes the connection or stops.</param>
    /// <returns>The answer, made with one of the methods of <see cref="LiveServerReply" />.</returns>
    ValueTask<LiveServerReply> AnswerAsync(LiveServerRequest request, CancellationToken cancellationToken);
}
