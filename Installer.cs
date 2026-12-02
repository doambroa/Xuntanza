using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Xuntanza
{
    /// <summary>Instalación por usuario (sin admin) + desinstalador propio.</summary>
    public static class Installer
    {
        public const string AppName = "Xuntanza";
        private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Xuntanza";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);
        public static string InstalledExe => Path.Combine(InstallDir, AppName + ".exe");
        public static string CurrentExe => Environment.ProcessPath;
        private static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk");
        private static string DesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk");

        public static bool IsInstalled
        {
            get { using var k = Registry.CurrentUser.OpenSubKey(UninstallKey); return k != null && File.Exists(InstalledExe); }
        }

        public static bool RunningInstalled =>
            string.Equals(Path.GetFullPath(CurrentExe), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase);

        public static bool StartWithWindows
        {
            get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue(AppName) != null; }
            set
            {
                using var k = Registry.CurrentUser.CreateSubKey(RunKey);
                if (value) k.SetValue(AppName, "\"" + (IsInstalled ? InstalledExe : CurrentExe) + "\" --tray");
                else k.DeleteValue(AppName, false);
            }
        }

        public static void Install(bool desktopShortcut, bool autostart)
        {
            Directory.CreateDirectory(InstallDir);
            if (!RunningInstalled) File.Copy(CurrentExe, InstalledExe, true);

            CreateShortcut(StartMenuLink, InstalledExe);
            if (desktopShortcut) CreateShortcut(DesktopLink, InstalledExe);

            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                var ver = typeof(Installer).Assembly.GetName().Version;
                k.SetValue("DisplayName", AppName + " – mezclador de micrófono");
                k.SetValue("DisplayVersion", $"{ver.Major}.{ver.Minor}.{ver.Build}");
                k.SetValue("Publisher", "Daniel");
                k.SetValue("DisplayIcon", InstalledExe + ",0");
                k.SetValue("InstallLocation", InstallDir);
                k.SetValue("UninstallString", "\"" + InstalledExe + "\" --uninstall");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                try { k.SetValue("EstimatedSize", (int)(new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord); } catch { }
            }
            StartWithWindows = autostart;
        }

        public static void Uninstall(bool removeSettings)
        {
            // Cerrar otras instancias
            foreach (var p in Process.GetProcessesByName(AppName))
                if (p.Id != Environment.ProcessId) { try { p.Kill(); p.WaitForExit(3000); } catch { } }

            StartWithWindows = false;
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
            foreach (var l in new[] { StartMenuLink, DesktopLink }) { try { if (File.Exists(l)) File.Delete(l); } catch { } }
            if (removeSettings) { try { Directory.Delete(Audio.GraphData.Folder, true); } catch { } }

            // El exe no se puede borrar a sí mismo mientras corre: se borra la carpeta al salir
            var cmd = "/c ping 127.0.0.1 -n 3 > nul";
            if (Directory.Exists(InstallDir)) cmd += $" & rmdir /s /q \"{InstallDir}\"";
            // Copia suelta (sin instalar): se borra también el propio exe
            if (!RunningInstalled && File.Exists(CurrentExe)) cmd += $" & del /f /q \"{CurrentExe}\"";
            Process.Start(new ProcessStartInfo("cmd.exe", cmd)
            { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        }

        private static void CreateShortcut(string lnk, string target)
        {
            try
            {
                var t = Type.GetTypeFromProgID("WScript.Shell");
                dynamic sh = Activator.CreateInstance(t);
                dynamic s = sh.CreateShortcut(lnk);
                s.TargetPath = target;
                s.WorkingDirectory = Path.GetDirectoryName(target);
                s.IconLocation = target + ",0";
                s.Description = "Junta micro y sonidos de apps en un solo micrófono";
                s.Save();
            }
            catch { }
        }
    }

    /// <summary>Ventanitas de asistente (instalar / desinstalar) con el mismo estilo oscuro.</summary>
    public static class Wizards
    {
        private static Window Shell(string title, out StackPanel body)
        {
            var w = new Window
            {
                Title = title, Width = 460, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = Theme.Bg,
                Foreground = Brushes.White, FontFamily = new FontFamily("Segoe UI"), FontSize = 14
            };
            try { w.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/app.ico")); } catch { }
            body = new StackPanel { Margin = new Thickness(24) };
            w.Content = body;
            return w;
        }

        private static TextBlock H(string t) => new TextBlock { Text = t, FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        private static TextBlock P(string t) => new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Dim, Margin = new Thickness(0, 0, 0, 14) };
        private static CheckBox C(string t, bool v) => new CheckBox { Content = t, IsChecked = v, Foreground = Brushes.White, Margin = new Thickness(0, 4, 0, 4) };

        /// <summary>Devuelve true si se instaló y hay que arrancar la copia instalada.</summary>
        public static bool ShowInstall()
        {
            var w = Shell("Instalar Xuntanza", out var b);
            b.Children.Add(H("Instalar Xuntanza"));
            b.Children.Add(P("Se instalará solo para tu usuario (sin pedir administrador), con acceso en el menú Inicio y su propio desinstalador en Windows."));
            var cDesk = C("Crear acceso directo en el escritorio", true);
            var cAuto = C("Arrancar con Windows (en la bandeja, sin ventana)", true);
            b.Children.Add(cDesk); b.Children.Add(cAuto);
            bool installed = false;
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            var bTry = Theme.Button("Solo probar", false);
            var bOk = Theme.Button("Instalar", true);
            bTry.Click += (s, e) => w.Close();
            bOk.Click += (s, e) =>
            {
                try { Installer.Install(cDesk.IsChecked == true, cAuto.IsChecked == true); installed = true; w.Close(); }
                catch (Exception ex) { MessageBox.Show(w, "No se pudo instalar: " + ex.Message, "Xuntanza"); }
            };
            row.Children.Add(bTry); row.Children.Add(bOk);
            b.Children.Add(row);
            w.ShowDialog();
            return installed;
        }

        public static void ShowUninstall()
        {
            var w = Shell("Desinstalar Xuntanza", out var b);
            b.Children.Add(H("Desinstalar Xuntanza"));
            b.Children.Add(P((Installer.IsInstalled ? "" : "Esta copia no está instalada; se borrará el propio Xuntanza.exe. ") + "Se quitará la app, sus accesos directos y el arranque con Windows. VB-CABLE no se toca (es un driver aparte; si quieres quitarlo, se desinstala desde su propio instalador)."));
            var cCfg = C("Borrar también mis cables y ajustes guardados", false);
            b.Children.Add(cCfg);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            var bNo = Theme.Button("Cancelar", false);
            var bYes = Theme.Button("Desinstalar", true);
            bNo.Click += (s, e) => w.Close();
            bYes.Click += (s, e) =>
            {
                Installer.Uninstall(cCfg.IsChecked == true);
                b.Children.Clear();
                b.Children.Add(H("Listo"));
                b.Children.Add(P("Xuntanza se ha desinstalado."));
                var close = Theme.Button("Cerrar", true);
                close.HorizontalAlignment = HorizontalAlignment.Right;
                close.Click += (s2, e2) => w.Close();
                b.Children.Add(close);
            };
            row.Children.Add(bNo); row.Children.Add(bYes);
            b.Children.Add(row);
            w.ShowDialog();
        }
    }
}
