using System.Security.Cryptography;
using Paddock.Core.Services;

namespace Paddock.Core.Tests;

public class UpdateManifestTests
{
    private static readonly byte[] FileBytes = [1, 2, 3];
    private static readonly UpdateManifest Info = new("3.2.0", "", 3, Convert.ToHexString(SHA256.HashData(FileBytes)));

    [Theory]
    [InlineData("3.2.0",true)]
    [InlineData("3.2.0-beta",false)]
    [InlineData("3.2",false)]
    [InlineData("3.2.0/other",false)]
    public void StableVersionsOnly(string version,bool allowed) => Assert.Equal(allowed, UpdateManifest.Stable(version));

    [Fact]
    public void MirrorCannotChangePackageName()
    {
        Assert.False(UpdateManifest.ValidMirror("http://example.org"));
        Assert.False(UpdateManifest.ValidMirror("https://user@example.org/path"));
        Assert.Equal(new[] { "https://example.org/PADX-CN-Setup-v3.2.0-win-x64.exe",
            "https://github.com/wyuhe936-spec/PADX-CN/releases/download/v3.2.0/PADX-CN-Setup-v3.2.0-win-x64.exe" },
            Info.Downloads("https://example.org/").ToArray());
        Assert.Single(Info.Downloads(""));
    }

    [Fact]
    public void RejectForeignSignature()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payload = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(Info);
        var signature = key.SignData(payload,HashAlgorithmName.SHA256);
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {payload, signature});
        Assert.Throws<InvalidDataException>(() => UpdateManifest.Verify(json));
    }

    [Fact]
    public async Task VerifyDownloads()
    {
        using var saved = new MemoryStream();
        await Info.CopyVerifiedAsync(new MemoryStream(FileBytes), saved, _=>{}, default);
        Assert.Equal(FileBytes,saved.ToArray());
        foreach (byte[] bad in new byte[][] { [1,2], [1,2,0], [1,2,3,4] })
            await Assert.ThrowsAsync<InvalidDataException>(()=>Info.CopyVerifiedAsync(new MemoryStream(bad), Stream.Null, _=>{}, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>Info.CopyVerifiedAsync(
            new MemoryStream(FileBytes), Stream.Null, _=>{}, new CancellationToken(true)));
    }
}
