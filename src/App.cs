// The window. All scanning and deleting runs on background threads; this file only wires it to the screen.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

namespace Deorbit
{
    public class Row : INotifyPropertyChanged
    {
        public string Header { get; set; }
        string title; public string Title { get { return title; } set { title = value; Raise("Title"); } }
        public string Detail { get; set; }
        public string Glyph { get; set; }
        public string Letter { get; set; }
        public bool HasPicture { get; set; }
        ImageSource picture;
        public ImageSource Picture { get { return picture; } set { picture = value; Raise("Picture"); Raise("GotPicture"); } }
        public bool GotPicture { get { return picture != null; } }
        public long Size;
        public object Data;
        string note, sizeText; bool check, expanded, canCheck = true; double fraction;
        public string Note { get { return note; } set { note = value; Raise("Note"); } }
        public string SizeText { get { return sizeText; } set { sizeText = value; Raise("SizeText"); } }
        public double Fraction { get { return fraction; } set { fraction = value; Raise("Fraction"); } }
        public bool HasCheck { get; set; }
        public bool CanCheck { get { return canCheck; } set { canCheck = value; Raise("CanCheck"); } }
        public bool Checked { get { return check; } set { if (check == value) return; check = value; Raise("Checked"); if (OnCheck != null) OnCheck(this); } }
        public Action<Row> OnCheck;
        public bool Expanded { get { return expanded; } set { expanded = value; Raise("Expanded"); } }
        List<Row> children; public List<Row> Children { get { return children; } set { children = value; Raise("Children"); } }
        public Action Action1 { get; set; } public string Icon1 { get; set; } public string Tip1 { get; set; } public bool Has1 { get { return Action1 != null; } }
        public Action Action2 { get; set; } public string Icon2 { get; set; } public string Tip2 { get; set; } public bool Has2 { get { return Action2 != null; } }
        public event PropertyChangedEventHandler PropertyChanged;
        void Raise(string p) { PropertyChangedEventHandler h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs(p)); }
    }

    /// <summary>Last 60 readings as a filled line.</summary>
    public class Spark : FrameworkElement
    {
        readonly Queue<double> v = new Queue<double>();
        static readonly Brush Fill = Frozen("#38FFC273");
        static readonly Pen Line = MakePen();
        static Brush Frozen(string c) { Brush b = (Brush)new BrushConverter().ConvertFromString(c); b.Freeze(); return b; }
        static Pen MakePen() { Pen p = new Pen(Frozen("#FFC273"), 1.5); p.Freeze(); return p; }
        public void Add(double x) { v.Enqueue(Math.Max(0, Math.Min(1, x))); if (v.Count > 60) v.Dequeue(); InvalidateVisual(); }
        protected override void OnRender(DrawingContext dc)
        {
            if (v.Count < 2 || ActualWidth < 2) return;
            double step = ActualWidth / 59, x = ActualWidth - step * (v.Count - 1), h = ActualHeight - 2;
            List<Point> pts = v.Select((y, i) => new Point(x + i * step, 1 + h * (1 - y))).ToList();
            StreamGeometry area = new StreamGeometry(), line = new StreamGeometry();
            using (StreamGeometryContext g = area.Open()) { g.BeginFigure(new Point(x, ActualHeight), true, true); g.PolyLineTo(pts, false, false); g.LineTo(new Point(ActualWidth, ActualHeight), false, false); }
            using (StreamGeometryContext g = line.Open()) { g.BeginFigure(pts[0], false, false); g.PolyLineTo(pts.Skip(1).ToList(), true, true); }
            dc.DrawGeometry(Fill, null, area); dc.DrawGeometry(null, Line, line);
        }
    }

    /// <summary>Squarified treemap: every box's area is its share of the folder.</summary>
    public class TreeMap : FrameworkElement
    {
        List<KeyValuePair<Rect, Node>> boxes = new List<KeyValuePair<Rect, Node>>();
        Node root, hover;
        public Action<Node> Open;
        static readonly Brush[] Fills = new string[] { "#A8653C", "#8A5A44", "#C08552", "#6E4636", "#96704F", "#B5774F", "#7C5140", "#5F4538" }.Select(Make).ToArray();
        static readonly Brush Rest = Make("#4A3B33"), Text = Make("#FFFFFF"), Soft = Make("#F0E2D6");
        static readonly Pen Hover = new Pen(Make("#FFE3C7"), 2);
        static readonly Typeface Face = new Typeface("Segoe UI Variable Text, Segoe UI");
        static Brush Make(string c) { Brush b = (Brush)new BrushConverter().ConvertFromString(c); b.Freeze(); return b; }
        public TreeMap() { ClipToBounds = true; ToolTipService.SetInitialShowDelay(this, 250); }
        public Node Root { get { return root; } set { root = value; hover = null; InvalidateVisual(); } }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            boxes.Clear();
            if (root == null || root.Children == null || root.Size <= 0 || ActualWidth < 20 || ActualHeight < 20) return;
            double area = ActualWidth * ActualHeight;
            List<Node> items = root.Children.Where(c => c.Size > 0 && area * c.Size / root.Size > 30).Take(120).ToList();
            Layout(items, new Rect(RenderSize), items.Sum(i => (double)i.Size));
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            int n = 0;
            foreach (KeyValuePair<Rect, Node> b in boxes)
            {
                Rect r = b.Key; r.Inflate(-1.5, -1.5);
                if (r.IsEmpty || r.Width < 1 || r.Height < 1) { n++; continue; }
                dc.DrawRoundedRectangle(b.Value.IsRest ? Rest : Fills[n++ % Fills.Length], b.Value == hover ? Hover : null, r, 4, 4);
                if (r.Width < 54 || r.Height < 24) continue;
                FormattedText t = Label(b.Value.Name, 12.5, Text, r.Width - 14, dpi);
                dc.DrawText(t, new Point(r.X + 8, r.Y + 6));
                if (r.Height > 44) dc.DrawText(Label(Fmt.Size(b.Value.Size), 11.5, Soft, r.Width - 14, dpi), new Point(r.X + 8, r.Y + 23));
            }
        }
        static FormattedText Label(string s, double size, Brush b, double w, double dpi)
        {
            FormattedText t = new FormattedText(s, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, b, dpi);
            t.MaxTextWidth = Math.Max(1, w); t.MaxLineCount = 1; t.Trimming = TextTrimming.CharacterEllipsis;
            return t;
        }
        void Layout(List<Node> items, Rect r, double total)
        {
            int at = 0;
            while (at < items.Count && r.Width > 1 && r.Height > 1 && total > 0)
            {
                double side = Math.Min(r.Width, r.Height), scale = r.Width * r.Height / total, sum = 0, worst = double.MaxValue;
                int end = at;
                while (end < items.Count)
                {
                    double s = sum + items[end].Size * scale, big = items[at].Size * scale, small = items[end].Size * scale;
                    double w = Math.Max(side * side * big / (s * s), s * s / (side * side * small));
                    if (w > worst) break;
                    worst = w; sum = s; end++;
                }
                double thick = sum / side, pos = 0;
                bool tall = r.Width >= r.Height;
                for (int i = at; i < end; i++)
                {
                    double len = items[i].Size * scale / thick;
                    boxes.Add(new KeyValuePair<Rect, Node>(tall ? new Rect(r.X, r.Y + pos, thick, len) : new Rect(r.X + pos, r.Y, len, thick), items[i]));
                    pos += len; total -= items[i].Size;
                }
                r = tall ? new Rect(r.X + thick, r.Y, Math.Max(0, r.Width - thick), r.Height) : new Rect(r.X, r.Y + thick, r.Width, Math.Max(0, r.Height - thick));
                at = end;
            }
        }
        Node At(Point p) { foreach (KeyValuePair<Rect, Node> b in boxes) if (b.Key.Contains(p)) return b.Value; return null; }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            Node n = At(e.GetPosition(this));
            if (n == hover) return;
            hover = n; Cursor = n != null && n.IsDir ? Cursors.Hand : null;
            ToolTip = n == null ? null : n.Name + "\n" + Fmt.Size(n.Size) + ", " + Fmt.Count(n.Files, "file", "files");
            InvalidateVisual();
        }
        protected override void OnMouseLeave(MouseEventArgs e) { hover = null; InvalidateVisual(); }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { Node n = At(e.GetPosition(this)); if (n == null || !n.IsDir || Open == null) return; Open(n); }
    }

    /// <summary>One centred line of text that changes many times a second. Normal text asks Windows to lay out every new
    /// number, and that call can wait a third of a second while a scan keeps the disk busy. This draws shapes made at startup.</summary>
    public class LiveText : FrameworkElement
    {
        class Shape { public Geometry Form; public double Width; }
        readonly Dictionary<char, Shape> shapes = new Dictionary<char, Shape>(); readonly double size; readonly Brush ink; readonly Typeface face; string text = "";
        public LiveText(double size, Brush ink, string font, FontWeight weight)
        {
            this.size = size; this.ink = ink; Height = Math.Ceiling(size * 1.36); IsHitTestVisible = false;
            face = new Typeface(new FontFamily(font), FontStyles.Normal, weight, FontStretches.Normal);
            foreach (char c in "0123456789.,:\\()-›… abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ") Get(c);
        }
        Shape Get(char c)
        {
            Shape s; if (shapes.TryGetValue(c, out s)) return s;
            FormattedText t = new FormattedText(c.ToString(), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, ink, 1);
            Geometry g = t.BuildGeometry(new Point()); g.Freeze();
            return shapes[c] = new Shape { Form = g, Width = t.WidthIncludingTrailingWhitespace };
        }
        public string Text { get { return text; } set { if (text == value) return; text = value; InvalidateVisual(); } }
        protected override void OnRender(DrawingContext dc)
        {
            double w = 0; foreach (char c in text) w += Get(c).Width;
            double x = Math.Round((ActualWidth - w) / 2);
            foreach (char c in text)
            {
                Shape s = Get(c);
                dc.PushTransform(new TranslateTransform(x, 0)); dc.DrawGeometry(ink, null, s.Form); dc.Pop(); x += s.Width;
            }
        }
        protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }
        class Peer : System.Windows.Automation.Peers.FrameworkElementAutomationPeer
        {
            public Peer(LiveText t) : base(t) { }
            protected override string GetNameCore() { return ((LiveText)Owner).text; }
            protected override System.Windows.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() { return System.Windows.Automation.Peers.AutomationControlType.Text; }
        }
    }

    /// <summary>Lets a list glide to where the wheel sends it, instead of jumping three lines at a time.</summary>
    public class Glide
    {
        ScrollViewer v; double to; bool on; TimeSpan last;
        public static void Attach(ListBox l)
        {
            Glide g = new Glide();
            l.PreviewMouseWheel += (s, e) =>
            {
                if (g.v == null) g.v = Find(l); if (g.v == null) return;
                if (!g.on) g.to = g.v.VerticalOffset;
                g.to = Math.Max(0, Math.Min(g.v.ScrollableHeight, g.to - e.Delta)); e.Handled = true;
                if (!g.on) { g.on = true; g.last = TimeSpan.Zero; CompositionTarget.Rendering += g.Frame; }
            };
        }
        static ScrollViewer Find(DependencyObject d)
        {
            if (d is ScrollViewer) return (ScrollViewer)d;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) { ScrollViewer r = Find(VisualTreeHelper.GetChild(d, i)); if (r != null) return r; }
            return null;
        }
        void Frame(object s, EventArgs e)
        {
            TimeSpan t = ((RenderingEventArgs)e).RenderingTime; if (t == last) return;
            double dt = last == TimeSpan.Zero ? 0.01 : Math.Min(0.05, (t - last).TotalSeconds), at = v.VerticalOffset; last = t;
            to = Math.Min(to, v.ScrollableHeight);
            if (Math.Abs(to - at) < 0.6) { v.ScrollToVerticalOffset(to); on = false; CompositionTarget.Rendering -= Frame; }
            else v.ScrollToVerticalOffset(at + (to - at) * (1 - Math.Exp(-dt * 17)));
        }
    }

    public class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            // --sandbox <folder>: use that folder instead of the real profile. --offscreen: hidden window. --soft: no graphics card.
            int box = Array.IndexOf(args, "--sandbox"); bool hidden = box >= 0 || args.Contains("--offscreen");
            if (box >= 0) Env.UseSandbox(args[box + 1]);
            Scene.ForceSoft = args.Contains("--soft");
            bool first;
            using (Mutex one = new Mutex(true, "Local\\DeorbitApp" + (hidden ? "Test" + Process.GetCurrentProcess().Id : ""), out first))
            {
                if (!first)
                {
                    foreach (Process p in Process.GetProcessesByName("Deorbit")) if (p.MainWindowHandle != IntPtr.Zero) { if (IsIconic(p.MainWindowHandle)) ShowWindow(p.MainWindowHandle, 9); SetForegroundWindow(p.MainWindowHandle); }
                    return;
                }
                Application app = new Application();
                app.DispatcherUnhandledException += (s, e) => { Crash(e.Exception); e.Handled = true; };
                Ui ui = new Ui();
                if (hidden) ui.OffScreen();
                app.Run(ui.Win);
            }
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int how);
        public static void Crash(Exception e)
        {
            Log.Write("Error", e.GetType().Name + ": " + e.Message.Replace('\t', ' ').Replace("\r\n", " "), 0, "app error");
            MessageBox.Show("Something went wrong, and Deorbit stopped what it was doing.\n\n" + e.Message, "Deorbit", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public class Ui
    {
        /// <summary>What the middle of a page shows: the planet with a headline, or (Hero = false) its list.</summary>
        class Stage
        {
            public bool Hero = true, Scanning; public string Big = "", Sub = "", After = "";
            public Func<double> Amount, Progress, Junk; public Func<string> Say;
            public Button[] Buttons = new Button[0];
        }
        static readonly string[] Order = { "Clean", "Overview", "Space", "Files", "Projects", "Apps", "Startup", "Tune", "History" };

        public readonly Window Win;
        readonly Dictionary<string, FrameworkElement> pages = new Dictionary<string, FrameworkElement>();
        readonly Dictionary<string, Stage> stages = new Dictionary<string, Stage>();
        readonly HashSet<string> loaded = new HashSet<string>();
        readonly Scene sky = new Scene();
        readonly Spark cpu = new Spark(), mem = new Spark();
        readonly TreeMap treemap = new TreeMap();
        readonly Monitor monitor = new Monitor();
        readonly bool calm = !SystemParameters.ClientAreaAnimation;
        readonly FrameworkElement hero, pagesBox, root; readonly TextBlock heroBig, heroSub; readonly LiveText number, doing;
        string page = ""; Stage cur = new Stage(); double shown, waited;
        bool working;  // one delete at a time

        T Get<T>(string n) where T : class { return Win.FindName(n) as T; }
        TextBlock Txt(string n) { return Get<TextBlock>(n); }
        Button Btn(string n) { return Get<Button>(n); }
        ListBox Lst(string n) { return Get<ListBox>(n); }
        IntPtr Handle { get { return new WindowInteropHelper(Win).Handle; } }

        public Ui()
        {
            using (Stream s = Scene.Res("Main.xaml")) Win = (Window)XamlReader.Load(s);
            using (Stream s = Scene.Res("Deorbit.ico"))
            {
                IList<BitmapFrame> f = BitmapDecoder.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
                Win.Icon = f.OrderByDescending(i => i.PixelWidth).First(); Get<Image>("Logo").Source = f.First(i => i.PixelWidth == 128);
            }
            hero = Get<FrameworkElement>("Hero"); pagesBox = Get<FrameworkElement>("Pages"); root = Get<FrameworkElement>("Root"); heroBig = Txt("HeroBig"); heroSub = Txt("HeroSub");
            const string display = "Segoe UI Variable Display, Segoe UI";
            number = new LiveText(46, heroBig.Foreground, display, FontWeights.SemiBold); doing = new LiveText(14.5, heroSub.Foreground, "Segoe UI Variable Text, Segoe UI", FontWeights.Normal) { Margin = new Thickness(0, 4, 0, 20) };
            StackPanel stack = (StackPanel)hero; stack.Children.Insert(0, number); stack.Children.Insert(stack.Children.IndexOf(heroSub), doing);
            Frameless();
            rail = Scene.Picture("rail.png", 0); LoadLooks();
            for (int i = 0; i < Order.Length; i++)
            {
                string name = Order[i];
                pages[name] = Get<FrameworkElement>("Page" + name); pages[name].Visibility = Visibility.Collapsed;
                RadioButton b = Get<RadioButton>("Nav" + name);
                b.Tag = Small(name); b.Checked += (s, e) => Show(name);
                stages[name] = new Stage { Hero = false };
            }
            Get<ContentControl>("Sky").Content = sky;
            Get<ContentControl>("CpuGraph").Content = cpu;
            Get<ContentControl>("MemGraph").Content = mem;
            Get<ContentControl>("SpMap").Content = treemap;
            treemap.Open = OpenNode;
            root.SizeChanged += (s, e) => Arrange();
            sky.Frame += Refresh; sky.Swap += SwapPlanet;
            foreach (string l in new string[] { "ClList", "SpList", "FiList", "PrList", "ApList", "StList", "HiList", "Procs" }) Glide.Attach(Lst(l));

            // Buttons in lists and on the centre stage carry their action in Tag, so one handler serves them all.
            Win.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, e) =>
            {
                FrameworkElement f = e.OriginalSource as FrameworkElement;
                Action a = f == null ? null : f.Tag as Action;
                if (a != null) a();
            }));

            Btn("ClScan").Click += (s, e) => ScanClean();
            Btn("ClGo").Click += (s, e) => CleanNow();
            Btn("SpUp").Click += (s, e) => { if (at != null && at.Parent != null) OpenNode(at.Parent); };
            Btn("SpOther").Click += (s, e) => SpaceIdle();
            Get<RadioButton>("SpByFolder").Checked += (s, e) => DrawSpace();
            Get<RadioButton>("SpByFile").Checked += (s, e) => DrawSpace();
            Clicks("SpList", r => { Node n = r.Data as Node; if (n != null && n.IsDir) OpenNode(n); });
            Clicks("ClList", r => { r.Expanded = !r.Expanded; });
            foreach (string t in new string[] { "FiArc", "FiIns", "FiDup" }) Get<RadioButton>(t).Checked += (s, e) => LoadFiles(false);
            Btn("FiScan").Click += (s, e) => LoadFiles(true);
            Btn("FiPick").Click += (s, e) => Pick("FiList", f => FilesTab == "ins" || (f.Sure && f.Note != "Keep"));
            Btn("FiGo").Click += (s, e) => RemoveFiles();
            Btn("PrScan").Click += (s, e) => LoadProjects();
            Btn("PrPick").Click += (s, e) => Pick("PrList", f => f.Sure && (DateTime.UtcNow - f.Write).TotalDays >= 30);
            Clicks("FiList", r => { if (r.CanCheck) r.Checked = !r.Checked; }); Clicks("PrList", r => { if (r.CanCheck) r.Checked = !r.Checked; }); Clicks("HiList", r => { r.Expanded = !r.Expanded; });
            Btn("StTask").Click += (s, e) => Open("taskmgr.exe", "/0 /startup");
            Win.PreviewKeyDown += Keys; Win.PreviewMouseDown += (s, e) => { if (e.ChangedButton == MouseButton.XButton1 && page == "Space" && at != null && at.Parent != null) OpenNode(at.Parent); };
            Btn("PrGo").Click += (s, e) => RemoveProjects();
            Get<TextBox>("ApFind").TextChanged += (s, e) => DrawApps(false);
            Btn("ApStore").Click += (s, e) => Open("ms-settings:appsfeatures", null);
            Btn("HiOpen").Click += (s, e) => { if (File.Exists(Log.File)) Open("notepad.exe", "\"" + Log.File + "\""); };
            BuildTune();
            CleanIdle(); SpaceIdle();
            Get<RadioButton>("NavClean").IsChecked = true;
            Win.Loaded += (s, e) => { Arrange(); Pulse(); Task.Run(() => Deleter.Resume()); };
            Action state = () => sky.SetState(Win.IsActive, Win.WindowState != WindowState.Minimized);
            Win.Activated += (s, e) => state(); Win.Deactivated += (s, e) => state();
            Win.StateChanged += (s, e) =>
            {
                bool max = Win.WindowState == WindowState.Maximized;
                root.Margin = new Thickness(max ? 7 : 0); Btn("CapMax").Content = max ? "\uE923" : "\uE922";
                state();
            };
            PlaceWindow();
            Win.Closing += (s, e) =>
            {
                if (!working) { KeepWindow(); return; }
                e.Cancel = true;
                Ask("Still working", "Deorbit is in the middle of removing files. Close it when that has finished.", "OK", null);
            };
        }

        // ---- The window opens the size it was closed ------------------------------------------------

        static string WindowFile { get { return Path.Combine(Env.Data, "window.txt"); } }
        void PlaceWindow()
        {
            try
            {
                if (!File.Exists(WindowFile)) return;
                double[] v = File.ReadAllText(WindowFile).Split(' ').Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                Rect screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight), w = new Rect(v[0], v[1], v[2], v[3]);
                w.Intersect(screen);
                if (w.IsEmpty || w.Width < 400 || w.Height < 300) return;      // that screen is gone
                Win.WindowStartupLocation = WindowStartupLocation.Manual; Win.Left = v[0]; Win.Top = v[1]; Win.Width = v[2]; Win.Height = v[3];
                if (v[4] == 1) Win.WindowState = WindowState.Maximized;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (FormatException) { }
            catch (IndexOutOfRangeException) { }
            catch (ArgumentException) { }
        }
        void KeepWindow()
        {
            Rect r = Win.RestoreBounds; if (r.IsEmpty || !Win.ShowInTaskbar) return;
            try { Directory.CreateDirectory(Env.Data); File.WriteAllText(WindowFile, string.Join(" ", new double[] { r.Left, r.Top, r.Width, r.Height, Win.WindowState == WindowState.Maximized ? 1 : 0 }.Select(x => x.ToString(System.Globalization.CultureInfo.InvariantCulture)))); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        void Frameless()
        {
            WindowChrome.SetWindowChrome(Win, new WindowChrome { CaptionHeight = 34, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0, 1, 0, 0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
            WindowChrome.SetIsHitTestVisibleInChrome(Get<FrameworkElement>("Captions"), true);
            WindowChrome.SetIsHitTestVisibleInChrome(Get<FrameworkElement>("NavBar"), true);
            WindowChrome.SetIsHitTestVisibleInChrome(sky.Ball, true);
            Btn("CapMin").Click += (s, e) => Win.WindowState = WindowState.Minimized;
            Btn("CapMax").Click += (s, e) => Win.WindowState = Win.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            Btn("CapClose").Click += (s, e) => Win.Close();
            Win.SourceInitialized += (s, e) =>
            {
                int on = 1, round = 2;
                Native.DwmSetWindowAttribute(Handle, 20, ref on, 4);
                Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);
            };
        }

        // ---- Stage --------------------------------------------------------------------------------

        void Set(string key, Stage s)
        {
            stages[key] = s;
            if (page == key) Apply(false);
        }
        void ShowList(string key) { Set(key, new Stage { Hero = false }); }

        void Apply(bool newPage)
        {
            Stage before = cur; cur = stages[page];
            sky.Scanning = cur.Scanning;
            if (cur.Hero)
            {
                StackPanel b = Get<StackPanel>("HeroButtons"); b.Children.Clear();
                foreach (Button x in cur.Buttons) b.Children.Add(x);
                // A finished job counts up from nothing; everything else carries on from the number on screen.
                if (newPage || before.Amount == null) shown = cur.Amount != null && !cur.Scanning && newPage ? cur.Amount() : 0;
                bool counts = cur.Amount != null, live = cur.Say != null;
                number.Visibility = counts ? Visibility.Visible : Visibility.Collapsed; heroBig.Visibility = counts ? Visibility.Collapsed : Visibility.Visible; heroBig.Text = cur.Big;
                doing.Visibility = live ? Visibility.Visible : Visibility.Collapsed; heroSub.Visibility = live ? Visibility.Collapsed : Visibility.Visible; heroSub.Text = cur.Sub;
                Refresh(calm ? 100 : 0);
            }
            else { sky.Junk = cur.Junk == null ? 0 : cur.Junk(); sky.Progress = -1; }
            hero.Visibility = cur.Hero ? Visibility.Visible : Visibility.Collapsed;
            pagesBox.Visibility = cur.Hero ? Visibility.Collapsed : Visibility.Visible;
            sky.StayAwake(1.6);
            Arrange();
        }

        /// <summary>Runs on every frame: live numbers, progress and junk for the current stage.</summary>
        void Refresh(double dt)
        {
            if (!cur.Hero) return;
            // Text costs far more to paint than the planet, and nobody can read a hundred numbers a second.
            waited += dt; if (dt > 0 && waited < 0.033) return; dt = waited; waited = 0;
            sky.Progress = cur.Progress == null ? -1 : cur.Progress();
            sky.Junk = cur.Junk == null ? 0 : cur.Junk();
            if (cur.Amount != null)
            {
                double to = cur.Amount(); shown += (to - shown) * (1 - Math.Exp(-dt * 6));
                if (Math.Abs(to - shown) < Math.Max(1, to * 0.003)) shown = to;
                number.Text = Fmt.Size((long)shown) + cur.After;
            }
            if (cur.Say != null) doing.Text = cur.Say();
        }

        void Arrange()
        {
            double w = root.ActualWidth, h = root.ActualHeight;
            if (w < 50) return;
            if (cur.Hero)
            {
                double r = Math.Min(200, Math.Min(h * 0.235, (w - 100) * 0.22)), cy = Math.Max(r * 1.16 + 40, h * 0.36);
                sky.Place(100 + (w - 100) / 2, cy, r);
                hero.Margin = new Thickness(0, cy + r * 1.16 + 22, 0, 0);
            }
            else sky.Place(w - 196, 82, 58);
        }

        static double JunkFor(double bytes) { return bytes < 1 ? 0 : Math.Min(44, 8 + 7 * Math.Log(1 + bytes / (1L << 30), 2)); }
        Button Big(string text, bool primary, Action a)
        {
            Button b = new Button { Content = text, Tag = a, Margin = new Thickness(5, 0, 5, 0), MinWidth = primary ? 150 : 0 };
            if (primary) b.Style = (Style)Win.FindResource("Primary");
            return b;
        }

        /// <summary>Ticks every row that fits; pressing the button again clears them.</summary>
        void Pick(string list, Func<Finding, bool> fits)
        {
            List<Row> l = Rows(list).Where(r => r.Data is Finding && fits((Finding)r.Data)).ToList(); bool on = l.Any(r => !r.Checked);
            foreach (Row r in l) r.Checked = on;
        }
        /// <summary>F5 scans again, Backspace goes up a folder, Ctrl+F searches the apps.</summary>
        void Keys(object sender, KeyEventArgs e)
        {
            if (Get<FrameworkElement>("Dim").Visibility == Visibility.Visible || cur.Scanning) return;
            if (e.Key == Key.F5)
            {
                if (page == "Clean") ScanClean(); else if (page == "Files") LoadFiles(true); else if (page == "Projects") LoadProjects(); else if (page == "Apps") LoadApps(); else if (page == "Space" && map != null) ScanSpace(map.Root.Name); else return;
                e.Handled = true;
            }
            else if (e.Key == Key.Back && page == "Space" && !cur.Hero && at != null && at.Parent != null) { OpenNode(at.Parent); e.Handled = true; }
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && page == "Apps") { Get<TextBox>("ApFind").Focus(); e.Handled = true; }
        }

        IEnumerable<Row> Rows(string list) { return (Lst(list).ItemsSource as IEnumerable<Row>) ?? new Row[0]; }

        /// <summary>Click, Enter or Space on a row, unless it was a button or checkbox inside it.</summary>
        void Clicks(string list, Action<Row> what)
        {
            ListBox l = Lst(list);
            l.PreviewMouseLeftButtonUp += (s, e) =>
            {
                DependencyObject d = e.OriginalSource as DependencyObject;
                while (d != null && !(d is ListBoxItem))
                {
                    if (d is ButtonBase || d is ItemsControl) return;
                    d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
                }
                ListBoxItem i = d as ListBoxItem;
                if (i != null && i.DataContext is Row) what((Row)i.DataContext);
            };
            l.PreviewKeyDown += (s, e) =>
            {
                ListBoxItem i = e.OriginalSource as ListBoxItem;
                if (i != null && e.Key == Key.Enter && i.DataContext is Row) { what((Row)i.DataContext); e.Handled = true; }
            };
        }

        void Show(string n)
        {
            page = n;
            foreach (KeyValuePair<string, FrameworkElement> p in pages) p.Value.Visibility = p.Key == n ? Visibility.Visible : Visibility.Collapsed;
            Paint();
            Apply(true);
            if (n == "History") LoadHistory();
            else if (n == "Startup") LoadStartup();
            else if (n == "Apps") { if (!cur.Hero) LoadApps(); }
            else if (loaded.Add(n))
            {
                if (n == "Files") LoadFiles(true);
                else if (n == "Projects") LoadProjects();
            }
        }
        // ---- Which planet belongs to which page: double-click changes it, and the choice is remembered -------------

        BitmapSource rail; readonly Dictionary<string, int> look = new Dictionary<string, int>();
        static string LookFile { get { return Path.Combine(Env.Data, "planets.txt"); } }
        void LoadLooks()
        {
            for (int i = 0; i < Order.Length; i++) look[Order[i]] = i;
            try
            {
                if (!File.Exists(LookFile)) return;
                foreach (string[] a in File.ReadAllLines(LookFile).Select(l => l.Split('=')).Where(a => a.Length == 2 && look.ContainsKey(a[0])))
                { int i = Array.FindIndex(World.All, w => w.Map == a[1]); if (i >= 0) look[a[0]] = i; }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        ImageSource Small(string key) { CroppedBitmap c = new CroppedBitmap(rail, new Int32Rect(look[key] * 72, 0, 72, 72)); c.Freeze(); return c; }
        void SwapPlanet()
        {
            look[page] = (look[page] + 1) % World.All.Length;
            Get<RadioButton>("Nav" + page).Tag = Small(page); Paint();
            try { Directory.CreateDirectory(Env.Data); File.WriteAllLines(LookFile, look.Select(l => l.Key + "=" + World.All[l.Value].Map).ToArray()); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        void Paint()
        {
            World w = World.All[look[page]];
            SolidColorBrush a = new SolidColorBrush(w.Accent); a.Freeze(); Win.Resources["Accent"] = a;
            LinearGradientBrush b = new LinearGradientBrush(w.Top, w.Bottom, 90); b.Freeze(); Get<Grid>("Root").Background = b;
            sky.Go(w);
        }

        bool Busy()
        {
            if (working) Ask("Still working", "Deorbit is removing files. Try again when that has finished.", "OK", null);
            return working;
        }

        static void Open(string what, string args)
        {
            try { ProcessStartInfo i = new ProcessStartInfo(what, args ?? ""); i.UseShellExecute = true; using (Process.Start(i)) { } }
            catch (Win32Exception) { }
        }
        static void Reveal(string path) { Open("explorer.exe", "/select,\"" + path + "\""); }

        // ---- Dialog ----------------------------------------------------------------------------

        TaskCompletionSource<bool> answer;
        RoutedEventHandler yes, no; KeyEventHandler esc;
        Task<bool> Ask(string title, string body, string ok, string cancel)
        {
            if (answer != null) answer.TrySetResult(false);
            TaskCompletionSource<bool> mine = answer = new TaskCompletionSource<bool>();
            FrameworkElement dim = Get<FrameworkElement>("Dim"), shell = Get<FrameworkElement>("Shell");
            Txt("DlTitle").Text = title; Txt("DlBody").Text = body;
            Button y = Btn("DlYes"), n = Btn("DlNo");
            y.Content = ok; n.Content = cancel; n.Visibility = cancel == null ? Visibility.Collapsed : Visibility.Visible;
            if (yes != null) { y.Click -= yes; n.Click -= no; Win.PreviewKeyDown -= esc; }
            Action<bool> done = r => { dim.Visibility = Visibility.Collapsed; shell.IsEnabled = true; if (answer == mine) answer = null; mine.TrySetResult(r); };
            yes = (s, e) => done(true); no = (s, e) => done(false);
            esc = (s, e) => { if (e.Key == Key.Escape && dim.Visibility == Visibility.Visible) { e.Handled = true; done(false); } };
            y.Click += yes; n.Click += no; Win.PreviewKeyDown += esc;
            shell.IsEnabled = false;
            dim.Visibility = Visibility.Visible;
            // Enter lands on the safe choice when there is one.
            Win.Dispatcher.BeginInvoke(new Action(() => (cancel == null ? y : n).Focus()));
            return mine.Task;
        }

        static string Problems(Outcome o)
        {
            return string.Join("\n", o.Problems.Take(40).Select(p => "• " + p.Replace(Env.Profile, "~"))) + (o.Problems.Count > 40 ? "\nand " + (o.Problems.Count - 40) + " more" : "");
        }
        /// <summary>The finish: a pulse of light, the amount counting up, and what was left alone.</summary>
        void Finished(string key, Outcome o, string after, string sub, Action done, params Button[] extra)
        {
            List<Button> b = new List<Button> { Big("Done", true, done) };
            b.AddRange(extra);
            if (o.Problems.Count > 0) b.Add(Big("See what was skipped", false, () => Ask("Left in place", Problems(o), "OK", null)));
            string skipped = o.Problems.Count == 0 ? "" : " " + Fmt.Count(o.Skipped, "item was", "items were") + " in use or had changed, and stayed.";
            if (o.Done == 0) Set(key, new Stage { Big = "Nothing was removed", Sub = skipped.Trim(), Buttons = b.ToArray() });
            else { Set(key, new Stage { Amount = () => o.Freed, After = after, Sub = (sub + skipped).Trim(), Buttons = b.ToArray() }); if (page == key) sky.Pulse(); }
        }
        static string FreeNow() { DriveInfo d = new DriveInfo(Path.GetPathRoot(Env.Profile)); return d.Name.TrimEnd('\\') + " has " + Fmt.Size(d.AvailableFreeSpace) + " free."; }

        // ---- Status ----------------------------------------------------------------------------

        readonly List<Row> procs = Enumerable.Range(0, 14).Select(i => new Row { Title = "" }).ToList();
        async void Pulse()
        {
            Lst("Procs").ItemsSource = procs;
            int n = 0;
            while (Win.IsLoaded)
            {
                if (page == "Overview" && Win.WindowState != WindowState.Minimized)
                {
                    try
                    {
                        Reading r = await Task.Run(() => monitor.Take());
                        cpu.Add(r.Cpu / 100); mem.Add(r.MemUsed / (double)r.MemTotal);
                        Txt("CpuBig").Text = r.Cpu.ToString("0") + "%";
                        Txt("MemBig").Text = (r.MemUsed / (double)(1L << 30)).ToString("0.0") + " of " + (r.MemTotal / (double)(1L << 30)).ToString("0") + " GB";
                        if (r.Gpu >= 0)
                        {
                            Txt("GpuLabel").Text = r.GpuName;
                            Txt("GpuBig").Text = r.Gpu.ToString("0") + "%";
                            Txt("GpuSub").Text = r.GpuTemp.ToString("0") + " °C\n" + (r.GpuMemUsed / 1024).ToString("0.0") + " of " + (r.GpuMemTotal / 1024).ToString("0") + " GB video memory";
                        }
                        else Txt("GpuSub").Text = "No NVIDIA card found";
                        Txt("NetBig").Text = Fmt.Size((long)r.Down) + "/s";
                        Txt("NetSub").Text = "Upload " + Fmt.Size((long)r.Up) + "/s";
                        Txt("OvSub").Text = Environment.MachineName + ", on for " + (r.Uptime.TotalDays >= 1 ? (int)r.Uptime.TotalDays + " d " : "") + r.Uptime.Hours + " h " + r.Uptime.Minutes + " min";
                        for (int i = 0; i < procs.Count; i++)
                        {
                            ProcUse p = i < r.Top.Count ? r.Top[i] : new ProcUse { Name = "" }; Row q = procs[i];
                            q.Title = p.Name + (p.Count > 1 ? "  ×" + p.Count : ""); q.Note = p.Cpu < 0.5 ? "" : p.Cpu.ToString("0") + "%"; q.SizeText = p.Memory > 0 ? Fmt.Size(p.Memory) : "";
                        }
                        if (n++ % 10 == 0) DrawDrives();
                    }
                    catch (InvalidOperationException) { }
                }
                await Task.Delay(page == "Overview" && n > 1 ? 2000 : 500);
            }
        }

        static IEnumerable<DriveInfo> Disks() { return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady); }
        void DrawDrives()
        {
            Get<ItemsControl>("Drives").ItemsSource = Disks().Select(d => new Row
            {
                Title = (string.IsNullOrEmpty(d.VolumeLabel) ? "Local disk" : d.VolumeLabel) + " (" + d.Name.TrimEnd('\\') + ")",
                SizeText = Fmt.Size(d.AvailableFreeSpace) + " free",
                Detail = Fmt.Size(d.TotalSize - d.TotalFreeSpace) + " used of " + Fmt.Size(d.TotalSize),
                Fraction = 1 - d.TotalFreeSpace / (double)d.TotalSize
            }).ToList();
        }

        // ---- Clean ----------------------------------------------------------------------------------

        void CleanIdle()
        {
            Set("Clean", new Stage { Big = "Clear the space junk", Sub = FreeNow() + " Scanning only looks. You decide what goes.", Junk = () => 14, Buttons = new Button[] { Big("Scan", true, ScanClean) } });
        }
        async void ScanClean()
        {
            if (Busy()) return;
            CleanRules.Found = 0;
            Set("Clean", new Stage { Scanning = true, Amount = () => CleanRules.Found, After = " found", Sub = "Looking through temporary files, apps and browsers", Junk = () => Math.Max(14, JunkFor(CleanRules.Found)) });
            string error = null; List<CleanGroup> g = null;
            try { g = await Task.Run(() => CleanRules.Scan()); }
            catch (AggregateException e) { error = e.InnerExceptions[0].Message; }
            catch (IOException e) { error = e.Message; }
            catch (UnauthorizedAccessException e) { error = e.Message; }
            if (error != null) { Set("Clean", new Stage { Big = "The scan stopped", Sub = error, Buttons = new Button[] { Big("Try again", true, ScanClean) } }); return; }
            string[] order = { "Temporary files", "Apps and browsers", "Developer tools", "Optional" };
            List<Row> rows = new List<Row>();
            string sec = null;
            foreach (CleanGroup x in g.OrderBy(i => Array.IndexOf(order, i.Section)).ThenByDescending(i => i.Free).ThenByDescending(i => i.Busy))
            {
                Row r = new Row { Title = x.Title, Detail = x.Detail, Data = x, HasCheck = true, Size = x.Free, SizeText = x.Free > 0 ? Fmt.Size(x.Free) : "" };
                if (x.Section != sec) { r.Header = sec = x.Section; if (sec == "Optional") r.Header = "Optional, off unless you choose it"; }
                if (x.Busy > 0) r.Note = "Close " + (x.Owner ?? "the apps using it") + " to free " + Fmt.Size(x.Busy) + (x.Free > 0 ? " more" : "");
                r.CanCheck = x.Free > 0;
                r.Checked = x.OnByDefault && x.Free > 0;
                r.OnCheck = z => CountClean();
                r.Icon1 = "\uE70D"; r.Tip1 = "Show what is in here"; r.Action1 = () => { r.Expanded = !r.Expanded; };
                r.Children = x.Items.OrderByDescending(i => i.Size).Take(60).Select(i =>
                {
                    Row c = new Row { Data = i, Title = i.Path.Replace(Env.Profile, "~"), SizeText = Fmt.Size(i.Size), Note = i.InUse ? "in use" : null };
                    if (i.Path != CleanRules.BinPath) { string p = i.Path; c.Icon1 = "\uE72E"; c.Tip1 = "Never clean this"; CleanItem it = i; c.Action1 = () => ProtectItem(r, it); }
                    return c;
                }).ToList();
                if (x.Items.Count > 60) r.Children.Add(new Row { Title = "and " + (x.Items.Count - 60) + " smaller ones", SizeText = "" });
                rows.Add(r);
            }
            Lst("ClList").ItemsSource = rows;
            CountClean();
            long on = rows.Where(r => r.Checked).Sum(r => r.Size), extra = rows.Sum(r => r.Size) - on, busy = g.Sum(x => x.Busy);
            Button review = Big("Review", true, () => { Set("Clean", new Stage { Hero = false, Junk = () => JunkFor(on) }); }), again = Big("Scan again", false, ScanClean);
            string more = extra > 0 ? "Another " + Fmt.Size(extra) + " is optional. " : "";
            if (busy > 50L << 20) more += "Open apps are holding " + Fmt.Size(busy) + " more.";
            if (on > 0) Set("Clean", new Stage { Amount = () => on, After = " of space junk", Sub = more == "" ? "Look it over, then clean." : more.Trim(), Junk = () => JunkFor(on), Buttons = new Button[] { review, again } });
            else Set("Clean", new Stage { Big = "Clear skies", Sub = ("Nothing worth cleaning right now. " + more).Trim(), Buttons = rows.Count > 0 ? new Button[] { review, again } : new Button[] { again } });
        }
        void CountClean()
        {
            long t = Rows("ClList").Where(r => r.Checked).Sum(r => r.Size);
            Btn("ClGo").IsEnabled = t > 0;
            Btn("ClGo").Content = t > 0 ? "Clean " + Fmt.Size(t) : "Clean";
            Txt("ClTitle").Text = Fmt.Size(Rows("ClList").Sum(r => r.Size)) + " can go";
        }
        async void ProtectItem(Row r, CleanItem i)
        {
            if (!await Ask("Never clean this?", i.Path + "\n\nDeorbit will skip it from now on. You can undo this in History.", "Protect", "Cancel")) return;
            Guard.Protect(i.Path);
            // Only this row changes; everything else stays ticked as it was.
            CleanGroup g = (CleanGroup)r.Data; g.Items.Remove(i); r.Size = g.Free; r.SizeText = Fmt.Size(g.Free);
            r.Children = r.Children.Where(c => c.Data != i).ToList(); r.CanCheck = g.Free > 0; if (g.Free == 0) r.Checked = false;
            CountClean();
        }
        async void CleanNow()
        {
            List<Row> on = Rows("ClList").Where(r => r.Checked && r.Size > 0).ToList();
            if (on.Count == 0 || Busy()) return;
            long total = on.Sum(r => r.Size);
            string list = string.Join("\n", on.Select(r => "• " + r.Title + ", " + r.SizeText));
            if (!await Ask("Delete " + Fmt.Size(total) + " for good?", "These are deleted permanently, not moved to the Recycle Bin:\n\n" + list, "Delete", "Cancel")) return;
            if (working) return;
            working = true;
            Outcome o = new Outcome(); List<CleanGroup> groups = on.Select(r => (CleanGroup)r.Data).ToList(); List<Deleter.Aside> crumbs = null;
            shown = total;
            Set("Clean", new Stage { Scanning = true, Amount = () => Math.Max(0, total - o.Freed), After = " to go", Sub = "Burning up the biggest pieces first", Progress = () => Math.Min(1, o.Freed / (double)total), Junk = () => JunkFor(Math.Max(0, total - o.Freed)) });
            shown = total;
            try { crumbs = await Task.Run(() => CleanRules.Quick(groups, o)); }
            finally { working = false; }
            Finished("Clean", o, " freed", FreeNow(), CleanIdle);
            SweepUp("Clean", o, crumbs);
        }

        /// <summary>Tiny leftovers go in the background; the finish screen keeps counting until they are gone.</summary>
        async void SweepUp(string key, Outcome o, List<Deleter.Aside> crumbs)
        {
            if (crumbs == null || crumbs.Count == 0) return;
            Stage s = stages[key]; string normal = s.Sub; s.Sub = "Sweeping up tiny leftovers in the background. You can carry on.";
            if (page == key) heroSub.Text = s.Sub;
            await Task.Run(() => Deleter.Sweep(crumbs, o));
            s.Sub = normal.Contains(" free.") ? FreeNow() + normal.Substring(normal.IndexOf(" free.") + 6) : normal;
            if (page == key && stages[key] == s) { heroSub.Text = s.Sub; sky.StayAwake(1.5); }
        }

        // ---- Disk space --------------------------------------------------------------------------------

        DiskMap map; Node at; CancellationTokenSource spaceStop;
        void SpaceIdle()
        {
            List<Button> b = new List<Button>();
            foreach (DriveInfo d in Disks()) { string r = d.Name; b.Add(Big("Scan " + r.TrimEnd('\\'), b.Count == 0, () => ScanSpace(r))); }
            b.Add(Big("My files", false, () => ScanSpace(Env.Profile)));
            Set("Space", new Stage { Big = "See what fills your drives", Sub = "Pick a place to map. A whole drive takes a few seconds.", Buttons = b.ToArray() });
        }
        async void ScanSpace(string root)
        {
            if (spaceStop != null) spaceStop.Cancel();
            CancellationTokenSource mine = spaceStop = new CancellationTokenSource();
            map = null; at = null; treemap.Root = null; Lst("SpList").ItemsSource = null;
            long items = 0, bytes = 0; double used = 0;
            if (root.Length == 3) { DriveInfo d = new DriveInfo(root); used = d.TotalSize - d.TotalFreeSpace; }
            Set("Space", new Stage { Scanning = true, Amount = () => bytes, After = " mapped", Say = () => items.ToString("N0") + " items in " + root, Progress = () => used > 0 ? Math.Min(0.99, bytes / used) : -1,
                Buttons = new Button[] { Big("Stop", false, () => { mine.Cancel(); SpaceIdle(); }) } });
            Stopwatch w = Stopwatch.StartNew();
            try
            {
                DiskMap m = await Task.Run(() => DiskMap.Scan(root, mine.Token, (n, b) => { items = n; bytes = b; }));
                if (spaceStop != mine || mine.IsCancellationRequested) return;
                map = m;
                Txt("SpSub").Text = Fmt.Size(m.Root.Size) + " in " + m.Root.Files.ToString("N0") + " files, mapped in " + w.Elapsed.TotalSeconds.ToString("0.0") + " s."
                    + (m.Unreadable > 0 ? " " + m.Unreadable + " system folders could not be read." : "") + " Files kept only in OneDrive count as zero.";
                ShowList("Space");
                OpenNode(m.Root);
            }
            catch (OperationCanceledException) { }
        }
        void OpenNode(Node n)
        {
            at = n;
            if (Get<RadioButton>("SpByFolder").IsChecked != true) Get<RadioButton>("SpByFolder").IsChecked = true; else DrawSpace();
            
        }
        int drawn;
        async void DrawSpace()
        {
            if (map == null || at == null) return;
            bool files = Get<RadioButton>("SpByFile").IsChecked == true;
            Node here = at; int mine = ++drawn;
            Txt("SpPath").Text = at.Path; Txt("SpPath").ToolTip = at.Path;
            Btn("SpUp").IsEnabled = at.Parent != null;
            treemap.Root = at;
            List<Row> rows = await Task.Run(() =>
            {
                List<Node> items = files ? DiskMap.Largest(here, 200) : here.Children.Where(c => c.Size > 0).Take(400).ToList();
                double max = items.Count > 0 ? items.Max(i => i.Size) : 1;
                return items.Select(n =>
            {
                Row r = new Row { Title = n.Name, SizeText = Fmt.Size(n.Size), Fraction = n.Size / max, Data = n, Detail = n.IsRest ? "Too small to list one by one" : n.Path, Glyph = n.IsDir ? "\uE8B7" : n.IsRest ? "\uE8E9" : "\uE7C3" };
                if (n.IsRest) return r;
                r.Icon1 = "\uE838"; r.Tip1 = "Show in File Explorer"; r.Action1 = () => Reveal(n.Path);
                if (Guard.Check(n.Path) == null && !DiskMap.HoldsVirtualDisk(n)) { r.Icon2 = "\uE74D"; r.Tip2 = "Move to Recycle Bin"; r.Action2 = () => RecycleNode(n); }
                return r;
            }).ToList();
            });
            if (mine == drawn) Lst("SpList").ItemsSource = rows;
        }
        async void RecycleNode(Node n)
        {
            if (Busy()) return;
            string id = Native.Identity(n.Path);
            if (!await Ask("Move to Recycle Bin?", n.Path + "\n\n" + Fmt.Size(n.Size) + (n.IsDir ? " in " + Fmt.Count(n.Files, "file", "files") : "") + ". You can restore it from the Recycle Bin."
                + (n.Path.IndexOf("\\AppData\\", StringComparison.OrdinalIgnoreCase) >= 0 || n.Path.Contains("\\.") ? "\n\nThis belongs to an app, which may lose its settings or stop working." : ""), "Move to Recycle Bin", "Cancel")) return;
            Outcome o = new Outcome(); IntPtr h = Handle;
            working = true;
            try { await Sta(() => Deleter.Delete(n.Path, id, HowToDelete.Recycle, "Disk space", o, h)); } finally { working = false; }
            if (o.Done > 0) { DiskMap.Remove(n); DrawSpace(); } else await Ask("Nothing was removed", Problems(o), "OK", null);
        }

        /// <summary>The shell's Recycle Bin call needs a single-threaded apartment.</summary>
        static Task Sta(Action a)
        {
            TaskCompletionSource<bool> t = new TaskCompletionSource<bool>();
            Thread th = new Thread(() => { try { a(); t.SetResult(true); } catch (Exception e) { t.SetException(e); } });
            th.SetApartmentState(ApartmentState.STA); th.IsBackground = true; th.Start();
            return t.Task;
        }

        // ---- Downloads -------------------------------------------------------------------------------------

        CancellationTokenSource filesStop; List<Finding> dupes = new List<Finding>();
        static List<string> MyFolders()
        {
            return new string[] { Env.Downloads, Env.Desktop, Env.Documents, Path.Combine(Env.Profile, "Pictures"), Path.Combine(Env.Profile, "Videos"), Path.Combine(Env.Profile, "Music") }.ToList();
        }
        string FilesTab { get { return Get<RadioButton>("FiArc").IsChecked == true ? "arc" : Get<RadioButton>("FiIns").IsChecked == true ? "ins" : "dup"; } }
        readonly Dictionary<string, Task<List<Finding>>> filesJobs = new Dictionary<string, Task<List<Finding>>>();
        readonly Dictionary<string, string> filesSay = new Dictionary<string, string>();
        Task<List<Finding>> FilesJob(string tab)
        {
            Task<List<Finding>> t;
            if (filesJobs.TryGetValue(tab, out t)) return t;
            CancellationToken stop = filesStop.Token;
            filesSay[tab] = tab == "arc" ? "Comparing each archive with the folder beside it" : tab == "ins" ? "Reading what each program says it is" : "Listing Downloads, Desktop, Documents and media folders";
            return filesJobs[tab] = Task.Run(() => tab == "arc" ? Finders.ExtractedArchives(Env.Downloads) : tab == "ins" ? Finders.Installers(Env.Downloads, 14) : Finders.Duplicates(MyFolders(), 1 << 20, stop, m => { lock (filesSay) filesSay[tab] = m; }));
        }
        void ForgetFiles() { if (filesStop != null) filesStop.Cancel(); filesStop = new CancellationTokenSource(); filesJobs.Clear(); }
        async void LoadFiles(bool again)
        {
            if (working || pages.Count == 0) return;
            string tab = FilesTab; List<Finding> f = null;
            if (again || filesStop == null) ForgetFiles();
            CancellationTokenSource mine = filesStop; Task<List<Finding>> job = FilesJob(tab);
            if (!job.IsCompleted) Set("Files", new Stage { Scanning = true, Big = tab == "arc" ? "Checking archives" : tab == "ins" ? "Looking for old installers" : "Hunting for duplicates", Say = () => { lock (filesSay) return filesSay[tab]; } });
            try { f = await job; }
            catch (OperationCanceledException) { return; }
            catch (AggregateException e) { if (mine.IsCancellationRequested) return; filesJobs.Remove(tab); Set("Files", new Stage { Big = "The search stopped", Sub = e.InnerExceptions[0].Message, Buttons = new Button[] { Big("Try again", true, () => LoadFiles(true)) } }); return; }
            if (filesStop != mine || FilesTab != tab || working) return;
            if (tab == "dup") dupes = f;
            string last = null;
            List<Row> rows = new List<Row>();
            foreach (Finding x in f)
            {
                Finding y = x;
                Row r = new Row { Title = Path.GetFileName(x.Path), Detail = Path.GetDirectoryName(x.Path).Replace(Env.Profile, "~") + ", " + Fmt.Age(x.Write), Note = x.Note, Size = x.Size, SizeText = Fmt.Size(x.Size), HasCheck = true, Data = x };
                if (tab == "dup" && x.Group != last) { last = x.Group; r.Header = f.Count(z => z.Group == x.Group) + " identical files"; }
                r.OnCheck = z => CountFiles();
                r.Icon1 = "\uE838"; r.Tip1 = "Show in File Explorer"; r.Action1 = () => Reveal(y.Path);
                rows.Add(r);
            }
            Lst("FiList").ItemsSource = rows; CountFiles();
            Btn("FiPick").Content = tab == "ins" ? "Select all" : "Select suggested"; Btn("FiPick").IsEnabled = rows.Count > 0;
            long all = tab == "dup" ? f.Where(x => x.Note != "Keep").Sum(x => x.Size) : f.Sum(x => x.Size);
            Txt("FiSub").Text = f.Count == 0 ? "Nothing found here." :
                tab == "arc" ? Fmt.Size(all) + " in archives you have already unpacked. For suggested ones, every file name and size matches." :
                tab == "ins" ? Fmt.Size(all) + " in setup files and unfinished downloads older than two weeks." :
                Fmt.Size(all) + " in extra copies. One copy always stays, and only obvious \"(1)\" style copies are suggested.";
            ShowList("Files");
            // Get the slower tabs ready while this one is being looked at.
            foreach (string next in new string[] { "arc", "ins", "dup" }) { if (filesStop != mine) return; try { await FilesJob(next); } catch (OperationCanceledException) { return; } catch (AggregateException) { } }
        }
        void CountFiles()
        {
            long t = Rows("FiList").Where(r => r.Checked).Sum(r => r.Size);
            Btn("FiGo").IsEnabled = t > 0;
            Btn("FiGo").Content = t > 0 ? "Recycle " + Fmt.Size(t) : "Move to Recycle Bin";
        }
        async void RemoveFiles()
        {
            List<Finding> pick = Rows("FiList").Where(r => r.Checked).Select(r => (Finding)r.Data).ToList();
            if (pick.Count == 0 || Busy()) return;
            bool dup = FilesTab == "dup";
            if (!await Ask("Move " + Fmt.Count(pick.Count, "file", "files") + " to the Recycle Bin?", Fmt.Size(pick.Sum(f => f.Size)) + " in total. The space comes back once you empty the Recycle Bin. If a file is too big for it, Windows will ask first.", "Move to Recycle Bin", "Cancel")) return;
            if (working) return;
            Outcome o = new Outcome(); IntPtr h = Handle; List<Finding> all = dupes;
            working = true;
            Set("Files", new Stage { Scanning = true, Big = "Moving to the Recycle Bin", Say = () => (o.Done + o.Skipped) + " of " + pick.Count, Progress = () => Math.Min(1, (o.Done + o.Skipped) / (double)pick.Count) });
            try
            {
                await Sta(() =>
                {
                    if (dup) Finders.RemoveDuplicates(all, pick, o, h);
                    else foreach (Finding f in pick) Deleter.Delete(f.Path, f.Identity, HowToDelete.Recycle, "Downloads", o, h);
                });
            }
            finally { working = false; }
            ForgetFiles();
            Finished("Files", o, " recycled", "Empty the Recycle Bin to get the space back.", () => LoadFiles(true), Big("Open Recycle Bin", false, () => Open("explorer.exe", "shell:RecycleBinFolder")));
        }

        // ---- Projects -----------------------------------------------------------------------------------------

        async void LoadProjects()
        {
            if (Busy()) return;
            Set("Projects", new Stage { Scanning = true, Big = "Exploring your projects", Sub = "Looking for folders your tools can rebuild" });
            List<string> roots = new List<string> { Env.Profile };
            if (!Env.Sandboxed) roots.AddRange(Disks().Select(d => d.Name).Where(n => !Env.Profile.StartsWith(n, StringComparison.OrdinalIgnoreCase)));
            List<Finding> f = await Task.Run(() => Finders.Projects(roots));
            Lst("PrList").ItemsSource = f.Select(x =>
            {
                string proj = Path.GetDirectoryName(x.Path);
                Row r = new Row { Title = Path.GetFileName(proj) + "  ›  " + Path.GetFileName(x.Path), Size = x.Size, SizeText = Fmt.Size(x.Size), HasCheck = true, Data = x, Note = x.Note };
                r.Detail = "Last changed " + Fmt.Age(x.Write) + (proj.IndexOf("\\OneDrive\\", StringComparison.OrdinalIgnoreCase) >= 0 ? ", syncing to OneDrive" : "") + ", " + proj.Replace(Env.Profile, "~");
                r.OnCheck = z => CountProjects();
                r.Icon1 = "\uE838"; r.Tip1 = "Show in File Explorer"; r.Action1 = () => Reveal(x.Path);
                return r;
            }).ToList();
            CountProjects();
            Txt("PrSub").Text = f.Count == 0 ? "No rebuildable folders found." : Fmt.Size(f.Sum(x => x.Size)) + " in folders that npm, Python and other tools made. Your own code is never listed.";
            ShowList("Projects");
        }
        void CountProjects()
        {
            long t = Rows("PrList").Where(r => r.Checked).Sum(r => r.Size);
            Btn("PrGo").IsEnabled = t > 0; Btn("PrGo").Content = t > 0 ? "Delete " + Fmt.Size(t) : "Delete";
        }
        async void RemoveProjects()
        {
            List<Finding> pick = Rows("PrList").Where(r => r.Checked).Select(r => (Finding)r.Data).ToList();
            if (pick.Count == 0 || Busy()) return;
            int risky = pick.Count(f => !f.Sure); long total = pick.Sum(f => f.Size);
            if (!await Ask("Delete " + Fmt.Size(total) + " for good?", string.Join("\n", pick.Select(f => "• " + f.Path.Replace(Env.Profile, "~")))
                + (risky > 0 ? "\n\n" + Fmt.Count(risky, "of these has", "of these have") + " no install list beside it, so it cannot be recreated automatically." : "\n\nReinstall when you next open the project."), "Delete", "Cancel")) return;
            if (working) return;
            Outcome o = new Outcome(); working = true;
            Set("Projects", new Stage { Scanning = true, Amount = () => Math.Max(0, total - o.Freed), After = " to go", Sub = "Removing folders you can rebuild", Progress = () => Math.Min(1, o.Freed / (double)total) });
            shown = total;
            CleanGroup g = new CleanGroup { Key = "projects", Title = "Project folder", Items = pick.Select(f => new CleanItem { Path = f.Path, Identity = f.Identity, Size = f.Size, How = HowToDelete.Whole }).ToList() };
            List<Deleter.Aside> crumbs = null;
            try { crumbs = await Task.Run(() => CleanRules.Quick(new List<CleanGroup> { g }, o)); } finally { working = false; }
            Finished("Projects", o, " freed", FreeNow(), LoadProjects);
            SweepUp("Projects", o, crumbs);
        }

        // ---- Apps ------------------------------------------------------------------------------------------------

        List<AppInfo> apps = new List<AppInfo>();
        readonly Dictionary<string, ImageSource> icons = new Dictionary<string, ImageSource>();
        async void LoadApps()
        {
            if (apps.Count == 0) Txt("ApSub").Text = "Reading installed apps…";
            List<AppInfo> l = await Task.Run(() => Apps.List());
            if (apps.Count > 0 && l.Count == apps.Count && l.Zip(apps, (x, y) => x.KeyPath == y.KeyPath && x.Version == y.Version).All(x => x)) return;   // nothing new: keep the scroll position
            apps = l; DrawApps(true);
            ShowList("Apps");
            // Icons arrive one by one so the list never waits for them.
            foreach (AppInfo a in apps.ToList())
            {
                AppInfo x = a; ImageSource im;
                if (icons.ContainsKey(a.KeyPath)) continue;
                im = await Task.Run(() => Apps.LoadIcon(x)); icons[a.KeyPath] = im;
                Row r = Rows("ApList").FirstOrDefault(q => q.Data == x); if (r != null) r.Picture = im;
            }
        }
        void DrawApps(bool fresh)
        {
            string q = Get<TextBox>("ApFind").Text.Trim();
            List<AppInfo> show = apps.Where(a => q.Length == 0 || a.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || a.Publisher.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            Txt("ApSub").Text = q.Length > 0 ? Fmt.Count(show.Count, "app matches", "apps match") : Fmt.Count(apps.Count, "app", "apps") + ", largest first. After an uninstall, Deorbit looks for folders the app left behind.";
            Lst("ApList").ItemsSource = show.Select(a =>
            {
                ImageSource im; icons.TryGetValue(a.KeyPath, out im);
                return new Row
                {
                    Title = a.Name, Data = a, HasPicture = true, Picture = im, Letter = a.Name.Substring(0, 1).ToUpperInvariant(), SizeText = a.Size > 0 ? Fmt.Size(a.Size) : "",
                    Detail = string.Join(", ", new string[] { a.Publisher, a.Version, a.Installed == DateTime.MinValue ? "" : "installed " + a.Installed.ToString("d MMM yyyy") }.Where(s => s.Length > 0)),
                    Icon1 = "\uE74D", Tip1 = "Uninstall " + a.Name, Action1 = () => Uninstall(a)
                };
            }).ToList();
        }
        async void Uninstall(AppInfo a)
        {
            if (Busy() || !await Ask("Uninstall " + a.Name + "?", "This starts the app's own uninstaller. Deorbit then checks for folders it left behind and asks before removing any.", "Uninstall", "Cancel")) return;
            string exe, args, error = null; bool stop = false;
            if (!Apps.Split(a.Uninstall, out exe, out args)) { await Ask("Could not start it", "The uninstall command for this app is not one Deorbit understands. Use Windows Settings instead.", "OK", null); return; }
            Set("Apps", new Stage { Scanning = true, Big = "Uninstalling " + a.Name, Sub = "Follow the app's own uninstaller if it opens a window.", Buttons = new Button[] { Big("Stop waiting", false, () => stop = true) } });
            try
            {
                await Task.Run(() =>
                {
                    ProcessStartInfo i = new ProcessStartInfo(exe, args); i.UseShellExecute = true; i.WindowStyle = exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal;
                    using (Process p = Process.Start(i)) while (p != null && !stop && !p.WaitForExit(200)) { }
                    // Many uninstallers hand over to a copy of themselves and exit at once.
                    for (int n = 0; n < 450 && !stop && Apps.StillInstalled(a); n++) Thread.Sleep(200);
                });
            }
            catch (Win32Exception e) { error = e.NativeErrorCode == 1223 ? "" : e.Message; }
            if (error != null || Apps.StillInstalled(a))
            {
                Log.Write("Uninstall", a.Name, 0, error == null ? "not finished" : error == "" ? "cancelled" : "failed: " + error);
                ShowList("Apps");
                if (error == null) await Ask(a.Name + " is still installed", "Its uninstaller was closed or has not finished. If it is still running, let it finish and open this page again.", "OK", null);
                else if (error != "") await Ask("Could not start it", error, "OK", null);
                return;
            }
            Log.Write("Uninstall", a.Name, a.Size, "uninstalled");
            apps.Remove(a);
            List<string> left = await Task.Run(() => Apps.LeftBehind(a));
            Outcome o = new Outcome();
            if (left.Count > 0)
            {
                List<string> ids = left.Select(Native.Identity).ToList();
                string sizes = await Task.Run(() => string.Join("\n", left.Select(l => "• " + l + ", " + Fmt.Size(Walk.Measure(l).Size))));
                if (await Ask("Remove what it left behind?", a.Name + " is uninstalled, but these folders remain. They may hold its settings or saved work.\n\n" + sizes, "Move to Recycle Bin", "Keep them") && !working)
                {
                    IntPtr h = Handle; working = true;
                    try { await Sta(() => { for (int i = 0; i < left.Count; i++) Deleter.Delete(left[i], ids[i], HowToDelete.Recycle, "App leftovers", o, h); }); } finally { working = false; }
                }
            }
            DrawApps(false);
            List<Button> b = new List<Button> { Big("Done", true, () => ShowList("Apps")) };
            if (o.Problems.Count > 0) b.Add(Big("See what was skipped", false, () => Ask("Left in place", Problems(o), "OK", null)));
            Set("Apps", new Stage { Big = a.Name + " is gone", Sub = o.Done > 0 ? "Its leftovers, " + Fmt.Size(o.Freed) + ", are in the Recycle Bin." : left.Count > 0 ? "Its leftover folders were kept." : "It left no folders behind that Deorbit could find.", Buttons = b.ToArray() });
            if (page == "Apps") sky.Pulse();
        }

        // ---- Startup -----------------------------------------------------------------------------------------------

        void LoadStartup()
        {
            List<StartupItem> l = Startup.List();
            int on = l.Count(i => i.Enabled);
            Txt("StSub").Text = on + " of " + l.Count + " start with Windows. Switching one off does not remove the app, and Task Manager shows the same switches.";
            Lst("StList").ItemsSource = l.Select(i =>
            {
                Row r = new Row { Title = i.Name, Detail = i.Command, CanCheck = !i.NeedsAdmin, Checked = i.Enabled, Note = i.NeedsAdmin ? "All users: change in Task Manager" : null };
                r.OnCheck = z =>
                {
                    try { Startup.Set(i, z.Checked); Log.Write("Startup", i.Name, 0, z.Checked ? "switched on" : "switched off"); }
                    catch (UnauthorizedAccessException) { LoadStartup(); }
                };
                return r;
            }).ToList();
           
        }

        // ---- Tune-up -------------------------------------------------------------------------------------------------

        void BuildTune()
        {
            List<Row> l = new List<Row>();
            Tool(l, "Fix websites that won't load", "Clears the saved list of website addresses (DNS cache).", "dns", null, false);
            Tool(l, "Restart the taskbar and desktop", "Restarts File Explorer when it is stuck. Open folder windows will close.", null, null, false);
            Tool(l, "Trim SSDs", "Tells your SSDs which space is free. Windows also does this weekly by itself.", "cmd.exe", "/c defrag /C /L /U & pause", true);
            Tool(l, "Repair Windows files", "Checks system files and replaces damaged ones. Takes several minutes.", "cmd.exe", "/c sfc /scannow & pause", true);
            Tool(l, "Shrink old Windows updates", "Removes replaced update files from the WinSxS folder. Takes several minutes.", "cmd.exe", "/c dism /online /cleanup-image /startcomponentcleanup & pause", true);
            Tool(l, "Windows Disk Cleanup", "Opens Microsoft's own tool for system-level leftovers.", "cleanmgr.exe", "", false);
            Lst("TuList").ItemsSource = l;
        }
        void Tool(List<Row> l, string title, string detail, string exe, string args, bool admin)
        {
            Row r = new Row { Title = title, Detail = detail, Note = admin ? "Asks for administrator" : null, SizeText = "" };
            r.Icon1 = "\uE768"; r.Tip1 = "Run: " + title;
            r.Action1 = async () =>
            {
                try
                {
                    if (exe == null)
                    {
                        if (!await Ask("Restart File Explorer?", "The taskbar disappears for a moment and open folder windows close.", "Restart", "Cancel")) return;
                        foreach (Process p in Process.GetProcessesByName("explorer")) using (p) p.Kill();
                        await Task.Delay(1500);
                        if (Process.GetProcessesByName("explorer").Length == 0) Open("explorer.exe", null);
                        r.Note = "Done";
                    }
                    else if (exe == "dns") r.Note = await Task.Run(() => Native.DnsFlushResolverCache()) ? "Done" : "Windows refused";
                    else
                    {
                        ProcessStartInfo i = new ProcessStartInfo(exe, args); i.UseShellExecute = true; if (admin) i.Verb = "runas";
                        using (Process.Start(i)) { }
                        r.Note = "Started in its own window";
                    }
                    Log.Write("Tune-up", title, 0, "run");
                }
                catch (Win32Exception e) { r.Note = e.NativeErrorCode == 1223 ? "Cancelled" : e.Message; }
            };
            l.Add(r);
        }

        // ---- History ---------------------------------------------------------------------------------------------------

        static DateTime When(string[] a) { DateTime t; DateTime.TryParse(a[0], out t); return t; }
        void LoadHistory()
        {
            List<string[]> h = Log.Read(); h.Reverse();
            long total = 0;
            foreach (string[] a in h) { long b; if (a[4] != "uninstalled" && long.TryParse(a[3], out b)) total += b; }
            Txt("HiSub").Text = h.Count == 0 ? "Nothing removed yet. Everything Deorbit does will be listed here." : Fmt.Size(total) + " removed so far. The newest entries come first.";
            List<Row> rows = Guard.UserProtected().Select(p => new Row { Title = p, Detail = "Deorbit never touches this", SizeText = "", Icon1 = "\uE785", Tip1 = "Stop protecting this", Action1 = () => { Guard.Unprotect(p); LoadHistory(); } }).ToList();
            if (rows.Count > 0) rows[0].Header = "Protected by you";
            // One line per kind of thing and run, not one per folder: a single clean can touch hundreds.
            List<Row> log = new List<Row>(); string lastDay = null;
            for (int i = 0; i < h.Count && log.Count < 200; )
            {
                int j = i + 1; DateTime t = When(h[i]);
                while (j < h.Count && h[j][1] == h[i][1] && (When(h[j - 1]) - When(h[j])).TotalMinutes < 2) j++;
                List<string[]> run = h.GetRange(i, j - i); i = j;
                long sum = run.Sum(a => { long b; long.TryParse(a[3], out b); return b; });
                Row r = new Row { SizeText = sum > 0 ? Fmt.Size(sum) : "" }; string day = t.Date == DateTime.Today ? "Today" : t.Date == DateTime.Today.AddDays(-1) ? "Yesterday" : t.ToString("d MMMM yyyy");
                if (day != lastDay) r.Header = lastDay = day;
                if (run.Count == 1) { r.Title = run[0][2].Replace(Env.Profile, "~"); r.Detail = run[0][1] + ", " + t.ToString("HH:mm"); r.Note = run[0][4]; }
                else
                {
                    int kept = run.Count(a => a[4].StartsWith("skipped") || a[4].StartsWith("failed") || a[4].StartsWith("leftovers"));
                    r.Title = run[0][1]; r.Detail = Fmt.Count(run.Count, "item", "items") + ", " + t.ToString("HH:mm"); r.Note = kept > 0 ? kept + " left in place" : run[0][4];
                    r.Icon1 = "\uE70D"; r.Tip1 = "Show the items"; r.Action1 = () => { r.Expanded = !r.Expanded; };
                    r.Children = run.Take(100).Select(a => { long b; long.TryParse(a[3], out b); return new Row { Title = a[2].Replace(Env.Profile, "~"), Note = a[4].StartsWith("skipped") ? a[4] : null, SizeText = b > 0 ? Fmt.Size(b) : "" }; }).ToList();
                    if (run.Count > 100) r.Children.Add(new Row { Title = "and " + (run.Count - 100) + " more in the log file", SizeText = "" });
                }
                log.Add(r);
            }
            Lst("HiList").ItemsSource = rows.Concat(log).ToList();
           
        }

        // ---- For tests: keeps the window off the visible screen -----------------------------------------------------

        public void OffScreen() { Win.WindowStartupLocation = WindowStartupLocation.Manual; Win.Left = -8000; Win.Top = 0; Win.ShowInTaskbar = false; Win.ShowActivated = false; }
    }
}
