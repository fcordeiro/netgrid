using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace NetGrid
{
    /// <summary>
    /// Executa um comando sem elevação a partir do NetGrid elevado, com o token da área de trabalho do usuário.
    /// O winget recusa, como administrador, pacotes instalados no escopo do usuário.
    /// </summary>
    static class Unelevated
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct SI { public int cb; public string r, desktop, title; public int x, y, xs, ys, xc, yc, fill, flags; public short show, r2; public IntPtr r3, i, o, e; }
        [StructLayout(LayoutKind.Sequential)] struct PI { public IntPtr proc, thread; public int pid, tid; }
        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr w, out int pid);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(int acc, bool inh, int pid);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr p, int acc, out IntPtr t);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool DuplicateTokenEx(IntPtr t, int acc, IntPtr sa, int imp, int type, out IntPtr n);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CreateProcessWithTokenW(IntPtr t, int logon, string app, StringBuilder cmd, int flags, IntPtr env, string dir, ref SI si, out PI pi);
        [DllImport("kernel32.dll")] static extern int WaitForSingleObject(IntPtr h, int ms);
        [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out int code);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        public static int Run(string command, CancellationToken ct, out string output)
        {
            int pid; GetWindowThreadProcessId(GetShellWindow(), out pid); if (pid == 0) throw new Exception("a área de trabalho do usuário não foi encontrada");
            IntPtr p = OpenProcess(0x1000, false, pid), t = IntPtr.Zero, n = IntPtr.Zero; string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NetGrid-" + Guid.NewGuid().ToString("N") + ".log");
            try
            {
                if (!OpenProcessToken(p, 0x0002, out t) || !DuplicateTokenEx(t, 0x018B, IntPtr.Zero, 2, 1, out n)) throw new System.ComponentModel.Win32Exception();
                var si = new SI(); si.cb = Marshal.SizeOf(typeof(SI)); PI pi; var cmd = new StringBuilder("\"" + Util.Sys("cmd.exe") + "\" /d /s /c \"" + command + " > \"" + file + "\" 2>&1\"");
                if (!CreateProcessWithTokenW(n, 0, null, cmd, 0x08000000, IntPtr.Zero, Environment.SystemDirectory, ref si, out pi)) throw new System.ComponentModel.Win32Exception();
                try { while (WaitForSingleObject(pi.proc, 200) != 0) if (ct.IsCancellationRequested) { Util.Run(Util.Sys("taskkill.exe"), "/PID " + pi.pid + " /T /F", 5000); ct.ThrowIfCancellationRequested(); } int code; GetExitCodeProcess(pi.proc, out code); output = File.Exists(file) ? File.ReadAllText(file, Encoding.UTF8) : ""; return code; }
                finally { CloseHandle(pi.proc); CloseHandle(pi.thread); }
            }
            finally { if (n != IntPtr.Zero) CloseHandle(n); if (t != IntPtr.Zero) CloseHandle(t); if (p != IntPtr.Zero) CloseHandle(p); try { File.Delete(file); } catch { } }
        }
    }
}
