// The flyout: a tank of liquid for the selected device, and a list of rings when there are more.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace PowerGlance
{
    internal sealed class Theme
    {
        public bool IsDark;
        public Color Panel, Text, Muted, Hover, Track;

        public static readonly Theme Dark = new Theme { IsDark = true, Panel = ChargeColors.Rgb(0x1B1E22), Text = ChargeColors.Rgb(0xF5F7F8), Muted = ChargeColors.Rgb(0xB4BDC5), Hover = Color.FromArgb(24, 255, 255, 255), Track = Color.FromArgb(38, 255, 255, 255) };
        public static readonly Theme Light = new Theme { IsDark = false, Panel = ChargeColors.Rgb(0xF6F8F9), Text = ChargeColors.Rgb(0x14191D), Muted = ChargeColors.Rgb(0x505B64), Hover = Color.FromArgb(16, 0, 0, 0), Track = Color.FromArgb(30, 0, 0, 0) };

        private static object Setting(string name)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                return k == null ? null : k.GetValue(name);
        }

        public static Theme Current() { return Equals(Setting("AppsUseLightTheme"), 0) ? Dark : Light; }
        public static bool Transparency { get { return !Equals(Setting("EnableTransparency"), 0) && !SystemParameters.HighContrast; } }
    }

    /// <summary>Windows 11 window effects. Older versions ignore them and keep the solid colours.</summary>
    internal static class Glass
    {
        [StructLayout(LayoutKind.Sequential)] private struct Margins { public int L, R, T, B; }
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr h, int attribute, ref int value, int size);
        [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref Margins m);

        private static bool Set(IntPtr h, int attribute, int value) { return DwmSetWindowAttribute(h, attribute, ref value, 4) == 0; }

        public static void Round(IntPtr h, bool dark) { Set(h, 20, dark ? 1 : 0); Set(h, 33, 2); }

        /// <summary>Hides a window from the screen while it still draws.</summary>
        public static void Cloak(IntPtr h, bool on) { Set(h, 13, on ? 1 : 0); }

        /// <summary>Turns on the blurred acrylic backdrop; false when this Windows does not have it.</summary>
        public static bool Acrylic(IntPtr h)
        {
            var m = new Margins { L = -1, R = -1, T = -1, B = -1 };
            return DwmExtendFrameIntoClientArea(h, ref m) == 0 && Set(h, 38, 3);
        }
    }

    internal sealed class Flyout : Window
    {
        private const double PanelWidth = 360, TankHeight = 208, Gap = 12;
        private static readonly FontFamily Face = new FontFamily("Segoe UI Variable Text, Segoe UI");
        private static readonly FontFamily Display = new FontFamily("Segoe UI Variable Display, Segoe UI");

        private readonly Store store;
        private readonly IntPtr handle;
        private Theme theme = Theme.Dark;
        private string selectedId;
        private bool scanning, opening;
        private int framesToReveal;
        private DateTime? fixedNow;

        // Parts that are updated in place while the panel is open.
        private LiquidView tank;
        private StackPanel title, list;
        private TextBlock number, percentSign, trend, status;
        private RotateTransform spin;

        public DateTime HiddenAt = DateTime.MinValue;
        public event Action RefreshRequested = delegate { };
        public event Action MenuRequested = delegate { };
        public event Action DeviceChanged = delegate { };
        public Func<bool> KeepOpen = delegate { return false; };

        public Flyout(Store store)
        {
            this.store = store;
            Title = "PowerGlance";
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true;
            Width = PanelWidth; SizeToContent = SizeToContent.Height; FontFamily = Face; UseLayoutRounding = true;
            Background = Brushes.Transparent;

            SizeChanged += delegate { Place(); };
            Deactivated += delegate { if (!KeepOpen()) HideNow(); };
            KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape) HideNow(); };
            handle = new WindowInteropHelper(this).EnsureHandle();
            HwndSource source = HwndSource.FromHwnd(handle);
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
            source.AddHook(Hook);
        }

        private IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x0219) DeviceChanged(); // WM_DEVICECHANGE
            return IntPtr.Zero;
        }

        public void ShowNow()
        {
            theme = Theme.Current();
            selectedId = null; // start with the device that needs charging first
            Glass.Round(handle, theme.IsDark);
            bool glass = Theme.Transparency && Glass.Acrylic(handle);
            opening = true;
            Content = Skeleton(glass);
            Rebuild();
            opening = false;
            // Keep the window cloaked until its first frame is drawn, otherwise the bare backdrop flashes.
            if (!IsVisible) { Glass.Cloak(handle, true); framesToReveal = 3; CompositionTarget.Rendering += Reveal; }
            Show(); Place(); Activate();
        }

        private void Reveal(object sender, EventArgs e)
        {
            if (--framesToReveal > 0) return;
            CompositionTarget.Rendering -= Reveal;
            Glass.Cloak(handle, false);
        }

        public void HideNow()
        {
            if (!IsVisible) return;
            HiddenAt = DateTime.Now;
            Hide();
            Content = null; tank = null; // stops the animation
        }

        private void Place()
        {
            Rect area = SystemParameters.WorkArea;
            Left = area.Right - Width - Gap; Top = area.Bottom - ActualHeight - Gap;
        }

        public void SetScanning(bool value)
        {
            scanning = value;
            if (tank == null) return;
            if (value && SystemParameters.ClientAreaAnimation)
                spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(700)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
            Rebuild();
        }

        /// <summary>A finished, motionless panel for previews.</summary>
        public FrameworkElement Preview(Theme t, string select, DateTime now)
        {
            theme = t; selectedId = select; fixedNow = now;
            FrameworkElement root = Skeleton(false);
            Rebuild();
            tank.Settle();
            return root;
        }

        // ---------------------------------------------------------------- layout

        private FrameworkElement Skeleton(bool glass)
        {
            tank = new LiquidView { IsHitTestVisible = false }; // the whole area stirs it, text included
            title = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(20, 18, 92, 0) };
            number = new TextBlock { FontFamily = Display, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
            percentSign = new TextBlock { Text = "%", FontFamily = Display, FontSize = 30, FontWeight = FontWeights.SemiBold, Foreground = B(Color.FromArgb(215, 255, 255, 255)), Margin = new Thickness(4, 0, 0, 15), VerticalAlignment = VerticalAlignment.Bottom };
            var level = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(18, 0, 0, 4), IsHitTestVisible = false };
            level.Children.Add(number); level.Children.Add(percentSign);

            spin = new RotateTransform(0, 9, 9);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 10, 10, 0) };
            buttons.Children.Add(IconButton(SolarIcon.Refresh, "Refresh", spin, delegate { RefreshRequested(); }));
            buttons.Children.Add(IconButton(SolarIcon.Settings, "Settings", null, delegate { MenuRequested(); }));

            var hero = new Grid { Height = TankHeight, Background = Brushes.Transparent };
            LiquidView own = tank;
            hero.PreviewMouseMove += delegate(object s, MouseEventArgs e) { own.Stir(e.GetPosition(own)); };
            hero.MouseLeave += delegate { own.PointerLeft(); };
            hero.Children.Add(tank); hero.Children.Add(title); hero.Children.Add(level); hero.Children.Add(buttons);

            trend = Words("", 13, theme.Muted); trend.Margin = new Thickness(20, 14, 20, 0);
            list = new StackPanel { Margin = new Thickness(8, 10, 8, 0) };
            status = Words("", 12, theme.Muted); status.Margin = new Thickness(20, 6, 20, 14);

            var below = new StackPanel();
            below.Children.Add(trend); below.Children.Add(list); below.Children.Add(status);
            var scroll = new ScrollViewer { Content = below, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(160, SystemParameters.WorkArea.Height - TankHeight - 60), Focusable = false };

            Color panel = theme.Panel;
            if (glass) panel.A = (byte)(theme.IsDark ? 200 : 190);
            var root = new StackPanel { Width = PanelWidth, Background = B(panel) };
            root.Children.Add(hero); root.Children.Add(scroll);
            return root;
        }

        /// <summary>Puts the latest readings into the open panel.</summary>
        public void Rebuild()
        {
            if (tank == null || title.Children.OfType<TextBox>().Any()) return; // closed, or a name is being typed
            DateTime now = fixedNow ?? DateTime.Now;
            List<DeviceRecord> devices = store.Sorted();
            DeviceRecord d = devices.FirstOrDefault(x => x.Id == selectedId) ?? devices.FirstOrDefault();
            selectedId = d == null ? null : d.Id;

            tank.Set(d == null ? 0 : d.Fill, ChargeColors.For(d, store.State.AlertAt), d != null && d.Charging && d.Online, d == null || !d.Online);
            FillTitle(d, now);
            number.Text = d == null ? "" : d.Percent.HasValue ? d.Percent.Value.ToString() : d.Coarse;
            number.FontSize = d != null && d.Percent.HasValue ? 84 : 48;
            percentSign.Visibility = d != null && d.Percent.HasValue ? Visibility.Visible : Visibility.Collapsed;
            trend.Text = d != null ? d.Trend(now) : "";
            trend.Visibility = trend.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            status.Text = scanning || !store.LastScan.HasValue ? "Reading levels..." : "Updated " + DeviceRecord.When(store.LastScan.Value, now);

            string focused = list.Children.OfType<Button>().Where(b => b.IsKeyboardFocused).Select(b => (string)b.Tag).FirstOrDefault();
            list.Children.Clear();
            if (devices.Count > 1) foreach (DeviceRecord x in devices) list.Children.Add(Row(x, now));
            if (store.Silent.Count > 0) list.Children.Add(SilentList());
            if (focused != null) foreach (Button b in list.Children.OfType<Button>().Where(b => (string)b.Tag == focused)) b.Focus();
        }

        private void FillTitle(DeviceRecord d, DateTime now)
        {
            title.Children.Clear();
            string name = d != null ? d.DisplayName : store.LastScan.HasValue ? "No wireless devices yet" : "Looking for devices";
            string about = d != null ? d.Describe(now) : store.LastScan.HasValue ? "Connect a Bluetooth device or plug in a USB receiver. It appears here by itself." : "";

            var line = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left };
            if (d != null)
            {
                line.Children.Add(new IconView(IconFor(d.Kind, d.Name), 20, Brushes.White) { Margin = new Thickness(0, 1, 8, 0) });
                var pen = new IconView(SolarIcon.Pen, 13, Brushes.White) { Margin = new Thickness(7, 2, 0, 0), Opacity = 0.65 };
                DockPanel.SetDock(pen, Dock.Right); line.Children.Add(pen);
            }
            TextBlock head = Words(name, 16, Colors.White);
            head.FontWeight = FontWeights.SemiBold; head.TextWrapping = TextWrapping.NoWrap; head.TextTrimming = TextTrimming.CharacterEllipsis;
            line.Children.Add(head);

            if (d == null) title.Children.Add(line);
            else
            {
                Button rename = Bare(line, "Rename " + name, Brushes.White);
                rename.HorizontalAlignment = HorizontalAlignment.Left; rename.ToolTip = "Rename";
                rename.Click += delegate { StartRename(d); };
                title.Children.Add(rename);
            }
            TextBlock sub = Words(about, 13, Color.FromArgb(225, 255, 255, 255));
            sub.Margin = new Thickness(0, 4, 0, 0); sub.IsHitTestVisible = false;
            title.Children.Add(sub);
        }

        private void StartRename(DeviceRecord d)
        {
            var box = new TextBox
            {
                Text = d.DisplayName, FontSize = 15, MaxLength = 40, Width = 230, Padding = new Thickness(7, 4, 7, 4), Foreground = Brushes.White, CaretBrush = Brushes.White,
                Background = B(Color.FromArgb(130, 0, 0, 0)), BorderBrush = B(Color.FromArgb(150, 255, 255, 255)), BorderThickness = new Thickness(1)
            };
            AutomationProperties.SetName(box, "Device name");
            bool done = false;
            Action<bool> finish = delegate(bool save)
            {
                if (done) return;
                done = true;
                string text = box.Text.Trim();
                if (save) { d.CustomName = text.Length == 0 || text == d.Name ? null : text; store.Save(); }
                title.Children.Clear(); // the box is gone, so the panel may update again
                Rebuild();
            };
            box.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key != Key.Enter && e.Key != Key.Escape) return;
                e.Handled = true; finish(e.Key == Key.Enter);
            };
            box.LostKeyboardFocus += delegate { finish(true); };
            title.Children.Clear(); title.Children.Add(box);
            box.Focus(); box.SelectAll();
        }

        private Button Row(DeviceRecord d, DateTime now)
        {
            ChargeColors colors = ChargeColors.For(d, store.State.AlertAt);
            var ring = new RingView { Width = 40, Height = 40, Track = B(theme.Track), Arc = B(theme.IsDark ? colors.RingOnDark : colors.RingOnLight), Value = d.Fill };
            if (opening && SystemParameters.ClientAreaAnimation)
                ring.BeginAnimation(RingView.ValueProperty, new DoubleAnimation(0, d.Fill, TimeSpan.FromMilliseconds(900)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            var gauge = new Grid { Width = 40, Margin = new Thickness(0, 0, 12, 0) };
            gauge.Children.Add(ring);
            gauge.Children.Add(new IconView(IconFor(d.Kind, d.Name), 18, B(d.Online ? theme.Text : theme.Muted)));

            TextBlock level = Words(d.LevelText, 16, d.Online ? theme.Text : theme.Muted);
            level.FontWeight = FontWeights.SemiBold; level.VerticalAlignment = VerticalAlignment.Center; level.Margin = new Thickness(10, 0, 0, 0);
            TextBlock name = Words(d.DisplayName, 14, theme.Text), about = Words(d.Describe(now), 12, theme.Muted);
            foreach (TextBlock t in new[] { name, about }) { t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; }
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(name); words.Children.Add(about);

            var row = new DockPanel();
            DockPanel.SetDock(gauge, Dock.Left); DockPanel.SetDock(level, Dock.Right);
            row.Children.Add(gauge); row.Children.Add(level); row.Children.Add(words);

            Brush over = B(theme.Hover), rest = d.Id == selectedId ? over : Brushes.Transparent;
            var plate = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(12, 7, 12, 7), Background = rest, Child = row };
            Button button = Bare(plate, d.DisplayName + ", " + d.LevelText + ", " + d.Describe(now), B(theme.Text));
            button.Tag = d.Id; button.Margin = new Thickness(0, 0, 0, 2);
            button.MouseEnter += delegate { plate.Background = over; };
            button.MouseLeave += delegate { plate.Background = rest; };
            button.Click += delegate { selectedId = d.Id; Rebuild(); };
            return button;
        }

        private UIElement SilentList()
        {
            var panel = new StackPanel { Margin = new Thickness(12, 8, 12, 6) };
            panel.Children.Add(Words("Connected, but no battery level available", 12, theme.Muted));
            foreach (Reading r in store.Silent)
            {
                var line = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
                line.Children.Add(new IconView(IconFor(r.Kind, r.Name), 18, B(theme.Muted)) { Margin = new Thickness(0, 0, 10, 0) });
                TextBlock name = Words(r.Name, 13, theme.Text);
                name.VerticalAlignment = VerticalAlignment.Center;
                line.Children.Add(name);
                panel.Children.Add(line);
            }
            return panel;
        }

        // ---------------------------------------------------------------- pieces

        private static SolarIcon IconFor(Kind kind, string name)
        {
            switch (kind)
            {
                case Kind.Mouse: return SolarIcon.Mouse;
                case Kind.Keyboard: return SolarIcon.Keyboard;
                // Bluetooth has no separate type for earbuds; the product name is the only hint.
                case Kind.Headphones: return Regex.IsMatch(name ?? "", @"buds?\b|pods?\b|\btws\b", RegexOptions.IgnoreCase) ? SolarIcon.Earbuds : SolarIcon.Headphones;
                case Kind.Gamepad: return SolarIcon.Gamepad;
                case Kind.Pen: return SolarIcon.Pen;
                case Kind.Phone: return SolarIcon.Phone;
                default: return SolarIcon.Device;
            }
        }

        private static SolidColorBrush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        private static TextBlock Words(string text, double size, Color color)
        {
            return new TextBlock { Text = text, FontSize = size, Foreground = B(color), TextWrapping = TextWrapping.Wrap };
        }

        /// <summary>A button with no chrome of its own, only a focus ring for keyboard use.</summary>
        private static Button Bare(UIElement content, string name, Brush focus)
        {
            var hit = new FrameworkElementFactory(typeof(Border));
            hit.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            hit.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            var ring = new FrameworkElementFactory(typeof(Rectangle));
            ring.SetValue(Shape.StrokeProperty, focus);
            ring.SetValue(Shape.StrokeThicknessProperty, 2.0);
            ring.SetValue(Rectangle.RadiusXProperty, 7.0); ring.SetValue(Rectangle.RadiusYProperty, 7.0);
            var focusStyle = new Style();
            focusStyle.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate { VisualTree = ring }));
            var b = new Button { Template = new ControlTemplate(typeof(Button)) { VisualTree = hit }, Content = content, Cursor = Cursors.Hand, FocusVisualStyle = focusStyle };
            AutomationProperties.SetName(b, name);
            return b;
        }

        private static Button IconButton(SolarIcon icon, string name, Transform turn, Action click)
        {
            var view = new IconView(icon, 18, Brushes.White);
            if (turn != null) view.RenderTransform = turn;
            var plate = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(7), Child = view, Background = Brushes.Transparent };
            Button b = Bare(plate, name, Brushes.White);
            Brush hover = B(Color.FromArgb(46, 255, 255, 255));
            b.MouseEnter += delegate { plate.Background = hover; };
            b.MouseLeave += delegate { plate.Background = Brushes.Transparent; };
            b.ToolTip = name;
            b.Click += delegate { click(); };
            return b;
        }
    }
}
