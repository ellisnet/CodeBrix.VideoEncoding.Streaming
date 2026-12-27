using System;
using System.IO;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>
/// The certificate with which a server proves who it is and encrypts its connections: <c>https://</c> for
/// <see cref="HttpLiveServer" />, <c>rtsps://</c> for <see cref="RtspLiveServer" />.
/// </summary>
/// <remarks>
/// A certificate from files is read again when the files change, so one that is renewed regularly is taken over without a
/// restart. Connections that are open keep the one they started with. When the new files cannot be read, the old
/// certificate stays in use and <see cref="LastError" /> says why. One object can serve several servers.
/// </remarks>
public sealed class ServerCertificate
{
    // Files are looked at no more often than this, however many clients connect.
    private const long CheckInterval = 5000;

    private readonly object sync = new object();
    private readonly string certificatePath;
    private readonly string keyPath;
    private readonly string password;

    private SslStreamCertificateContext context;
    private X509Certificate2 certificate;
    private DateTime version;
    private long checkedAt;
    private Exception lastError;

    private ServerCertificate(string certificatePath, string keyPath, string password)
    {
        this.certificatePath = certificatePath;
        this.keyPath = keyPath;
        this.password = password;
        version = Version();
        Load();
        checkedAt = Environment.TickCount64;
    }

    private ServerCertificate(X509Certificate2 certificate, X509Certificate2Collection intermediates)
    {
        this.certificate = certificate;
        context = SslStreamCertificateContext.Create(certificate, intermediates, offline: true);
    }

    /// <summary>Why the changed files could not be used, or null when all is well.</summary>
    public Exception LastError
    {
        get
        {
            lock (sync) return lastError;
        }
    }

    /// <summary>When the certificate now in use expires, in local time.</summary>
    public DateTime ExpiresAt
    {
        get
        {
            lock (sync) return certificate.NotAfter;
        }
    }

    /// <summary>
    /// Uses a certificate and its key from PEM files, the form in which most certificate authorities and tools supply
    /// them.
    /// </summary>
    /// <param name="certificatePath">The file with the certificate, followed by those of the authorities in between, if any.</param>
    /// <param name="keyPath">The file with the private key.</param>
    /// <returns>The certificate.</returns>
    /// <exception cref="ArgumentException">A path is empty.</exception>
    /// <exception cref="IOException">A file cannot be read.</exception>
    /// <exception cref="System.Security.Cryptography.CryptographicException">The files do not hold a certificate and its key.</exception>
    public static ServerCertificate FromPemFiles(string certificatePath, string keyPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(certificatePath);
        ArgumentException.ThrowIfNullOrEmpty(keyPath);
        return new ServerCertificate(certificatePath, keyPath, null);
    }

    /// <summary>Uses a certificate and its key from one PKCS #12 file (.pfx or .p12).</summary>
    /// <param name="path">The file.</param>
    /// <param name="password">The password of the file, or null when it has none.</param>
    /// <returns>The certificate.</returns>
    /// <exception cref="ArgumentException">The path is empty.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="System.Security.Cryptography.CryptographicException">The file does not hold a certificate with a key, or the password is wrong.</exception>
    public static ServerCertificate FromPfxFile(string path, string password = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return new ServerCertificate(path, null, password);
    }

    /// <summary>Uses a certificate the application already has.</summary>
    /// <param name="certificate">The certificate with its private key. It must not be disposed while a server uses it.</param>
    /// <param name="intermediates">The certificates of the authorities in between, or null when there are none.</param>
    /// <returns>The certificate.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="certificate" /> is null.</exception>
    /// <exception cref="ArgumentException">The certificate has no private key.</exception>
    public static ServerCertificate FromCertificate(X509Certificate2 certificate, X509Certificate2Collection intermediates = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        if (!certificate.HasPrivateKey) throw new ArgumentException("The certificate has no private key.", nameof(certificate));
        return new ServerCertificate(certificate, intermediates);
    }

    /// <summary>What a new connection uses.</summary>
    internal SslStreamCertificateContext Current()
    {
        lock (sync)
        {
            if (certificatePath == null || Environment.TickCount64 - checkedAt < CheckInterval) return context;

            checkedAt = Environment.TickCount64;
            try
            {
                DateTime found = Version();
                if (found == version) return context;
                Load();
                version = found;
                lastError = null;
            }
            catch (Exception failure)
            {
                // Half-written files are the usual reason; the next look finds them complete.
                lastError = failure;
            }

            return context;
        }
    }

    /// <summary>Makes the next connection look at the files.</summary>
    internal void CheckNow()
    {
        lock (sync) checkedAt = Environment.TickCount64 - CheckInterval;
    }

    private DateTime Version()
    {
        DateTime first = File.GetLastWriteTimeUtc(certificatePath);
        DateTime second = keyPath == null ? first : File.GetLastWriteTimeUtc(keyPath);
        return first > second ? first : second;
    }

    private void Load()
    {
        X509Certificate2 loaded;
        X509Certificate2Collection others = new X509Certificate2Collection();
        if (keyPath == null)
        {
            loaded = X509CertificateLoader.LoadPkcs12FromFile(certificatePath, password);
            if (!loaded.HasPrivateKey) throw new System.Security.Cryptography.CryptographicException("The file holds no private key.");
        }
        else
        {
            using X509Certificate2 fromPem = X509Certificate2.CreateFromPemFile(certificatePath, keyPath);

            // Windows cannot use a key that exists in memory only; the detour through PKCS #12 gives it one it can.
            loaded = X509CertificateLoader.LoadPkcs12(fromPem.Export(X509ContentType.Pkcs12), null);
            others.ImportFromPemFile(certificatePath);
            if (others.Count > 0) others.RemoveAt(0);
        }

        // Connections that are open may still use the certificate before this one, so it is left to the garbage collector.
        context = SslStreamCertificateContext.Create(loaded, others, offline: true);
        certificate = loaded;
    }
}
