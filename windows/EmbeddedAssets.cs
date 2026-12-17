using System.Collections.Concurrent;
using System.Reflection;

namespace MotoTalkie.Windows;

/// <summary>
/// Serves static PWA assets directly from embedded assembly resources (zero loose wwwroot folder required),
/// falling back to a local wwwroot folder if present alongside the executable.
/// </summary>
public static class EmbeddedAssets
{
    private const string ResourcePrefix = "wwwroot/";
    private static readonly Assembly Self = typeof(EmbeddedAssets).Assembly;
    private static readonly ConcurrentDictionary<string, string> ResourceMap = BuildMap();

    private static ConcurrentDictionary<string, string> BuildMap()
    {
        var map = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in Self.GetManifestResourceNames())
        {
            var normalized = name.Replace('\\', '/');
            int idx = normalized.IndexOf(ResourcePrefix, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var rel = "/" + normalized[(idx + ResourcePrefix.Length)..].TrimStart('/');
                map[rel] = name;
            }
        }
        return map;
    }

    public static bool TryRead(string requestPath, out byte[] bytes, out string contentType)
    {
        var clean = string.IsNullOrEmpty(requestPath) ? "/index.html" : requestPath;
        if (clean == "/") clean = "/index.html";
        if (!clean.StartsWith('/')) clean = "/" + clean;
        contentType = GetContentType(clean);

        var diskRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (Directory.Exists(diskRoot))
        {
            var fullPath = Path.GetFullPath(Path.Combine(diskRoot, clean.TrimStart('/')));
            var rootWithSep = diskRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (fullPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase) && File.Exists(fullPath))
            {
                bytes = File.ReadAllBytes(fullPath);
                return true;
            }
        }

        if (ResourceMap.TryGetValue(clean, out var resName))
        {
            using var stream = Self.GetManifestResourceStream(resName);
            if (stream != null)
            {
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                bytes = ms.ToArray();
                return true;
            }
        }

        bytes = Array.Empty<byte>();
        return false;
    }

    public static string GetContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "application/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".json" or ".webmanifest" => "application/manifest+json; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".ico" => "image/x-icon",
        ".cer" or ".crt" => "application/x-x509-ca-cert",
        _ => "application/octet-stream"
    };
}
