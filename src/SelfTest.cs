// Checks for the pure logic, runnable without any device:  .\PowerGlance.ps1 -Test
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PowerGlance
{
    public static class SelfTest
    {
        internal static readonly DateTime Now = new DateTime(2026, 12, 28, 19, 40, 0);

        public static string[] Run()
        {
            var bad = new List<string>();
            Action<string, bool> check = delegate(string name, bool ok) { if (!ok) bad.Add("FAIL " + name); };

            // FFB5 receivers: first line is a real reply from 09DA:0025
            check("ffb5 real reply", Wire.ParseFfB5(new byte[] { 0xB5, 1, 1, 0x38, 0xD4, 0x58, 9, 0x10 }, 8) == 56);
            check("ffb5 idle report", Wire.ParseFfB5(new byte[] { 0xB5, 0x67, 0x83, 0xC6, 0xD4, 0x58, 9, 0x10 }, 8) == null);
            check("ffb5 over 100", Wire.ParseFfB5(new byte[] { 0xB5, 1, 1, 101, 0, 0, 0, 0 }, 8) == null);
            check("ffb5 short", Wire.ParseFfB5(new byte[] { 0xB5, 1, 1 }, 3) == null);

            // Razer
            byte[] rz = Wire.RazerRequest(0x1F, 0x80);
            check("razer layout", rz.Length == 91 && rz[0] == 0 && rz[2] == 0x1F && rz[6] == 2 && rz[7] == 7 && rz[8] == 0x80 && rz[89] == (2 ^ 7 ^ 0x80));
            check("razer request is not a reply", !Wire.RazerOk(rz, 0x80));
            rz[1] = 2; rz[10] = 128; rz[89] = Wire.RazerChecksum(rz);
            check("razer reply", Wire.RazerOk(rz, 0x80) && Wire.RazerPercent(rz[10]) == 50 && Wire.RazerPercent(255) == 100);
            rz[10] = 1;
            check("razer bad checksum", !Wire.RazerOk(rz, 0x80));

            // Logitech
            byte[] lq = Wire.LogiRequest(false, 1, 0, 0, 0x10, 0x04);
            check("logi request", BitConverter.ToString(lq) == "10-01-00-0B-10-04-00");
            var la = new byte[20]; la[0] = 0x11; la[1] = 1; la[3] = 0x0B; la[4] = 6;
            check("logi answer", Wire.LogiMatch(la, 20, lq) == 1);
            la[1] = 2; check("logi other device", Wire.LogiMatch(la, 20, lq) == 0);
            check("logi 1.0 error", Wire.LogiMatch(new byte[] { 0x10, 1, 0x8F, 0, 0x0B, 8, 0 }, 7, lq) == -1);
            check("logi 2.0 error", Wire.LogiMatch(new byte[] { 0x11, 1, 0xFF, 0, 0x0B, 2, 0 }, 7, lq) == -1);
            check("voltage", Wire.VoltagePercent(4300) == 100 && Wire.VoltagePercent(3811) == 50 && Wire.VoltagePercent(3400) == 0 && Wire.VoltagePercent(3835) == 55);

            check("sleeping logitech hides its receiver", Store.SameReceiver("logi-C52B-01", "usb-046D:C52B") && !Store.SameReceiver("logi-C52B-01", "usb-046D:C548"));

            // Bluetooth class of device
            check("cod headset", Wire.KindFromBluetoothClass(0x240404) == Kind.Headphones);
            check("cod mouse", Wire.KindFromBluetoothClass(0x002580) == Kind.Mouse);
            check("cod keyboard", Wire.KindFromBluetoothClass(0x002540) == Kind.Keyboard);
            check("cod phone", Wire.KindFromBluetoothClass(0x5A020C) == Kind.Phone);

            // Alerts
            var a = new AlertTracker();
            check("alert healthy", !a.Update(56, false, 20));
            check("alert at 20", a.Update(20, false, 20));
            check("alert no repeat", !a.Update(18, false, 20));
            check("alert at 10", a.Update(9, false, 20));
            check("alert at 5", a.Update(5, false, 20) && !a.Update(3, false, 20));
            check("alert rearmed by charging", !a.Update(6, true, 20) && a.Update(15, false, 20));
            check("severity", Levels.Severity(0.21, 20) == 0 && Levels.Severity(0.2, 20) == 1 && Levels.Severity(0.1, 20) == 2);

            // Forecast
            var p = new List<HistoryPoint> { new HistoryPoint(Now.AddDays(-20), 10), new HistoryPoint(Now.AddDays(-10), 100), new HistoryPoint(Now.AddDays(-5), 90), new HistoryPoint(Now, 80) };
            TimeSpan? left = Forecast.TimeLeft(p, Now);
            check("forecast ignores old battery", left.HasValue && Math.Abs(left.Value.TotalDays - 40) < 0.01);
            check("forecast needs a drop", Forecast.TimeLeft(p.Skip(1).Take(1).ToList(), Now) == null && Forecast.TimeLeft(new List<HistoryPoint>(), Now) == null);
            check("forecast words", Forecast.Describe(TimeSpan.FromDays(12)) == "About 12 days left" && Forecast.Describe(TimeSpan.FromHours(1)) == "About 1 hour left");

            // Storage round trip, in a throwaway folder
            string folder = Path.Combine(Path.GetTempPath(), "PowerGlanceTest-" + Guid.NewGuid().ToString("N"));
            try
            {
                var s = new Store(folder);
                Func<int?, Reading> mouse = delegate(int? level) { return new Reading { Id = "m", Name = "Mouse", Kind = Kind.Mouse, Percent = level, Source = "USB receiver" }; };
                check("store alert", s.Apply(new[] { mouse(50) }, Now.AddDays(-2)).Count == 0 && s.Apply(new[] { mouse(15) }, Now).Count == 1);
                s.State.Devices[0].CustomName = "Desk"; s.Save();
                File.AppendAllText(s.HistoryFile, "broken line\r\n");
                s = new Store(folder);
                DeviceRecord d = s.State.Devices.Single();
                check("store reload", d.DisplayName == "Desk" && d.Percent == 15 && d.Kind == Kind.Mouse && d.History.Count == 2 && d.LastSeen == Now);
                s.Apply(new[] { mouse(null) }, Now.AddMinutes(5));
                check("asleep keeps last level", !d.Online && d.Percent == 15 && s.Silent.Count == 0 && d.Describe(Now) == "Asleep or off, last read 19:40");
                s.Apply(new Reading[0], Now.AddDays(31));
                check("forgotten after 30 days", s.State.Devices.Count == 0);
                File.WriteAllText(Path.Combine(folder, "state.json"), "{\"AlertAt\":20,\"Devices\":[{\"Id\":\"x\"}]}");
                check("incomplete entry is dropped", new Store(folder).State.Devices.Count == 0);
                File.WriteAllText(Path.Combine(folder, "state.json"), "{not json");
                check("damaged file is survived", new Store(folder).State.Devices.Count == 0);
            }
            finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }

            return bad.Count == 0 ? new[] { "All checks passed" } : bad.ToArray();
        }

        /// <summary>Made-up devices for previews; nothing is written to disk.</summary>
        internal static Store SampleStore()
        {
            var s = new Store(Path.Combine(Path.GetTempPath(), "PowerGlanceSample-none")) { LastScan = Now };
            Action<string, Kind, int?, string, bool, bool, int> add = delegate(string name, Kind kind, int? percent, string coarse, bool charging, bool online, int from)
            {
                var d = new DeviceRecord { Id = name, Name = name, Kind = kind, Percent = percent, Coarse = coarse, Charging = charging, Online = online, Source = "Bluetooth", LastSeen = Now.AddHours(-3) };
                if (percent.HasValue) { d.History.Add(new HistoryPoint(Now.AddDays(-6), from)); d.History.Add(new HistoryPoint(Now, percent.Value)); }
                s.State.Devices.Add(d);
            };
            add("Travel keyboard", Kind.Keyboard, 14, null, false, true, 30);
            add("A4Tech G3-330NS", Kind.Mouse, 56, null, false, true, 71);
            add("Xbox controller", Kind.Gamepad, null, "Medium", false, true, 0);
            add("Earbuds", Kind.Headphones, 82, null, true, true, 82);
            add("Office headset with a very long product name", Kind.Headphones, 40, null, false, false, 90);
            s.Silent.Add(new Reading { Name = "2.4G Wireless Receiver", Kind = Kind.Keyboard });
            return s;
        }
    }
}
