// Device access: finds wireless devices and reads their battery level. Nothing here changes device settings.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace PowerGlance
{
    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)] public struct InterfaceData { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)] public struct DevInfo { public int Size; public Guid Class; public int Inst; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)] public struct PropKey { public Guid Id; public int Pid; public PropKey(string id, int pid) { Id = new Guid(id); Pid = pid; } }
        [StructLayout(LayoutKind.Sequential)] public struct HidAttributes { public int Size; public ushort Vid, Pid, Version; }

        [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll")] public static extern bool HidD_GetAttributes(SafeFileHandle h, ref HidAttributes a);
        [DllImport("hid.dll", CharSet = CharSet.Unicode)] public static extern bool HidD_GetProductString(SafeFileHandle h, StringBuilder s, int bytes);
        [DllImport("hid.dll")] public static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
        [DllImport("hid.dll")] public static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr data, byte[] caps);
        [DllImport("hid.dll")] public static extern int HidP_GetValueCaps(int type, byte[] caps, ref ushort count, IntPtr data);
        [DllImport("hid.dll")] public static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out uint value, IntPtr data, byte[] report, int length);
        [DllImport("hid.dll")] public static extern bool HidD_GetInputReport(SafeFileHandle h, byte[] b, int length);
        [DllImport("hid.dll")] public static extern bool HidD_SetOutputReport(SafeFileHandle h, byte[] b, int length);
        [DllImport("hid.dll")] public static extern bool HidD_GetFeature(SafeFileHandle h, byte[] b, int length);
        [DllImport("hid.dll")] public static extern bool HidD_SetFeature(SafeFileHandle h, byte[] b, int length);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetClassDevsW")] public static extern IntPtr GetClassDevs(ref Guid cls, string enumerator, IntPtr hwnd, int flags);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetClassDevsW")] public static extern IntPtr GetAllDevs(IntPtr cls, string enumerator, IntPtr hwnd, int flags);
        [DllImport("setupapi.dll")] public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr dev, ref Guid cls, int index, ref InterfaceData data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetDeviceInterfaceDetailW")] public static extern bool GetInterfaceDetail(IntPtr set, ref InterfaceData data, IntPtr detail, int size, out int required, IntPtr dev);
        [DllImport("setupapi.dll")] public static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref DevInfo dev);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetDeviceInstanceIdW")] public static extern bool GetInstanceId(IntPtr set, ref DevInfo dev, StringBuilder id, int size, IntPtr required);
        [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDevicePropertyW")] public static extern bool GetProperty(IntPtr set, ref DevInfo dev, ref PropKey key, out int type, byte[] buffer, int size, out int required, int flags);
        [DllImport("setupapi.dll")] public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll")] public static extern bool CancelIoEx(SafeFileHandle h, IntPtr overlapped);

        [DllImport("xinput1_4.dll")] public static extern int XInputGetState(int user, byte[] state);
        [DllImport("xinput1_4.dll")] public static extern int XInputGetBatteryInformation(int user, byte type, byte[] info);

        public static SafeFileHandle Open(string path, bool readWrite)
        {
            return CreateFile(path, readWrite ? 0xC0000000u : 0u, 3, IntPtr.Zero, 3, readWrite ? 0x40000000u : 0u, IntPtr.Zero);
        }
    }

    /// <summary>One HID collection that is currently connected.</summary>
    internal sealed class HidNode
    {
        public string Path, Product;
        public int Vid, Pid, UsagePage, Usage, InLen, OutLen, FeatureLen;

        public bool IsBluetooth
        {
            get { return Path.Contains("{00001124-") || Path.Contains("{00001812-"); }
        }

        /// <summary>Same value for all collections that belong to one USB interface.</summary>
        public string InterfaceKey
        {
            get
            {
                string[] p = Path.Split('#');
                if (p.Length < 3) return Path;
                int col = p[1].IndexOf("&col", StringComparison.Ordinal), end = p[2].LastIndexOf('&');
                return (col < 0 ? p[1] : p[1].Substring(0, col)) + "#" + (end < 0 ? p[2] : p[2].Substring(0, end));
            }
        }

        public static List<HidNode> Enumerate()
        {
            var list = new List<HidNode>();
            Guid cls;
            Native.HidD_GetHidGuid(out cls);
            IntPtr set = Native.GetClassDevs(ref cls, null, IntPtr.Zero, 0x12); // PRESENT | DEVICEINTERFACE
            if (set == new IntPtr(-1)) return list;
            try
            {
                var data = new Native.InterfaceData { Size = Marshal.SizeOf(typeof(Native.InterfaceData)) };
                for (int i = 0; Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref cls, i, ref data); i++)
                {
                    int need;
                    Native.GetInterfaceDetail(set, ref data, IntPtr.Zero, 0, out need, IntPtr.Zero);
                    if (need <= 0) continue;
                    IntPtr detail = Marshal.AllocHGlobal(need);
                    try
                    {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (!Native.GetInterfaceDetail(set, ref data, detail, need, out need, IntPtr.Zero)) continue;
                        HidNode node = Inspect(Marshal.PtrToStringUni(new IntPtr(detail.ToInt64() + 4)).ToLowerInvariant());
                        if (node != null) list.Add(node);
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                }
            }
            finally { Native.SetupDiDestroyDeviceInfoList(set); }
            return list;
        }

        private static HidNode Inspect(string path)
        {
            using (SafeFileHandle h = Native.Open(path, false))
            {
                if (h.IsInvalid) return null;
                var a = new Native.HidAttributes { Size = Marshal.SizeOf(typeof(Native.HidAttributes)) };
                IntPtr pre;
                if (!Native.HidD_GetAttributes(h, ref a) || !Native.HidD_GetPreparsedData(h, out pre)) return null;
                try
                {
                    var c = new byte[64];
                    Native.HidP_GetCaps(pre, c);
                    var name = new StringBuilder(127);
                    bool named = Native.HidD_GetProductString(h, name, 252);
                    return new HidNode
                    {
                        Path = path, Vid = a.Vid, Pid = a.Pid, Product = named ? name.ToString().Trim() : "",
                        Usage = BitConverter.ToUInt16(c, 0), UsagePage = BitConverter.ToUInt16(c, 2),
                        InLen = BitConverter.ToUInt16(c, 4), OutLen = BitConverter.ToUInt16(c, 6), FeatureLen = BitConverter.ToUInt16(c, 8)
                    };
                }
                finally { Native.HidD_FreePreparsedData(pre); }
            }
        }
    }

    /// <summary>An open HID collection with one read always in flight, so no answer is missed.</summary>
    internal sealed class HidChannel : IDisposable
    {
        private readonly FileStream stream;
        private readonly byte[] buffer;
        private IAsyncResult pending;
        public readonly SafeFileHandle Handle;

        private HidChannel(SafeFileHandle h, int inLen)
        {
            Handle = h; buffer = new byte[inLen];
            stream = new FileStream(h, FileAccess.ReadWrite, inLen, true);
            Arm();
        }

        public static HidChannel Open(HidNode node)
        {
            SafeFileHandle h = Native.Open(node.Path, true);
            if (h.IsInvalid) { h.Dispose(); return null; }
            return new HidChannel(h, node.InLen);
        }

        public WaitHandle Ready { get { return pending.AsyncWaitHandle; } }

        private void Arm() { pending = stream.BeginRead(buffer, 0, buffer.Length, null, null); }

        /// <summary>Takes the finished read and starts the next one.</summary>
        public byte[] Take()
        {
            IAsyncResult done = pending;
            pending = null;
            int n = stream.EndRead(done);
            var copy = new byte[n];
            Array.Copy(buffer, copy, n);
            Arm();
            return copy;
        }

        public void Write(byte[] report) { stream.Write(report, 0, report.Length); stream.Flush(); }

        public void Dispose()
        {
            // The read must be finished before the handle goes away.
            try
            {
                Native.CancelIoEx(Handle, IntPtr.Zero);
                if (pending != null && pending.AsyncWaitHandle.WaitOne(1000)) stream.EndRead(pending);
            }
            catch (IOException) { }
            catch (OperationCanceledException) { }
            try { stream.Dispose(); } catch (IOException) { }
        }
    }

    public static class Scanner
    {
        /// <summary>Reads every device it can. One failing provider never hides the others.</summary>
        public static List<Reading> Scan(Action<string> log)
        {
            var found = new List<Reading>();
            var claimed = new HashSet<string>(); // "vid:pid" handled by a vendor provider
            List<HidNode> nodes = new List<HidNode>();
            Attempt("hid list", log, delegate { nodes = HidNode.Enumerate(); });
            Attempt("bluetooth", log, delegate { found.AddRange(WindowsBluetooth.Read()); });
            Attempt("receiver FFB5", log, delegate { found.AddRange(FfB5Receivers.Read(nodes, claimed)); });
            Attempt("logitech", log, delegate { found.AddRange(Logitech.Read(nodes, claimed)); });
            Attempt("razer", log, delegate { found.AddRange(Razer.Read(nodes, claimed)); });
            Attempt("standard hid", log, delegate { found.AddRange(StandardHid.Read(nodes, claimed)); });
            // A Bluetooth controller already has an exact level from Windows; do not list it twice.
            Attempt("xbox", log, delegate { if (!found.Any(r => r.Kind == Kind.Gamepad && r.HasLevel)) found.AddRange(Xbox.Read()); });
            Attempt("other receivers", log, delegate { found.AddRange(UnknownReceivers.Read(nodes, claimed)); });
            return found.GroupBy(r => r.Id).Select(g => g.OrderByDescending(r => r.HasLevel).First()).ToList();
        }

        private static void Attempt(string name, Action<string> log, Action work)
        {
            Stopwatch t = Stopwatch.StartNew();
            string result = "ok";
            try { work(); }
            catch (Exception ex) { result = ex.GetType().Name + ": " + ex.Message; }
            if (log != null) log(name + ": " + result + " (" + t.ElapsedMilliseconds + " ms)");
        }

        internal static string Key(HidNode n) { return n.Vid.ToString("X4") + ":" + n.Pid.ToString("X4"); }
    }

    /// <summary>Bluetooth earbuds, headsets, mice, keyboards, pens: Windows itself keeps their level.</summary>
    internal static class WindowsBluetooth
    {
        private static Native.PropKey battery = new Native.PropKey("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2);
        private static Native.PropKey connected = new Native.PropKey("83DA6326-97A6-4088-9453-A1923F573B29", 15);
        private static Native.PropKey container = new Native.PropKey("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C", 2);
        private static Native.PropKey friendlyName = new Native.PropKey("A45C254E-DF1C-4EFD-8020-67D146A850E0", 14);
        private static Native.PropKey className = new Native.PropKey("A45C254E-DF1C-4EFD-8020-67D146A850E0", 9);
        private static Native.PropKey bluetoothClass = new Native.PropKey("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A", 10);

        private sealed class Group { public string Name; public bool IsDevice, Connected; public int? Percent; public Kind Kind; }

        public static List<Reading> Read()
        {
            var groups = new Dictionary<Guid, Group>();
            IntPtr set = Native.GetAllDevs(IntPtr.Zero, null, IntPtr.Zero, 0x06); // PRESENT | ALLCLASSES
            if (set == new IntPtr(-1)) return new List<Reading>();
            try
            {
                var dev = new Native.DevInfo { Size = Marshal.SizeOf(typeof(Native.DevInfo)) };
                var id = new StringBuilder(400);
                for (int i = 0; Native.SetupDiEnumDeviceInfo(set, i, ref dev); i++)
                {
                    byte[] c = Get(set, ref dev, ref container);
                    if (c == null || c.Length != 16) continue;
                    var key = new Guid(c);
                    if (key == Guid.Empty || key == new Guid("00000000-0000-0000-FFFF-FFFFFFFFFFFF")) continue; // the computer itself
                    Group g;
                    if (!groups.TryGetValue(key, out g)) groups[key] = g = new Group();

                    byte[] level = Get(set, ref dev, ref battery);
                    if (level != null && level.Length >= 1 && level[0] <= 100) g.Percent = level[0];

                    string cls = Text(Get(set, ref dev, ref className));
                    if (g.Kind == Kind.Other)
                        g.Kind = cls == "Mouse" ? Kind.Mouse : cls == "Keyboard" ? Kind.Keyboard : cls == "AudioEndpoint" ? Kind.Headphones : Kind.Other;

                    id.Length = 0;
                    if (!Native.GetInstanceId(set, ref dev, id, id.Capacity, IntPtr.Zero)) continue;
                    string instance = id.ToString().ToUpperInvariant();
                    if (!instance.StartsWith(@"BTHENUM\DEV_") && !instance.StartsWith(@"BTHLE\DEV_")) continue;
                    g.IsDevice = true;
                    g.Name = Text(Get(set, ref dev, ref friendlyName)) ?? g.Name;
                    byte[] on = Get(set, ref dev, ref connected);
                    if (on != null && on.Length > 0 && on[0] != 0) g.Connected = true;
                    byte[] cod = Get(set, ref dev, ref bluetoothClass);
                    if (cod != null && cod.Length == 4)
                    {
                        Kind k = Wire.KindFromBluetoothClass(BitConverter.ToUInt32(cod, 0));
                        if (k != Kind.Other) g.Kind = k;
                    }
                }
            }
            finally { Native.SetupDiDestroyDeviceInfoList(set); }

            // Windows keeps the last level of a disconnected device, so only connected ones count as current.
            return groups.Where(p => p.Value.IsDevice && p.Value.Connected).Select(p => new Reading
            {
                Id = "bt-" + p.Key.ToString("N"), Name = p.Value.Name ?? "Bluetooth device", Kind = p.Value.Kind,
                Percent = p.Value.Percent, Source = "Bluetooth"
            }).ToList();
        }

        private static byte[] Get(IntPtr set, ref Native.DevInfo dev, ref Native.PropKey key)
        {
            var buffer = new byte[512];
            int type, size;
            if (!Native.GetProperty(set, ref dev, ref key, out type, buffer, buffer.Length, out size, 0)) return null;
            return buffer.Take(size).ToArray();
        }

        private static string Text(byte[] raw)
        {
            string s = raw == null ? null : Encoding.Unicode.GetString(raw).TrimEnd('\0').Trim();
            return string.IsNullOrEmpty(s) ? null : s;
        }
    }

    /// <summary>
    /// Low-cost 2.4G receivers with usage page FFB5 / report B5. The query was tested on 09DA:0025 and is
    /// documented for 1EA7:0064; other receivers are left alone rather than sent bytes nobody has tried.
    /// </summary>
    internal static class FfB5Receivers
    {
        private static readonly Dictionary<string, string> Known = new Dictionary<string, string> {
            { "09DA:0025", "A4Tech wireless mouse" }, { "1EA7:0064", "Inphic wireless mouse" } };

        public static IEnumerable<Reading> Read(List<HidNode> nodes, HashSet<string> claimed)
        {
            var result = new List<Reading>();
            foreach (HidNode node in nodes.Where(n => n.UsagePage == 0xFFB5 && n.InLen == 8 && n.OutLen == 8 && Known.ContainsKey(Scanner.Key(n))))
            {
                claimed.Add(Scanner.Key(node));
                result.Add(new Reading
                {
                    Id = "usb-" + Scanner.Key(node), Name = Known[Scanner.Key(node)], Kind = Kind.Mouse,
                    Source = "USB receiver", MayStick = true, Percent = Query(node)
                });
            }
            return result;
        }

        private static int? Query(HidNode node)
        {
            using (HidChannel ch = HidChannel.Open(node))
            {
                if (ch == null) return null;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    // This firmware only listens on the control endpoint.
                    if (Native.HidD_SetOutputReport(ch.Handle, Wire.FfB5Query(), 8) && ch.Ready.WaitOne(1500))
                    {
                        byte[] reply = ch.Take();
                        int? percent = Wire.ParseFfB5(reply, reply.Length);
                        if (percent.HasValue) return percent;
                    }
                    Thread.Sleep(120);
                }
                return null;
            }
        }
    }

    /// <summary>Logitech receivers (Unifying, Bolt, Lightspeed) and directly connected devices, over HID++ 2.0.</summary>
    internal static class Logitech
    {
        private const int TimeoutMs = 700;

        public static IEnumerable<Reading> Read(List<HidNode> nodes, HashSet<string> claimed)
        {
            var result = new List<Reading>();
            var interfaces = nodes.Where(n => n.Vid == 0x046D && !n.IsBluetooth && (n.UsagePage & 0xFF00) == 0xFF00 && (n.OutLen == 7 || n.OutLen == 20))
                                  .GroupBy(n => n.InterfaceKey);
            foreach (var group in interfaces)
            {
                HidNode s = group.FirstOrDefault(n => n.OutLen == 7), l = group.FirstOrDefault(n => n.OutLen == 20);
                if (l == null) continue;
                HidChannel shortCh = null, longCh = null;
                try
                {
                    longCh = HidChannel.Open(l);
                    if (longCh == null) continue;
                    if (s != null) shortCh = HidChannel.Open(s);
                    bool receiver = (l.Pid & 0xFF00) == 0xC500;
                    for (int slot = 1; slot <= (receiver ? 6 : 1); slot++)
                    {
                        Reading r = ReadDevice(shortCh, longCh, (byte)(receiver ? slot : 0xFF), l);
                        if (r != null) { result.Add(r); claimed.Add(Scanner.Key(l)); }
                    }
                }
                catch (IOException) { } // unplugged while reading
                finally { if (shortCh != null) shortCh.Dispose(); if (longCh != null) longCh.Dispose(); }
            }
            return result;
        }

        private static Reading ReadDevice(HidChannel s, HidChannel l, byte device, HidNode node)
        {
            // An empty slot or a sleeping device fails this first lookup.
            byte nameFeature = Feature(s, l, device, 0x0005);
            if (nameFeature == 0) return null;
            byte unified = Feature(s, l, device, 0x1004);
            byte status = unified != 0 ? (byte)0 : Feature(s, l, device, 0x1000);
            byte voltage = unified != 0 || status != 0 ? (byte)0 : Feature(s, l, device, 0x1001);
            if (unified == 0 && status == 0 && voltage == 0) return null;

            var r = new Reading { Source = device == 0xFF ? "USB" : "USB receiver" };
            byte[] a;
            if (unified != 0 && (a = Ask(s, l, device, unified, 1)) != null)
            {
                r.Charging = Wire.LogiCharging(a[2]);
                if (a[0] > 0 && a[0] <= 100) r.Percent = a[0];
                else r.Coarse = a[1] >= 8 ? "Full" : a[1] >= 4 ? "Medium" : a[1] >= 2 ? "Low" : "Empty";
            }
            else if (status != 0 && (a = Ask(s, l, device, status, 0)) != null)
            {
                r.Charging = Wire.LogiCharging(a[2]);
                if (a[0] > 0 && a[0] <= 100) r.Percent = a[0]; // 0 means unknown, common while charging
            }
            else if (voltage != 0 && (a = Ask(s, l, device, voltage, 0)) != null)
            {
                r.Charging = (a[2] & 0x80) != 0;
                r.Percent = Wire.VoltagePercent((a[0] << 8) | a[1]);
            }

            {
                byte[] size = Ask(s, l, device, nameFeature, 0);
                var name = new StringBuilder();
                while (size != null && name.Length < size[0])
                {
                    byte[] part = Ask(s, l, device, nameFeature, 1, (byte)name.Length);
                    if (part == null) break;
                    int before = name.Length;
                    foreach (byte b in part) { if (b == 0 || name.Length >= size[0]) break; name.Append((char)b); }
                    if (name.Length == before) break;
                }
                if (name.Length > 0) r.Name = name.ToString();
                byte[] kind = Ask(s, l, device, nameFeature, 2);
                if (kind != null) r.Kind = kind[0] == 0 || kind[0] == 2 ? Kind.Keyboard : kind[0] == 3 || kind[0] == 5 ? Kind.Mouse : kind[0] == 8 ? Kind.Headphones : Kind.Other;
            }
            r.Id = "logi-" + node.Pid.ToString("X4") + "-" + device.ToString("X2");
            if (!r.HasLevel && r.Name == null) r.Name = "Logitech device";
            return r;
        }

        private static byte Feature(HidChannel s, HidChannel l, byte device, int id)
        {
            byte[] a = Ask(s, l, device, 0, 0, (byte)(id >> 8), (byte)id);
            return a == null ? (byte)0 : a[0];
        }

        /// <summary>Sends one request and returns the parameters of its answer, or null.</summary>
        private static byte[] Ask(HidChannel s, HidChannel l, byte device, byte feature, byte function, params byte[] args)
        {
            byte[] request = Wire.LogiRequest(s == null, device, feature, function, args);
            (s ?? l).Write(request);
            Stopwatch t = Stopwatch.StartNew();
            while (t.ElapsedMilliseconds < TimeoutMs)
            {
                WaitHandle[] waits = s == null ? new[] { l.Ready } : new[] { l.Ready, s.Ready };
                int hit = WaitHandle.WaitAny(waits, (int)Math.Max(1, TimeoutMs - t.ElapsedMilliseconds));
                if (hit == WaitHandle.WaitTimeout) return null;
                byte[] reply = (hit == 0 ? l : s).Take();
                int match = Wire.LogiMatch(reply, reply.Length, request);
                if (match < 0) return null;
                if (match > 0) return reply.Skip(4).ToArray();
            }
            return null;
        }
    }

    /// <summary>Razer wireless mice and keyboards. Only models with a published battery command are queried.</summary>
    internal static class Razer
    {
        private static readonly Dictionary<int, byte> Models = Build();

        private static Dictionary<int, byte> Build()
        {
            var m = new Dictionary<int, byte>();
            Action<byte, int[]> add = delegate(byte transaction, int[] pids) { foreach (int p in pids) m[p] = transaction; };
            add(0x3F, new[] { 0x59, 0x5A, 0x72, 0x73, 0x7C, 0x7D, 0x25A });
            add(0x1F, new[] { 0x8F, 0x90, 0x88, 0x86, 0x6F, 0x70, 0x62, 0x94, 0xE0, 0x77, 0x80, 0x9C, 0xA6, 0xA5, 0x9E, 0x9F, 0xDB, 0xDA, 0xB0, 0xAF,
                0xB7, 0xB6, 0xC3, 0xC2, 0xC4, 0xC5, 0xB3, 0xAA, 0xAB, 0xCB, 0xCC, 0xCD, 0xD6, 0xD7, 0x9A, 0xA7, 0xA8, 0xB4, 0xB8, 0xB9, 0xD4, 0xD3,
                0xBE, 0xBF, 0xE5, 0xE6, 0xC0, 0xC1, 0xDE, 0xDF, 0xC8, 0xC7, 0xD0, 0xD1, 0x258, 0x2B9, 0x2CD, 0x292, 0x298, 0x2D7, 0x2D4 });
            add(0x9F, new[] { 0x25C, 0x271, 0x2BA, 0x290, 0x296, 0x2D5, 0x2D2 });
            add(0xFF, new[] { 0x1F, 0x24, 0x25, 0x32, 0x3E, 0x3F, 0x44, 0x45, 0x7A, 0x7B, 0x83 });
            return m;
        }

        public static IEnumerable<Reading> Read(List<HidNode> nodes, HashSet<string> claimed)
        {
            var result = new List<Reading>();
            foreach (var group in nodes.Where(n => n.Vid == 0x1532 && !n.IsBluetooth && n.FeatureLen == Wire.RazerLength && Models.ContainsKey(n.Pid)).GroupBy(n => n.Pid))
            {
                var r = new Reading
                {
                    Id = "razer-" + group.Key.ToString("X4"), Kind = group.Key >= 0x200 ? Kind.Keyboard : Kind.Mouse, Source = "USB receiver",
                    Name = group.Select(n => n.Product).FirstOrDefault(p => p.Length > 0) ?? "Razer device"
                };
                claimed.Add(Scanner.Key(group.First()));
                foreach (HidNode node in group)
                {
                    int? level = Ask(node, Models[group.Key], 0x80);
                    if (!level.HasValue || level.Value == 0) continue; // 0 is what a sleeping device returns
                    r.Percent = Wire.RazerPercent((byte)level.Value);
                    r.Charging = Ask(node, Models[group.Key], 0x84) == 1;
                    break;
                }
                result.Add(r);
            }
            return result;
        }

        private static int? Ask(HidNode node, byte transaction, byte command)
        {
            using (SafeFileHandle h = Native.Open(node.Path, false))
            {
                if (h.IsInvalid || !Native.HidD_SetFeature(h, Wire.RazerRequest(transaction, command), Wire.RazerLength)) return null;
                for (int i = 0; i < 8; i++)
                {
                    Thread.Sleep(60);
                    var reply = new byte[Wire.RazerLength];
                    if (!Native.HidD_GetFeature(h, reply, reply.Length)) return null;
                    if (Wire.RazerOk(reply, command)) return reply[10];
                    if (reply[1] > 2) return null; // failed, timed out or not supported
                }
                return null;
            }
        }
    }

    /// <summary>Any USB device that follows the HID standard for battery strength.</summary>
    internal static class StandardHid
    {
        public static IEnumerable<Reading> Read(List<HidNode> nodes, HashSet<string> claimed)
        {
            var result = new List<Reading>();
            // 0x84/0x85 at the top level is a UPS, not a wireless device.
            foreach (HidNode n in nodes.Where(n => !n.IsBluetooth && n.Vid != 0 && n.UsagePage != 0x84 && n.UsagePage != 0x85 && !claimed.Contains(Scanner.Key(n))))
            {
                int? percent = Query(n);
                if (!percent.HasValue) continue;
                result.Add(new Reading
                {
                    Id = "hid-" + Scanner.Key(n), Name = n.Product.Length > 0 ? n.Product : "Wireless device", Percent = percent, Source = "USB receiver",
                    Kind = KindOf(nodes.Where(x => x.Vid == n.Vid && x.Pid == n.Pid))
                });
            }
            foreach (Reading r in result) claimed.Add(r.Id.Substring(4));
            return result;
        }

        internal static Kind KindOf(IEnumerable<HidNode> nodes)
        {
            List<int> usages = nodes.Where(n => n.UsagePage == 1).Select(n => n.Usage).ToList();
            if (nodes.Any(n => n.UsagePage == 0x0D && n.Usage == 2)) return Kind.Pen;
            if (nodes.Any(n => n.UsagePage == 0x0B)) return Kind.Headphones;
            // Many mouse receivers also expose a keyboard for their extra buttons, so mouse wins.
            return usages.Contains(4) || usages.Contains(5) ? Kind.Gamepad : usages.Contains(2) ? Kind.Mouse : usages.Contains(6) ? Kind.Keyboard : Kind.Other;
        }

        private static int? Query(HidNode node)
        {
            using (SafeFileHandle h = Native.Open(node.Path, false))
            {
                IntPtr pre;
                if (h.IsInvalid || !Native.HidD_GetPreparsedData(h, out pre)) return null;
                try
                {
                    var caps = new byte[64];
                    Native.HidP_GetCaps(pre, caps);
                    foreach (int type in new[] { 0, 2 }) // input, feature
                    {
                        ushort count = BitConverter.ToUInt16(caps, type == 0 ? 48 : 60);
                        int length = type == 0 ? node.InLen : node.FeatureLen;
                        if (count == 0 || length == 0) continue;
                        var v = new byte[72 * count];
                        Native.HidP_GetValueCaps(type, v, ref count, pre);
                        for (int o = 0; o < 72 * count; o += 72)
                        {
                            ushort page = BitConverter.ToUInt16(v, o), usage = BitConverter.ToUInt16(v, o + 56);
                            bool match = (page == 0x06 && usage == 0x20) || (page == 0x85 && (usage == 0x64 || usage == 0x65));
                            if (!match) continue;
                            var report = new byte[length];
                            report[0] = v[o + 2];
                            bool ok = type == 0 ? Native.HidD_GetInputReport(h, report, length) : Native.HidD_GetFeature(h, report, length);
                            uint value;
                            int max = BitConverter.ToInt32(v, o + 44);
                            if (!ok || max <= 0 || Native.HidP_GetUsageValue(type, page, BitConverter.ToUInt16(v, o + 6), usage, out value, pre, report, length) != 0x00110000) continue;
                            if (value > 0 && value <= max) return (int)Math.Round(value * 100.0 / max); // 0 = nothing reported yet
                        }
                    }
                    return null;
                }
                finally { Native.HidD_FreePreparsedData(pre); }
            }
        }
    }

    /// <summary>Xbox controllers report four steps, not a percentage.</summary>
    internal static class Xbox
    {
        public static IEnumerable<Reading> Read()
        {
            var result = new List<Reading>();
            for (int i = 0; i < 4; i++)
            {
                var info = new byte[2];
                if (Native.XInputGetState(i, new byte[16]) != 0 || Native.XInputGetBatteryInformation(i, 0, info) != 0) continue;
                if ((info[0] != 2 && info[0] != 3) || info[1] > 3) continue; // wired, or level unknown
                result.Add(new Reading { Id = "xbox-" + i, Name = i == 0 ? "Xbox controller" : "Xbox controller " + (i + 1), Kind = Kind.Gamepad, Coarse = Levels.CoarseNames[info[1]], Source = "Xbox wireless" });
            }
            return result;
        }
    }

    /// <summary>Receivers that are plugged in but whose battery protocol is unknown. Listed, never queried.</summary>
    internal static class UnknownReceivers
    {
        public static IEnumerable<Reading> Read(List<HidNode> nodes, HashSet<string> claimed)
        {
            return nodes.Where(n => !n.IsBluetooth && !claimed.Contains(Scanner.Key(n)))
                .GroupBy(n => Scanner.Key(n))
                .Where(g => g.Any(n => Regex.IsMatch(n.Product, @"2\.4\s?G|wireless|receiver|dongle", RegexOptions.IgnoreCase)))
                .Select(g => new Reading { Id = "usb-" + g.Key, Name = g.First(n => n.Product.Length > 0).Product, Kind = StandardHid.KindOf(g), Source = "USB receiver" })
                .ToList();
        }
    }
}
