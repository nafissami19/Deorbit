// The planet: one small square that the graphics card repaints at the screen's own speed. Nothing else moves,
// so the rest of the window is never redrawn for it. Drag it to turn it; double-click for another planet.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;

namespace Deorbit
{
    public class World
    {
        public string Map; public Color Top, Bottom, Accent, Glow; public bool Sun, Rings;
        public double Roll, Pitch, Spin = 0.09, Start = 0.5, Scale = 1;

        static World W(string map, string top, string bottom, string accent, string glow, double roll, double pitch)
        {
            return new World { Map = map, Top = C(top), Bottom = C(bottom), Accent = C(accent), Glow = C(glow), Roll = roll, Pitch = pitch };
        }
        public static Color C(string s) { return (Color)ColorConverter.ConvertFromString(s); }

        /// <summary>In side bar order, which is also the order of the pictures in rail.png.</summary>
        public static readonly World[] All = {
            W("earth", "#0E2242", "#070C17", "#9CCBFF", "#5B9DFF", -0.30, 0.32), W("sun", "#341A08", "#120903", "#FFC273", "#FF8A2B", 0.1, 0.1),
            W("jupiter", "#2E1D13", "#110B07", "#F3BF93", "#E0A070", -0.10, 0.08), W("saturn", "#2B2415", "#100D07", "#EFD79C", "#E3C68A", -0.40, 0.36),
            W("neptune", "#12214F", "#070B1C", "#A3B8FF", "#5C80FF", 0.40, 0.2), W("mars", "#37170F", "#140806", "#FFAA8A", "#FF8F62", -0.38, 0.2),
            W("uranus", "#0D2F35", "#051214", "#9FEAE6", "#7FE3E0", 1.20, 0.2), W("venus", "#2E1D27", "#120B0F", "#F7CDA6", "#F2B98A", 0.1, 0.1),
            W("moon", "#20252E", "#0C0E12", "#CBD6E6", "#8E9BB0", 0.0, 0.1) };
        static World()
        {
            All[1].Sun = true; All[3].Rings = true; All[3].Scale = 0.52; All[8].Start = 0.46;
            // Begin above the part of the world this PC's clock is set to.
            All[0].Start = ((TimeZoneInfo.Local.BaseUtcOffset.TotalHours * 15 + 180) / 360 + 1) % 1;
        }
    }

