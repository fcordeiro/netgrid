using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace NetGrid
{
    /// <summary>Preferências em netgrid.config.json, ao lado do programa (acompanham o pendrive) ou, se a pasta for protegida, no perfil do usuário.</summary>
    public static class Config
    {
        static readonly object gate = new object();
        static string Far { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetGrid", "netgrid.config.json"); } }
        static string Near { get { return Path.Combine(Util.BaseDir, "netgrid.config.json"); } }

        static Dictionary<string, object> Load()
        {
            try { return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(File.Exists(Near) ? Near : Far)) ?? new Dictionary<string, object>(); } catch { return new Dictionary<string, object>(); }
        }
        public static string Get(string key) { lock (gate) { object v; return Load().TryGetValue(key, out v) ? v as string : null; } }
        public static void Set(string key, string value)
        {
            lock (gate)
            {
                var d = Load(); object old; if (d.TryGetValue(key, out old) && old as string == value) return; d[key] = value; string json = new JavaScriptSerializer().Serialize(d);
                try { File.WriteAllText(Near, json); } catch { try { Directory.CreateDirectory(Path.GetDirectoryName(Far)); File.WriteAllText(Far, json); } catch { } }
            }
        }
    }
}
