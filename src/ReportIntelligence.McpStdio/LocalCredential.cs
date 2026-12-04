using System.Runtime.Versioning;
using System.Security.Cryptography;

internal static class LocalCredential
{
    public static string? Read(bool environmentOnly)
    {
        var token = Environment.GetEnvironmentVariable("Workspace__DemoToken");
        if (token is not null || environmentOnly || !OperatingSystem.IsWindows())
        {
            return token;
        }

        return ReadWindowsCredential();
    }

    [SupportedOSPlatform("windows")]
    private static string? ReadWindowsCredential()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ReportIntelligence", "mcp-demo.dpapi");
        if (!File.Exists(path))
        {
            return null;
        }

        using var file = File.OpenRead(path);
        var buffer = new byte[4097];
        var read = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (read is 0 or > 4096)
        {
            throw new IOException("Invalid local credential size.");
        }

        var raw = ProtectedData.Unprotect(buffer[..read], optionalEntropy: null, DataProtectionScope.CurrentUser);
        try
        {
            return raw.Length == 32 ? Convert.ToBase64String(raw) : null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(raw);
        }
    }
}