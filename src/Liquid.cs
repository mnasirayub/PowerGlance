// Custom-drawn gauges: the liquid tank for the selected device and the small rings for the list.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace PowerGlance
{
    /// <summary>Colours of one charge state. The tank is dark glass in both Windows themes.</summary>
    internal sealed class ChargeColors
    {
        public Color Shine, Top, Deep, RingOnDark, RingOnLight;

        private static ChargeColors Make(int shine, int top, int deep, int onDark, int onLight)
        {
            return new ChargeColors { Shine = Rgb(shine), Top = Rgb(top), Deep = Rgb(deep), RingOnDark = Rgb(onDark), RingOnLight = Rgb(onLight) };
        }

        public static Color Rgb(int v) { return Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v); }

        public static readonly ChargeColors Good = Make(0x7DF5CF, 0x12806A, 0x06403F, 0x35CFA2, 0x0B8767);
        public static readonly ChargeColors Low = Make(0xFFD58A, 0xA8620C, 0x57290A, 0xF2A940, 0xAD6200);
        public static readonly ChargeColors Critical = Make(0xFFB0A1, 0xB83A2C, 0x5C1420, 0xF56B58, 0xC43626);
        public static readonly ChargeColors Charging = Make(0x9CD8FF, 0x1F6FC2, 0x10296B, 0x57B0FF, 0x1A6FCB);
        public static readonly ChargeColors Off = Make(0x9AA5AF, 0x4A545D, 0x2A3138, 0x828D97, 0x7C8791);

        public static ChargeColors For(DeviceRecord d, int alertAt)
        {
            if (d == null || !d.Online) return Off;
            if (d.Charging) return Charging;
            int s = Levels.Severity(d.Fill, alertAt);
            return s == 2 ? Critical : s == 1 ? Low : Good;
        }
    }

    /// <summary>
    /// A tank of liquid filled to the battery level. The surface is a row of connected springs, so pouring,
    /// level changes and the pointer all make real waves. It only animates while it is on screen.
    /// </summary>
    internal sealed class LiquidView : FrameworkElement
    {
        private const int Columns = 72;
        private readonly double[] height = new double[Columns], speed = new double[Columns];
        private readonly List<Point> bubbles = new List<Point>(); // x and y as fractions of the tank
        private readonly Random random = new Random(7);
        private readonly bool still = !SystemParameters.ClientAreaAnimation;
        private double level, levelSpeed, target, time;
        private Color shine, top, deep;
        private ChargeColors goal = ChargeColors.Off;
        private bool bubbling, calm, lively = true;
        private TimeSpan lastFrame;
        private Point? pointer;

        public LiquidView()
        {
            ClipToBounds = true;
            shine = goal.Shine; top = goal.Top; deep = goal.Deep;
            IsVisibleChanged += delegate { CompositionTarget.Rendering -= Frame; if (IsVisible && !still) CompositionTarget.Rendering += Frame; };
            Unloaded += delegate { CompositionTarget.Rendering -= Frame; };
        }

        public void Set(double fill, ChargeColors colors, bool charging, bool asleep)
        {
            double change = fill - target;
            lively = true;
            target = fill; goal = colors; bubbling = charging; calm = asleep;
            if (still) { Settle(); return; }
            // Liquid arrives from one side, so a change of level tilts the surface and lets it slosh.
            for (int i = 0; i < Columns; i++) speed[i] += Math.Cos(Math.PI * i / (Columns - 1)) * change * 5.5;
        }

        /// <summary>Jumps to the final state.</summary>
        public void Settle()
        {
            level = target; levelSpeed = 0; shine = goal.Shine; top = goal.Top; deep = goal.Deep;
            InvalidateVisual();
        }

        public void PointerLeft() { pointer = null; }

        public void Stir(Point p)
        {
            if (pointer.HasValue && ActualWidth > 0)
            {
                double push = Math.Max(-2.2, Math.Min(2.2, (p - pointer.Value).Length * 0.09));
                int c = (int)(p.X / ActualWidth * (Columns - 1));
                for (int i = Math.Max(0, c - 5); i <= Math.Min(Columns - 1, c + 5); i++)
                    speed[i] += push * Math.Cos((i - c) / 5.0 * Math.PI / 2);
            }
            pointer = p; lively = true;
        }

        private void Frame(object sender, EventArgs e)
        {
            TimeSpan now = ((RenderingEventArgs)e).RenderingTime;
            if (now == lastFrame) return;
            double elapsed = lastFrame == TimeSpan.Zero ? 1 / 60.0 : Math.Min(0.05, (now - lastFrame).TotalSeconds);
            // Gentle idling needs far fewer frames than a splash.
            if (!lively && elapsed < 1 / 26.0) return;
            lastFrame = now;
            int steps = Math.Max(1, (int)Math.Round(elapsed * 120)); // fixed step keeps the springs stable at any refresh rate
            for (int s = 0; s < steps; s++) Step(1 / 120.0);
            lively = Math.Abs(target - level) > 0.002 || speed.Max(v => Math.Abs(v)) > 0.05 || shine != goal.Shine;
            InvalidateVisual();
        }

        private void Step(double dt)
        {
            time += dt;
            levelSpeed += ((target - level) * 34 - levelSpeed * 9.5) * dt;
            level += levelSpeed * dt;

            double mean = 0;
            for (int i = 0; i < Columns; i++)
            {
                double left = height[Math.Max(0, i - 1)], right = height[Math.Min(Columns - 1, i + 1)];
                speed[i] += 0.22 * (left + right - 2 * height[i]) - 0.0016 * height[i];
                speed[i] *= 0.988;
            }
            for (int i = 0; i < Columns; i++) { height[i] = Math.Max(-34, Math.Min(34, height[i] + speed[i] * 0.5)); mean += height[i]; }
            mean /= Columns;
            for (int i = 0; i < Columns; i++) height[i] -= mean; // the amount of liquid stays the same

            double blend = 1 - Math.Exp(-5 * dt);
            shine = Mix(shine, goal.Shine, blend); top = Mix(top, goal.Top, blend); deep = Mix(deep, goal.Deep, blend);

            if (bubbling && bubbles.Count < 14 && random.NextDouble() < 0.05) bubbles.Add(new Point(random.NextDouble(), 1.03));
            for (int i = bubbles.Count - 1; i >= 0; i--)
            {
                Point b = bubbles[i];
                b.Y -= dt * (0.16 + 0.12 * Hash(b.X));
                if (b.Y < 1 - level) bubbles.RemoveAt(i); else bubbles[i] = b;
            }
        }

        private static double Hash(double x) { double v = Math.Sin(x * 127.1) * 43758.5; return v - Math.Floor(v); }

        private static Color Mix(Color a, Color b, double t)
        {
            // Keep moving by at least one step so the colour really arrives.
            Func<byte, byte, byte> f = delegate(byte x, byte y) { int d = y - x; int m = (int)Math.Round(d * t); if (m == 0) m = Math.Sign(d) * (t > 0.03 ? 1 : 0); return (byte)(x + m); };
            return Color.FromRgb(f(a.R, b.R), f(a.G, b.G), f(a.B, b.B));
        }

        private double Surface(double w, double h, double x, double phase, double lift)
        {
            double at = x / w * (Columns - 1);
            int i = Math.Min(Columns - 2, (int)at);
            double wave = height[i] + (height[i + 1] - height[i]) * (at - i);
            double idle = calm ? 0.6 : 2.4;
            wave += Math.Sin(x * 0.021 + time * 1.5 + phase) * idle + Math.Sin(x * 0.043 - time * 1.1 + phase * 2) * idle * 0.45;
            return h - (h - 7) * Math.Max(0, Math.Min(1, level)) - lift + wave;
        }

        private Geometry Body(double w, double h, double phase, double lift, bool closed)
        {
            var g = new StreamGeometry();
            using (StreamGeometryContext c = g.Open())
            {
                c.BeginFigure(new Point(-4, Surface(w, h, 0, phase, lift)), closed, closed);
                for (double x = 0; x <= w; x += 6) c.LineTo(new Point(x, Surface(w, h, x, phase, lift)), true, true);
                c.LineTo(new Point(w + 4, Surface(w, h, w, phase, lift)), true, true);
                if (closed) { c.LineTo(new Point(w + 4, h + 4), false, false); c.LineTo(new Point(-4, h + 4), false, false); }
            }
            g.Freeze();
            return g;
        }

        private static Color Alpha(Color c, double a) { return Color.FromArgb((byte)(255 * a), c.R, c.G, c.B); }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;
            var all = new Rect(0, 0, w, h);

            // Empty glass, lit softly by the liquid below it.
            dc.DrawRectangle(new LinearGradientBrush(ChargeColors.Rgb(0x1D2228), ChargeColors.Rgb(0x12161A), 90), null, all);
            double line = h - (h - 7) * Math.Max(0, Math.Min(1, level));
            var glow = new RadialGradientBrush(Alpha(top, 0.55), Alpha(top, 0)) { MappingMode = BrushMappingMode.Absolute, Center = new Point(w * 0.5, line), GradientOrigin = new Point(w * 0.5, line), RadiusX = w * 0.75, RadiusY = 95 };
            dc.DrawRectangle(glow, null, all);

            if (level > 0.002)
            {
                dc.DrawGeometry(new SolidColorBrush(Alpha(shine, 0.22)), null, Body(w, h, 2.1, 5, true));

                var body = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, line - 8), EndPoint = new Point(w * 0.18, Math.Max(h, line + 40)) };
                body.GradientStops.Add(new GradientStop(top, 0));
                body.GradientStops.Add(new GradientStop(deep, 1));
                Geometry front = Body(w, h, 0, 0, true);
                dc.DrawGeometry(body, null, front);

                // Light caught just under the surface, and one drifting highlight deeper down.
                dc.PushClip(front);
                dc.DrawRectangle(new LinearGradientBrush(Alpha(shine, 0.34), Alpha(shine, 0), 90) { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, line - 6), EndPoint = new Point(0, line + 34) }, null, all);
                double drift = w * (0.72 + 0.1 * Math.Sin(time * 0.35));
                dc.DrawRectangle(new RadialGradientBrush(Alpha(shine, 0.2), Alpha(shine, 0)) { MappingMode = BrushMappingMode.Absolute, Center = new Point(drift, h * 0.95), GradientOrigin = new Point(drift, h * 0.95), RadiusX = 150, RadiusY = 90 }, null, all);
                foreach (Point b in bubbles)
                {
                    double r = 1.6 + 2.6 * Hash(b.X + 0.3);
                    dc.DrawEllipse(new SolidColorBrush(Alpha(shine, 0.16)), new Pen(new SolidColorBrush(Alpha(shine, 0.5)), 0.8), new Point(b.X * w + Math.Sin(b.Y * 18 + b.X * 9) * 3, b.Y * h), r, r);
                }
                dc.Pop();
                dc.DrawGeometry(null, new Pen(new SolidColorBrush(Alpha(shine, 0.9)), 1.4), Body(w, h, 0, 0, false));
            }

            // Reflection along the top edge of the glass.
            dc.DrawRectangle(new LinearGradientBrush(Color.FromArgb(26, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90), null, new Rect(0, 0, w, h * 0.42));
        }
    }

    /// <summary>A thin ring showing one level.</summary>
    internal sealed class RingView : FrameworkElement
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register("Value", typeof(double), typeof(RingView),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public double Value { get { return (double)GetValue(ValueProperty); } set { SetValue(ValueProperty, value); } }
        public Brush Track, Arc;

        protected override void OnRender(DrawingContext dc)
        {
            const double thick = 3;
            double r = (Math.Min(ActualWidth, ActualHeight) - thick) / 2;
            var center = new Point(ActualWidth / 2, ActualHeight / 2);
            dc.DrawEllipse(null, new Pen(Track, thick), center, r, r);
            double v = Math.Max(0, Math.Min(1, Value));
            if (v <= 0) return;
            var pen = new Pen(Arc, thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (v > 0.998) { dc.DrawEllipse(null, pen, center, r, r); return; }
            double a = v * 2 * Math.PI;
            var g = new StreamGeometry();
            using (StreamGeometryContext c = g.Open())
            {
                c.BeginFigure(new Point(center.X, center.Y - r), false, false);
                c.ArcTo(new Point(center.X + r * Math.Sin(a), center.Y - r * Math.Cos(a)), new Size(r, r), 0, v > 0.5, SweepDirection.Clockwise, true, false);
            }
            dc.DrawGeometry(null, pen, g);
        }
    }
}
