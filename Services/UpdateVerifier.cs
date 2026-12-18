using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace SkylineShell.Services;

/// <summary>An update was rejected (bad signature, bad hash, bad manifest); the message says why.</summary>
internal sealed class UpdateException(string message) : Exception(message);

/// <summary>
/// latest.json is <c>{ "payload": base64(manifest JSON bytes), "signature": base64(Ed25519 signature of those bytes) }</c>.
/// Signing the exact bytes avoids any JSON canonicalisation question. Only a manifest signed with the release key
/// below is accepted, and only an installer whose SHA-256 and size match the signed manifest is run.
/// </summary>
internal static class UpdateVerifier
{
    /// <summary>Ed25519 public key of the release signing key (the private key never leaves the release machine).</summary>
    public const string PublicKey = "5eEHRSt5bVB57wrkvxm+2xUD9Gx0bjF+vbPhlvVtIsI=";

    /// <summary>latest.json is a few kilobytes; refuse anything that is not.</summary>
    public const int MaxManifestBytes = 64 * 1024;

    /// <summary>Checks the signature and returns the manifest, or throws <see cref="UpdateException"/>.</summary>
    public static UpdateManifest VerifyManifest(byte[] latestJson, string? publicKey = null)
    {
        if (latestJson.Length > MaxManifestBytes) throw new UpdateException("The update manifest is too large");
        byte[] payload, signature;
        try
        {
            using var doc = JsonDocument.Parse(latestJson);
            payload = Convert.FromBase64String(doc.RootElement.GetProperty("payload").GetString() ?? "");
            signature = Convert.FromBase64String(doc.RootElement.GetProperty("signature").GetString() ?? "");
        }
        catch (Exception ex) when (ex is JsonException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            throw new UpdateException("The update manifest is not in the expected format");
        }
        if (signature.Length != 64 || !SignatureIsValid(payload, signature, Convert.FromBase64String(publicKey ?? PublicKey)))
            throw new UpdateException("The update manifest signature is not valid");
        try
        {
            return UpdateManifest.Parse(payload);
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            throw new UpdateException("The signed update manifest is invalid: " + ex.Message);
        }
    }

    /// <summary>True when <paramref name="file"/> has exactly the size and SHA-256 the manifest promises.</summary>
    public static bool InstallerMatches(string file, UpdateManifest manifest)
    {
        using var stream = OpenVerified(file, manifest);
        return stream != null;
    }

    /// <summary>
    /// Opens the installer so nobody can change or replace it (read sharing only), and checks size and SHA-256 through
    /// that same handle. Keep the returned stream open until the installer process has started: what was verified is
    /// then exactly what runs. Null when it does not match.
    /// </summary>
    public static FileStream? OpenVerified(string file, UpdateManifest manifest)
    {
        if (!File.Exists(file) || File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) return null;
        var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length == manifest.Size &&
                Convert.ToHexString(SHA256.HashData(stream)).Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase))
                return stream;
        }
        catch
        {
            // unreadable: treated as a mismatch
        }
        stream.Dispose();
        return null;
    }

    // Kept out of line so the BouncyCastle assembly loads only when a manifest is actually verified.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool SignatureIsValid(byte[] payload, byte[] signature, byte[] publicKey)
    {
        if (publicKey.Length != 32) return false;
        var verifier = new Org.BouncyCastle.Crypto.Signers.Ed25519Signer();
        verifier.Init(false, new Org.BouncyCastle.Crypto.Parameters.Ed25519PublicKeyParameters(publicKey, 0));
        verifier.BlockUpdate(payload, 0, payload.Length);
        return verifier.VerifySignature(signature);
    }
}
