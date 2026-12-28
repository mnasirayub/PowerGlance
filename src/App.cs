// Tray icon, scheduling, notifications, settings, and the entry point.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace PowerGlance
{
    internal static class TrayIcon
    {
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);

        public static Icon Render(DeviceRecord d, int alertAt)
        {
            using (var bmp = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    System.Windows.Media.Color c = ChargeColors.For(d, alertAt).Top;
                    Color color = Color.FromArgb(c.R, c.G, c.B);
                    using (var brush = new SolidBrush(color))
                    using (var path = new GraphicsPath())
                    {
                        path.AddArc(0, 3, 8, 8, 180, 90); path.AddArc(21, 3, 8, 8, 270, 90);
                        path.AddArc(21, 20, 8, 8, 0, 90); path.AddArc(0, 20, 8, 8, 90, 90);
                        path.CloseFigure();
                        g.FillPath(brush, path);
                        g.FillRectangle(brush, 29, 11, 3, 9); // terminal
                    }
                    string text = d == null ? "?" : d.Percent.HasValue ? d.Percent.Value.ToString() : d.Coarse.Substring(0, 1);
                    using (var font = new Font("Segoe UI", text.Length > 2 ? 14f : 20f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(text, font, Brushes.White, new RectangleF(-6, 2, 42, 28), center);
                }
                IntPtr h = bmp.GetHicon();
                try { using (Icon i = Icon.FromHandle(h)) return (Icon)i.Clone(); }
                finally { DestroyIcon(h); }
            }
        }
    }

    /// <summary>Gives the settings menu the same dark or light look as the panel.</summary>
    internal sealed class MenuLook : Forms.ToolStripProfessionalRenderer
    {
        private readonly Color back, text, hover, line;

        private MenuLook(bool dark)
        {
            back = dark ? Color.FromArgb(32, 35, 40) : Color.FromArgb(249, 250, 251);
            text = dark ? Color.FromArgb(245, 247, 248) : Color.FromArgb(20, 25, 29);
            hover = dark ? Color.FromArgb(54, 59, 66) : Color.FromArgb(230, 234, 237);
            line = dark ? Color.FromArgb(62, 68, 75) : Color.FromArgb(218, 223, 227);
        }

        public static void Apply(Forms.ToolStripDropDown menu)
        {
            bool dark = Theme.Current().IsDark;
            menu.Renderer = new MenuLook(dark);
            menu.Font = new Font("Segoe UI", 9.75f);
            Glass.Round(menu.Handle, dark);
            foreach (Forms.ToolStripItem i in menu.Items)
            {
                if (!(i is Forms.ToolStripSeparator)) i.Padding = new Forms.Padding(0, 5, 0, 5);
                var parent = i as Forms.ToolStripMenuItem;
                if (parent != null && parent.HasDropDownItems) Apply(parent.DropDown);
            }
        }

        protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e) { e.Graphics.Clear(back); }
        protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e) { }
        protected override void OnRenderImageMargin(Forms.ToolStripRenderEventArgs e) { }
        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e) 
        {
            e.TextColor = text;
            e.TextRectangle = new Rectangle(e.TextRectangle.X, 0, e.TextRectangle.Width, e.Item.Height);
            e.TextFormat = (e.TextFormat & ~Forms.TextFormatFlags.Bottom) | Forms.TextFormatFlags.VerticalCenter;
            base.OnRenderItemText(e);
        }
        protected override void OnRenderArrow(Forms.ToolStripArrowRenderEventArgs e) { e.ArrowColor = text; base.OnRenderArrow(e); }

        protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
        {
            using (var p = new Pen(line)) e.Graphics.DrawLine(p, 10, e.Item.Height / 2, e.Item.Width - 10, e.Item.Height / 2);
        }

        protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(4, 1, e.Item.Width - 9, e.Item.Height - 3);
            using (var path = new GraphicsPath())
            using (var b = new SolidBrush(hover))
            {
                path.AddArc(r.X, r.Y, 8, 8, 180, 90); path.AddArc(r.Right - 8, r.Y, 8, 8, 270, 90);
                path.AddArc(r.Right - 8, r.Bottom - 8, 8, 8, 0, 90); path.AddArc(r.X, r.Bottom - 8, 8, 8, 90, 90);
                path.CloseFigure();
                e.Graphics.FillPath(b, path);
            }
        }

        protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float x = e.ImageRectangle.X + e.ImageRectangle.Width / 2f, y = e.Item.Height / 2f;
            using (var p = new Pen(text, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                e.Graphics.DrawLines(p, new[] { new PointF(x - 4, y), new PointF(x - 1, y + 3), new PointF(x + 5, y - 4) });
        }
    }

    internal sealed class TrayApp : IDisposable
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunValue = "PowerGlance";
        private readonly Store store;
        private readonly Flyout flyout;
        private readonly Forms.NotifyIcon tray = new Forms.NotifyIcon();
        private readonly Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
        private readonly DispatcherTimer settle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        private readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        private bool busy, again;

        public TrayApp(Store store)
        {
            this.store = store;
            flyout = new Flyout(store);
            flyout.RefreshRequested += Refresh;
            flyout.MenuRequested += delegate { menu.Show(Forms.Cursor.Position); };
            flyout.KeepOpen = delegate { return menu.Visible; };
            flyout.DeviceChanged += delegate { settle.Stop(); settle.Start(); }; // wait until plugging in has settled
            settle.Tick += delegate { settle.Stop(); Refresh(); };
            timer.Tick += delegate { Refresh(); };
            timer.Start();

            BuildMenu();
            tray.ContextMenuStrip = menu;
            menu.Closed += delegate(object s, Forms.ToolStripDropDownClosedEventArgs e)
            {
                // The panel stays open under its menu, so it has to close itself when the click went elsewhere.
                if (!flyout.IsVisible) return;
                bool stay = e.CloseReason == Forms.ToolStripDropDownCloseReason.ItemClicked || e.CloseReason == Forms.ToolStripDropDownCloseReason.Keyboard || flyout.IsMouseOver;
                ui.BeginInvoke(new Action(delegate { if (stay) flyout.Activate(); else flyout.HideNow(); }));
            };
            tray.MouseClick += delegate(object s, Forms.MouseEventArgs e)
            {
                if (e.Button != Forms.MouseButtons.Left) return;
                // Clicking the icon while the panel is open has just closed it; do not open it again.
                if ((DateTime.Now - flyout.HiddenAt).TotalMilliseconds > 300) Open();
            };
            tray.BalloonTipClicked += delegate { Open(); };
            UpdateTray();
            tray.Visible = true;
            SystemEvents.PowerModeChanged += OnPower;
        }

        public void Open() { flyout.ShowNow(); Refresh(); }

        private void OnPower(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume) ui.BeginInvoke(new Action(delegate { settle.Stop(); settle.Start(); }));
        }

        private void BuildMenu()
        {
            menu.Items.Add("Open", null, delegate { Open(); });
            menu.Items.Add("Refresh", null, delegate { Refresh(); });
            menu.Items.Add(new Forms.ToolStripSeparator());
            var alert = new Forms.ToolStripMenuItem("Low battery alert");
            foreach (int level in new[] { 10, 20, 30 })
            {
                int value = level;
                alert.DropDownItems.Add(new Forms.ToolStripMenuItem("At " + value + "%", null, delegate
                {
                    store.State.AlertAt = value; store.Save(); UpdateTray(); if (flyout.IsVisible) flyout.Rebuild();
                }) { Tag = value });
            }
            menu.Items.Add(alert);
            var startup = new Forms.ToolStripMenuItem("Start with Windows", null, delegate { ToggleStartup(); });
            menu.Items.Add(startup);
            menu.Items.Add("Open history", null, delegate { if (File.Exists(store.HistoryFile)) Process.Start("notepad.exe", "\"" + store.HistoryFile + "\""); });
            menu.Items.Add("About icons", null, delegate { Forms.MessageBox.Show("Icons: Solar by 480 Design, licensed under CC BY 4.0.\nhttps://icon-sets.iconify.design/solar/", "PowerGlance"); });
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { ui.InvokeShutdown(); });
            menu.Opening += delegate
            {
                MenuLook.Apply(menu);
                startup.Checked = StartupEnabled();
                foreach (Forms.ToolStripMenuItem i in alert.DropDownItems) i.Checked = (int)i.Tag == store.State.AlertAt;
            };
        }

        public void Refresh()
        {
            if (busy) { again = true; return; }
            busy = true;
            flyout.SetScanning(true);
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<Reading> readings = Scanner.Scan(null);
                ui.BeginInvoke(new Action(delegate
                {
                    busy = false;
                    List<DeviceRecord> due = store.Apply(readings, DateTime.Now);
                    flyout.SetScanning(false);
                    UpdateTray();
                    if (due.Count > 0) Notify(due);
                    if (again) { again = false; Refresh(); }
                }));
            });
        }

        private void Notify(List<DeviceRecord> due)
        {
            string title = due.Count == 1 ? due[0].DisplayName + " is low" : due.Count + " devices are low";
            tray.ShowBalloonTip(10000, title, string.Join("\n", due.Select(d => d.DisplayName + ": " + d.LevelText)), Forms.ToolTipIcon.Warning);
        }

        private void UpdateTray()
        {
            List<DeviceRecord> devices = store.Sorted();
            Icon old = tray.Icon;
            tray.Icon = TrayIcon.Render(devices.FirstOrDefault(), store.State.AlertAt); // the lowest one that is on
            if (old != null) old.Dispose();
            string text = devices.Count == 0 ? "PowerGlance" : string.Join("\n", devices.Where(d => d.Online).Select(d => d.DisplayName + ": " + d.LevelText));
            if (text.Length == 0) text = "All devices are off";
            tray.Text = text.Length <= 63 ? text : text.Substring(0, 60) + "..."; // Windows limit
        }

        private static bool StartupEnabled()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(RunValue) != null;
        }

        private static void ToggleStartup()
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                if (k.GetValue(RunValue) != null) k.DeleteValue(RunValue, false); else k.SetValue(RunValue, Launcher.StartupCommand);
        }

        public void Dispose()
        {
            SystemEvents.PowerModeChanged -= OnPower;
            tray.Visible = false;
            tray.Dispose(); menu.Dispose();
        }
    }

    /// <summary>Entry point, called by PowerGlance.ps1.</summary>
    public static class Launcher
    {
        public static string StartupCommand = "";

        private static string Folder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerGlance"); }
        }

        /// <summary>Runs the tray app until Exit. With quiet, the panel stays closed at start.</summary>
        public static void Run(bool quiet)
        {
            bool first, ignored;
            using (var mutex = new Mutex(true, @"Local\PowerGlance", out first))
            using (var open = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PowerGlance.Open", out ignored))
            {
                if (!first) { open.Set(); return; } // already running: show its panel instead
                Forms.Application.EnableVisualStyles();
                using (var app = new TrayApp(new Store(Folder)))
                {
                    Dispatcher ui = Dispatcher.CurrentDispatcher;
                    RegisteredWaitHandle wait = ThreadPool.RegisterWaitForSingleObject(open, delegate { ui.BeginInvoke(new Action(app.Open)); }, null, -1, false);
                    if (quiet) app.Refresh(); else app.Open();
                    Dispatcher.Run();
                    wait.Unregister(null);
                }
                GC.KeepAlive(mutex);
            }
        }

        /// <summary>One scan as text, for troubleshooting.</summary>
        public static string[] Scan()
        {
            var lines = new List<string>();
            foreach (Reading r in Scanner.Scan(lines.Add))
                lines.Add("  " + r.Name + " [" + r.Kind + ", " + r.Source + ", " + r.Id + "]: " + (r.Percent.HasValue ? r.Percent + "%" : r.Coarse ?? "no level") + (r.Charging ? ", charging" : ""));
            return lines.ToArray();
        }

        /// <summary>Saves a picture of the panel filled with sample devices.</summary>
        public static void RenderSample(string file, bool dark, string selectId)
        {
            Store store = SelfTest.SampleStore();
            var panel = new Flyout(store);
            System.Windows.FrameworkElement view = panel.Preview(dark ? Theme.Dark : Theme.Light, selectId, SelfTest.Now);
            System.Windows.Documents.TextElement.SetFontFamily(view, panel.FontFamily);
            view.Measure(new System.Windows.Size(400, 2000));
            view.Arrange(new System.Windows.Rect(view.DesiredSize));
            view.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)(view.DesiredSize.Width * 2), (int)(view.DesiredSize.Height * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
            bmp.Render(view);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using (FileStream f = File.Create(file)) png.Save(f);
        }
    }
}
