using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.OpenSsl;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;
using Org.BouncyCastle.X509.Extension;
using System;
using System.IO;
using System.Linq;

namespace MelonLoader.Installer.Core;

/// <summary>
/// A certificate and private key for signing patched APKs, stored as PEM.
/// </summary>
/// <remarks>
/// Android only installs an APK over an installed app when both are signed with the same certificate. Reusing a game's
/// key when it is patched again lets the new APK install as an update, which keeps the game's data and OBBs.
/// Keep stored keys private: anyone with one can sign an update that takes over the patched game's data.
/// </remarks>
public sealed class SigningKey
{
    public string Pem { get; }

    /// <summary>
    /// DER encoding of the certificate, as it appears in an APK's signature block.
    /// </summary>
    public byte[] Certificate { get; }

    private SigningKey(string pem, byte[] certificate)
    {
        Pem = pem;
        Certificate = certificate;
    }

    /// <summary>
    /// Reads a key written by <see cref="Pem"/>.
    /// </summary>
    /// <exception cref="InvalidDataException">The PEM doesn't contain both a certificate and an RSA private key.</exception>
    public static SigningKey FromPem(string pem)
    {
        X509Certificate? certificate = null;
        bool hasPrivateKey = false;

        try
        {
            using StringReader reader = new(pem);
            PemReader pemReader = new(reader);
            object? item;
            while ((item = pemReader.ReadObject()) != null)
            {
                certificate ??= item as X509Certificate;
                hasPrivateKey |= item is AsymmetricCipherKeyPair;
            }
        }
        catch (Exception ex) when (ex is IOException or PemException)
        {
            throw new InvalidDataException("The signing key isn't valid PEM.", ex);
        }

        if (certificate == null || !hasPrivateKey)
            throw new InvalidDataException("The signing key needs both a certificate and an RSA private key.");

        return new SigningKey(pem, certificate.GetEncoded());
    }

    /// <summary>
    /// Creates a new self-signed key.
    /// </summary>
    public static SigningKey Generate()
    {
        RsaKeyPairGenerator generator = new();
        generator.Init(new KeyGenerationParameters(new SecureRandom(), 2048));
        AsymmetricCipherKeyPair keyPair = generator.GenerateKeyPair();

        X509V3CertificateGenerator certificateGenerator = new();
        X509Name name = new("CN=lemon");
        certificateGenerator.SetSerialNumber(BigInteger.ProbablePrime(120, new Random()));
        certificateGenerator.SetIssuerDN(name);
        certificateGenerator.SetSubjectDN(name);
        certificateGenerator.SetNotBefore(DateTime.UtcNow.Date.AddYears(-999));
        certificateGenerator.SetNotAfter(DateTime.UtcNow.Date.AddYears(999));
        certificateGenerator.SetPublicKey(keyPair.Public);
        certificateGenerator.AddExtension(X509Extensions.SubjectKeyIdentifier.Id, false, new SubjectKeyIdentifierStructure(keyPair.Public));
        certificateGenerator.AddExtension(X509Extensions.BasicConstraints.Id, true, new BasicConstraints(false));

        X509Certificate certificate = certificateGenerator.Generate(new Asn1SignatureFactory("SHA256WITHRSA", keyPair.Private));

        using StringWriter writer = new();
        PemWriter pemWriter = new(writer);
        pemWriter.WriteObject(new Org.BouncyCastle.Utilities.IO.Pem.PemObject("CERTIFICATE", certificate.GetEncoded()));
        pemWriter.WriteObject(keyPair.Private);

        return new SigningKey(writer.ToString(), certificate.GetEncoded());
    }

    /// <summary>
    /// Whether <paramref name="apkPath"/> is signed (v2 or v3) with this key's certificate.
    /// </summary>
    public bool Signed(string apkPath) => ApkSignature.GetSignerCertificates(apkPath).Any(c => c.AsSpan().SequenceEqual(Certificate));
}