    public class PlanetEffect : ShaderEffect
    {
        static readonly DependencyProperty[] Consts = Enumerable.Range(0, 5).Select(i => DependencyProperty.Register("C" + i, typeof(Point4D), typeof(PlanetEffect),
            new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(i)))).ToArray();
        static readonly DependencyProperty[] Maps = Enumerable.Range(1, 2).Select(i => RegisterPixelShaderSamplerProperty("S" + i, typeof(PlanetEffect), i, SamplingMode.Bilinear)).ToArray();
        public PlanetEffect(Stream code)
        {
            PixelShader p = new PixelShader(); p.SetStreamSource(code); PixelShader = p;
            foreach (DependencyProperty d in Consts.Concat(Maps)) UpdateShaderValue(d);
        }
        public void Set(int i, double a, double b, double c, double d) { SetValue(Consts[i], new Point4D(a, b, c, d)); }
        public void Map(int i, BitmapSource b) { ImageBrush br = new ImageBrush(b); br.Freeze(); SetValue(Maps[i - 1], br); }
    }

    /// <summary>A turn in space, planet to screen.</summary>
    public struct Turn
    {
        public double A, B, C, D, E, F, G, H, I;
        public static Turn About(int axis, double angle)
        {
            double c = Math.Cos(angle), s = Math.Sin(angle);
            if (axis == 0) return new Turn { A = 1, E = c, F = -s, H = s, I = c };
            if (axis == 1) return new Turn { A = c, C = s, E = 1, G = -s, I = c };
            return new Turn { A = c, B = -s, D = s, E = c, I = 1 };
        }
        public static Turn operator *(Turn x, Turn y)
        {
            return new Turn { A = x.A * y.A + x.B * y.D + x.C * y.G, B = x.A * y.B + x.B * y.E + x.C * y.H, C = x.A * y.C + x.B * y.F + x.C * y.I,
                D = x.D * y.A + x.E * y.D + x.F * y.G, E = x.D * y.B + x.E * y.E + x.F * y.H, F = x.D * y.C + x.E * y.F + x.F * y.I,
                G = x.G * y.A + x.H * y.D + x.I * y.G, H = x.G * y.B + x.H * y.E + x.I * y.H, I = x.G * y.C + x.H * y.F + x.I * y.I };
        }
        /// <summary>Removes the rounding errors that build up over thousands of small turns.</summary>
        public Turn Clean()
        {
            Turn t = this; double l = Math.Sqrt(t.A * t.A + t.D * t.D + t.G * t.G); t.A /= l; t.D /= l; t.G /= l;
            double k = t.A * t.B + t.D * t.E + t.G * t.H; t.B -= k * t.A; t.E -= k * t.D; t.H -= k * t.G;
            l = Math.Sqrt(t.B * t.B + t.E * t.E + t.H * t.H); t.B /= l; t.E /= l; t.H /= l;
            t.C = t.D * t.H - t.G * t.E; t.F = t.G * t.B - t.A * t.H; t.I = t.A * t.E - t.D * t.B; return t;
        }
    }

    public class Scene : Grid
    {
        const double Room = 1.24;                 // the square is this much bigger than the planet, for glow and rings
        public static bool ForceSoft;             // Deorbit.exe --soft: pretend there is no capable graphics card
        readonly bool gpu = !ForceSoft && (RenderCapability.Tier >> 16) >= 2 && RenderCapability.IsPixelShaderVersionSupported(3, 0);
        readonly bool calm = !SystemParameters.ClientAreaAnimation;   // Windows setting: show animations off
        readonly PlanetEffect fx; readonly Image flat = new Image(); readonly FrameworkElement ball; readonly Overlay over; readonly Stars stars = new Stars();
        World now; BitmapSource big, small; Turn at; double x, y, r, pop = 1, spin = 1, awake, scale = 1;
        double wx, wy; bool drag, moved; Point grab, seen; TimeSpan last; bool hooked; int count;

        public bool Scanning; public double Progress = -1, Junk;
        public event Action<double> Frame;
        public event Action Swap;                 // double-click on the planet
        public FrameworkElement Ball { get { return ball; } }

        public Scene()
        {
            if (gpu)
            {
                using (Stream s = Res("Planet.ps")) fx = new PlanetEffect(s);
                fx.Map(2, Picture("ring.png", 0));
                ball = new Rectangle { Fill = Brushes.Black, Effect = fx };
            }
            else ball = flat;
            ball.HorizontalAlignment = HorizontalAlignment.Left; ball.VerticalAlignment = VerticalAlignment.Top; ball.Cursor = Cursors.SizeAll;
            ball.ToolTip = "Drag to turn. Double-click for another planet."; ToolTipService.SetInitialShowDelay(ball, 900);
            over = new Overlay(this) { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
            Children.Add(stars); Children.Add(ball); Children.Add(over);

            ball.MouseLeftButtonDown += (s, e) => { if (Grab(e.GetPosition(this), e.ClickCount)) { ball.CaptureMouse(); e.Handled = true; } };
            ball.MouseMove += (s, e) => MoveTo(e.GetPosition(this));
            ball.MouseLeftButtonUp += (s, e) => { Release(); ball.ReleaseMouseCapture(); };
            ball.LostMouseCapture += (s, e) => Release();
            Unloaded += (s, e) => { if (hooked) { CompositionTarget.Rendering -= OnFrame; hooked = false; } };
        }

        /// <summary>Takes hold of the planet; true when the point is on it.</summary>
        public bool Grab(Point p, int clicks)
        {
            if ((p - new Point(x, y)).Length > r * 1.1) return false;
            if (clicks == 2) { if (Swap != null) Swap(); return false; }
            drag = true; moved = false; grab = seen = p; wx = wy = 0; Wake(); return true;
        }
        public void MoveTo(Point p) { if (drag) { seen = p; moved = true; } }
        public void Release() { drag = false; }

        public static Stream Res(string n) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(n); }
        public static BitmapSource Picture(string n, int width)
        {
            using (Stream s = Res(n))
            {
                BitmapImage b = new BitmapImage();
                b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.StreamSource = s; if (width > 0) b.DecodePixelWidth = width; b.EndInit(); b.Freeze();
                return b;
            }
        }

        public void Go(World w)
        {
            if (w == now) return;
            now = w; scale = w.Scale; wx = wy = 0;
            // Two sizes: a big map squeezed onto a small planet would flicker while it turns.
            big = Picture(w.Map + ".jpg", 0); small = Picture(w.Map + ".jpg", 320);
            at = Turn.About(2, w.Roll) * Turn.About(0, w.Pitch) * Turn.About(1, -(w.Start - 0.5) * 2 * Math.PI);
            over.Reset(w); Pop(); UseMap();
        }
        void UseMap() { if (fx != null && now != null) fx.Map(1, r * scale < 90 ? small : big); }
        void Pop() { pop = calm ? 1 : 0.86; Wake(); Draw(); }

        public void Place(double cx, double cy, double radius)
        {
            if (cx == x && cy == y && radius == r) return;
            bool jump = Math.Abs(radius - r) > 20; x = cx; y = cy; r = radius;
            double side = Math.Round(2 * r * Room); ball.Width = ball.Height = side; ball.Margin = new Thickness(Math.Round(x - side / 2), Math.Round(y - side / 2), 0, 0);
            double o = Math.Round(r * 3.3); over.Width = over.Height = o; over.Margin = new Thickness(Math.Round(x - o / 2), Math.Round(y - o / 2), 0, 0);
            UseMap(); if (jump) Pop(); else { Wake(); Draw(); }
        }
        public void Pulse() { over.Wave = calm ? 0 : 1; Wake(); }

        // ---- Clock: every screen refresh while there is something to show, nothing at all otherwise --------------------

        bool active = true, visible = true;
        public void SetState(bool isActive, bool isVisible) { active = isActive; visible = isVisible; Wake(); }
        /// <summary>Keeps frames coming for a moment, for a number that is still counting.</summary>
        public void StayAwake(double seconds) { awake = Math.Max(awake, seconds); Wake(); }
        bool Needed { get { return visible && now != null && ((active && !calm) || Scanning || drag || awake > 0 || pop < 1 || over.Wave > 0 || Math.Abs(wx) + Math.Abs(wy) > 0.02); } }
        void Wake()
        {
            bool on = Needed; if (on == hooked) return;
            hooked = on; last = TimeSpan.Zero;
            if (on) CompositionTarget.Rendering += OnFrame; else CompositionTarget.Rendering -= OnFrame;
        }

        void OnFrame(object s, EventArgs e)
        {
            TimeSpan t = ((RenderingEventArgs)e).RenderingTime;
            if (t == last) return;                                     // WPF can call twice for one screen refresh
            double dt = last == TimeSpan.Zero ? 0.01 : Math.Min(0.05, (t - last).TotalSeconds); last = t;
            if (drag)
            {
                if (moved)
                {
                    double k = 1 / Math.Max(20, r * scale), dx = (seen.X - grab.X) * k, dy = (seen.Y - grab.Y) * k; grab = seen; moved = false;
                    at = Turn.About(0, dy) * Turn.About(1, dx) * at;
                    wx += (dy / dt - wx) * 0.35; wy += (dx / dt - wy) * 0.35;
                }
                else { wx *= 0.8; wy *= 0.8; }
            }
            else
            {
                if (Math.Abs(wx) + Math.Abs(wy) > 0.02)
                {
                    at = Turn.About(0, wx * dt) * Turn.About(1, wy * dt) * at;
                    double f = Math.Exp(-dt * 1.8); wx *= f; wy *= f;
                }
                spin += ((Scanning ? 9 : 1) - spin) * (1 - Math.Exp(-dt * 3));
                if (!calm) at = at * Turn.About(1, now.Spin * spin * dt);
            }
            if (++count % 200 == 0) at = at.Clean();
            if (pop < 1) { pop += (1 - pop) * (1 - Math.Exp(-dt * 13)); if (pop > 0.998) pop = 1; }
            if (awake > 0) awake -= dt;
            Draw();
            if (over.Step(dt)) over.InvalidateVisual();
            if (Frame != null) Frame(dt);
            Wake();
        }

        void Draw()
        {
            if (now == null || r < 1) return;
            double rad = r * scale * pop, a = Math.Min(1, (pop - 0.84) / 0.1);
            if (fx != null)
            {
                fx.Set(0, ball.Width, rad, now.Sun ? 1 : 0, now.Rings ? 1 : 0);
                fx.Set(1, at.A, at.D, at.G, 0); fx.Set(2, at.B, at.E, at.H, 0); fx.Set(3, at.C, at.F, at.I, 0);
                fx.Set(4, now.Glow.R / 255.0, now.Glow.G / 255.0, now.Glow.B / 255.0, a);
            }
            else DrawSoft();
        }

        // Without a capable graphics card: the same ball, worked out on the processor at a small size.
        WriteableBitmap soft; byte[] map, dots; int mw, mh; BitmapSource mapOf; const int N = 200;
        void DrawSoft()
        {
            if (mapOf != small)
            {
                FormatConvertedBitmap f = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
                mw = f.PixelWidth; mh = f.PixelHeight; map = new byte[mw * mh * 4]; f.CopyPixels(map, mw * 4, 0); mapOf = small;
            }
            if (soft == null) { soft = new WriteableBitmap(N, N, 96, 96, PixelFormats.Pbgra32, null); dots = new byte[N * N * 4]; flat.Source = soft; }
            double half = Room / (scale * pop);
            for (int py = 0; py < N; py++) for (int px = 0; px < N; px++)
            {
                int i = (py * N + px) * 4; double u = ((px + 0.5) / N * 2 - 1) * half, v = (1 - (py + 0.5) / N * 2) * half, q = u * u + v * v;
                if (q >= 1) { dots[i] = dots[i + 1] = dots[i + 2] = dots[i + 3] = 0; continue; }
                double z = Math.Sqrt(1 - q), a = at.A * u + at.D * v + at.G * z, b = at.B * u + at.E * v + at.H * z, c = at.C * u + at.F * v + at.I * z;
                int mx = (int)((Math.Atan2(a, c) / (2 * Math.PI) + 0.5) * mw) % mw, my = Math.Min(mh - 1, (int)((0.5 - Math.Asin(Math.Max(-1, Math.Min(1, b))) / Math.PI) * mh)), k = (my * mw + mx) * 4;
                double lit = now.Sun ? 0.72 + 0.45 * z : 0.07 + 1.12 * Math.Max(0, Math.Min(1, (u * -0.5 + v * 0.42 + z * 0.757) * 0.92 + 0.1)), al = Math.Min(1, (1 - Math.Sqrt(q)) * N / 2 / half);
                for (int n = 0; n < 3; n++) dots[i + n] = (byte)(Math.Min(255, map[k + n] * lit) * al);
                dots[i + 3] = (byte)(255 * al);
            }
            soft.WritePixels(new Int32Rect(0, 0, N, N), dots, N * 4, 0);
        }

        /// <summary>Painted once per window size and then left alone.</summary>
        class Stars : FrameworkElement
        {
            public Stars() { IsHitTestVisible = false; }
            protected override void OnRender(DrawingContext dc)
            {
                Random rnd = new Random(5); SolidColorBrush[] b = Enumerable.Range(0, 4).Select(i => { SolidColorBrush x = new SolidColorBrush(Color.FromArgb((byte)(35 + i * 35), 235, 242, 255)); x.Freeze(); return x; }).ToArray();
                for (int i = 0; i < 130; i++) { double s = rnd.NextDouble() < 0.8 ? 1 : 2; dc.DrawRectangle(b[rnd.Next(4)], null, new Rect(Math.Floor(rnd.NextDouble() * ActualWidth), Math.Floor(rnd.NextDouble() * ActualHeight), s, s)); }
            }
        }

        /// <summary>The progress ring and, on the Clean page, a few pieces of junk in orbit.</summary>
        class Overlay : FrameworkElement
        {
            class Piece { public double A, Rad, Speed, Tilt, Lean, Size, Fall = -1; }
            readonly Scene s; readonly List<Piece> junk = new List<Piece>(); readonly Random rnd = new Random(7);
            Brush speck, hot; Pen arc, track; double shown, turn, done; bool blank = true; public double Wave;
            public Overlay(Scene scene) { s = scene; speck = Solid(World.C("#DCE6F4")); hot = Solid(World.C("#FFB45E")); }
            static Brush Solid(Color c) { SolidColorBrush b = new SolidColorBrush(c); b.Freeze(); return b; }
            public void Reset(World w)
            {
                junk.Clear();
                arc = new Pen(Solid(w.Accent), 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; arc.Freeze();
                track = new Pen(Solid(Color.FromArgb(40, w.Accent.R, w.Accent.G, w.Accent.B)), 2); track.Freeze();
            }
            /// <summary>Returns false when there is nothing to paint, so an idle page paints only the planet.</summary>
            public bool Step(double dt)
            {
                int have = 0; foreach (Piece p in junk) if (p.Fall < 0) have++;
                int want = (int)s.Junk;
                for (; have < want; have++) junk.Add(new Piece { A = rnd.NextDouble() * 6.283, Rad = 1.12 + rnd.NextDouble() * 0.45, Speed = 0.25 + rnd.NextDouble() * 0.3, Tilt = 1.05 + (rnd.NextDouble() - 0.5) * 1.4, Lean = (rnd.NextDouble() - 0.5) * 2.4, Size = 2 + rnd.NextDouble() * 1.8 });
                for (int i = 0; i < junk.Count; i++)
                {
                    Piece p = junk[i];
                    if (p.Fall < 0 && have > want) { p.Fall = 0; have--; }
                    if (p.Fall >= 0) p.Fall += dt * 1.6;
                    p.A += p.Speed * dt * (p.Fall > 0 ? 1 + p.Fall * 5 : 1);
                }
                junk.RemoveAll(p => p.Fall >= 1);
                shown = Math.Max(0, Math.Min(1, shown + (s.Scanning ? dt : -dt) * 6)); turn += dt * 3.2;
                done = s.Progress < 0 ? 0 : done + (s.Progress - done) * (1 - Math.Exp(-dt * 8));
                Wave = Math.Max(0, Wave - dt * 1.3);
                bool empty = junk.Count == 0 && shown == 0 && Wave == 0, paint = !(empty && blank); blank = empty; return paint;
            }
            protected override void OnRender(DrawingContext dc)
            {
                if (s.now == null || blank) return;
                double c = ActualWidth / 2, r = s.r * s.scale;
                foreach (Piece p in junk)
                {
                    double f = Math.Max(0, p.Fall), rad = p.Rad + (0.97 - p.Rad) * f * f, x = Math.Cos(p.A) * rad, z = Math.Sin(p.A) * rad, y = z * Math.Cos(p.Tilt); z *= Math.Sin(p.Tilt);
                    double cl = Math.Cos(p.Lean), sl = Math.Sin(p.Lean), sx = x * cl - y * sl, sy = x * sl + y * cl;
                    if (z < 0 && sx * sx + sy * sy < 1) continue;
                    double q = p.Size * (1 + 0.25 * z); dc.DrawRectangle(p.Fall > 0.2 ? hot : speck, null, new Rect(c + sx * r - q / 2, c - sy * r - q / 2, q, q));
                }
                double k = s.r * 1.17;
                if (Wave > 0) { dc.PushOpacity(Wave); double w = s.r * (1.05 + (1 - Wave) * 0.55); dc.DrawEllipse(null, arc, new Point(c, c), w, w); dc.Pop(); }
                if (shown <= 0) return;
                dc.PushOpacity(shown); dc.DrawEllipse(null, track, new Point(c, c), k, k);
                double from = s.Progress >= 0 ? -Math.PI / 2 : turn, sweep = s.Progress >= 0 ? Math.Max(0.02, Math.Min(0.999, done)) * 2 * Math.PI : 1.3;
                StreamGeometry g = new StreamGeometry();
                using (StreamGeometryContext o = g.Open())
                {
                    o.BeginFigure(new Point(c + Math.Cos(from) * k, c + Math.Sin(from) * k), false, false);
                    o.ArcTo(new Point(c + Math.Cos(from + sweep) * k, c + Math.Sin(from + sweep) * k), new Size(k, k), 0, sweep > Math.PI, SweepDirection.Clockwise, true, false);
                }
                g.Freeze(); dc.DrawGeometry(null, arc, g); dc.Pop();
            }
        }
    }
}
