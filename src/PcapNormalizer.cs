using System;
using System.Collections.Generic;
using System.IO;

namespace NetGrid
{
    /// <summary>
    /// O pktmon grava quadros Wi-Fi com cabeçalho 802.11, mas declara o arquivo como Ethernet.
    /// O tshark então não reconhece nada (tcp = 0). Aqui cada quadro 802.11 vira Ethernet II e
    /// cópias idênticas do mesmo quadro (visto em mais de um ponto da pilha) são descartadas.
    /// </summary>
    public class PcapNormalizer
    {
        public long Total, Converted, Duplicates, Undecoded, Written;

        const double DupWindow = 0.0002; // 200 µs: menor que qualquer retransmissão TCP real

        public static PcapNormalizer Run(string input, string output)
        {
            var n = new PcapNormalizer();
            using (var fi = new BufferedStream(File.OpenRead(input), 1 << 20))
            using (var fo = new BufferedStream(File.Create(output), 1 << 20))
            {
                var w = new BinaryWriter(fo);
                w.Write(0xa1b23c4du); // pcap com resolução de nanossegundos
                w.Write((ushort)2); w.Write((ushort)4);
                w.Write(0); w.Write(0); w.Write(262144); w.Write(1);
                n.Process(new BinaryReader(fi), w);
            }
            return n;
        }

        void Process(BinaryReader r, BinaryWriter w)
        {
            var res = new List<double>();     // segundos por unidade, por interface
            var recent = new Dictionary<ulong, double>();
            double lastPurge = 0;
            while (true)
            {
                byte[] h = r.ReadBytes(8);
                if (h.Length < 8) return;
                uint type = BitConverter.ToUInt32(h, 0);
                uint len = BitConverter.ToUInt32(h, 4);
                if (len < 12 || len > 64 * 1024 * 1024) return;
                byte[] b = r.ReadBytes((int)len - 8);
                if (b.Length < len - 8) return;

                if (type == 0x0A0D0D0A) { res.Clear(); continue; }
                if (type == 1) { res.Add(TimeResolution(b)); continue; }
                if (type != 6) continue;

                Total++;
                int ifc = BitConverter.ToInt32(b, 0);
                ulong ts = ((ulong)BitConverter.ToUInt32(b, 4) << 32) | BitConverter.ToUInt32(b, 8);
                int cap = BitConverter.ToInt32(b, 12);
                int orig = BitConverter.ToInt32(b, 16);
                if (cap < 14 || 20 + cap > b.Length) { Undecoded++; continue; }
                double unit = ifc >= 0 && ifc < res.Count ? res[ifc] : 1e-6;
                ulong nanos = unit == 1e-9 ? ts : unit == 1e-6 ? ts * 1000UL : unit == 1e-7 ? ts * 100UL : (ulong)(ts * unit * 1e9);
                double t = nanos / 1e9;

                byte[] f = new byte[cap];
                Buffer.BlockCopy(b, 20, f, 0, cap);
                int removed;
                byte[] eth = ToEthernet(f, out removed);
                if (eth == null) { Undecoded++; continue; }
                if (removed != 0) Converted++;

                ulong key = Hash(eth) ^ ((ulong)(uint)orig << 32);
                double prev;
                if (recent.TryGetValue(key, out prev) && Math.Abs(t - prev) < DupWindow) { Duplicates++; continue; }
                recent[key] = t;
                if (recent.Count > 20000 && t - lastPurge > 0.05)
                {
                    var keep = new Dictionary<ulong, double>();
                    foreach (var kv in recent) if (t - kv.Value < DupWindow) keep[kv.Key] = kv.Value;
                    recent = keep; lastPurge = t;
                }

                w.Write((uint)(nanos / 1000000000UL));
                w.Write((uint)(nanos % 1000000000UL));
                w.Write(eth.Length);
                w.Write(Math.Max(eth.Length, orig - removed));
                w.Write(eth);
                Written++;
            }
        }

        static double TimeResolution(byte[] idb)
        {
            int p = 8;
            while (p + 4 <= idb.Length - 4)
            {
                int code = BitConverter.ToUInt16(idb, p), l = BitConverter.ToUInt16(idb, p + 2);
                if (code == 0) break;
                if (code == 9 && l >= 1)
                {
                    byte v = idb[p + 4];
                    if ((v & 0x80) != 0) return Math.Pow(2, -(v & 0x7f));
                    if (v == 6) return 1e-6; if (v == 7) return 1e-7; if (v == 9) return 1e-9;
                    return Math.Pow(10, -v);
                }
                p += 4 + ((l + 3) & ~3);
            }
            return 1e-6;
        }

        static bool Snap(byte[] f, int o)
        {
            return o + 8 <= f.Length && f[o] == 0xAA && f[o + 1] == 0xAA && f[o + 2] == 3 &&
                   f[o + 3] == 0 && f[o + 4] == 0 && (f[o + 5] == 0 || f[o + 5] == 0xF8);
        }

        /// <returns>null quando o quadro não carrega dados (gerência/controle).</returns>
        public static byte[] ToEthernet(byte[] f, out int removed)
        {
            removed = 0;
            bool dataFc = (f[0] & 0x0F) == 0x08;     // versão 0, tipo "dados"
            if (dataFc)
            {
                bool toDs = (f[1] & 1) != 0, fromDs = (f[1] & 2) != 0;
                int hl = 24 + (toDs && fromDs ? 6 : 0);
                bool qos = (f[0] & 0x80) != 0;
                int[] tries = qos ? new[] { hl + 2, hl + 6, hl, hl + 10 } : new[] { hl, hl + 2, hl + 8 };
                foreach (int o in tries)
                {
                    if (!Snap(f, o)) continue;
                    int dst = toDs ? 16 : 4, src = fromDs ? (toDs ? 24 : 16) : 10;
                    var e = new byte[14 + f.Length - o - 8];
                    Buffer.BlockCopy(f, dst, e, 0, 6);
                    Buffer.BlockCopy(f, src, e, 6, 6);
                    e[12] = f[o + 6]; e[13] = f[o + 7];
                    Buffer.BlockCopy(f, o + 8, e, 14, f.Length - o - 8);
                    removed = f.Length - e.Length;
                    return e;
                }
            }
            int et = (f[12] << 8) | f[13];
            if (et == 0x0800 || et == 0x86DD || et == 0x0806 || et == 0x8100 || et == 0x8864 || et == 0x888E || et < 0x0600) return f;
            return null;
        }

        static ulong Hash(byte[] d)
        {
            ulong h = 14695981039346656037UL;
            // ignora os MACs: o mesmo pacote pode aparecer com endereço de ponte diferente
            for (int i = 12; i < d.Length; i++) { h ^= d[i]; h *= 1099511628211UL; }
            return h;
        }
    }
}
