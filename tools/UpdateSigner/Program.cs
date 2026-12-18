using System.Text;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

// Skyline Shell update signing tool.
//   keygen <private-key-file>                      creates a key pair; prints the public key to embed in the app
//   sign   <private-key-file> <payload.json> <out> writes latest.json: { "payload": base64(payload bytes), "signature": ... }
//   verify <public-key-base64> <latest.json>       checks a manifest the way the app does
// The private key file holds the 32-byte Ed25519 seed in base64. Keep it outside the repository.

return args.FirstOrDefault() switch
{
    "keygen" when args.Length == 2 => KeyGen(args[1]),
    "sign" when args.Length == 4 => Sign(args[1], args[2], args[3]),
    "verify" when args.Length == 3 => Verify(args[1], args[2]),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("usage: UpdateSigner keygen <private-key-file> | sign <private-key-file> <payload.json> <latest.json> | verify <public-key> <latest.json>");
    return 2;
}

static int KeyGen(string keyFile)
{
    if (File.Exists(keyFile))
    {
        Console.Error.WriteLine($"{keyFile} already exists; not overwriting a signing key.");
        return 1;
    }
    var generator = new Ed25519KeyPairGenerator();
    generator.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
    var pair = generator.GenerateKeyPair();
    var privateKey = (Ed25519PrivateKeyParameters)pair.Private;
    var publicKey = (Ed25519PublicKeyParameters)pair.Public;
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(keyFile))!);
    File.WriteAllText(keyFile, Convert.ToBase64String(privateKey.GetEncoded()) + Environment.NewLine);
    Console.WriteLine($"Private key written to {Path.GetFullPath(keyFile)} (keep it secret, back it up, never commit it).");
    Console.WriteLine($"Public key (embed in UpdateVerifier.PublicKey): {Convert.ToBase64String(publicKey.GetEncoded())}");
    return 0;
}

static int Sign(string keyFile, string payloadFile, string outFile)
{
    var privateKey = new Ed25519PrivateKeyParameters(Convert.FromBase64String(File.ReadAllText(keyFile).Trim()), 0);
    byte[] payload = File.ReadAllBytes(payloadFile);
    var signer = new Ed25519Signer();
    signer.Init(true, privateKey);
    signer.BlockUpdate(payload, 0, payload.Length);
    byte[] signature = signer.GenerateSignature();
    string manifest = "{\n" +
                      $"  \"payload\": \"{Convert.ToBase64String(payload)}\",\n" +
                      $"  \"signature\": \"{Convert.ToBase64String(signature)}\"\n" +
                      "}\n";
    File.WriteAllText(outFile, manifest, new UTF8Encoding(false));
    Console.WriteLine($"Signed {payloadFile} -> {outFile}");
    Console.WriteLine($"Public key: {Convert.ToBase64String(privateKey.GeneratePublicKey().GetEncoded())}");
    return 0;
}

static int Verify(string publicKeyBase64, string manifestFile)
{
    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifestFile));
    byte[] payload = Convert.FromBase64String(doc.RootElement.GetProperty("payload").GetString()!);
    byte[] signature = Convert.FromBase64String(doc.RootElement.GetProperty("signature").GetString()!);
    var verifier = new Ed25519Signer();
    verifier.Init(false, new Ed25519PublicKeyParameters(Convert.FromBase64String(publicKeyBase64), 0));
    verifier.BlockUpdate(payload, 0, payload.Length);
    bool ok = verifier.VerifySignature(signature);
    Console.WriteLine(ok ? "signature OK" : "signature INVALID");
    if (ok) Console.WriteLine(Encoding.UTF8.GetString(payload));
    return ok ? 0 : 1;
}
