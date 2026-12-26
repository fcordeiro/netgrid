using System;
using System.IO;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Threading;

namespace NetGrid
{
    /// <summary>Trilha original da tela Sobre (tools/musica.py). Entra e sai em fade. Sem recursos de mídia no Windows, fica em silêncio.</summary>
    public static class Music
    {
        const double Top = .6; static MediaPlayer p; static DispatcherTimer fade; static bool on; public static bool Playing { get { return on; } }
        public static bool Enabled { get { return Config.Get("musica") != "nao"; } set { Config.Set("musica", value ? "sim" : "nao"); } }
        public static void Play()
        {
            if (on || !Enabled) return; on = true;
            try
            {
                if (p == null)
                {
                    string f = Path.Combine(Util.Session, "sobre.mp3"); using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("sobre.mp3")) { if (s == null) return; using (var o = File.Create(f)) s.CopyTo(o); }
                    p = new MediaPlayer { Volume = 0 }; p.MediaEnded += (s, e) => { p.Position = TimeSpan.Zero; p.Play(); }; p.MediaFailed += (s, e) => { p = null; on = false; }; p.Open(new Uri(f));
                    fade = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) }; fade.Tick += (s, e) => { if (p == null) { fade.Stop(); return; } double v = p.Volume + (on ? .03 : -.05); p.Volume = Math.Max(0, Math.Min(Top, v)); if (on && v >= Top) fade.Stop(); if (!on && v <= 0) { fade.Stop(); p.Stop(); } };
                }
                p.Play(); fade.Start();
            }
            catch { p = null; on = false; }
        }
        public static void Stop() { if (!on) return; on = false; if (p != null) fade.Start(); }
        public static void Close() { on = false; if (p == null) return; fade.Stop(); p.Stop(); p.Close(); p = null; }
    }
}
