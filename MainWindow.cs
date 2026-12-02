using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using Xuntanza.Audio;

namespace Xuntanza
{
    public sealed class MainWindow : Window
    {
        private readonly Engine _engine;
        private readonly Canvas _canvas = new Canvas { ClipToBounds = true, Background = Brushes.Transparent };
        private readonly StackPanel _sidebar = new StackPanel();
        private readonly StackPanel _banners = new StackPanel { Margin = new Thickness(16, 12, 16, 0) };
        private readonly Dictionary<string, NodeView> _views = new Dictionary<string, NodeView>();
        private readonly List<Cable> _cables = new List<Cable>();
        private readonly DispatcherTimer _meterTimer, _slowTimer, _saveTimer;
        private System.Windows.Forms.NotifyIcon _tray;
        private bool _quitting;
        private string _lastBannerState;

        // Arrastre de cable
        private NodeView _dragFrom;
        private Path _dragPath;

        public MainWindow()
        {
            var ver = typeof(MainWindow).Assembly.GetName().Version;
            Title = $"Xuntanza {ver.Major}.{ver.Minor}.{ver.Build} – junta sonidos en tu micro";
            Width = 1180; Height = 720; MinWidth = 820; MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Theme.Bg; Foreground = Brushes.White;
            FontFamily = new FontFamily("Segoe UI"); FontSize = 13;
            try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/app.ico")); } catch { }

            var graph = GraphData.Load();
            bool firstRun = graph == null;
            graph ??= new GraphData();
            if (firstRun) BuildDefaultGraph(graph);
            _engine = new Engine(graph);

            Content = BuildLayout();
            foreach (var n in graph.Nodes) AddView(n);
            foreach (var l in graph.Links) AddCable(l);
            Loaded += (s, e) => { RefreshSidebar(); UpdateAllCables(); RefreshBanners(); };

            _meterTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
            _meterTimer.Tick += (s, e) => { foreach (var v in _views.Values) v.SetLevel(_engine.TakePeak(v.Data.Id)); };
            _meterTimer.Start();

            _slowTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _slowTimer.Tick += (s, e) =>
            {
                _engine.Reconcile();
                foreach (var v in _views.Values) { var st = _engine.StatusOf(v.Data.Id); v.SetStatus(st.ok, st.status); }
                RefreshBanners();
            };
            _slowTimer.Start();

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _saveTimer.Tick += (s, e) => { _saveTimer.Stop(); _engine.Graph.Save(); };

            Activated += (s, e) => RefreshSidebar();
            SetupTray();
            if (firstRun) _engine.Graph.Save();
        }

        // ------------------------------------------------------------------ grafo por defecto

        private static void BuildDefaultGraph(GraphData g)
        {
            var mic = Devices.List(DataFlow.Capture).Where(d => !d.IsCable).OrderByDescending(d => d.IsDefault).FirstOrDefault();
            if (mic != null) g.Nodes.Add(new NodeData { Kind = NodeKind.Mic, Key = mic.Id, Label = mic.Name, X = 60, Y = 80 });
            var cable = Devices.VirtualMicInput();
            if (cable != null)
            {
                var vm = new NodeData { Kind = NodeKind.Output, Key = cable.Id, Label = "Micro virtual", X = 620, Y = 200 };
                g.Nodes.Add(vm);
                g.VirtualMicAdded = true;
                if (mic != null) g.Links.Add(new LinkData { From = g.Nodes[0].Id, To = vm.Id });
            }
        }

        private void EnsureVirtualMicNode()
        {
            var cable = Devices.VirtualMicInput();
            if (cable == null || _engine.Graph.Nodes.Any(n => n.Kind == NodeKind.Output && n.Key == cable.Id)) return;
            if (_engine.Graph.VirtualMicAdded || _engine.Graph.Nodes.Any(n => n.Kind == NodeKind.Output)) return; // solo la primera vez
            _engine.Graph.VirtualMicAdded = true;
            var vm = new NodeData { Kind = NodeKind.Output, Key = cable.Id, Label = "Micro virtual", X = Math.Max(420, _canvas.ActualWidth - 300), Y = 200 };
            _engine.AddNode(vm);
            AddView(vm);
            var mic = _engine.Graph.Nodes.FirstOrDefault(n => n.Kind == NodeKind.Mic);
            if (mic != null && _engine.Connect(mic.Id, vm.Id)) AddCable(_engine.Graph.Links.Last());
            Changed();
        }

