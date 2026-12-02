using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace Xuntanza.Audio
{
    public sealed class DeviceInfo
    {
        public string Id, Name;
        public bool IsCable;      // dispositivo de VB-CABLE
        public bool IsDefault;
    }

    public static class Devices
    {
        private static readonly MMDeviceEnumerator Enum = new MMDeviceEnumerator();

        public static MMDevice Get(string id)
        {
            try
            {
                var d = Enum.GetDevice(id);
                return d.State == DeviceState.Active ? d : null;
            }
            catch { return null; }
        }

        public static List<DeviceInfo> List(DataFlow flow)
        {
            var res = new List<DeviceInfo>();
            string defId = null;
            try { defId = Enum.GetDefaultAudioEndpoint(flow, Role.Multimedia).ID; } catch { }
            try
            {
                foreach (var d in Enum.EnumerateAudioEndPoints(flow, DeviceState.Active))
                {
                    string name;
                    try { name = d.FriendlyName; } catch { name = "Dispositivo"; }
                    res.Add(new DeviceInfo
                    {
                        Id = d.ID,
                        Name = name,
                        IsCable = name.IndexOf("CABLE", StringComparison.OrdinalIgnoreCase) >= 0
                                  && name.IndexOf("VB-Audio", StringComparison.OrdinalIgnoreCase) >= 0,
                        IsDefault = d.ID == defId
                    });
                }
            }
            catch { }
            return res;
        }

        /// <summary>"CABLE Input": la entrada del cable virtual, donde mandamos la mezcla.</summary>
        public static DeviceInfo VirtualMicInput() =>
            List(DataFlow.Render).FirstOrDefault(d => d.IsCable && d.Name.StartsWith("CABLE Input", StringComparison.OrdinalIgnoreCase))
            ?? List(DataFlow.Render).FirstOrDefault(d => d.IsCable);

        /// <summary>Procesos que están ahora mismo emitiendo/teniendo sesión de audio.</summary>
        public static HashSet<int> PidsWithAudioSessions()
        {
            var set = new HashSet<int>();
            try
            {
                foreach (var d in Enum.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    try
                    {
                        var sessions = d.AudioSessionManager.Sessions;
                        for (int i = 0; i < sessions.Count; i++)
                        {
                            var s = sessions[i];
                            if (s.IsSystemSoundsSession) continue;
                            set.Add((int)s.GetProcessID);
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return set;
        }
    }

    public sealed class AppInfo
    {
        public string Exe;          // nombre sin .exe, p.ej. "Spotify"
        public string Title;        // nombre bonito
        public string Path;         // ruta completa (para el icono)
        public bool PlayingNow;
    }

    public static class ProcessTools
    {
        public static bool ProcessLoopbackSupported => Environment.OSVersion.Version.Build >= 19041;

        private struct ProcEntry { public int Pid, Parent; public string Exe; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32W
        {
            public uint dwSize, cntUsage, th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID, cntThreads, th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

        private static List<ProcEntry> Snapshot()
        {
            var list = new List<ProcEntry>();
            IntPtr snap = CreateToolhelp32Snapshot(0x2, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return list;
            try
            {
                var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
                if (!Process32FirstW(snap, ref e)) return list;
                do
                {
                    var exe = e.szExeFile ?? "";
                    if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe = exe.Substring(0, exe.Length - 4);
                    list.Add(new ProcEntry { Pid = (int)e.th32ProcessID, Parent = (int)e.th32ParentProcessID, Exe = exe });
                } while (Process32NextW(snap, ref e));
            }
            finally { CloseHandle(snap); }
            return list;
        }

        /// <summary>
        /// Procesos de una app a capturar (cada uno con sus hijos). Nunca devuelve un proceso del que
        /// cuelgue Xuntanza: si lo abriste desde Chrome, capturar "Chrome y sus hijos" incluiría nuestra
        /// propia salida y se formaría un bucle infinito. En ese caso se baja a sus hijos.
        /// </summary>
        public static HashSet<int> RootProcessesOf(string exe)
        {
            var all = Snapshot();
            var byPid = all.GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First());
            var children = all.GroupBy(p => p.Parent).ToDictionary(g => g.Key, g => g.Select(x => x.Pid).ToList());
            int me = Environment.ProcessId;

            // Mis antepasados
            var myAncestors = new HashSet<int>();
            int cur = me;
            for (int i = 0; i < 64 && byPid.TryGetValue(cur, out var pe); i++)
            {
                if (pe.Parent == 0 || pe.Parent == cur || !myAncestors.Add(pe.Parent)) break;
                cur = pe.Parent;
            }

            bool Is(int pid) => byPid.TryGetValue(pid, out var e) && string.Equals(e.Exe, exe, StringComparison.OrdinalIgnoreCase);
            var res = new HashSet<int>();
            void Add(int pid, int depth)
            {
                if (pid == me || depth > 16) return;
                if (!myAncestors.Contains(pid)) { res.Add(pid); return; }
                if (children.TryGetValue(pid, out var kids))
                    foreach (var k in kids) if (Is(k)) Add(k, depth + 1);
            }
            foreach (var p in all)
            {
                if (!Is(p.Pid)) continue;
                if (byPid.ContainsKey(p.Parent) && Is(p.Parent)) continue; // su padre es la misma app → va incluido
                Add(p.Pid, 0);
            }
            return res;
        }

        public static string ParentName(int pid)
        {
            var all = Snapshot();
            var me = all.FirstOrDefault(p => p.Pid == pid);
            if (me.Pid == 0) return null;
            var parent = all.FirstOrDefault(p => p.Pid == me.Parent);
            return parent.Pid == 0 && me.Parent != 0 ? null : parent.Exe;
        }

        /// <summary>Lanza un exe "suelto" (hijo del Explorador, no nuestro), para no quedar dentro del árbol de nadie.</summary>
        public static void LaunchDetached(string exe, string args = null)
        {
            try
            {
                if (string.IsNullOrEmpty(args))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + exe + "\"") { UseShellExecute = false });
                    return;
                }
            }
            catch { }
            Process.Start(new ProcessStartInfo(exe, args ?? "") { UseShellExecute = true });
        }

        private static readonly HashSet<string> Ignore = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "TextInputHost", "ApplicationFrameHost", "SystemSettings", "ShellExperienceHost",
            "StartMenuExperienceHost", "SearchHost", "LockApp", "Xuntanza", "audiodg", "svchost", "dwm"
        };

        /// <summary>Apps candidatas: las que están sonando + las que tienen ventana.</summary>
        public static List<AppInfo> ListApps()
        {
            var all = Snapshot();
            var byPid = all.GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First());
            var playing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pid in Devices.PidsWithAudioSessions())
                if (byPid.TryGetValue(pid, out var pe)) playing.Add(pe.Exe);

            var result = new Dictionary<string, AppInfo>(StringComparer.OrdinalIgnoreCase);
            void Add(Process proc, string exe)
            {
                if (string.IsNullOrEmpty(exe) || Ignore.Contains(exe) || result.ContainsKey(exe)) return;
                string path = null, title = exe;
                try { path = proc?.MainModule?.FileName; } catch { }
                try
                {
                    if (path != null)
                    {
                        var fd = FileVersionInfo.GetVersionInfo(path).FileDescription;
                        if (!string.IsNullOrWhiteSpace(fd) && fd.Length < 40) title = fd.Trim();
                    }
                }
                catch { }
                result[exe] = new AppInfo { Exe = exe, Title = title, Path = path, PlayingNow = playing.Contains(exe) };
            }

            foreach (var exe in playing)
            {
                var p = all.FirstOrDefault(x => string.Equals(x.Exe, exe, StringComparison.OrdinalIgnoreCase));
                Process proc = null;
                try { proc = Process.GetProcessById(p.Pid); } catch { }
                Add(proc, exe);
            }
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    if (proc.MainWindowHandle == IntPtr.Zero || string.IsNullOrEmpty(proc.MainWindowTitle)) continue;
                    Add(proc, proc.ProcessName);
                }
                catch { }
            }
            return result.Values
                .OrderByDescending(a => a.PlayingNow)
                .ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        public static string FriendlyTitle(string exe)
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(exe))
                {
                    try
                    {
                        var path = p.MainModule?.FileName;
                        if (path == null) continue;
                        var fd = FileVersionInfo.GetVersionInfo(path).FileDescription;
                        if (!string.IsNullOrWhiteSpace(fd) && fd.Length < 40) return fd.Trim();
                    }
                    catch { }
                }
            }
            catch { }
            return exe;
        }

        public static string PathOf(string exe)
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(exe))
                    try { var f = p.MainModule?.FileName; if (f != null && File.Exists(f)) return f; } catch { }
            }
            catch { }
            return null;
        }
    }
}
