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
                if (!Installer.RunningInstalled && Installer.IsInstalled)
                {
                    // Abriste una versión nueva mientras la vieja sigue en la bandeja: cerramos la vieja para poder actualizarla
                    foreach (var p in Process.GetProcessesByName(Installer.AppName))
                        if (p.Id != Environment.ProcessId) { try { p.Kill(); p.WaitForExit(5000); } catch { } }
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
                    Process.Start(new ProcessStartInfo(Installer.InstalledExe) { UseShellExecute = true });
                    return;
                }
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
