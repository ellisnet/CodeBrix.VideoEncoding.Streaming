using System;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public sealed class ServerCertificateTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("codebrix-certificate").FullName;

    public void Dispose() => Directory.Delete(folder, true);

    [Fact]
    public void FromPemFiles_takes_up_new_files_and_survives_broken_ones()
    {
        //Arrange
        using X509Certificate2 first = TestCertificate.Create("first");
        using X509Certificate2 second = TestCertificate.Create("second");
        string certificatePath = Path.Combine(folder, "server.crt");
        string keyPath = Path.Combine(folder, "server.key");
        Write(first, 1);
        ServerCertificate certificate = ServerCertificate.FromPemFiles(certificatePath, keyPath);

        //Act
        string before = Name();
        File.WriteAllText(certificatePath, "half");
        File.SetLastWriteTimeUtc(certificatePath, DateTime.UtcNow.AddMinutes(2));
        certificate.CheckNow();
        string whileBroken = Name();
        Exception error = certificate.LastError;
        Write(second, 3);
        certificate.CheckNow();
        string after = Name();

        //Assert
        before.Should().Be("CN=first");
        whileBroken.Should().Be("CN=first");
        error.Should().NotBeNull();
        after.Should().Be("CN=second");
        certificate.LastError.Should().BeNull();

        string Name() => certificate.Current().TargetCertificate.Subject;

        void Write(X509Certificate2 source, int minutes)
        {
            File.WriteAllText(certificatePath, source.ExportCertificatePem());
            File.WriteAllText(keyPath, source.GetRSAPrivateKey().ExportPkcs8PrivateKeyPem());
            File.SetLastWriteTimeUtc(certificatePath, DateTime.UtcNow.AddMinutes(minutes));
            File.SetLastWriteTimeUtc(keyPath, DateTime.UtcNow.AddMinutes(minutes));
        }
    }

    [Fact]
    public void FromPfxFile_reads_a_file_with_a_password()
    {
        //Arrange
        using X509Certificate2 source = TestCertificate.Create("pfx");
        string path = Path.Combine(folder, "server.pfx");
        File.WriteAllBytes(path, source.Export(X509ContentType.Pkcs12, "secret"));

        //Act
        ServerCertificate certificate = ServerCertificate.FromPfxFile(path, "secret");

        //Assert
        certificate.Current().TargetCertificate.Subject.Should().Be("CN=pfx");
        certificate.ExpiresAt.Should().BeCloseTo(DateTime.Now.AddDays(1), TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void FromCertificate_needs_the_private_key()
    {
        //Arrange
        using X509Certificate2 source = TestCertificate.Create();
        using X509Certificate2 publicPart = X509CertificateLoader.LoadCertificate(source.Export(X509ContentType.Cert));
        Action create = () => ServerCertificate.FromCertificate(publicPart);

        //Assert
        create.Should().Throw<ArgumentException>();
    }
}
