using System.Security.Cryptography;
using System.Text.Json;

namespace Paddock.Core.Services;

public sealed record UpdateManifest(string Version, string Notes, long Size, string Sha256)
{
    private const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEyzf8M0zrmiH8iZtc5aB05FduQ2617fXxxUAl5/g5/kCqlKJL61QsnnQkBpViTiZJEVNembBPKf+yyQ17REV8gw==";
    public const string Repository = "https://github.com/wyuhe936-spec/PADX-CN/releases";
    public string Filename => $"PADX-CN-Setup-v{Version}-win-x64.exe";
    public System.Version Number => System.Version.Parse(Version);

    public static UpdateManifest Verify(byte[] data)
    {
        using var json = JsonDocument.Parse(data);
        var payload = json.RootElement.GetProperty("payload").GetBytesFromBase64();
        var signature = json.RootElement.GetProperty("signature").GetBytesFromBase64();
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PublicKey), out _);
        if (!key.VerifyData(payload, signature, HashAlgorithmName.SHA256)) throw new InvalidDataException();
        var info = JsonSerializer.Deserialize<UpdateManifest>(payload) ?? throw new InvalidDataException();
        if (!Stable(info.Version) || info.Size is < 1 or > 536870912 ||
            info.Sha256 is not { Length: 64 } || !info.Sha256.All(Uri.IsHexDigit) ||
            info.Notes is not { Length: <= 16000 }) throw new InvalidDataException();
        return info;
    }

    public static bool Stable(string? version) =>
        System.Version.TryParse(version, out var v) && v.Build >= 0 && v.Revision == -1 && v.ToString() == version;

    public static bool ValidMirror(string value) => value == "" ||
        (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
         uri.UserInfo == "" && uri.Query == "" && uri.Fragment == "" && !uri.IsLoopback);

    public IEnumerable<string> Downloads(string mirror)
    {
        if (mirror != "" && ValidMirror(mirror)) yield return mirror.TrimEnd('/') + "/" + Filename;
        yield return $"{Repository}/download/v{Version}/{Filename}";
    }

    public async Task CopyVerifiedAsync(Stream source, Stream destination, Action<int> progress, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long done = 0;
        int percent = -1;
        while (true)
        {
            int read = await source.ReadAsync(buffer, token);
            if (read == 0) break;
            done += read;
            if (done > Size) throw new InvalidDataException();
            hash.AppendData(buffer, 0, read);
            await destination.WriteAsync(buffer.AsMemory(0,read), token);
            int next = (int)(done * 100 / Size);
            if (next != percent) progress(percent = next);
        }
        if (done != Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
    }
}