        // ------------------------------------------------------------------ layout

        private UIElement BuildLayout()
        {
            var root = new Grid();
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
            root.ColumnDefinitions.Add(new ColumnDefinition());

            // Barra lateral
            var side = new Border { Background = Theme.Panel, BorderBrush = Theme.NodeBorder, BorderThickness = new Thickness(0, 0, 1, 0) };
            var sideGrid = new DockPanel();
            var head = new StackPanel { Margin = new Thickness(18, 18, 18, 8) };
            head.Children.Add(new TextBlock { Text = "Xuntanza", FontSize = 24, FontWeight = FontWeights.SemiBold });
            head.Children.Add(new TextBlock
            {
                Text = "Pulsa algo para añadirlo al tablero y arrastra un cable desde su punto hasta el micro virtual.",
                TextWrapping = TextWrapping.Wrap, Foreground = Theme.Dim, Margin = new Thickness(0, 4, 0, 0)
            });
            DockPanel.SetDock(head, Dock.Top);
            sideGrid.Children.Add(head);
            var foot = Theme.Flat(new TextBlock { Text = "Desinstalar Xuntanza…", Foreground = Theme.Faint, FontSize = 12 }, 8);
            foot.Margin = new Thickness(10, 4, 10, 10);
            foot.Click += (s, e) => Open2(Installer.IsInstalled ? Installer.InstalledExe : Installer.CurrentExe, "--uninstall");
            DockPanel.SetDock(foot, Dock.Bottom);
            sideGrid.Children.Add(foot);
            var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _sidebar, Padding = new Thickness(10, 0, 10, 12) };
            sideGrid.Children.Add(sv);
            side.Child = sideGrid;
            root.Children.Add(side);

            // Zona de trabajo
            var work = new DockPanel();
            DockPanel.SetDock(_banners, Dock.Top);
            work.Children.Add(_banners);
            var board = new Border { Child = _canvas, Margin = new Thickness(0) };
            board.Background = MakeGridBrush();
            work.Children.Add(board);
            Grid.SetColumn(work, 1);
            root.Children.Add(work);

            _canvas.MouseMove += Canvas_MouseMove;
            _canvas.MouseLeftButtonUp += Canvas_MouseUp;
            _canvas.SizeChanged += (s, e) => UpdateAllCables();
            return root;
        }

