namespace Paddock.Core.Services;

/// <summary>Match a pad shortcut to a window without falling back to an unrelated process with the same name.</summary>
public sealed record PinProgram(string Executable, string Label)
{
    public bool Matches(string path, string title)
    {
        // Web app shortcuts run a proxy and then share the browser executable.
        // Require a matching app caption as well, never pick an arbitrary browser.
        var browser = Path.GetFileName(Executable).ToLowerInvariant() switch
        {
            "chrome_proxy.exe" => "chrome.exe",
            "msedge_proxy.exe" => "msedge.exe",
            _ => null
        };
        if (browser is null)
            return string.Equals(Executable, path, StringComparison.OrdinalIgnoreCase);
        return string.Equals(Path.Combine(Path.GetDirectoryName(Executable) ?? "", browser), path, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Label.Trim(), title.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
