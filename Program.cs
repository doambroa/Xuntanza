using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;

namespace Xuntanza
{
    public static class Program
    {
        private const string MutexName = "Xuntanza_SingleInstance_v1";
        private const string ShowEventName = "Xuntanza_Show_v1";

        /// <summary>Evita un bucle de relanzamientos si por lo que sea el padre nunca es el Explorador.</summary>
        private static bool RelaunchedRecently()
        {
            var f = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "xuntanza_relaunch.txt");
            try
            {
                if (System.IO.File.Exists(f) && (DateTime.UtcNow - System.IO.File.GetLastWriteTimeUtc(f)).TotalSeconds < 20)
                    return true;
                System.IO.File.WriteAllText(f, DateTime.UtcNow.ToString("o"));
            }
            catch { }
            return false;
        }

        private static bool ParentIsNotExplorer()
        {
            try
            {
                var parent = Audio.ProcessTools.ParentName(Environment.ProcessId);
                return parent != null && !parent.Equals("explorer", StringComparison.OrdinalIgnoreCase)
                       && !parent.Equals("Xuntanza", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        [STAThread]
        public static void Main(string[] args)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                MessageBox.Show("Ha pasado algo raro: " + e.Exception.Message, "Xuntanza");
                e.Handled = true;
            };

            if (args.Contains("--uninstall", StringComparer.OrdinalIgnoreCase))
            {
                Wizards.ShowUninstall();
                return;
            }

            var mutex = new Mutex(true, MutexName, out bool first);
            if (!first)
            {
                // ¿La que está abierta es otra copia u otra versión? Entonces la sustituimos por esta.
                bool replaced = false;
                var myVer = typeof(Program).Assembly.GetName().Version;
                foreach (var p in Process.GetProcessesByName(Installer.AppName))
                {
                    if (p.Id == Environment.ProcessId) continue;
                    string path = null; Version ver = null;
                    try { path = p.MainModule?.FileName; } catch { }
                    try { if (path != null) ver = Version.Parse(FileVersionInfo.GetVersionInfo(path).FileVersion ?? "0.0.0.0"); } catch { }
                    bool samePath = path != null && string.Equals(System.IO.Path.GetFullPath(path), System.IO.Path.GetFullPath(Installer.CurrentExe), StringComparison.OrdinalIgnoreCase);
                    bool sameVer = ver != null && ver == myVer;
                    if (samePath && sameVer) continue;
                    if (!samePath && sameVer && !Installer.RunningInstalled && Installer.IsInstalled
                        && string.Equals(path, Installer.InstalledExe, StringComparison.OrdinalIgnoreCase)) continue; // ya está la instalada igual
                    try { p.Kill(); p.WaitForExit(5000); replaced = true; } catch { }
                }
                if (replaced)
                {
                    try { first = mutex.WaitOne(5000); } catch (AbandonedMutexException) { first = true; }
                }
                if (!first)
                {
                    try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
                    return;
                }
            }

            // Instalación / actualización
            if (!Installer.RunningInstalled)
            {
                bool launch = false;
                if (Installer.IsInstalled)
                {
                    // Ejecutado desde otro sitio (p.ej. una versión nueva descargada): actualizar la instalada
                    for (int i = 0; i < 10 && !launch; i++)
                    {
                        try { System.IO.File.Copy(Installer.CurrentExe, Installer.InstalledExe, true); launch = true; }
                        catch { Thread.Sleep(300); }
                    }
                    if (!launch)
                        MessageBox.Show("No pude actualizar la versión instalada (¿sigue abierta?). Se ejecutará esta copia.", "Xuntanza");
                }
                else
                {
                    launch = Wizards.ShowInstall();
                }
                if (launch)
                {
                    mutex.ReleaseMutex();
                    mutex.Dispose();
                    Audio.ProcessTools.LaunchDetached(Installer.InstalledExe);
                    return;
                }
            }

            if (ParentIsNotExplorer() && !RelaunchedRecently())
            {
                // Nos abrió otra app (p.ej. Chrome al descargar). Si seguimos colgando de ella, al capturar
                // esa app nos capturaríamos a nosotros mismos → bucle. Nos relanzamos desde el Explorador.
                mutex.ReleaseMutex();
                mutex.Dispose();
                Audio.ProcessTools.LaunchDetached(Installer.CurrentExe);
                return;
            }

            bool tray = args.Contains("--tray", StringComparer.OrdinalIgnoreCase);
            var win = new MainWindow();
            var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            var t = new Thread(() =>
            {
                while (true)
                {
                    showEvent.WaitOne();
                    app.Dispatcher.BeginInvoke(new Action(win.ShowFromTray));
                }
            }) { IsBackground = true };
            t.Start();

            if (!tray) win.Show();
            app.Run();
            GC.KeepAlive(mutex);
        }
    }
}
