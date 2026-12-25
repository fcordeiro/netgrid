using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace NetGrid
{
    public static class SystemInfo
    {
        [StructLayout(LayoutKind.Sequential)]
        public class MemStatus { public uint Length = 64, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExt; }
        [DllImport("kernel32.dll")] public static extern bool GlobalMemoryStatusEx([In, Out] MemStatus m);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();

        public static double CpuLoad(int ms)
        {
            long i1, k1, u1, i2, k2, u2;
            GetSystemTimes(out i1, out k1, out u1); Thread.Sleep(ms); GetSystemTimes(out i2, out k2, out u2);
            double total = (k2 - k1) + (u2 - u1);
            return total <= 0 ? 0 : Math.Max(0, 100.0 * (total - (i2 - i1)) / total);
        }

        public static MachineInfo Collect()
        {
            var m = new MachineInfo { Name = Environment.MachineName, Admin = Util.IsAdmin, Arch = Environment.Is64BitOperatingSystem ? "64 bits" : "32 bits" };
            m.CpuPct = CpuLoad(1200);
            var ms = new MemStatus(); GlobalMemoryStatusEx(ms);
            m.RamGb = ms.TotalPhys / 1073741824.0; m.RamUsedPct = ms.Load;
            var up = TimeSpan.FromMilliseconds(GetTickCount64()); m.UptimeDays = up.TotalDays;
            m.Uptime = up.TotalDays >= 1 ? string.Format("{0} d {1} h", (int)up.TotalDays, up.Hours) : string.Format("{0} h {1} min", up.Hours, up.Minutes);

            foreach (var o in Util.Wmi("SELECT Manufacturer,Model FROM Win32_ComputerSystem")) { m.Maker = o.S("Manufacturer"); m.Model = o.S("Model"); }
            foreach (var o in Util.Wmi("SELECT Version FROM Win32_ComputerSystemProduct")) { var v = o.S("Version"); if (v.Length > 3 && v.Any(char.IsLetter) && !v.ToLower().Contains("system")) m.Model = v + " (" + m.Model + ")"; }
            foreach (var o in Util.Wmi("SELECT Manufacturer,Product FROM Win32_BaseBoard")) m.Board = (o.S("Manufacturer") + " " + o.S("Product")).Trim();
            foreach (var o in Util.Wmi("SELECT SMBIOSBIOSVersion,ReleaseDate FROM Win32_BIOS")) m.Bios = o.S("SMBIOSBIOSVersion") + WmiDate(o.S("ReleaseDate"), " de ");
            foreach (var o in Util.Wmi("SELECT Name,NumberOfCores,NumberOfLogicalProcessors FROM Win32_Processor")) { m.Cpu = o.S("Name"); m.Cores += (int)o.D("NumberOfCores"); m.Threads += (int)o.D("NumberOfLogicalProcessors"); }
            foreach (var o in Util.Wmi("SELECT Capacity,Speed,ConfiguredClockSpeed,Manufacturer,SMBIOSMemoryType FROM Win32_PhysicalMemory"))
            {
                int t = (int)o.D("SMBIOSMemoryType"); string tn = t == 26 ? "DDR4" : t == 34 ? "DDR5" : t == 24 ? "DDR3" : t == 35 ? "LPDDR5" : t == 30 ? "LPDDR4" : "";
                m.RamSticks.Add(string.Format("{0:0} GB {1} {2} MHz {3}", o.D("Capacity") / 1073741824.0, tn, Math.Max(o.D("ConfiguredClockSpeed"), 0), o.S("Manufacturer")).Replace("  ", " ").Trim());
            }
            foreach (var o in Util.Wmi("SELECT Name FROM Win32_VideoController")) m.Gpus.Add(o.S("Name"));

            using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            {
                string build = "" + k.GetValue("CurrentBuildNumber"); int b; int.TryParse(build, out b);
                m.OsBuild = k.GetValue("DisplayVersion") + " (compilação " + build + "." + k.GetValue("UBR") + ")";
                foreach (var o in Util.Wmi("SELECT Caption FROM Win32_OperatingSystem")) m.Os = o.S("Caption").Replace("Microsoft ", "");
                if (string.IsNullOrEmpty(m.Os)) m.Os = b >= 22000 ? "Windows 11" : "Windows 10";
            }
            m.Disks = Disks();
            try
            {
                m.TopMemory = string.Join(", ", Process.GetProcesses().GroupBy(p => p.ProcessName)
                    .Select(g => new { g.Key, Mb = g.Sum(p => { try { return p.WorkingSet64; } catch { return 0L; } }) / 1048576.0 })
                    .Where(x => x.Key != "Memory Compression").OrderByDescending(x => x.Mb).Take(4).Select(x => string.Format("{0} ({1:0} MB)", x.Key, x.Mb)));
            }
            catch { }
            return m;
        }

        public static string WmiDate(string s, string prefix = "")
        {
            try { return string.IsNullOrEmpty(s) ? "" : prefix + ManagementDateTimeConverter.ToDateTime(s).ToString("dd/MM/yyyy"); } catch { return ""; }
        }

        public static List<DiskInfo> Disks()
        {
            const string st = @"root\Microsoft\Windows\Storage";
            var phys = new Dictionary<string, ManagementObject>();
            foreach (var o in Util.Wmi("SELECT DeviceId,FriendlyName,MediaType,BusType,HealthStatus FROM MSFT_PhysicalDisk", st)) phys[o.S("DeviceId")] = o;
            var letter = new Dictionary<char, string>();
            foreach (var o in Util.Wmi("SELECT DriveLetter,DiskNumber FROM MSFT_Partition", st))
            { try { char c = Convert.ToChar(o["DriveLetter"]); if (char.IsLetter(c)) letter[char.ToUpper(c)] = o.S("DiskNumber"); } catch { } }
            string sys = Path.GetPathRoot(Environment.SystemDirectory).Substring(0, 1).ToUpper();
            var list = new List<DiskInfo>();
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                var i = new DiskInfo { Letter = d.Name.Substring(0, 1).ToUpper(), Label = d.VolumeLabel, TotalGb = d.TotalSize / 1073741824.0, FreeGb = d.TotalFreeSpace / 1073741824.0 };
                i.System = i.Letter == sys; i.Media = "Não identificado"; i.Health = "Não informado";
                string n; ManagementObject p;
                if (letter.TryGetValue(i.Letter[0], out n) && phys.TryGetValue(n, out p))
                {
                    int bus = (int)p.D("BusType"), mt = (int)p.D("MediaType"), h = (int)p.D("HealthStatus");
                    i.Model = p.S("FriendlyName"); i.Bus = bus == 17 ? "NVMe" : bus == 11 ? "SATA" : bus == 7 ? "USB" : bus == 8 ? "RAID" : "";
                    i.Media = mt == 4 || bus == 17 ? "SSD" : mt == 3 ? "HD mecânico" : "Não identificado";
                    i.Health = h == 0 ? "Saudável" : h == 1 ? "Em alerta" : h == 2 ? "Com falha" : "Não informado";
                }
                list.Add(i);
            }
            return list;
        }
    }
}