        private static Brush MakeGridBrush()
        {
            var dot = new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0x2A, 0x2E, 0x3D)), null, new EllipseGeometry(new Point(1, 1), 1.2, 1.2));
            var bg = new GeometryDrawing(Theme.Bg, null, new RectangleGeometry(new Rect(0, 0, 24, 24)));
            var group = new DrawingGroup(); group.Children.Add(bg); group.Children.Add(dot);
            return new DrawingBrush(group) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 24, 24), ViewportUnits = BrushMappingMode.Absolute };
        }

        // ------------------------------------------------------------------ barra lateral

        private readonly Dictionary<string, ImageSource> _iconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        private DateTime _lastSidebar = DateTime.MinValue;

        private void RefreshSidebar(bool force = false)
        {
            if (!force && (DateTime.Now - _lastSidebar).TotalSeconds < 3) return;
            _lastSidebar = DateTime.Now;
            _sidebar.Children.Clear();

            var mics = Devices.List(DataFlow.Capture).Where(d => !d.IsCable).ToList();
            Section("Micrófonos", Theme.IcoMic, NodeKind.Mic, null);
            foreach (var d in mics)
                Item(NodeKind.Mic, d.Id, d.Name, d.IsDefault ? "Predeterminado" : null, null);
            if (mics.Count == 0) Hint("No hay micrófonos conectados.");

            Section("Aplicaciones", Theme.IcoApp, NodeKind.App, () => RefreshSidebar(true));
            if (!ProcessTools.ProcessLoopbackSupported) Hint("Capturar apps sueltas necesita Windows 10 versión 2004 o Windows 11.");
            else
            {
                var apps = ProcessTools.ListApps();
                foreach (var a in apps)
                {
                    string sub = a.PlayingNow ? "Sonando ahora" : null;
                    if (a.Exe.StartsWith("Discord", StringComparison.OrdinalIgnoreCase)) sub = "¡Ojo! Tus amigos se oirían a sí mismos";
                    Item(NodeKind.App, a.Exe, a.Title, sub, AppIcon(a.Path));
                }
                Hint("¿No sale? Ábrela (o ponla a sonar) y pulsa ⟳.");
            }

            var outs = Devices.List(DataFlow.Render);
            Section("Todo lo que suena en…", Theme.IcoSpeaker, NodeKind.Loopback, null);
            foreach (var d in outs.Where(d => !d.IsCable))
                Item(NodeKind.Loopback, d.Id, d.Name, d.IsDefault ? "Salida predeterminada" : null, null);

            Section("Salidas", Theme.IcoHead, NodeKind.Output, null);
            foreach (var d in outs.OrderByDescending(d => d.IsCable))
                Item(NodeKind.Output, d.Id, d.IsCable ? "Micro virtual" : d.Name,
                    d.IsCable ? "Lo que oye Discord" : "Para escucharte tú", null);
        }

        private void Section(string title, string icon, NodeKind kind, Action refresh)
        {
            var g = new DockPanel { Margin = new Thickness(8, 16, 4, 4) };
            var ic = Theme.Icon(icon, 13, Theme.KindColor(kind)); ic.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(ic, Dock.Left);
            g.Children.Add(ic);
            if (refresh != null)
            {
                var b = Theme.Flat(Theme.Icon(Theme.IcoRefresh, 12, Theme.Dim), 4);
                b.ToolTip = "Actualizar lista";
                b.Click += (s, e) => refresh();
                DockPanel.SetDock(b, Dock.Right);
                g.Children.Add(b);
            }
            g.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.Dim, VerticalAlignment = VerticalAlignment.Center });
            _sidebar.Children.Add(g);
        }

        private void Hint(string t) => _sidebar.Children.Add(new TextBlock
        {
            Text = t, Foreground = Theme.Faint, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 2, 6, 2)
        });

        private void Item(NodeKind kind, string key, string title, string sub, ImageSource img)
        {
            bool added = _engine.Graph.Nodes.Any(n => n.Kind == kind && n.Key == key);
            var row = new DockPanel();
            FrameworkElement lead = img != null
                ? new Image { Source = img, Width = 18, Height = 18, Margin = new Thickness(0, 0, 10, 0) }
                : Theme.Icon(Theme.KindIcon(kind), 14, Theme.KindColor(kind));
            if (img == null) lead.Margin = new Thickness(2, 0, 10, 0);
            DockPanel.SetDock(lead, Dock.Left);
            row.Children.Add(lead);
            var right = Theme.Icon(added ? "" : Theme.IcoAdd, 11, added ? Theme.Faint : Theme.Dim);
            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(right);
            var txt = new StackPanel();
            txt.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis });
            if (sub != null) txt.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = sub.StartsWith("¡") ? Theme.Danger : Theme.Dim, TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(txt);
            var b = Theme.Flat(row, 8);
            b.IsEnabled = !added;
            b.ToolTip = added ? "Ya está en el tablero" : "Añadir al tablero";
            b.Click += (s, e) => AddNodeFromSidebar(kind, key, title);
            _sidebar.Children.Add(b);
        }

        private ImageSource AppIcon(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (_iconCache.TryGetValue(path, out var c)) return c;
            ImageSource src = null;
            try
            {
                using var ico = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (ico != null)
                {
                    src = Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze();
                }
            }
            catch { }
            _iconCache[path] = src;
            return src;
        }

        private void AddNodeFromSidebar(NodeKind kind, string key, string title)
        {
            var pos = FreeSpot(kind != NodeKind.Output);
            var n = new NodeData { Kind = kind, Key = key, Label = title, X = pos.X, Y = pos.Y };
            _engine.AddNode(n);
            AddView(n);
            RefreshSidebar(true);
            Changed();
        }

        private Point FreeSpot(bool source)
        {
            double w = Math.Max(_canvas.ActualWidth, 700);
            double x = source ? 50 : Math.Max(420, w - 300);
            double y = 40;
            var rects = _views.Values.Select(v => new Rect(v.Data.X, v.Data.Y, NodeView.W, Math.Max(v.ActualHeight, 120))).ToList();
            for (int i = 0; i < 40; i++)
            {
                var r = new Rect(x, y, NodeView.W, 130);
                if (!rects.Any(o => o.IntersectsWith(r))) return new Point(x, y);
                y += 40;
                if (y > Math.Max(_canvas.ActualHeight, 500) - 140) { y = 40; x += source ? 60 : -60; }
            }
            return new Point(x, 40);
        }

        // ------------------------------------------------------------------ avisos

        private void RefreshBanners()
        {
            var cable = Devices.VirtualMicInput();
            var defOut = Devices.List(DataFlow.Render).FirstOrDefault(d => d.IsDefault);
            string state = (cable == null ? "nocable" : "cable") + "|" + (defOut?.IsCable == true) + "|" + _engine.Graph.TipDismissed;
            if (cable != null) EnsureVirtualMicNode();
            if (state == _lastBannerState) return;
            _lastBannerState = state;
            _banners.Children.Clear();

            if (cable == null)
            {
                _banners.Children.Add(Banner(Theme.IcoWarn, Theme.Danger, "Falta el micro virtual (VB-CABLE, gratis)",
                    "Es el único paso manual: descarga VB-CABLE, descomprime el zip, clic derecho en «VBCABLE_Setup_x64.exe» → Ejecutar como administrador → «Install Driver» y reinicia el PC. Xuntanza lo detecta solo y pone el nodo «Micro virtual».",
                    ("Abrir la web de VB-CABLE", () => Open("https://vb-audio.com/Cable/"))));
            }
            if (defOut?.IsCable == true)
            {
                _banners.Children.Add(Banner(Theme.IcoWarn, Theme.Gold, "Windows está mandando todo tu sonido al cable",
                    "«CABLE Input» se ha puesto como salida predeterminada, así que no oirás nada y tus amigos lo oirán todo. Vuelve a poner tus cascos/altavoces como predeterminados.",
                    ("Abrir Sonido de Windows", () => Open("mmsys.cpl"))));
            }
            if (cable != null && !_engine.Graph.TipDismissed)
            {
                _banners.Children.Add(Banner(Theme.IcoInfo, Theme.B("#5AC8FF"), "En Discord: elige «CABLE Output» como micrófono",
                    "Ajustes → Voz y vídeo → Dispositivo de entrada: «CABLE Output (VB-Audio Virtual Cable)». Desactiva la supresión de ruido (Krisp) y la cancelación de eco: si no, se comen la música y los efectos. Mejor «Pulsar para hablar» o sensibilidad manual.",
                    ("Entendido", () => { _engine.Graph.TipDismissed = true; Changed(); RefreshBanners(); })));
            }
        }

        private static void Open(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
        }

        private static UIElement Banner(string icon, Brush accent, string title, string text, (string, Action) action)
        {
            var b = new Border
            {
                Background = Theme.Panel, BorderBrush = accent, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 8)
            };
            var d = new DockPanel();
            var ic = Theme.Icon(icon, 18, accent); ic.Margin = new Thickness(0, 0, 12, 0); ic.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(ic, Dock.Left); d.Children.Add(ic);
            var btn = Theme.Button(action.Item1, false);
            btn.Click += (s, e) => action.Item2();
            btn.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(btn, Dock.Right); d.Children.Add(btn);
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 14 });
            sp.Children.Add(new TextBlock { Text = text, Foreground = Theme.Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            d.Children.Add(sp);
            b.Child = d;
            return b;
        }

        // ------------------------------------------------------------------ nodos

        private void AddView(NodeData n)
        {
            bool isCable = n.Kind == NodeKind.Output && Devices.List(DataFlow.Render).Any(d => d.Id == n.Key && d.IsCable);
            var v = new NodeView(n, isCable);
            v.HeaderDrag += (dx, dy) =>
            {
                n.X = Math.Max(0, n.X + dx); n.Y = Math.Max(0, n.Y + dy);
                Canvas.SetLeft(v, n.X); Canvas.SetTop(v, n.Y);
                UpdateAllCables();
            };
            v.HeaderDragEnd += Changed;
            v.CloseRequested += () => RemoveNode(n.Id);
            v.GainChanged += () => { _engine.ApplyGain(n); Changed(); };
            v.PortPressed += StartCableDrag;
            v.SizeChanged += (s, e) => UpdateAllCables();
            Canvas.SetLeft(v, n.X); Canvas.SetTop(v, n.Y);
            Panel.SetZIndex(v, 10);
            _canvas.Children.Add(v);
            _views[n.Id] = v;
            var st = _engine.StatusOf(n.Id); v.SetStatus(st.ok, st.status);
        }

        private void RemoveNode(string id)
        {
            _engine.RemoveNode(id);
            if (_views.TryGetValue(id, out var v)) { _canvas.Children.Remove(v); _views.Remove(id); }
            foreach (var c in _cables.Where(c => c.Link.From == id || c.Link.To == id).ToList()) { _canvas.Children.Remove(c.Path); _cables.Remove(c); }
            RefreshSidebar(true);
            Changed();
        }

        // ------------------------------------------------------------------ cables

        private sealed class Cable { public LinkData Link; public Path Path; }

        private void AddCable(LinkData l)
        {
            if (!_views.TryGetValue(l.From, out var from)) return;
            var path = new Path
            {
                Stroke = Theme.KindColor(from.Data.Kind), StrokeThickness = 4, Cursor = Cursors.Hand,
                ToolTip = "Clic para desconectar", StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 0, Opacity = 0.5, Color = ((SolidColorBrush)Theme.KindColor(from.Data.Kind)).Color }
            };
            var cable = new Cable { Link = l, Path = path };
            path.MouseEnter += (s, e) => { path.StrokeThickness = 6; path.Stroke = Theme.Danger; };
            path.MouseLeave += (s, e) => { path.StrokeThickness = 4; path.Stroke = Theme.KindColor(from.Data.Kind); };
            path.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                _engine.Disconnect(l.From, l.To);
                _canvas.Children.Remove(path);
                _cables.Remove(cable);
                Changed();
            };
            Panel.SetZIndex(path, 1);
            _canvas.Children.Add(path);
            _cables.Add(cable);
            UpdateCable(cable);
        }

        private void UpdateAllCables() { foreach (var c in _cables) UpdateCable(c); }

        private void UpdateCable(Cable c)
        {
            if (!_views.TryGetValue(c.Link.From, out var a) || !_views.TryGetValue(c.Link.To, out var b)) return;
            c.Path.Data = Bezier(a.PortCenter(_canvas), b.PortCenter(_canvas));
        }

        private static Geometry Bezier(Point p1, Point p2)
        {
            double dx = Math.Max(60, Math.Abs(p2.X - p1.X) * 0.5);
            var fig = new PathFigure { StartPoint = p1 };
            fig.Segments.Add(new BezierSegment(new Point(p1.X + dx, p1.Y), new Point(p2.X - dx, p2.Y), p2, true));
            var g = new PathGeometry(); g.Figures.Add(fig);
            return g;
        }

        private void StartCableDrag(NodeView from)
        {
            _dragFrom = from;
            _dragPath = new Path
            {
                Stroke = Theme.KindColor(from.Data.IsSource ? from.Data.Kind : NodeKind.Output), StrokeThickness = 4,
                StrokeDashArray = new DoubleCollection { 2, 1.5 }, IsHitTestVisible = false, Opacity = 0.9
            };
            Panel.SetZIndex(_dragPath, 50);
            _canvas.Children.Add(_dragPath);
            _canvas.CaptureMouse();
            foreach (var v in _views.Values) v.SetDropHint(v.Data.IsSource != from.Data.IsSource);
            UpdateDragPath(Mouse.GetPosition(_canvas));
        }

        private void UpdateDragPath(Point m)
        {
            var p = _dragFrom.PortCenter(_canvas);
            _dragPath.Data = _dragFrom.Data.IsSource ? Bezier(p, m) : Bezier(m, p);
        }

        private void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (_dragFrom != null) UpdateDragPath(e.GetPosition(_canvas));
        }

        private void Canvas_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_dragFrom == null) return;
            var from = _dragFrom;
            _dragFrom = null;
            _canvas.ReleaseMouseCapture();
            _canvas.Children.Remove(_dragPath);
            _dragPath = null;
            foreach (var v in _views.Values) v.SetDropHint(false);

            var pt = e.GetPosition(_canvas);
            NodeView target = null;
            VisualTreeHelper.HitTest(_canvas, null, r =>
            {
                DependencyObject d = r.VisualHit;
                while (d != null && !(d is NodeView)) d = VisualTreeHelper.GetParent(d);
                if (d is NodeView nv && nv != from) { target = nv; return HitTestResultBehavior.Stop; }
                return HitTestResultBehavior.Continue;
            }, new PointHitTestParameters(pt));
            if (target == null) return;

            var src = from.Data.IsSource ? from : target;
            var dst = from.Data.IsSource ? target : from;
            var why = _engine.CanConnect(src.Data.Id, dst.Data.Id);
            if (why != null) { dst.Flash(why); return; }
            if (_engine.Connect(src.Data.Id, dst.Data.Id))
            {
                AddCable(_engine.Graph.Links.Last());
                _engine.Reconcile();
                Changed();
            }
        }

        // ------------------------------------------------------------------ guardar, bandeja

        private void Changed() { _saveTimer.Stop(); _saveTimer.Start(); }

        private void SetupTray()
        {
            System.Drawing.Icon ico = null;
            try { ico = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath); } catch { }
            _tray = new System.Windows.Forms.NotifyIcon { Icon = ico ?? System.Drawing.SystemIcons.Application, Text = "Xuntanza – mezclando en tu micro", Visible = true };
            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("Abrir Xuntanza", null, (s, e) => ShowFromTray());
            var auto = new System.Windows.Forms.ToolStripMenuItem("Arrancar con Windows") { CheckOnClick = true };
            menu.Opening += (s, e) => auto.Checked = Installer.StartWithWindows;
            auto.Click += (s, e) => { try { Installer.StartWithWindows = auto.Checked; } catch { } };
            menu.Items.Add(auto);
            menu.Items.Add("Desinstalar…", null, (s, e) =>
            {
                // Cerramos esta instancia y abrimos el asistente de desinstalación
                Open2(Installer.IsInstalled ? Installer.InstalledExe : Installer.CurrentExe, "--uninstall");
            });
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add("Salir (deja de mezclar)", null, (s, e) => Quit());
            _tray.ContextMenuStrip = menu;
            _tray.MouseClick += (s, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Left) ShowFromTray(); };
        }

        private static void Open2(string exe, string args)
        {
            try { Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true }); } catch { }
        }

        public void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            RefreshSidebar(true);
        }

        private void Quit()
        {
            _quitting = true;
            _engine.Graph.Save();
            _tray.Visible = false;
            _tray.Dispose();
            _engine.Dispose();
            Application.Current.Shutdown();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!_quitting)
            {
                e.Cancel = true;
                Hide();
                _engine.Graph.Save();
                if (!_engine.Graph.TrayHintShown)
                {
                    _engine.Graph.TrayHintShown = true;
                    _tray.ShowBalloonTip(4000, "Xuntanza sigue mezclando",
                        "La ventana se esconde en la bandeja para que Discord siga oyendo la mezcla. Para cerrarla del todo: clic derecho → Salir.",
                        System.Windows.Forms.ToolTipIcon.Info);
                }
            }
            base.OnClosing(e);
        }
    }

    /// <summary>Tarjeta de un nodo en el tablero.</summary>
    public sealed class NodeView : Border
    {
        public const double W = 236;
        public NodeData Data { get; }
        public event Action<double, double> HeaderDrag;
        public event Action HeaderDragEnd;
        public event Action CloseRequested;
        public event Action GainChanged;
        public event Action<NodeView> PortPressed;

        private readonly Ellipse _port;
        private readonly Rectangle _meter;
        private readonly ScaleTransform _meterScale = new ScaleTransform(0, 1);
        private readonly TextBlock _status;
        private readonly Ellipse _dot;
        private readonly TextBlock _pct;
        private readonly Grid _outer;
        private double _level;
        private Point? _dragStart;
        private readonly DispatcherTimer _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        private string _lastStatus = "";

        public NodeView(NodeData data, bool isVirtualMic)
        {
            Data = data;
            var color = isVirtualMic ? Theme.Gold : Theme.KindColor(data.Kind);
            Width = W;
            Background = Brushes.Transparent;

            _outer = new Grid();
            var card = new Border
            {
                Background = Theme.Node, BorderBrush = isVirtualMic ? Theme.Gold : Theme.NodeBorder,
                BorderThickness = new Thickness(isVirtualMic ? 2 : 1), CornerRadius = new CornerRadius(12),
                Margin = new Thickness(data.IsSource ? 0 : 10, 0, data.IsSource ? 10 : 0, 0),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.45 }
            };
            var body = new StackPanel();

            // Cabecera (para mover)
            var header = new Border { Background = Brushes.Transparent, Padding = new Thickness(12, 10, 6, 6), Cursor = Cursors.SizeAll };
            var hd = new DockPanel();
            var ic = Theme.Icon(isVirtualMic ? Theme.IcoMic : Theme.KindIcon(data.Kind), 15, color);
            ic.Margin = new Thickness(0, 0, 9, 0);
            DockPanel.SetDock(ic, Dock.Left); hd.Children.Add(ic);
            var close = Theme.Flat(Theme.Icon(Theme.IcoClose, 10, Theme.Dim), 6);
            close.ToolTip = "Quitar del tablero";
            close.Click += (s, e) => CloseRequested?.Invoke();
            DockPanel.SetDock(close, Dock.Right); hd.Children.Add(close);
            var titles = new StackPanel();
            titles.Children.Add(new TextBlock
            {
                Text = isVirtualMic ? "Micro virtual" : data.Label, FontWeight = FontWeights.SemiBold, FontSize = 14,
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = data.Label
            });
            titles.Children.Add(new TextBlock
            {
                Text = isVirtualMic ? "Lo que oye Discord («CABLE Output»)" : KindName(data.Kind),
                FontSize = 11, Foreground = isVirtualMic ? Theme.Gold : Theme.Dim, TextTrimming = TextTrimming.CharacterEllipsis
            });
            hd.Children.Add(titles);
            header.Child = hd;
            header.MouseLeftButtonDown += (s, e) => { _dragStart = e.GetPosition(Parent as IInputElement); header.CaptureMouse(); e.Handled = true; };
            header.MouseMove += (s, e) =>
            {
                if (_dragStart == null) return;
                var p = e.GetPosition(Parent as IInputElement);
                HeaderDrag?.Invoke(p.X - _dragStart.Value.X, p.Y - _dragStart.Value.Y);
                _dragStart = p;
            };
            header.MouseLeftButtonUp += (s, e) => { if (_dragStart != null) { _dragStart = null; header.ReleaseMouseCapture(); HeaderDragEnd?.Invoke(); } };
            body.Children.Add(header);

            // Estado
            var stRow = new DockPanel { Margin = new Thickness(12, 0, 12, 6) };
            _dot = new Ellipse { Width = 7, Height = 7, Fill = Theme.Faint, Margin = new Thickness(0, 0, 6, 0) };
            DockPanel.SetDock(_dot, Dock.Left); stRow.Children.Add(_dot);
            _status = new TextBlock { FontSize = 11, Foreground = Theme.Dim, TextTrimming = TextTrimming.CharacterEllipsis };
            stRow.Children.Add(_status);
            body.Children.Add(stRow);

            // Vúmetro
            var meterTrack = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = Theme.B("#1A1D27"), Margin = new Thickness(12, 0, 12, 8), ClipToBounds = true };
            _meter = new Rectangle
            {
                RadiusX = 3, RadiusY = 3, HorizontalAlignment = HorizontalAlignment.Stretch, RenderTransform = _meterScale,
                Fill = new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Theme.B("#4ADE80").Color, 0), new GradientStop(Theme.B("#FACC15").Color, 0.75), new GradientStop(Theme.B("#FF5A6A").Color, 1)
                }, 0)
            };
            meterTrack.Child = _meter;
            body.Children.Add(meterTrack);

            // Volumen + silencio
            var vol = new DockPanel { Margin = new Thickness(8, 0, 12, 10) };
            var mute = new ToggleButton { IsChecked = data.Muted, Width = 30, Height = 26, Cursor = Cursors.Hand, ToolTip = "Silenciar", Focusable = false };
            mute.Template = MuteTemplate();
            var muteIcon = Theme.Icon(data.Muted ? Theme.IcoMute : Theme.IcoVol, 13, data.Muted ? Theme.Danger : Theme.Dim);
            mute.Content = muteIcon;
            mute.Click += (s, e) =>
            {
                Data.Muted = mute.IsChecked == true;
                muteIcon.Text = Data.Muted ? Theme.IcoMute : Theme.IcoVol;
                muteIcon.Foreground = Data.Muted ? Theme.Danger : Theme.Dim;
                GainChanged?.Invoke();
            };
            DockPanel.SetDock(mute, Dock.Left); vol.Children.Add(mute);
            _pct = new TextBlock { Width = 40, TextAlignment = TextAlignment.Right, Foreground = Theme.Dim, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
            DockPanel.SetDock(_pct, Dock.Right); vol.Children.Add(_pct);
            var slider = new Slider
            {
                Minimum = 0, Maximum = 2, Value = data.Gain, Style = Theme.SliderStyle, Tag = color, Margin = new Thickness(6, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center, ToolTip = "Volumen (doble clic: 100 %)", SmallChange = 0.05, LargeChange = 0.1
            };
            slider.ValueChanged += (s, e) => { Data.Gain = (float)slider.Value; _pct.Text = $"{Math.Round(slider.Value * 100)} %"; GainChanged?.Invoke(); };
            slider.MouseDoubleClick += (s, e) => slider.Value = 1;
            _pct.Text = $"{Math.Round(data.Gain * 100)} %";
            vol.Children.Add(slider);
            body.Children.Add(vol);

            card.Child = body;
            _outer.Children.Add(card);

            // Conector
            _port = new Ellipse
            {
                Width = 20, Height = 20, Fill = color, Stroke = Theme.Bg, StrokeThickness = 3, Cursor = Cursors.Cross,
                HorizontalAlignment = data.IsSource ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = data.IsSource ? "Arrastra desde aquí hasta una salida" : "Suelta aquí un cable"
            };
            _port.MouseLeftButtonDown += (s, e) => { e.Handled = true; PortPressed?.Invoke(this); };
            _outer.Children.Add(_port);
            Child = _outer;

            _flashTimer.Tick += (s, e) => { _flashTimer.Stop(); _status.Foreground = Theme.Dim; _status.Text = _lastStatus; };
        }

        private static ControlTemplate _muteT;
        private static ControlTemplate MuteTemplate() => _muteT ??= (ControlTemplate)System.Windows.Markup.XamlReader.Parse(@"
<ControlTemplate TargetType='ToggleButton' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Border x:Name='b' Background='Transparent' CornerRadius='6'><ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>
  <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='#2E3345'/></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>");

        private static string KindName(NodeKind k) => k switch
        {
            NodeKind.Mic => "Micrófono", NodeKind.App => "Aplicación", NodeKind.Loopback => "Todo lo que suena aquí", _ => "Salida"
        };

        public Point PortCenter(Visual relativeTo)
        {
            try { return _port.TranslatePoint(new Point(10, 10), (UIElement)relativeTo); }
            catch { return new Point(Data.X, Data.Y); }
        }

        public void SetLevel(float peak)
        {
            double db = peak > 0.00001 ? 20 * Math.Log10(peak) : -90;
            double target = Math.Clamp((db + 60) / 60, 0, 1);
            _level = target > _level ? target : _level * 0.88;
            _meterScale.ScaleX = _level;
        }

        public void SetStatus(bool ok, string text)
        {
            _lastStatus = text ?? "";
            if (_flashTimer.IsEnabled) return;
            _status.Text = _lastStatus;
            _dot.Fill = ok ? Theme.B("#4ADE80") : (text?.StartsWith("Error") == true || text?.StartsWith("Se cortó") == true ? Theme.Danger : Theme.Faint);
        }

        public void SetDropHint(bool on) { _port.StrokeThickness = on ? 5 : 3; _port.Stroke = on ? Brushes.White : Theme.Bg; }

        public void Flash(string msg)
        {
            _status.Text = msg; _status.Foreground = Theme.Danger;
            _status.ToolTip = msg;
            _flashTimer.Stop(); _flashTimer.Start();
        }
    }
}
