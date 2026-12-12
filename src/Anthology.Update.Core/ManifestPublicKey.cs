using System.Security.Cryptography;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Asn1.X9;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace Anthology.Update.Core;

/// <summary>
/// Read-only ECDSA P-256 verification without Windows CNG/NCrypt. Wine can run
/// the launcher but does not implement the named-curve key import used by .NET.
/// Signing remains in the releaser; this class never accepts private keys.
/// </summary>
public sealed class ManifestPublicKey
{
    private readonly ECPublicKeyParameters _key;

    private ManifestPublicKey(ECPublicKeyParameters key, byte[] canonicalDer)
    {
        _key = key;
        // Preserve the existing production trust anchor: SHA-256 of DER SPKI.
        Fingerprint = Convert.ToHexString(DigestUtilities.CalculateDigest("SHA-256", canonicalDer));
    }

    public string Fingerprint { get; }

    public static ManifestPublicKey FromPem(string pem)
    {
        ArgumentNullException.ThrowIfNull(pem);
        try
        {
            if (pem.Length > 16 * 1024 || !PemEncoding.TryFind(pem, out var fields)
                || !pem.AsSpan(fields.Label).SequenceEqual("PUBLIC KEY")
                || !pem.AsSpan(0, fields.Location.Start.GetOffset(pem.Length)).Trim().IsEmpty
                || !pem.AsSpan(fields.Location.End.GetOffset(pem.Length)).Trim().IsEmpty)
            {
                throw new CryptographicException("Expected exactly one PEM PUBLIC KEY.");
            }

            var der = Convert.FromBase64String(pem[fields.Base64Data]);
            var info = SubjectPublicKeyInfo.GetInstance(Asn1Object.FromByteArray(der))
                ?? throw new CryptographicException("Empty public key.");
            var canonicalDer = info.GetDerEncoded();
            if (!der.AsSpan().SequenceEqual(canonicalDer)
                || !info.Algorithm.Algorithm.Equals(X9ObjectIdentifiers.IdECPublicKey)
                || !X9ObjectIdentifiers.Prime256v1.Equals(info.Algorithm.Parameters))
            {
                throw new CryptographicException("Update signatures require a named-curve P-256 public key.");
            }

            // PublicKeyFactory validates the encoded point against the named curve.
            var key = (ECPublicKeyParameters)PublicKeyFactory.CreateKey(info);
            return new ManifestPublicKey(key, canonicalDer);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException
            or InvalidCastException or FormatException or Org.BouncyCastle.Security.SecurityUtilityException)
        {
            throw new CryptographicException("Invalid ECDSA P-256 public key.", exception);
        }
    }

    public bool VerifyData(byte[] data, byte[] signature)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(signature);
        // The signed protocol uses fixed-width r || s, not ASN.1 DER signatures.
        if (signature.Length != 64) return false;
        var verifier = new DsaDigestSigner(new ECDsaSigner(), new Sha256Digest(), PlainDsaEncoding.Instance);
        verifier.Init(false, _key);
        verifier.BlockUpdate(data, 0, data.Length);
        return verifier.VerifySignature(signature);
    }
}
