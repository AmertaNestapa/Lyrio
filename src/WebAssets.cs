using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Lyrio
{
    // The files from web\ are embedded in the exe (see Lyrio.csproj) and served from memory.
    static class WebAssets
    {
        static readonly Assembly Self = typeof(WebAssets).Assembly;

        // Resource name, with the folder separator normalized: "web/assets/icon.png".
        static readonly Dictionary<string, string> Names =
            Self.GetManifestResourceNames().ToDictionary(n => n.Replace('\\', '/'), n => n);

        static readonly Dictionary<string, string> Types = new Dictionary<string, string>
        {
            [".html"] = "text/html; charset=utf-8",
            [".js"] = "text/javascript; charset=utf-8",
            [".png"] = "image/png",
            [".ico"] = "image/x-icon",
        };

        public static Stream Open(string path) =>
            Names.TryGetValue("web/" + path, out string name) ? Self.GetManifestResourceStream(name) : null;

        public static (byte[] Bytes, string Type) Get(string path)
        {
            using (var s = Open(path))
            {
                if (s == null || !Types.TryGetValue(Path.GetExtension(path), out string type)) return (null, null);
                var ms = new MemoryStream();
                s.CopyTo(ms);
                return (ms.ToArray(), type);
            }
        }
    }
}
