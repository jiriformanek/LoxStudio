using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace LoxoneStudio.Loxone;

// "Communicating with the Miniserver", WebSocket key exchange and command
// encryption. Gen 1 encrypts sign-in messages, but not the live event stream.
internal sealed class Gen1Commands : IDisposable
{
    private readonly Aes aes = Aes.Create();
    private string? salt;
    internal string Exchange { get; }

    internal static bool IsGen1(string? serial) => serial is { Length: 12 } && serial.All(Uri.IsHexDigit) &&
        (serial.StartsWith("504F941", StringComparison.OrdinalIgnoreCase) ||
         serial.StartsWith("EEE000", StringComparison.OrdinalIgnoreCase));

    private Gen1Commands(RSA rsa)
    {
        aes.KeySize = 256;
        aes.GenerateKey();
        aes.GenerateIV();
        string material = Convert.ToHexStringLower(aes.Key) + ":" + Convert.ToHexStringLower(aes.IV);
        var cipher = rsa.Encrypt(Encoding.ASCII.GetBytes(material), RSAEncryptionPadding.Pkcs1);
        Exchange = "jdev/sys/keyexchange/" + Convert.ToBase64String(cipher);
    }

    internal static async Task<Gen1Commands> Open(HttpMessageHandler handler, string host, int port,
        string pin, CancellationToken token)
    {
        using var http = new HttpClient(handler, disposeHandler: false) { MaxResponseContentBufferSize = 65536 };
        var uri = new UriBuilder("http", host, port, "jdev/sys/getPublicKey").Uri;
        try
        {
            using var response = await http.GetAsync(uri, token);
            if (!response.IsSuccessStatusCode)
                throw new InvalidDataException($"Gen 1 public key request failed (HTTP {(int)response.StatusCode}). Check the HTTP port in Config.");
            var data = await response.Content.ReadAsByteArrayAsync(token);
            var value = LiveConnection.Reply(data);
            if (value.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("This server did not return a Gen 1 public key.");
            using var rsa = ReadKey(value.GetString()!);
            string actual = Convert.ToHexString(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo()));
            if (!actual.Equals(pin, StringComparison.OrdinalIgnoreCase))
                throw new LiveCertificateException(pin.Length == 0
                    ? "Verify the displayed Gen 1 public key fingerprint before signing in. Live readings are unencrypted."
                    : "The Gen 1 public key changed. Verify the server and its new key before reconnecting.", actual);
            return new(rsa);
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidDataException($"Cannot read the Gen 1 public key on HTTP port {port}. Check the address and HTTP port in Config.", ex);
        }
        catch (Exception ex) when (ex is JsonException or CryptographicException or FormatException or ArgumentException or KeyNotFoundException)
        {
            throw new InvalidDataException("Invalid Gen 1 public key response. Check the HTTP port and Miniserver firmware.", ex);
        }
    }

    private static RSA ReadKey(string pem)
    {
        // Some firmware wraps a SubjectPublicKeyInfo block in CERTIFICATE markers.
        string body = pem.Replace("\\n", "\n").Replace("\\r", "\r").Trim();
        // Accept both line-wrapped and inline keys in the JSON string.
        foreach (var label in new[] { "CERTIFICATE", "PUBLIC KEY", "RSA PUBLIC KEY" })
        {
            string start = $"-----BEGIN {label}-----", end = $"-----END {label}-----";
            if (!body.StartsWith(start, StringComparison.Ordinal) || !body.EndsWith(end, StringComparison.Ordinal)) continue;
            body = body[start.Length..^end.Length];
            break;
        }
        byte[] der = Convert.FromBase64String(body);
        var rsa = RSA.Create();
        try
        {
            try { rsa.ImportSubjectPublicKeyInfo(der, out _); }
            catch (CryptographicException)
            {
                try { rsa.ImportRSAPublicKey(der, out _); }
                catch (CryptographicException)
                {
                    using var cert = X509CertificateLoader.LoadCertificate(der);
                    using var key = cert.GetRSAPublicKey() ?? throw new CryptographicException();
                    rsa.ImportParameters(key.ExportParameters(false));
                }
            }
            return rsa;
        }
        catch { rsa.Dispose(); throw; }
    }

    internal string EncryptLogin(string command)
    {
        string next = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
        string prefix = salt == null ? $"salt/{next}/" : $"nextSalt/{salt}/{next}/";
        salt = next;
        var cipher = aes.EncryptCbc(Encoding.UTF8.GetBytes(prefix + command), aes.IV, PaddingMode.Zeros);
        return "jdev/sys/fenc/" + Uri.EscapeDataString(Convert.ToBase64String(cipher));
    }

    internal byte[] Decrypt(byte[] reply)
    {
        try
        {
            var cipher = Convert.FromBase64String(Encoding.ASCII.GetString(reply));
            var plain = aes.DecryptCbc(cipher, aes.IV, PaddingMode.None);
            return plain.AsSpan().TrimEnd((byte)0).ToArray();
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            // A refused encrypted command can carry a plain error. Never
            // accept a plaintext success in place of an encrypted login.
            if (reply.Length > 0 && reply[0] == '{') LiveConnection.Reply(reply);
            throw new InvalidDataException("Could not verify the encrypted Gen 1 sign-in reply.", ex);
        }
    }

    public void Dispose() => aes.Dispose();
}
