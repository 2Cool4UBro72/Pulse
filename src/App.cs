using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

[assembly: AssemblyTitle("Pulse")]
[assembly: AssemblyDescription("Gestionnaire des tâches")]
[assembly: AssemblyProduct("Pulse")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace PulseApp
{
    public class Row : Observable
    {
        public string Key, Path; public double Cpu, Gpu, Io; public long Mem;
        public List<Proc> Procs = new List<Proc>();
        string _cpu, _mem, _gpu, _io, _badge, _pid; double _ch, _mh, _gh, _ih; Visibility _bv = Visibility.Collapsed;
        public string Display { get; set; }
        public string Exe { get; set; }
        public string Tip { get; set; }
        public ImageSource Icon { get; set; }
        public string PidText { get { return _pid; } set { Set(ref _pid, value, "PidText"); } }
        public string Badge { get { return _badge; } set { Set(ref _badge, value, "Badge"); } }
        public Visibility BadgeVis { get { return _bv; } set { Set(ref _bv, value, "BadgeVis"); } }
        public string CpuText { get { return _cpu; } set { Set(ref _cpu, value, "CpuText"); } }
        public string MemText { get { return _mem; } set { Set(ref _mem, value, "MemText"); } }
        public string GpuText { get { return _gpu; } set { Set(ref _gpu, value, "GpuText"); } }
        public string IoText { get { return _io; } set { Set(ref _io, value, "IoText"); } }
        public double CpuHeat { get { return _ch; } set { Set(ref _ch, value, "CpuHeat"); } }
        public double MemHeat { get { return _mh; } set { Set(ref _mh, value, "MemHeat"); } }
        public double GpuHeat { get { return _gh; } set { Set(ref _gh, value, "GpuHeat"); } }
        public double IoHeat { get { return _ih; } set { Set(ref _ih, value, "IoHeat"); } }

        static double Heat(double v) { return v < 0.01 ? 0 : Math.Round(0.06 + 0.36 * Math.Sqrt(Math.Min(1, v)), 2); }
        static string Pct(double v) { return v < 0.05 ? "–" : Fmt.Pct(v); }
        public void Refresh(long memTotal)
        {
            Cpu = 0; Gpu = 0; Io = 0; Mem = 0;
            foreach (var p in Procs) { Cpu += p.Cpu; Gpu += p.Gpu; Io += p.Io; Mem += p.Mem; }
            Gpu = Math.Min(100, Gpu);
            int n = Procs.Count;
            Badge = n.ToString(); BadgeVis = n > 1 ? Visibility.Visible : Visibility.Collapsed;
            PidText = n > 1 ? "" : Procs[0].Pid.ToString();
            CpuText = Pct(Cpu); GpuText = Pct(Gpu); MemText = Fmt.Bytes(Mem); IoText = Io < 100 ? "–" : Fmt.Rate(Io);
            CpuHeat = Heat(Cpu / 50); GpuHeat = Heat(Gpu / 60); MemHeat = Heat((double)Mem / memTotal / 0.2); IoHeat = Heat(Io / 5e7);
        }
    }

    public class Program
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);

        // Les tuer ferait planter Windows ou fermerait la session.
        static readonly HashSet<string> Critical = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "System", "Registry", "Secure System", "Memory Compression", "smss.exe", "csrss.exe", "wininit.exe", "winlogon.exe", "services.exe", "lsass.exe", "LsaIso.exe", "dwm.exe" };

        Window _w; Metric[] _m; Metric _cpu, _mem, _gpu, _disk, _net;
        ListBox _cards, _list; TextBox _search; Button _kill; RadioButton _tabG;
        readonly ObservableCollection<Row> _rows = new ObservableCollection<Row>();
        Dictionary<string, Row> _all = new Dictionary<string, Row>();
        Snapshot _snap; string _sort = "CPU"; bool _desc = true, _mini, _menuOpen;
        Rect _saved; WindowState _savedState; double _minW, _minH;
        volatile bool _quit; Action _confirm; IInputElement _focusBack;

        T F<T>(string n) where T : class { return (T)_w.FindName(n); }

        [STAThread]
        public static void Main()
        {
            // Mémorise ce qui est compilé au démarrage pour ouvrir plus vite les fois suivantes.
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pulse");
                Directory.CreateDirectory(dir);
                System.Runtime.ProfileOptimization.SetProfileRoot(dir);
                System.Runtime.ProfileOptimization.StartProfile("demarrage.prof");
            }
            catch (Exception) { } // simple accélération : sans elle, tout fonctionne
            var app = new Application();
            app.DispatcherUnhandledException += delegate(object s, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
            {
                MessageBox.Show(e.Exception.Message, "Pulse a rencontré une erreur", MessageBoxButton.OK, MessageBoxImage.Error);
            };
            app.Run(new Program().Build());
        }

        Window Build()
        {
            using (var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))) _w = (Window)XamlReader.Parse(r.ReadToEnd());
            using (var i = Assembly.GetExecutingAssembly().GetManifestResourceStream("Pulse.ico")) _w.Icon = BitmapFrame.Create(i, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

            double mhz = 0; string cpuName = "";
            using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                if (k != null) { mhz = Convert.ToDouble(k.GetValue("~MHz", 0)); cpuName = Convert.ToString(k.GetValue("ProcessorNameString", "")).Trim(); }

            _cpu = new Metric("Processeur", Color.FromRgb(0xC8, 0xFF, 0x4D), false) { Device = cpuName };
            _mem = new Metric("Mémoire", Color.FromRgb(0x4D, 0xD8, 0xFF), false);
            _gpu = new Metric("Carte graphique", Color.FromRgb(0xFF, 0x7A, 0xC2), false);
            _disk = new Metric("Disque", Color.FromRgb(0xFF, 0xB0, 0x3B), false) { Device = "Temps d'activité" };
            _net = new Metric("Réseau", Color.FromRgb(0x9B, 0xA6, 0xFF), true) { Unit = " o/s" };
            _m = new[] { _cpu, _mem, _gpu, _disk, _net };

            _cards = F<ListBox>("Cards"); _list = F<ListBox>("Procs"); _search = F<TextBox>("Search"); _kill = F<Button>("BKill"); _tabG = F<RadioButton>("TabG");
            _list.ItemsSource = _rows;
            _cards.SelectionChanged += delegate { if (_cards.SelectedItem != null) Accent((Metric)_cards.SelectedItem); };
            _cards.ItemsSource = _m; _cards.SelectedIndex = 0;
            F<TextBlock>("CoreLabel").Text = Environment.ProcessorCount + " cœurs logiques";

            F<Button>("BClose").Click += delegate { _w.Close(); };
            F<Button>("BMin").Click += delegate { _w.WindowState = WindowState.Minimized; };
            F<Button>("BMax").Click += delegate { _w.WindowState = _w.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; };
            F<Button>("BMini").Click += delegate { ToggleMini(); };
            var admin = F<Button>("BAdmin");
            if (new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) admin.Visibility = Visibility.Collapsed;
            admin.Click += delegate { Elevate(); };
            _w.StateChanged += delegate
            {
                bool mx = _w.WindowState == WindowState.Maximized;
                F<Grid>("Root").Margin = new Thickness(mx ? 8 : 0);
                F<Button>("BMax").Content = mx ? "\uE923" : "\uE922";
                if (_w.WindowState != WindowState.Minimized) UpdateRows(false);
            };

            _tabG.Checked += delegate { UpdateRows(true); };
            F<RadioButton>("TabD").Checked += delegate { UpdateRows(true); };
            _search.TextChanged += delegate { F<TextBlock>("Hint").Visibility = _search.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible; UpdateRows(true); };
            _list.SelectionChanged += delegate { _kill.IsEnabled = _list.SelectedItem != null; };
            _kill.Click += delegate { AskKill(); };
            foreach (Button b in F<Grid>("Heads").Children) b.Click += SortClick;
            Heads(); Menu();

            F<Button>("MNo").Click += delegate { CloseModal(false); };
            F<Button>("MYes").Click += delegate { CloseModal(true); };
            _w.PreviewKeyDown += Keys;
            _w.SourceInitialized += delegate
            {
                IntPtr h = new WindowInteropHelper(_w).Handle; int on = 1, round = 2;
                DwmSetWindowAttribute(h, 20, ref on, 4); DwmSetWindowAttribute(h, 33, ref round, 4);
            };
            _w.Closed += delegate { _quit = true; };
            _w.ContentRendered += delegate { new Thread(delegate() { Loop(mhz); }) { IsBackground = true }.Start(); };
            return _w;
        }

        void Loop(double mhz)
        {
            var s = new Sampler(mhz); var sw = Stopwatch.StartNew();
            s.Next(); Thread.Sleep(350);
            long due = sw.ElapsedMilliseconds;
            while (!_quit)
            {
                var snap = s.Next();
                try { _w.Dispatcher.Invoke(new Action(delegate { Apply(snap); })); }
                catch (OperationCanceledException) { return; }
                due = Math.Max(due + 1000, sw.ElapsedMilliseconds + 200);
                Thread.Sleep((int)(due - sw.ElapsedMilliseconds));
            }
        }

        void Accent(Metric m)
        {
            _w.Resources["Accent"] = Chart.Frozen(m.Color);
            F<Border>("Hero").DataContext = m;
            var c = m.Color;
            var g = new RadialGradientBrush(Color.FromArgb(38, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B)) { Center = new Point(0.1, 0), GradientOrigin = new Point(0.1, 0), RadiusX = 0.6, RadiusY = 1 };
            g.Freeze(); F<Border>("Glow").Background = g;
        }

        void Apply(Snapshot s)
        {
            _snap = s;
            _cpu.Value = Fmt.Num(s.Cpu, "0");
            _cpu.SetStats("Vitesse", Fmt.Num(s.Ghz, "0.00") + " GHz", "Processus", s.Procs.Count.ToString(), "Threads", Fmt.Num(s.Threads, "N0"), "Allumé depuis", Up(s.Uptime));
            _cpu.Push(s.Cpu, 0);

            double used = s.MemTotal - s.MemAvail, mp = 100 * used / Math.Max(1, s.MemTotal);
            _mem.Value = Fmt.Num(mp, "0"); _mem.Device = Fmt.Bytes(s.MemTotal) + " utilisables";
            _mem.SetStats("Utilisée", Fmt.Bytes(used), "Disponible", Fmt.Bytes(s.MemAvail), "Engagée", Fmt.Bytes(s.CommitUsed) + " / " + Fmt.Bytes(s.CommitTotal));
            _mem.Push(mp, 0);

            _gpu.Value = Fmt.Num(s.Gpu, "0"); _gpu.Device = "Moteur le plus sollicité";
            _gpu.SetStats("Mémoire dédiée", Fmt.Bytes(s.GpuDed), "Mémoire partagée", Fmt.Bytes(s.GpuShared));
            _gpu.Push(s.Gpu, 0);

            _disk.Value = Fmt.Num(s.Disk, "0");
            _disk.SetStats("Lecture", Fmt.Rate(s.DiskR), "Écriture", Fmt.Rate(s.DiskW), "Libre sur " + Path.GetPathRoot(Environment.SystemDirectory).TrimEnd('\\'), Fmt.Bytes(s.DiskFree) + " / " + Fmt.Bytes(s.DiskSize));
            _disk.Push(s.Disk, 0);

            string n, u; Fmt.Split(s.NetDown + s.NetUp, out n, out u);
            _net.Value = n; _net.Unit = " " + u + "/s"; _net.Device = s.NetName;
            _net.SetStats("Réception", Fmt.Rate(s.NetDown), "Envoi", Fmt.Rate(s.NetUp), "Reçu depuis l'ouverture", Fmt.Bytes(s.SessDown));
            _net.Push(s.NetDown, s.NetUp);

            F<CoreBars>("Cores").Update(s.Cores);
            if (_w.WindowState != WindowState.Minimized && !_mini) UpdateRows(false);
        }

        static string Up(TimeSpan t) { return t.TotalDays >= 1 ? (int)t.TotalDays + " j " + t.Hours + " h" : t.Hours + " h " + t.Minutes.ToString("00"); }

        void UpdateRows(bool reset)
        {
            if (_snap == null) return;
            bool group = _tabG.IsChecked == true;
            var next = new Dictionary<string, Row>();
            foreach (var p in _snap.Procs)
            {
                string key = group ? "g:" + (p.Path ?? p.Name).ToLowerInvariant() : p.Pid + ":" + p.Created;
                Row r;
                if (!next.TryGetValue(key, out r))
                {
                    if (!_all.TryGetValue(key, out r)) r = new Row { Key = key, Path = p.Path, Display = p.Display, Exe = p.Name, Icon = p.Icon, Tip = p.Path ?? p.Name };
                    r.Procs = new List<Proc>(); next[key] = r;
                }
                r.Procs.Add(p);
            }
            _all = next;
            string q = _search.Text.Trim();
            var want = new List<Row>();
            foreach (var r in next.Values)
            {
                r.Refresh(_snap.MemTotal);
                if (q.Length == 0 || Has(r.Display, q) || Has(r.Exe, q) || r.Procs.Any(p => p.Pid.ToString() == q)) want.Add(r);
            }
            // Ctrl maintenu ou menu ouvert : l'ordre ne bouge plus sous la souris.
            if (!reset && (_menuOpen || (_w.IsActive && (Keyboard.Modifiers & ModifierKeys.Control) != 0)))
            {
                var pos = new Dictionary<Row, int>(); for (int i = 0; i < _rows.Count; i++) pos[_rows[i]] = i;
                want = want.OrderBy(r => { int i; return pos.TryGetValue(r, out i) ? i : int.MaxValue; }).ToList();
            }
            else want.Sort(Compare);

            var sel = _list.SelectedItem as Row;
            var set = new HashSet<Row>(want);
            for (int i = _rows.Count - 1; i >= 0; i--) if (!set.Contains(_rows[i])) _rows.RemoveAt(i);
            for (int i = 0; i < want.Count; i++)
            {
                if (i < _rows.Count && _rows[i] == want[i]) continue;
                int at = _rows.IndexOf(want[i]);
                if (at < 0) _rows.Insert(i, want[i]); else _rows.Move(at, i);
            }
            if (sel != null && set.Contains(sel) && _list.SelectedItem != sel) _list.SelectedItem = sel;
            if (reset && _rows.Count > 0) _list.ScrollIntoView(_rows[0]);
            F<TextBlock>("Count").Text = want.Count + (group ? (want.Count > 1 ? " groupes" : " groupe") : " processus");
            F<TextBlock>("Empty").Visibility = want.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        static bool Has(string s, string q) { return s.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0; }

        int Compare(Row a, Row b)
        {
            int c = 0;
            switch (_sort)
            {
                case "PID": c = a.Procs[0].Pid.CompareTo(b.Procs[0].Pid); break;
                case "CPU": c = Math.Round(a.Cpu, 1).CompareTo(Math.Round(b.Cpu, 1)); break;
                case "Mémoire": c = a.Mem.CompareTo(b.Mem); break;
                case "GPU": c = Math.Round(a.Gpu, 1).CompareTo(Math.Round(b.Gpu, 1)); break;
                case "E/S": c = a.Io.CompareTo(b.Io); break;
                default: c = string.Compare(a.Display, b.Display, StringComparison.CurrentCultureIgnoreCase); break;
            }
            if (_desc) c = -c;
            if (c == 0) c = b.Mem.CompareTo(a.Mem);
            return c != 0 ? c : string.CompareOrdinal(a.Key, b.Key);
        }

        void SortClick(object o, RoutedEventArgs e)
        {
            string t = (string)((Button)o).Tag;
            if (t == _sort) _desc = !_desc; else { _sort = t; _desc = t != "Nom" && t != "PID"; }
            Heads(); UpdateRows(true);
        }
        void Heads()
        {
            foreach (Button b in F<Grid>("Heads").Children)
            {
                bool on = (string)b.Tag == _sort;
                b.Content = b.Tag + (on ? (_desc ? "  ↓" : "  ↑") : "");
                b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
                if (on) b.SetResourceReference(Control.ForegroundProperty, "Ink"); else b.ClearValue(Control.ForegroundProperty);
            }
        }

        void Menu()
        {
            var cm = new ContextMenu();
            Action<string, Action<Row>> add = delegate(string h, Action<Row> act)
            {
                var it = new MenuItem { Header = h };
                it.Click += delegate { var r = _list.SelectedItem as Row; if (r != null) act(r); };
                cm.Items.Add(it);
            };
            add("Arrêter la tâche", delegate { AskKill(); });
            add("Ouvrir l'emplacement du fichier", delegate(Row r) { Process.Start("explorer.exe", "/select,\"" + r.Path + "\""); });
            add("Copier le chemin", delegate(Row r) { try { Clipboard.SetText(r.Path); Say("Chemin copié"); } catch (COMException) { Say("Le presse-papiers est occupé, réessaie."); } });
            add("Priorité haute", delegate(Row r) { Prio(r, 0x80, "haute"); });
            add("Priorité normale", delegate(Row r) { Prio(r, 0x20, "normale"); });
            add("Priorité basse", delegate(Row r) { Prio(r, 0x4000, "basse"); });
            _list.ContextMenu = cm;
            _list.ContextMenuOpening += delegate(object s, ContextMenuEventArgs e)
            {
                var r = _list.SelectedItem as Row;
                if (r == null) { e.Handled = true; return; }
                ((MenuItem)cm.Items[1]).IsEnabled = ((MenuItem)cm.Items[2]).IsEnabled = r.Path != null;
            };
            cm.Opened += delegate { _menuOpen = true; };
            cm.Closed += delegate { _menuOpen = false; };
        }

        void Prio(Row r, uint cls, string name)
        {
            int bad = r.Procs.Count(p => Sampler.Priority(p.Pid, p.Created, cls) != 0);
            Say(bad == 0 ? "Priorité " + name + " : " + r.Display : "Accès refusé. Relance Pulse en administrateur (bouclier en haut).");
        }

        void AskKill()
        {
            var r = _list.SelectedItem as Row; if (r == null) return;
            if (Critical.Contains(r.Exe)) { Say(r.Exe + " est indispensable à Windows : l'arrêter ferait planter le PC."); return; }
            if (r.Procs.Count > 1 && r.Exe.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase)) { Say("Ce groupe contient les services de Windows. Passe en vue Détaillés pour en choisir un seul."); return; }
            var targets = r.Procs.ToList(); string name = r.Display;
            F<TextBlock>("MTitle").Text = "Arrêter " + name + " ?";
            F<TextBlock>("MText").Text = (targets.Count > 1 ? targets.Count + " processus vont être fermés de force. " : r.Exe + " (PID " + targets[0].Pid + ") va être fermé de force. ") + "Tout travail non enregistré sera perdu.";
            _confirm = delegate { Kill(targets, name); };
            _focusBack = Keyboard.FocusedElement;
            F<Grid>("Modal").Visibility = Visibility.Visible;
            _w.Dispatcher.BeginInvoke(new Action(delegate { F<Button>("MYes").Focus(); }), System.Windows.Threading.DispatcherPriority.Input);
        }

        void CloseModal(bool yes)
        {
            F<Grid>("Modal").Visibility = Visibility.Collapsed;
            var a = _confirm; _confirm = null;
            if (_focusBack != null) _focusBack.Focus();
            if (yes && a != null) a();
        }

        void Kill(List<Proc> targets, string name)
        {
            Task.Factory.StartNew(delegate
            {
                int denied = 0, other = 0;
                foreach (var p in targets) { int e = Sampler.Kill(p.Pid, p.Created); if (e == 5) denied++; else if (e != 0) other++; }
                // Un enfant peut disparaître avec son parent pendant la boucle : l'accès est alors refusé à tort.
                if (denied > 0) { Thread.Sleep(200); denied = targets.Count(p => Sampler.Kill(p.Pid, p.Created) == 5); }
                _w.Dispatcher.BeginInvoke(new Action(delegate
                {
                    Say(denied > 0 ? "Accès refusé pour " + name + ". Relance Pulse en administrateur (bouclier en haut)."
                        : other > 0 ? "Impossible d'arrêter complètement " + name + "." : name + " est arrêté.");
                }));
            });
        }

        void Say(string t)
        {
            F<TextBlock>("ToastText").Text = t;
            var a = new DoubleAnimationUsingKeyFrames();
            a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140))));
            a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(4.5))));
            a.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(4.9))));
            F<Border>("Toast").BeginAnimation(UIElement.OpacityProperty, a);
        }

        void Keys(object o, KeyEventArgs e)
        {
            if (F<Grid>("Modal").Visibility == Visibility.Visible)
            {
                if (e.Key == Key.Escape) { CloseModal(false); e.Handled = true; }
                else if (e.Key == Key.Tab || e.Key == Key.Left || e.Key == Key.Right)
                {
                    var y = F<Button>("MYes"); if (y.IsFocused) F<Button>("MNo").Focus(); else y.Focus();
                    e.Handled = true;
                }
                return;
            }
            bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
            if (ctrl && e.Key == Key.M) { ToggleMini(); e.Handled = true; }
            else if (_mini) return;
            else if (ctrl && e.Key == Key.F) { _search.Focus(); _search.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.Escape && _search.Text.Length > 0) { _search.Clear(); e.Handled = true; }
            else if (e.Key == Key.Delete && !_search.IsKeyboardFocused) { AskKill(); e.Handled = true; }
        }

        void ToggleMini()
        {
            _mini = !_mini;
            var main = F<Grid>("MainPane");
            if (_mini)
            {
                _savedState = _w.WindowState; _w.WindowState = WindowState.Normal;
                _saved = new Rect(_w.Left, _w.Top, _w.Width, _w.Height); _minW = _w.MinWidth; _minH = _w.MinHeight;
                main.Visibility = Visibility.Collapsed;
                _w.MinWidth = 280; _w.MinHeight = 200; _w.Width = 280; _w.Height = 600; _w.ResizeMode = ResizeMode.CanMinimize; _w.Topmost = true;
                _w.Left = _saved.Right - 280;
            }
            else
            {
                _w.Topmost = false; _w.ResizeMode = ResizeMode.CanResize;
                _w.Left = _saved.Left; _w.Top = _saved.Top; _w.Width = _saved.Width; _w.Height = _saved.Height;
                _w.MinWidth = _minW; _w.MinHeight = _minH;
                main.Visibility = Visibility.Visible; _w.WindowState = _savedState; UpdateRows(false);
            }
            F<Button>("BMax").Visibility = _mini ? Visibility.Collapsed : Visibility.Visible;
            var b = F<Button>("BMini"); b.Content = _mini ? "\uE740" : "\uE73F"; b.ToolTip = _mini ? "Revenir à la fenêtre complète (Ctrl+M)" : "Mode compact, toujours visible (Ctrl+M)";
        }

        void Elevate()
        {
            try { Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location) { Verb = "runas", UseShellExecute = true }); _w.Close(); }
            catch (Win32Exception) { Say("Élévation annulée."); }
        }
    }
}
