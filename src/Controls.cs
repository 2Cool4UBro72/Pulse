using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PulseApp
{
    public class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected void Set<T>(ref T field, T value, string name)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            var h = PropertyChanged; if (h != null) h(this, new PropertyChangedEventArgs(name));
        }
    }

    public static class Fmt
    {
        static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        static readonly string[] Units = { "o", "Ko", "Mo", "Go", "To" };
        public static void Split(double b, out string num, out string unit)
        {
            int i = 0; while (b >= 1000 && i < 4) { b /= 1024; i++; }
            num = b.ToString(i == 0 || b >= 100 ? "0" : "0.0", Fr); unit = Units[i];
        }
        public static string Bytes(double b) { string n, u; Split(b, out n, out u); return n + "\u00A0" + u; }
        public static string Rate(double b) { return Bytes(b) + "/s"; }
        public static string Pct(double v) { return v.ToString(v < 9.95 ? "0.0" : "0", Fr) + "\u00A0%"; }
        public static string Num(double v, string f) { return v.ToString(f, Fr); }
    }

    public class Metric : Observable
    {
        public const int Samples = 62;
        public string Name { get; private set; }
        public Color Color { get; private set; }
        public bool IsRate { get; private set; }
        public readonly List<double> History = new List<double>();
        public readonly List<double> Second = new List<double>();
        public event Action Updated;
        public int Count; // mesures réelles : rien n'est tracé avant l'ouverture
        string _value = "0", _unit = " %", _device = "";
        List<KeyValuePair<string, string>> _stats;
        public string Value { get { return _value; } set { Set(ref _value, value, "Value"); } }
        public string Unit { get { return _unit; } set { Set(ref _unit, value, "Unit"); } }
        public string Device { get { return _device; } set { Set(ref _device, value, "Device"); } }
        public List<KeyValuePair<string, string>> Stats { get { return _stats; } set { Set(ref _stats, value, "Stats"); } }

        public Metric(string name, Color c, bool rate)
        {
            Name = name; Color = c; IsRate = rate;
            for (int i = 0; i < Samples; i++) { History.Add(0); if (rate) Second.Add(0); }
        }
        public void Push(double v, double v2)
        {
            History.Add(v); History.RemoveAt(0); Count = Math.Min(Samples, Count + 1);
            if (IsRate) { Second.Add(v2); Second.RemoveAt(0); }
            if (Updated != null) Updated();
        }
        public void SetStats(params string[] kv)
        {
            var l = new List<KeyValuePair<string, string>>();
            for (int i = 0; i < kv.Length; i += 2) l.Add(new KeyValuePair<string, string>(kv[i], kv[i + 1]));
            Stats = l;
        }
        public double Max()
        {
            if (!IsRate) return 100;
            double m = 100 * 1024;
            foreach (double v in History) m = Math.Max(m, v);
            foreach (double v in Second) m = Math.Max(m, v);
            double p = 1024; // plafond « rond » : 1, 2 ou 5 × 10^n Ko ou Mo
            while (p * 1024 <= m) p *= 1024;
            double r = m / p, d = 1;
            while (d * 10 < r) d *= 10;
            double nice = r <= d ? d : r <= 2 * d ? 2 * d : r <= 5 * d ? 5 * d : 10 * d;
            return nice * p;
        }
    }

    public class Chart : FrameworkElement
    {
        public static readonly DependencyProperty SourceProperty = DependencyProperty.Register("Source", typeof(object), typeof(Chart), new PropertyMetadata(null, OnSource));
        public object Source { get { return GetValue(SourceProperty); } set { SetValue(SourceProperty, value); } }
        public bool Big { get; set; }

        readonly DrawingVisual _plot = new DrawingVisual();
        readonly TranslateTransform _slide = new TranslateTransform();
        static readonly Typeface Face = new Typeface("Bahnschrift, Segoe UI");
        static readonly Brush LabelBrush = Frozen(Color.FromRgb(0x8F, 0x98, 0xA8));
        static readonly Pen GridPen = FrozenPen(Color.FromRgb(0x22, 0x27, 0x31), 1);

        public Chart() { ClipToBounds = true; _plot.Transform = _slide; AddVisualChild(_plot); }
        protected override int VisualChildrenCount { get { return 1; } }
        protected override Visual GetVisualChild(int index) { return _plot; }

        public static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        static Pen FrozenPen(Color c, double w)
        {
            var p = new Pen(Frozen(c), w) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            p.Freeze(); return p;
        }
        static Color A(Color c, byte a) { return Color.FromArgb(a, c.R, c.G, c.B); }

        static void OnSource(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var c = (Chart)d; var o = e.OldValue as Metric; var n = e.NewValue as Metric;
            if (o != null) o.Updated -= c.Tick;
            if (n != null) n.Updated += c.Tick;
            c._slide.BeginAnimation(TranslateTransform.XProperty, null);
            c.InvalidateVisual(); c.Draw();
        }
        protected override void OnRenderSizeChanged(SizeChangedInfo i) { base.OnRenderSizeChanged(i); Draw(); }

        double Step { get { return ActualWidth / (Metric.Samples - 2); } }

        void Tick()
        {
            if (!IsVisible) return;
            Draw();
            if (!Big) return;
            InvalidateVisual();
            if (!SystemParameters.ClientAreaAnimation) return;
            var a = new DoubleAnimation(Step, 0, TimeSpan.FromSeconds(1));
            Timeline.SetDesiredFrameRate(a, 30);
            _slide.BeginAnimation(TranslateTransform.XProperty, a);
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            var m = Source as Metric;
            if (!Big || m == null || ActualHeight < 40) return;
            double max = m.Max();
            for (int i = 0; i <= 2; i++)
            {
                double y = Math.Round(Y(max * (2 - i) / 2, max)) + 0.5;
                dc.DrawLine(GridPen, new Point(24, y), new Point(ActualWidth - 24, y));
                string t = m.IsRate ? (i == 2 ? "0" : Fmt.Rate(max * (2 - i) / 2)) : (100 - 50 * i) + "\u00A0%";
                if (i < 2) Label(dc, t, 24, y + 4, false);
            }
            double by = ActualHeight - 15;
            Label(dc, "il y a 60 s", 24, by, false);
            if (m.IsRate) Label(dc, "trait épais : réception    trait fin : envoi", ActualWidth / 2 - 110, by, false);
            Label(dc, "maintenant", ActualWidth - 24, by, true);
        }

        void Label(DrawingContext dc, string s, double x, double y, bool right)
        {
#pragma warning disable 618
            var f = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 11.5, LabelBrush);
#pragma warning restore 618
            dc.DrawText(f, new Point(right ? x - f.Width : x, y));
        }

        double Y(double v, double max)
        {
            double top = Big ? 6 : 3, bot = ActualHeight - (Big ? 20 : 3);
            return bot - Math.Min(1, v / max) * (bot - top);
        }

        StreamGeometry Geo(List<double> h, int from, double max, bool fill)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                double st = Step, x = -st, x0 = x + st * from;
                var p = new Point(x0, Y(h[from], max));
                if (fill) { c.BeginFigure(new Point(x0, Y(0, max)), true, true); c.LineTo(p, false, false); }
                else c.BeginFigure(p, false, false);
                for (int i = from + 1; i < h.Count; i++)
                {
                    var q = new Point(x + st * i, Y(h[i], max)); double mx = (p.X + q.X) / 2;
                    c.BezierTo(new Point(mx, p.Y), new Point(mx, q.Y), q, true, true);
                    p = q;
                }
                if (fill) c.LineTo(new Point(p.X, Y(0, max)), false, false);
            }
            g.Freeze(); return g;
        }

        void Draw()
        {
            var m = Source as Metric;
            using (var dc = _plot.RenderOpen())
            {
                if (m == null || m.Count < 2 || ActualWidth < 4 || ActualHeight < 8) return;
                double max = m.Max(); int from = Metric.Samples - m.Count;
                var area = new LinearGradientBrush(A(m.Color, (byte)(Big ? 105 : 70)), A(m.Color, 0), 90) { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0), EndPoint = new Point(0, Y(0, max)) };
                area.Freeze();
                dc.DrawGeometry(area, null, Geo(m.History, from, max, true));
                var line = Geo(m.History, from, max, false);
                if (Big)
                {
                    dc.DrawGeometry(null, FrozenPen(A(m.Color, 22), 11), line);
                    dc.DrawGeometry(null, FrozenPen(A(m.Color, 48), 6), line);
                }
                if (m.IsRate) dc.DrawGeometry(null, FrozenPen(Color.FromArgb(200, 255, 255, 255), Big ? 1.2 : 0.8), Geo(m.Second, from, max, false));
                dc.DrawGeometry(null, FrozenPen(m.Color, Big ? 2.4 : 1.6), line);
            }
        }
    }

    /// Vumètre : une colonne de segments par cœur logique.
    public class CoreBars : FrameworkElement
    {
        double[] _v = new double[0];
        static readonly Brush Off = Chart.Frozen(Color.FromRgb(0x1B, 0x20, 0x29));
        static readonly Brush Lo = Chart.Frozen(Color.FromRgb(0xC8, 0xFF, 0x4D)), Mid = Chart.Frozen(Color.FromRgb(0xFF, 0xB0, 0x3B)), Hi = Chart.Frozen(Color.FromRgb(0xFF, 0x5A, 0x52));
        public void Update(double[] v) { _v = v; InvalidateVisual(); }
        protected override void OnRender(DrawingContext dc)
        {
            int n = _v.Length; if (n == 0 || ActualHeight < 10) return;
            double gap = n > 24 ? 1.5 : 4, w = (ActualWidth - gap * (n - 1)) / n; if (w <= 0) return;
            int seg = Math.Max(4, (int)(ActualHeight / 8)); double sh = ActualHeight / seg;
            for (int i = 0; i < n; i++)
            {
                int on = (int)Math.Round(_v[i] / 100 * seg);
                if (on == 0 && _v[i] > 0.5) on = 1;
                for (int k = 0; k < seg; k++)
                {
                    double f = (double)k / seg;
                    Brush b = k >= on ? Off : f < 0.65 ? Lo : f < 0.87 ? Mid : Hi;
                    dc.DrawRoundedRectangle(b, null, new Rect(i * (w + gap), ActualHeight - (k + 1) * sh, w, Math.Max(1, sh - 3)), 1.5, 1.5);
                }
            }
        }
    }
}
