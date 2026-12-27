using System;
using System.Text;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>
/// Who may watch a stream that an <see cref="RtspPublisher" /> sends to a server. The server must allow publishers to
/// decide this.
/// </summary>
public sealed class ViewerAccess
{
    internal const string AccessHeader = "X-CodeBrix-Viewer-Access";
    internal const string UserHeader = "X-CodeBrix-Viewer-User";
    internal const string PasswordHeader = "X-CodeBrix-Viewer-Password";
    internal const string AddressHeader = "X-CodeBrix-Viewer-Address";

    private const string AnonymousValue = "anonymous";
    private const string LoginValue = "login";

    private ViewerAccess(string userName, string password)
    {
        UserName = userName;
        Password = password;
    }

    /// <summary>Everybody who knows the address may watch.</summary>
    public static ViewerAccess Anonymous { get; } = new ViewerAccess(null, null);

    /// <summary>True when viewers need no user name and password.</summary>
    public bool IsAnonymous => UserName == null;

    /// <summary>The user name viewers must give, or null.</summary>
    public string UserName { get; }

    /// <summary>The password viewers must give, or null.</summary>
    public string Password { get; }

    /// <summary>Viewers must give a user name and password.</summary>
    /// <param name="userName">The user name. It must not contain a colon or a control character.</param>
    /// <param name="password">The password. It must not contain a control character.</param>
    /// <returns>The access.</returns>
    /// <exception cref="ArgumentException">One of the two is empty or has a character that is not allowed.</exception>
    public static ViewerAccess Login(string userName, string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(userName);
        ArgumentException.ThrowIfNullOrEmpty(password);
        if (userName.Contains(':') || LiveServerOptions.HasControlCharacter(userName))
            throw new ArgumentException("The user name must not contain a colon or a control character.", nameof(userName));
        if (LiveServerOptions.HasControlCharacter(password))
            throw new ArgumentException("The password must not contain a control character.", nameof(password));
        return new ViewerAccess(userName, password);
    }

    /// <summary>What a publisher asks for in its request, or null when it leaves the matter to the server.</summary>
    /// <param name="request">A request to publish.</param>
    /// <returns>The access, or null.</returns>
    /// <exception cref="FormatException">The request asks for something that is not understood. Refuse it.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="request" /> is null.</exception>
    public static ViewerAccess FromRequest(LiveServerRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string kind = request.GetHeader(AccessHeader);
        if (kind.Length == 0) return null;
        if (kind == AnonymousValue) return Anonymous;
        try
        {
            if (kind == LoginValue) return Login(FromBase64(request.GetHeader(UserHeader)), FromBase64(request.GetHeader(PasswordHeader)));
        }
        catch (ArgumentException)
        {
            // Said below; the message must not repeat the password.
        }

        throw new FormatException("The publisher's wish about who may watch is malformed.");
    }

    /// <summary>
    /// Adds to an answer that the publisher's wish has been granted, and the addresses to give to viewers.
    /// </summary>
    /// <param name="reply">The answer to a request to publish.</param>
    /// <param name="accepted">Whether the publisher asked for an access and got it.</param>
    /// <param name="addresses">
    /// The addresses, the best one first. Put <c>{password}</c> where the password belongs, never the password itself.
    /// </param>
    /// <returns>The same answer.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply" /> or <paramref name="addresses" /> is null.</exception>
    /// <exception cref="ArgumentException">An address is not plain ASCII, or has a space.</exception>
    public static LiveServerReply AddTo(LiveServerReply reply, bool accepted, params string[] addresses)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ArgumentNullException.ThrowIfNull(addresses);
        foreach (string address in addresses)
        {
            foreach (char c in address)
            {
                if (c <= ' ' || c > '~') throw new ArgumentException("An address must be plain ASCII without spaces.", nameof(addresses));
            }
        }

        if (accepted) reply.WithHeader(AccessHeader, "accepted");
        reply.ViewerAddresses = [.. addresses];
        return reply;
    }

    internal string ToHeaders() => IsAnonymous
        ? $"{AccessHeader}: {AnonymousValue}\r\n"
        : $"{AccessHeader}: {LoginValue}\r\n{UserHeader}: {ToBase64(UserName)}\r\n{PasswordHeader}: {ToBase64(Password)}\r\n";

    // Header text is plain ASCII; names and passwords need not be.
    private static string ToBase64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    private static string FromBase64(string text) => Encoding.UTF8.GetString(Convert.FromBase64String(text));
}
