// Brightly: a Windows tray app for monitor brightness, contrast, color and a night light.
// Brightness, contrast, RGB and the night light are sent to each monitor over DDC/CI.
// Hue and saturation use the Windows fullscreen color effect, since most monitors do not support them over DDC/CI.
// The panel is WPF built in code (no XAML); the tray icon and its menu are WinForms.
// Build: build.cmd (uses the C# compiler that ships with Windows).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Win32;
using D = System.Drawing;
using D2 = System.Drawing.Drawing2D;
using WF = System.Windows.Forms;
using UniformGrid = System.Windows.Controls.Primitives.UniformGrid;

namespace BrightlyTray
{
    static class Native
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct PHYSICAL_MONITOR
        {
            public IntPtr hPhysicalMonitor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szPhysicalMonitorDescription;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor, rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        public const uint EDD_GET_DEVICE_INTERFACE_NAME = 1;
        public const int DISPLAY_DEVICE_ACTIVE = 1;

        [StructLayout(LayoutKind.Sequential)]
        public struct MAGCOLOREFFECT
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 25)] public float[] transform;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct AccentPolicy
        {
            public int AccentState, AccentFlags;
            public uint GradientColor;
            public int AnimationId;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WindowCompositionAttributeData
        {
            public int Attribute;
            public IntPtr Data;
            public int SizeOfData;
        }

        public delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr lprcMonitor, IntPtr dwData);

        [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool EnumDisplayDevices(string device, uint devNum, ref DISPLAY_DEVICE dd, uint flags);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr hIcon);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int index);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hWnd, int index, int value);
        [DllImport("user32.dll")] public static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool redraw);
        [DllImport("user32.dll")] static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr CreateDC(string driver, string device, string output, IntPtr devMode);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern bool SetDeviceGammaRamp(IntPtr dc, ushort[] ramp);

        [DllImport("dxva2.dll")] public static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint count);
        [DllImport("dxva2.dll")] public static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint count, [Out] PHYSICAL_MONITOR[] monitors);
        [DllImport("dxva2.dll")] public static extern bool DestroyPhysicalMonitors(uint count, PHYSICAL_MONITOR[] monitors);
        [DllImport("dxva2.dll")] public static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr hMonitor, byte code, IntPtr type, out uint cur, out uint max);
        [DllImport("dxva2.dll")] public static extern bool SetVCPFeature(IntPtr hMonitor, byte code, uint value);

        [DllImport("magnification.dll")] public static extern bool MagInitialize();
        [DllImport("magnification.dll")] public static extern bool MagUninitialize();
        [DllImport("magnification.dll")] public static extern bool MagSetFullscreenColorEffect(ref MAGCOLOREFFECT effect);

        // Blurs whatever is behind the window (the Windows 10 "acrylic" material). Tint is AABBGGRR.
        public static void EnableAcrylic(IntPtr hwnd, uint tint)
        {
            var accent = new AccentPolicy { AccentState = 4, AccentFlags = 2, GradientColor = tint };
            int size = Marshal.SizeOf(accent);
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new WindowCompositionAttributeData { Attribute = 19, Data = ptr, SizeOfData = size };
                SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
    }

    // MCCS feature codes.
    static class Vcp
    {
        public const byte Brightness = 0x10, Contrast = 0x12, Red = 0x16, Green = 0x18, Blue = 0x1A;
    }

    // Every connected monitor, each addressed by a stable key. Monitors that don't answer DDC/CI are listed too
    // (Ddc = false) so they can still be color matched in software. Values are fractions 0..1 of each monitor's own range.
    class Monitors
    {
        public class Info
        {
            public string Key, Name, Device;
            public Native.RECT Bounds;
            public bool Ddc;
        }

        class Mon
        {
            public string Key, Name, Device;
            public Native.RECT Bounds;
            public bool Ddc;
            public IntPtr Handle;
            public readonly Dictionary<byte, uint> Max = new Dictionary<byte, uint>();
            public readonly Dictionary<byte, uint> Last = new Dictionary<byte, uint>();
        }

        readonly object sync = new object();
        readonly List<Native.PHYSICAL_MONITOR[]> groups = new List<Native.PHYSICAL_MONITOR[]>();
        readonly List<Mon> mons = new List<Mon>();
        int seen;

        // Monitors Windows knows about, including ones that don't answer DDC/CI.
        public int Seen { get { lock (sync) return seen; } }

        public List<Info> List()
        {
            lock (sync)
            {
                var list = new List<Info>();
                foreach (var m in mons) list.Add(new Info { Key = m.Key, Name = m.Name, Device = m.Device, Bounds = m.Bounds, Ddc = m.Ddc });
                return list;
            }
        }

        public bool HasDdc(string key)
        {
            lock (sync)
            {
                var m = Find(key);
                return m != null && m.Ddc;
            }
        }

        public void Refresh()
        {
            var names = FriendlyNames();
            lock (sync)
            {
                foreach (var g in groups) Native.DestroyPhysicalMonitors((uint)g.Length, g);
                groups.Clear();
                mons.Clear();
                seen = 0;
                Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr hMon, IntPtr hdc, IntPtr rect, IntPtr data)
                {
                    var info = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFOEX)) };
                    if (!Native.GetMonitorInfo(hMon, ref info)) return true;
                    uint n;
                    if (!Native.GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out n) || n == 0) return true;
                    var arr = new Native.PHYSICAL_MONITOR[n];
                    if (!Native.GetPhysicalMonitorsFromHMONITOR(hMon, n, arr)) return true;
                    groups.Add(arr);
                    seen += (int)n;
                    List<string> ids = DeviceIds(info.szDevice);
                    for (int i = 0; i < arr.Length; i++)
                    {
                        uint cur, max;
                        bool ddc = Native.GetVCPFeatureAndVCPFeatureReply(arr[i].hPhysicalMonitor, Vcp.Brightness, IntPtr.Zero, out cur, out max) && max > 0;
                        string instance = i < ids.Count ? Instance(ids[i]) : null;
                        string name;
                        if (instance == null || !names.TryGetValue(instance, out name)) name = null;
                        var m = new Mon
                        {
                            Key = instance ?? info.szDevice + "#" + i, Name = name, Device = info.szDevice,
                            Bounds = info.rcMonitor, Ddc = ddc, Handle = arr[i].hPhysicalMonitor
                        };
                        if (ddc) m.Max[Vcp.Brightness] = max;
                        mons.Add(m);
                    }
                    return true;
                }, IntPtr.Zero);

                // Left to right, the way they sit on the desk.
                mons.Sort(delegate(Mon a, Mon b)
                {
                    int x = a.Bounds.Left.CompareTo(b.Bounds.Left);
                    return x != 0 ? x : a.Bounds.Top.CompareTo(b.Bounds.Top);
                });
                var counts = new Dictionary<string, int>();
                for (int i = 0; i < mons.Count; i++)
                {
                    if (mons[i].Name == null) mons[i].Name = "Display " + (i + 1);
                    int c;
                    counts.TryGetValue(mons[i].Name, out c);
                    counts[mons[i].Name] = ++c;
                    if (c > 1) mons[i].Name += " " + c;
                }
            }
        }

        // Device interface paths of the active monitors on one display output, such as
        // \\?\DISPLAY#HPN3712#5&2b5a3d8c&0&UID4352#{e6f07b5f-...}.
        static List<string> DeviceIds(string device)
        {
            var ids = new List<string>();
            var dd = new Native.DISPLAY_DEVICE { cb = Marshal.SizeOf(typeof(Native.DISPLAY_DEVICE)) };
            for (uint i = 0; Native.EnumDisplayDevices(device, i, ref dd, Native.EDD_GET_DEVICE_INTERFACE_NAME); i++)
            {
                if ((dd.StateFlags & Native.DISPLAY_DEVICE_ACTIVE) != 0) ids.Add(dd.DeviceID);
                dd.cb = Marshal.SizeOf(typeof(Native.DISPLAY_DEVICE));
            }
            return ids;
        }

        // Turns a device interface path into a PnP instance id like DISPLAY\HPN3712\5&2B5A3D8C&0&UID4352.
        static string Instance(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            string s = id.StartsWith(@"\\?\") ? id.Substring(4) : id;
            int guid = s.IndexOf("#{");
            if (guid >= 0) s = s.Substring(0, guid);
            return s.Replace('#', '\\').ToUpperInvariant();
        }

        // Model names ("HP 534pm") from each monitor's EDID, keyed by PnP instance id.
        static Dictionary<string, string> FriendlyNames()
        {
            var names = new Dictionary<string, string>();
            try
            {
                using (var search = new ManagementObjectSearcher(@"root\wmi", "SELECT InstanceName, UserFriendlyName FROM WmiMonitorID"))
                    foreach (ManagementObject o in search.Get())
                    {
                        var instance = o["InstanceName"] as string;
                        var chars = o["UserFriendlyName"] as ushort[];
                        if (instance == null || chars == null) continue;
                        var sb = new StringBuilder();
                        foreach (ushort c in chars) if (c != 0) sb.Append((char)c);
                        if (sb.Length == 0) continue;
                        // WMI adds a "_0" suffix to the instance id.
                        int u = instance.LastIndexOf('_');
                        if (u > 0) instance = instance.Substring(0, u);
                        names[instance.ToUpperInvariant()] = sb.ToString().Trim();
                    }
            }
            catch { }
            return names;
        }

        Mon Find(string key)
        {
            foreach (var m in mons) if (string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase)) return m;
            return null;
        }

        // Current value of one monitor, or -1 if it doesn't answer.
        public double Get(string key, byte code)
        {
            lock (sync)
            {
                var m = Find(key);
                if (m == null || !m.Ddc) return -1;
                m.Last.Remove(code);
                uint cur, max;
                if (!Native.GetVCPFeatureAndVCPFeatureReply(m.Handle, code, IntPtr.Zero, out cur, out max) || max == 0) return -1;
                m.Max[code] = max;
                return (double)cur / max;
            }
        }

        public bool Set(string key, byte code, double fraction)
        {
            lock (sync)
            {
                var m = Find(key);
                if (m == null || !m.Ddc) return false;
                uint max = MaxFor(m, code);
                if (max == 0) return false;
                uint v = (uint)Math.Round(Math.Max(0, Math.Min(1, fraction)) * max);
                uint last;
                if (m.Last.TryGetValue(code, out last) && last == v) return true;
                if (!Native.SetVCPFeature(m.Handle, code, v)) return false;
                m.Last[code] = v;
                return true;
            }
        }

        static uint MaxFor(Mon m, byte code)
        {
            uint cur, max;
            if (m.Max.TryGetValue(code, out max)) return max;
            if (Native.GetVCPFeatureAndVCPFeatureReply(m.Handle, code, IntPtr.Zero, out cur, out max) && max > 0)
            {
                m.Max[code] = max;
                return max;
            }
            return 0;
        }
    }

    // DDC/CI is slow (tens of ms per command), so writes go through one background thread
    // and only the newest value per monitor and feature is sent.
    class DdcQueue
    {
        readonly Monitors mons;
        readonly AutoResetEvent signal = new AutoResetEvent(false);
        readonly object sync = new object();
        readonly Dictionary<Tuple<string, byte>, double> pending = new Dictionary<Tuple<string, byte>, double>();

        public DdcQueue(Monitors mons)
        {
            this.mons = mons;
            new Thread(Work) { IsBackground = true, Name = "ddc" }.Start();
        }

        public void Set(string key, byte code, double fraction)
        {
            lock (sync) pending[Tuple.Create(key, code)] = fraction;
            signal.Set();
        }

        void Work()
        {
            while (true)
            {
                signal.WaitOne();
                while (true)
                {
                    Tuple<string, byte> target = null;
                    double value = 0;
                    lock (sync)
                    {
                        foreach (var kv in pending) { target = kv.Key; value = kv.Value; break; }
                        if (target != null) pending.Remove(target);
                    }
                    if (target == null) break;
                    if (!mons.Set(target.Item1, target.Item2, value) && mons.HasDdc(target.Item1))
                    {
                        // Handles go stale after sleep or a cable replug; re-enumerate once and retry.
                        mons.Refresh();
                        mons.Set(target.Item1, target.Item2, value);
                    }
                }
            }
        }
    }

    // Per-monitor gamma curves set through the graphics driver. Used for calibration, and for color on
    // monitors without DDC/CI. Windows rejects curves that stray too far from a straight line.
    static class GammaRamp
    {
        static readonly Dictionary<string, string> written = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // gamma: exponent per channel (1 = unchanged, higher = lighter mid-tones). scale: 0..1 per channel.
        public static bool Apply(string device, double[] gamma, double[] scale, bool force)
        {
            bool identity = true;
            for (int c = 0; c < 3; c++) if (gamma[c] != 1 || scale[c] != 1) identity = false;
            // Leave the curve alone if Brightly never changed it, so other software can use it.
            if (identity && !written.ContainsKey(device)) return true;
            string sig = string.Join(",", gamma[0], gamma[1], gamma[2], scale[0], scale[1], scale[2]);
            string last;
            if (!force && written.TryGetValue(device, out last) && last == sig) return true;

            var ramp = new ushort[768];
            for (int c = 0; c < 3; c++)
                for (int i = 0; i < 256; i++)
                {
                    double v = Math.Pow(i / 255.0, 1 / gamma[c]) * scale[c];
                    ramp[c * 256 + i] = (ushort)Math.Round(Math.Max(0, Math.Min(1, v)) * 65535);
                }
            IntPtr dc = Native.CreateDC("DISPLAY", device, null, IntPtr.Zero);
            if (dc == IntPtr.Zero) return false;
            bool ok = Native.SetDeviceGammaRamp(dc, ramp);
            Native.DeleteDC(dc);
            if (!ok) return false;
            if (identity) written.Remove(device);
            else written[device] = sig;
            return true;
        }

        // Puts back a straight curve on every display Brightly changed.
        public static void ResetAll()
        {
            var one = new[] { 1.0, 1.0, 1.0 };
            foreach (string device in new List<string>(written.Keys)) Apply(device, one, one, true);
        }

        // Makes the next Apply write again, for when other software may have replaced the curve.
        public static void Forget()
        {
            foreach (string device in new List<string>(written.Keys)) written[device] = "";
        }
    }

    class Settings
    {
        public int Hue = 0, Saturation = 100;
        public int Night = 0, Warmth = 50, Start = 21 * 60, End = 7 * 60;
        // Red, green and blue levels for each monitor, by monitor key.
        public readonly Dictionary<string, int[]> Rgb = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
        // Calibration for each monitor: red, green, blue gain (percent), red, green, blue gamma (x100),
        // brightness offset from the reference monitor.
        public readonly Dictionary<string, int[]> Cal = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
        // Whether calibration is applied and adjustments keep the monitors matched.
        public bool Linked;
        // The single red/green/blue setting from before colors were stored per monitor.
        public int[] Legacy;

        public static int[] NoCalibration() { return new[] { 100, 100, 100, 100, 100, 100, 0 }; }

        static string FilePath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Brightly", "settings.txt"); }
        }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int eq = line.LastIndexOf('=');
                    if (eq < 0) continue;
                    string name = line.Substring(0, eq), text = line.Substring(eq + 1);
                    if (name.StartsWith("rgb|"))
                    {
                        string[] parts = text.Split(',');
                        int r, g, b;
                        if (parts.Length == 3 && int.TryParse(parts[0], out r) && int.TryParse(parts[1], out g) && int.TryParse(parts[2], out b))
                            s.Rgb[name.Substring(4)] = new[] { r, g, b };
                        continue;
                    }
                    if (name.StartsWith("cal|"))
                    {
                        string[] parts = text.Split(',');
                        var cal = new int[7];
                        bool ok = parts.Length == 7;
                        for (int i = 0; ok && i < 7; i++) ok = int.TryParse(parts[i], out cal[i]);
                        if (ok) s.Cal[name.Substring(4)] = cal;
                        continue;
                    }
                    int v;
                    if (!int.TryParse(text, out v)) continue;
                    switch (name)
                    {
                        case "red": LegacyRgb(s)[0] = v; break;
                        case "green": LegacyRgb(s)[1] = v; break;
                        case "blue": LegacyRgb(s)[2] = v; break;
                        case "hue": s.Hue = v; break;
                        case "saturation": s.Saturation = v; break;
                        case "night": s.Night = v; break;
                        case "warmth": s.Warmth = v; break;
                        case "start": s.Start = v; break;
                        case "end": s.End = v; break;
                        case "linked": s.Linked = v != 0; break;
                    }
                }
            }
            catch { }
            return s;
        }

        static int[] LegacyRgb(Settings s)
        {
            if (s.Legacy == null) s.Legacy = new[] { 100, 100, 100 };
            return s.Legacy;
        }

        public void Save()
        {
            try
            {
                var lines = new List<string>
                {
                    "hue=" + Hue, "saturation=" + Saturation,
                    "night=" + Night, "warmth=" + Warmth, "start=" + Start, "end=" + End, "linked=" + (Linked ? 1 : 0)
                };
                foreach (var kv in Rgb) lines.Add("rgb|" + kv.Key + "=" + kv.Value[0] + "," + kv.Value[1] + "," + kv.Value[2]);
                foreach (var kv in Cal) lines.Add("cal|" + kv.Key + "=" + string.Join(",", kv.Value));
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, lines);
            }
            catch { }
        }
    }

    static class ColorMath
    {
        // Warmth 0..100 maps to 6500K (neutral) .. 1900K (candlelight).
        public static int Kelvin(int warmth) { return 6500 - warmth * 46; }

        // Per channel gain multipliers for the night light at the given strength 0..1.
        public static void NightFactors(double strength, int warmth, out double r, out double g, out double b)
        {
            double r0, g0, b0, r1, g1, b1;
            KelvinToRgb(6500, out r0, out g0, out b0);
            KelvinToRgb(6500 + (Kelvin(warmth) - 6500) * strength, out r1, out g1, out b1);
            r = Math.Min(1, r1 / r0);
            g = Math.Min(1, g1 / g0);
            b = Math.Min(1, b1 / b0);
        }

        // Tanner Helland's blackbody approximation.
        public static void KelvinToRgb(double kelvin, out double r, out double g, out double b)
        {
            double t = kelvin / 100;
            if (t <= 66)
            {
                r = 255;
                g = 99.4708025861 * Math.Log(t) - 161.1195681661;
            }
            else
            {
                r = 329.698727446 * Math.Pow(t - 60, -0.1332047592);
                g = 288.1221695283 * Math.Pow(t - 60, -0.0755148492);
            }
            if (t >= 66) b = 255;
            else if (t <= 19) b = 0;
            else b = 138.5177312231 * Math.Log(t - 10) - 305.0447927307;
            r = Math.Max(0, Math.Min(1, r / 255));
            g = Math.Max(0, Math.Min(1, g / 255));
            b = Math.Max(0, Math.Min(1, b / 255));
        }

        public static float[] Identity()
        {
            var t = new float[25];
            t[0] = t[6] = t[12] = t[18] = t[24] = 1;
            return t;
        }

        // Luminance preserving hue rotation and saturation, as a 5x5 row vector color matrix.
        public static float[] HueSaturation(int hueDegrees, int saturationPercent)
        {
            double a = hueDegrees * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
            double[,] h =
            {
                { 0.213 + c * 0.787 - s * 0.213, 0.715 - c * 0.715 - s * 0.715, 0.072 - c * 0.072 + s * 0.928 },
                { 0.213 - c * 0.213 + s * 0.143, 0.715 + c * 0.285 + s * 0.140, 0.072 - c * 0.072 - s * 0.283 },
                { 0.213 - c * 0.213 - s * 0.787, 0.715 - c * 0.715 + s * 0.715, 0.072 + c * 0.928 + s * 0.072 }
            };
            double v = saturationPercent / 100.0;
            double[,] sat =
            {
                { 0.213 + 0.787 * v, 0.715 - 0.715 * v, 0.072 - 0.072 * v },
                { 0.213 - 0.213 * v, 0.715 + 0.285 * v, 0.072 - 0.072 * v },
                { 0.213 - 0.213 * v, 0.715 - 0.715 * v, 0.072 + 0.928 * v }
            };
            var t = Identity();
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                {
                    double m = 0;
                    for (int k = 0; k < 3; k++) m += h[i, k] * sat[k, j];
                    t[j * 5 + i] = (float)m; // output i from input j, transposed for row vectors
                }
            return t;
        }
    }

    // Colors follow the Windows app theme (light or dark) and accent color.
    static class Palette
    {
        public static bool Light, TaskbarLight;
        public static Color Accent, Accent2, OnAccent, Text, Dim, Faint, Track, CardFill, CardStroke, ThumbCore;
        public static Color GlassTop, GlassBottom, StrokeHi, StrokeLo, Hover, Menu, MenuHover;
        public static uint AcrylicTint;
        public static readonly Color Good = Color.FromRgb(0x3D, 0xDC, 0x97), Bad = Color.FromRgb(0xFF, 0x5C, 0x6C);
        public static readonly Color Warm = Color.FromRgb(0xFF, 0xA2, 0x4C);
        public static readonly FontFamily Font = new FontFamily("Segoe UI");
        public static readonly FontFamily Icons = new FontFamily("Segoe MDL2 Assets");

        const string Personalize = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        public static void Load()
        {
            Light = ReadDword(Personalize, "AppsUseLightTheme", 0) == 1;
            TaskbarLight = ReadDword(Personalize, "SystemUsesLightTheme", 0) == 1;
            int abgr = ReadDword(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", unchecked((int)0xFFD77800));
            Color system = Color.FromRgb((byte)(abgr & 0xFF), (byte)((abgr >> 8) & 0xFF), (byte)((abgr >> 16) & 0xFF));

            // Keep the accent's hue but make it vivid, and pair it with a neighboring hue for gradients.
            double h, s, l;
            ToHsl(system, out h, out s, out l);
            if (s > 0.1) s = Math.Max(0.6, Math.Min(1, s * 1.4));
            Accent = FromHsl(h, s, Light ? 0.40 : 0.60);
            Accent2 = FromHsl(h + 40, s, Light ? 0.46 : 0.68);
            OnAccent = Luma(Accent) > 0.55 ? Color.FromRgb(0x0B, 0x0D, 0x12) : Colors.White;

            if (Light)
            {
                Text = Rgb(0x0F131A); Dim = Rgb(0x586274); Faint = Rgb(0x9AA2AF);
                Track = Alpha(Colors.Black, 0.10); CardFill = Alpha(Colors.White, 0.62); CardStroke = Alpha(Colors.Black, 0.07);
                ThumbCore = Colors.White;
                GlassTop = Color.FromArgb(0xD0, 0xF8, 0xFA, 0xFD); GlassBottom = Color.FromArgb(0xE2, 0xEC, 0xEF, 0xF5);
                StrokeHi = Colors.White; StrokeLo = Alpha(Colors.Black, 0.10);
                Hover = Alpha(Colors.Black, 0.06);
                Menu = Rgb(0xF7F8FA); MenuHover = Rgb(0xE6E9EF);
                AcrylicTint = 0x30F8F6F4;
            }
            else
            {
                Text = Rgb(0xF2F5FA); Dim = Rgb(0x8C97AA); Faint = Rgb(0x4E5869);
                Track = Alpha(Colors.White, 0.11); CardFill = Alpha(Colors.White, 0.045); CardStroke = Alpha(Colors.White, 0.08);
                ThumbCore = Rgb(0xF7F9FC);
                GlassTop = Color.FromArgb(0xC8, 0x17, 0x1B, 0x24); GlassBottom = Color.FromArgb(0xDC, 0x0B, 0x0D, 0x12);
                StrokeHi = Alpha(Colors.White, 0.30); StrokeLo = Alpha(Colors.White, 0.05);
                Hover = Alpha(Colors.White, 0.08);
                Menu = Rgb(0x1A1E26); MenuHover = Rgb(0x2B313C);
                AcrylicTint = 0x40120E0B;
            }
        }

        static int ReadDword(string key, string name, int fallback)
        {
            try
            {
                object v = Registry.GetValue(key, name, null);
                return v is int ? (int)v : fallback;
            }
            catch { return fallback; }
        }

        public static Color Rgb(int rgb) { return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb); }
        public static Color Alpha(Color c, double a) { return Color.FromArgb((byte)Math.Round(Math.Max(0, Math.Min(1, a)) * 255), c.R, c.G, c.B); }

        public static Color Mix(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        }

        static double Luma(Color c) { return (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255; }

        public static void ToHsl(Color c, out double h, out double s, out double l)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            l = (max + min) / 2;
            if (d == 0) { h = 0; s = 0; return; }
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h *= 60;
        }

        public static Color FromHsl(double h, double s, double l)
        {
            h = ((h % 360) + 360) % 360 / 360;
            double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
            return Color.FromRgb(ToByte(HueToRgb(p, q, h + 1 / 3.0)), ToByte(HueToRgb(p, q, h)), ToByte(HueToRgb(p, q, h - 1 / 3.0)));
        }

        static byte ToByte(double v) { return (byte)Math.Max(0, Math.Min(255, Math.Round(v * 255))); }

        static double HueToRgb(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1 / 6.0) return p + (q - p) * 6 * t;
            if (t < 1 / 2.0) return q;
            if (t < 2 / 3.0) return p + (q - p) * (2 / 3.0 - t) * 6;
            return p;
        }

        public static Color Kelvin(int kelvin)
        {
            double r, g, b;
            ColorMath.KelvinToRgb(kelvin, out r, out g, out b);
            return Color.FromRgb(ToByte(r), ToByte(g), ToByte(b));
        }

        public static SolidColorBrush Brush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public static LinearGradientBrush Gradient(Color a, Color b, bool diagonal)
        {
            var g = new LinearGradientBrush(a, b, new Point(0, 0), diagonal ? new Point(1, 1) : new Point(1, 0));
            g.Freeze();
            return g;
        }

        public static Effect Glow(Color c, double radius, double opacity)
        {
            var e = new DropShadowEffect { Color = c, BlurRadius = radius, ShadowDepth = 0, Opacity = opacity };
            e.Freeze();
            return e;
        }

        public static D.Color ToDrawing(Color c) { return D.Color.FromArgb(c.A, c.R, c.G, c.B); }
    }

    static class Parse
    {
        // Pulls a whole number out of text like "45", "45%", "-30 deg" or "3400K".
        public static bool TryNumber(string text, out int value)
        {
            var digits = new StringBuilder();
            foreach (char c in text.Trim())
            {
                if (char.IsDigit(c) || (c == '-' && digits.Length == 0)) digits.Append(c);
                else if (c == '.' || c == ',') break;
                else if (digits.Length > 0) break;
            }
            return int.TryParse(digits.ToString(), out value);
        }

        // Accepts "9pm", "9:30 PM", "21:30", "930p", "2130" or "7".
        public static bool TryTime(string text, out int minutes)
        {
            minutes = 0;
            string t = text.Trim().ToLowerInvariant().Replace(".", "").Replace(" ", "");
            if (t.EndsWith("a") || t.EndsWith("p")) t += "m";
            string suffix = "";
            if (t.EndsWith("am") || t.EndsWith("pm")) { suffix = t.Substring(t.Length - 2); t = t.Substring(0, t.Length - 2); }
            int h, m = 0;
            string[] parts = t.Split(':');
            if (parts.Length == 1 && t.Length > 2) parts = new[] { t.Substring(0, t.Length - 2), t.Substring(t.Length - 2) };
            if (parts.Length > 2 || !int.TryParse(parts[0], out h)) return false;
            if (parts.Length == 2 && !int.TryParse(parts[1], out m)) return false;
            if (m < 0 || m > 59) return false;
            if (suffix != "")
            {
                if (h < 1 || h > 12) return false;
                h = h % 12 + (suffix == "pm" ? 12 : 0);
            }
            else if (h < 0 || h > 23) return false;
            minutes = h * 60 + m;
            return true;
        }

        public static string Clock(int minutes) { return DateTime.Today.AddMinutes(minutes).ToString("h:mm tt"); }
    }

    static class Schedule
    {
        // Night light strength 0..1 at a minute of the day: fades in over `fade` minutes after start
        // and out over `fade` minutes before end. Handles schedules that cross midnight.
        public static double Strength(double minute, int start, int end, double fade)
        {
            double since = ((minute - start) % 1440 + 1440) % 1440;
            double length = ((end - start) % 1440 + 1440) % 1440;
            if (since >= length) return 0;
            return Math.Max(0, Math.Min(1, Math.Min(since / fade, (length - since) / fade)));
        }
    }

    static class Ui
    {
        public static readonly Duration Fast = new Duration(TimeSpan.FromMilliseconds(140));
        public static readonly Duration Medium = new Duration(TimeSpan.FromMilliseconds(260));

        public static TextBlock Text(string s, double size, Color c, FontWeight weight)
        {
            return new TextBlock
            {
                Text = s, FontSize = size, FontWeight = weight, FontFamily = Palette.Font,
                Foreground = Palette.Brush(c), VerticalAlignment = VerticalAlignment.Center
            };
        }

        public static TextBlock Glyph(string glyph, double size, Color c)
        {
            return new TextBlock
            {
                Text = glyph, FontSize = size, FontFamily = Palette.Icons, Foreground = Palette.Brush(c),
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
            };
        }

        // Small letter spaced caps label.
        public static TextBlock Caption(string s, Color c)
        {
            var sb = new StringBuilder();
            foreach (char ch in s.ToUpperInvariant())
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(ch);
            }
            return Text(sb.ToString(), 9.5, c, FontWeights.SemiBold);
        }

        public static Border Card(UIElement child, Thickness padding)
        {
            return new Border
            {
                Child = child, Padding = padding, CornerRadius = new CornerRadius(16),
                Background = Palette.Brush(Palette.CardFill), BorderBrush = Palette.Brush(Palette.CardStroke),
                BorderThickness = new Thickness(1)
            };
        }

        public static Clickable Step(string glyph, double size)
        {
            var b = new Clickable(Colors.Transparent, Palette.Hover, true)
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size / 2),
                Child = Glyph(glyph, size * 0.36, Palette.Dim)
            };
            return b;
        }

        public static Clickable Pill(string glyph, string text)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Glyph(glyph, 11, Palette.Dim));
            var label = Text(text, 12, Palette.Dim, FontWeights.Normal);
            label.Margin = new Thickness(6, 0, 0, 1);
            row.Children.Add(label);
            return new Clickable(Colors.Transparent, Palette.Hover, false)
            {
                Child = row, Padding = new Thickness(10, 4, 11, 4), CornerRadius = new CornerRadius(10)
            };
        }

        public static void Animate(IAnimatable target, DependencyProperty p, double to, Duration d)
        {
            target.BeginAnimation(p, new DoubleAnimation(to, d) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        public static void Snap(IAnimatable target, DependencyProperty p, double value)
        {
            target.BeginAnimation(p, null);
            ((DependencyObject)target).SetValue(p, value);
        }

        public static void AnimateColor(SolidColorBrush brush, Color to, Duration d)
        {
            brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, d));
        }
    }

    // Anything clickable with an animated hover fill. Steppers fire on press and repeat while held.
    class Clickable : Border
    {
        readonly SolidColorBrush fill;
        readonly DispatcherTimer repeat;
        Color rest, hot;
        public event Action Clicked;

        public Clickable(Color rest, Color hot, bool repeats)
        {
            this.rest = rest;
            this.hot = hot;
            fill = new SolidColorBrush(rest);
            Background = fill;
            Cursor = Cursors.Hand;
            if (repeats)
            {
                repeat = new DispatcherTimer();
                repeat.Tick += delegate { repeat.Interval = TimeSpan.FromMilliseconds(50); Fire(); };
            }
        }

        public void SetColors(Color newRest, Color newHot)
        {
            rest = newRest;
            hot = newHot;
            Ui.AnimateColor(fill, IsMouseOver ? hot : rest, Ui.Fast);
        }

        void Fire() { if (Clicked != null) Clicked(); }

        void Stop() { if (repeat != null) repeat.Stop(); }

        protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); Ui.AnimateColor(fill, hot, Ui.Fast); }

        protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); Ui.AnimateColor(fill, rest, Ui.Fast); Stop(); }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            e.Handled = true;
            CaptureMouse();
            if (repeat == null) return;
            Fire();
            repeat.Interval = TimeSpan.FromMilliseconds(400);
            repeat.Start();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            bool inside = IsMouseOver;
            ReleaseMouseCapture();
            Stop();
            if (repeat == null && inside) Fire();
        }
    }

    // Number that turns into a text box when clicked. Enter or clicking away commits, Esc cancels.
    class ValueBox : Border
    {
        readonly TextBox box;
        readonly SolidColorBrush fill = new SolidColorBrush(Colors.Transparent);
        readonly SolidColorBrush stroke = new SolidColorBrush(Colors.Transparent);
        bool editing;
        public Func<string> Display = delegate { return ""; };
        public Func<string> EditText;
        public Action<string> Commit = delegate { };
        public UIElement FocusAfter;

        public ValueBox(double fontSize, FontWeight weight, double minWidth)
        {
            CornerRadius = new CornerRadius(8);
            Background = fill;
            BorderBrush = stroke;
            BorderThickness = new Thickness(1);
            box = new TextBox
            {
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Foreground = Palette.Brush(Palette.Text), CaretBrush = Palette.Brush(Palette.Accent),
                SelectionBrush = Palette.Brush(Palette.Accent), FontFamily = Palette.Font, FontSize = fontSize,
                FontWeight = weight, TextAlignment = TextAlignment.Center, MinWidth = minWidth,
                Padding = new Thickness(3, 0, 3, 0), VerticalContentAlignment = VerticalAlignment.Center,
                FocusVisualStyle = null, Cursor = Cursors.IBeam
            };
            Child = box;

            box.GotKeyboardFocus += delegate
            {
                editing = true;
                box.Text = EditText != null ? EditText() : Display();
                box.Dispatcher.BeginInvoke(new Action(box.SelectAll), DispatcherPriority.Input);
                Ui.AnimateColor(fill, Palette.Hover, Ui.Fast);
                Ui.AnimateColor(stroke, Palette.Alpha(Palette.Accent, 0.8), Ui.Fast);
            };
            box.LostKeyboardFocus += delegate
            {
                if (editing)
                {
                    editing = false;
                    Commit(box.Text);
                }
                Refresh();
                Ui.AnimateColor(fill, IsMouseOver ? Palette.Hover : Colors.Transparent, Ui.Fast);
                Ui.AnimateColor(stroke, Colors.Transparent, Ui.Fast);
            };
            box.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Enter) { e.Handled = true; Leave(); }
                else if (e.Key == Key.Escape) { e.Handled = true; editing = false; Leave(); }
            };
        }

        void Leave()
        {
            if (FocusAfter != null) FocusAfter.Focus();
            else Keyboard.ClearFocus();
        }

        public void Refresh() { if (!editing) box.Text = Display(); }

        protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); if (!editing) Ui.AnimateColor(fill, Palette.Hover, Ui.Fast); }
        protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); if (!editing) Ui.AnimateColor(fill, Colors.Transparent, Ui.Fast); }
    }

    // Labelled slider: name and typeable value on top, [-] track [+] below.
    class Bar : StackPanel
    {
        readonly int min, max;
        readonly Track track;
        readonly ValueBox box;
        int val;
        public int Default, Origin;
        public Func<int, string> Format = delegate(int v) { return v.ToString(); };
        public Func<int, string> EditText = delegate(int v) { return v.ToString(); };
        public Func<int, int> FromTyped = delegate(int typed) { return typed; };
        public Func<double, Color> Spectrum; // when set, the whole track shows this gradient instead of a fill
        public Color FillFrom = Palette.Accent, FillTo = Palette.Accent2;
        public event Action<int> Changed; // user changes only

        public Bar(string name, int min, int max, int def, Func<int, string> format)
        {
            this.min = min;
            this.max = max;
            Default = def;
            Origin = min;
            val = def;
            Format = format;

            var head = new Grid { Margin = new Thickness(2, 0, 0, 0) };
            head.Children.Add(Ui.Text(name, 13, Palette.Text, FontWeights.Normal));
            box = new ValueBox(13, FontWeights.SemiBold, 50) { HorizontalAlignment = HorizontalAlignment.Right };
            box.Display = delegate { return Format(val); };
            box.EditText = delegate { return EditText(val); };
            box.Commit = delegate(string text)
            {
                int n;
                if (Parse.TryNumber(text, out n)) SetFromUser(FromTyped(n));
            };
            head.Children.Add(box);
            Children.Add(head);

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var minus = Ui.Step("", 28);
            var plus = Ui.Step("", 28);
            minus.Clicked += delegate { SetFromUser(val - 1); };
            plus.Clicked += delegate { SetFromUser(val + 1); };
            track = new Track(this);
            Grid.SetColumn(track, 1);
            Grid.SetColumn(plus, 2);
            row.Children.Add(minus);
            row.Children.Add(track);
            row.Children.Add(plus);
            Children.Add(row);

            box.FocusAfter = track;
            box.Refresh();
        }

        public int Min { get { return min; } }
        public int Max { get { return max; } }
        public int Value { get { return val; } }

        int Clamp(int v) { return Math.Max(min, Math.Min(max, v)); }
        public double Fraction(int v) { return (double)(v - min) / (max - min); }

        public void Set(int v)
        {
            val = Clamp(v);
            track.InvalidateVisual();
            box.Refresh();
        }

        public void SetFromUser(int v)
        {
            v = Clamp(v);
            if (v == val) return;
            Set(v);
            if (Changed != null) Changed(val);
        }
    }

    class Track : FrameworkElement
    {
        public static readonly DependencyProperty HoverProperty = DependencyProperty.Register("Hover", typeof(double), typeof(Track),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

        const double Pad = 12, Thick = 6;
        readonly Bar bar;
        bool dragging;

        public Track(Bar bar)
        {
            this.bar = bar;
            Height = 30;
            Focusable = true;
            FocusVisualStyle = null;
            Cursor = Cursors.Hand;
            Margin = new Thickness(2, 0, 2, 0);
        }

        double X(double fraction) { return Pad + Math.Max(0, ActualWidth - 2 * Pad) * fraction; }

        void SetFromX(double x)
        {
            double f = (x - Pad) / Math.Max(1, ActualWidth - 2 * Pad);
            bar.SetFromUser(bar.Min + (int)Math.Round(f * (bar.Max - bar.Min)));
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, cy = ActualHeight / 2, f = bar.Fraction(bar.Value), x = X(f);
            double hover = (double)GetValue(HoverProperty);
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, ActualHeight)); // whole strip is clickable
            var trackRect = new Rect(Pad, cy - Thick / 2, Math.Max(0, w - 2 * Pad), Thick);
            Color thumb;

            if (bar.Spectrum != null)
            {
                var stops = new GradientStopCollection();
                for (int i = 0; i <= 12; i++) stops.Add(new GradientStop(bar.Spectrum(i / 12.0), i / 12.0));
                dc.DrawRoundedRectangle(new LinearGradientBrush(stops, 0), null, trackRect, Thick / 2, Thick / 2);
                thumb = bar.Spectrum(f);
            }
            else
            {
                dc.DrawRoundedRectangle(Palette.Brush(Palette.Track), null, trackRect, Thick / 2, Thick / 2);
                double x0 = X(bar.Fraction(bar.Origin)), a = Math.Min(x0, x), b = Math.Max(x0, x);
                if (b - a > 0.5)
                {
                    // Soft glow under the fill, then the fill itself.
                    var glowRect = new Rect(a - 3, cy - Thick / 2 - 3, b - a + 6, Thick + 6);
                    dc.DrawRoundedRectangle(Palette.Brush(Palette.Alpha(bar.FillTo, 0.16 + 0.08 * hover)), null, glowRect, Thick, Thick);
                    var fill = new LinearGradientBrush(bar.FillFrom, bar.FillTo, new Point(0, 0), new Point(1, 0));
                    dc.DrawRoundedRectangle(fill, null, new Rect(a, cy - Thick / 2, b - a, Thick), Thick / 2, Thick / 2);
                }
                thumb = bar.FillTo;
            }

            double r = 8 + 2 * hover + (dragging ? 1 : 0);
            var halo = new RadialGradientBrush(Palette.Alpha(thumb, 0.40 + 0.25 * hover), Palette.Alpha(thumb, 0));
            dc.DrawEllipse(halo, null, new Point(x, cy), r + 9, r + 9);
            dc.DrawEllipse(Palette.Brush(Palette.ThumbCore), new Pen(Palette.Brush(thumb), 3), new Point(x, cy), r - 1.5, r - 1.5);
            if (IsKeyboardFocused)
                dc.DrawEllipse(null, new Pen(Palette.Brush(Palette.Alpha(Palette.Text, 0.45)), 1), new Point(x, cy), r + 3, r + 3);
        }

        protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); Ui.Animate(this, HoverProperty, 1, Ui.Fast); }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (!dragging) Ui.Animate(this, HoverProperty, 0, Ui.Fast);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            e.Handled = true;
            Focus();
            if (e.ClickCount == 2) { bar.SetFromUser(bar.Default); return; }
            dragging = true;
            CaptureMouse();
            SetFromX(e.GetPosition(this).X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging) SetFromX(e.GetPosition(this).X);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!dragging) return;
            dragging = false;
            ReleaseMouseCapture();
            if (!IsMouseOver) Ui.Animate(this, HoverProperty, 0, Ui.Fast);
            InvalidateVisual();
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            e.Handled = true;
            int step = Math.Max(1, (bar.Max - bar.Min) / 50);
            bar.SetFromUser(bar.Value + (e.Delta > 0 ? step : -step));
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            int page = Math.Max(1, (bar.Max - bar.Min) / 10);
            switch (e.Key)
            {
                case Key.Left: case Key.Down: bar.SetFromUser(bar.Value - 1); break;
                case Key.Right: case Key.Up: bar.SetFromUser(bar.Value + 1); break;
                case Key.PageDown: bar.SetFromUser(bar.Value - page); break;
                case Key.PageUp: bar.SetFromUser(bar.Value + page); break;
                case Key.Home: bar.SetFromUser(bar.Min); break;
                case Key.End: bar.SetFromUser(bar.Max); break;
                default: return;
            }
            e.Handled = true;
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); InvalidateVisual(); }
        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); InvalidateVisual(); }
    }

    // Brightness ring: a 270 degree arc with ticks, a big typeable readout and steppers in the gap.
    class Dial : Grid
    {
        public static readonly DependencyProperty ShownProperty = DependencyProperty.Register("Shown", typeof(double), typeof(Dial),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty HoverProperty = DependencyProperty.Register("Hover", typeof(double), typeof(Dial),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

        const double StartAngle = 135, Sweep = 270, Thick = 10, Inset = 20;
        readonly ValueBox box;
        int val;
        bool dragging;
        public event Action<int> Changed; // user changes only

        public Dial(double size)
        {
            Width = size;
            Height = size;
            Background = Brushes.Transparent;
            Focusable = true;
            FocusVisualStyle = null;

            var center = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };
            var number = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            box = new ValueBox(40, FontWeights.Light, 0);
            box.Display = delegate { return val.ToString(); };
            box.Commit = delegate(string text)
            {
                int n;
                if (Parse.TryNumber(text, out n)) SetFromUser(n, true);
            };
            box.FocusAfter = this;
            number.Children.Add(box);
            var pct = Ui.Text("%", 15, Palette.Dim, FontWeights.Normal);
            pct.VerticalAlignment = VerticalAlignment.Top;
            pct.Margin = new Thickness(1, 12, 0, 0);
            number.Children.Add(pct);
            center.Children.Add(number);
            var caption = Ui.Caption("Brightness", Palette.Dim);
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            caption.Margin = new Thickness(0, -2, 0, 0);
            center.Children.Add(caption);
            Children.Add(center);

            // Steppers sit in the open bottom of the ring.
            double r = size / 2 - Inset, dx = r * 0.36, bottom = Math.Max(0, size / 2 - r * 0.98 - 12);
            var minus = Ui.Step("", 24);
            var plus = Ui.Step("", 24);
            foreach (var b in new[] { minus, plus })
            {
                b.HorizontalAlignment = HorizontalAlignment.Center;
                b.VerticalAlignment = VerticalAlignment.Bottom;
                b.Margin = new Thickness(0, 0, 0, bottom);
                Children.Add(b);
            }
            minus.RenderTransform = new TranslateTransform(-dx, 0);
            plus.RenderTransform = new TranslateTransform(dx, 0);
            minus.Clicked += delegate { SetFromUser(val - 1, true); };
            plus.Clicked += delegate { SetFromUser(val + 1, true); };
        }

        public int Value { get { return val; } }

        public void Set(int v, bool animate)
        {
            val = Math.Max(0, Math.Min(100, v));
            box.Refresh();
            if (animate) Ui.Animate(this, ShownProperty, val, Ui.Medium);
            else Ui.Snap(this, ShownProperty, val);
        }

        void SetFromUser(int v, bool animate)
        {
            v = Math.Max(0, Math.Min(100, v));
            if (v == val) return;
            Set(v, animate);
            if (Changed != null) Changed(val);
        }

        static Point P(double cx, double cy, double r, double degrees)
        {
            double a = degrees * Math.PI / 180;
            return new Point(cx + r * Math.Cos(a), cy + r * Math.Sin(a));
        }

        static Geometry Arc(double cx, double cy, double r, double start, double sweep)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(P(cx, cy, r, start), false, false);
                ctx.ArcTo(P(cx, cy, r, start + sweep), new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true, false);
            }
            g.Freeze();
            return g;
        }

        static Pen RoundPen(Brush b, double thickness)
        {
            return new Pen(b, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double cx = ActualWidth / 2, cy = ActualHeight / 2, r = Math.Min(ActualWidth, ActualHeight) / 2 - Inset;
            double shown = (double)GetValue(ShownProperty) / 100, hover = (double)GetValue(HoverProperty);

            const int ticks = 48;
            for (int i = 0; i <= ticks; i++)
            {
                double t = (double)i / ticks, a = StartAngle + Sweep * t;
                bool major = i % 6 == 0, lit = t <= shown + 1e-6;
                Color c = lit ? Palette.Mix(Palette.Accent, Palette.Accent2, t) : Palette.Alpha(Palette.Faint, 0.7);
                dc.DrawLine(new Pen(Palette.Brush(c), major ? 1.6 : 1), P(cx, cy, r + 10, a), P(cx, cy, r + (major ? 16 : 13), a));
            }

            dc.DrawGeometry(null, RoundPen(Palette.Brush(Palette.Track), Thick), Arc(cx, cy, r, StartAngle, Sweep));
            double sweep = Sweep * shown;
            if (sweep > 0.5)
            {
                var arc = Arc(cx, cy, r, StartAngle, sweep);
                dc.DrawGeometry(null, RoundPen(Palette.Brush(Palette.Alpha(Palette.Accent, 0.10 + 0.06 * hover)), Thick + 16), arc);
                dc.DrawGeometry(null, RoundPen(Palette.Brush(Palette.Alpha(Palette.Accent, 0.20)), Thick + 6), arc);
                var grad = new LinearGradientBrush(Palette.Accent, Palette.Accent2, new Point(cx - r, cy + r), new Point(cx + r, cy - r))
                {
                    MappingMode = BrushMappingMode.Absolute
                };
                dc.DrawGeometry(null, RoundPen(grad, Thick), arc);
            }

            Point knob = P(cx, cy, r, StartAngle + sweep);
            Color kc = Palette.Mix(Palette.Accent, Palette.Accent2, shown);
            dc.DrawEllipse(new RadialGradientBrush(Palette.Alpha(kc, 0.6), Palette.Alpha(kc, 0)), null, knob, 17, 17);
            dc.DrawEllipse(Palette.Brush(Palette.ThumbCore), null, knob, 5.5 + 1.5 * hover, 5.5 + 1.5 * hover);
        }

        bool OnRing(Point p)
        {
            double r = Math.Min(ActualWidth, ActualHeight) / 2 - Inset;
            double d = (p - new Point(ActualWidth / 2, ActualHeight / 2)).Length;
            return d > r - 22;
        }

        void FromPoint(Point p)
        {
            double a = Math.Atan2(p.Y - ActualHeight / 2, p.X - ActualWidth / 2) * 180 / Math.PI;
            double rel = ((a - StartAngle) % 360 + 360) % 360;
            if (rel > Sweep) rel = rel > Sweep + (360 - Sweep) / 2 ? 0 : Sweep;
            SetFromUser((int)Math.Round(rel / Sweep * 100), false);
        }

        protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); Ui.Animate(this, HoverProperty, 1, Ui.Fast); }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (!dragging) Ui.Animate(this, HoverProperty, 0, Ui.Fast);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging) { FromPoint(e.GetPosition(this)); return; }
            Cursor = OnRing(e.GetPosition(this)) ? Cursors.Hand : null;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            e.Handled = true;
            Focus();
            if (!OnRing(e.GetPosition(this))) return;
            dragging = true;
            CaptureMouse();
            FromPoint(e.GetPosition(this));
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!dragging) return;
            dragging = false;
            ReleaseMouseCapture();
            if (!IsMouseOver) Ui.Animate(this, HoverProperty, 0, Ui.Fast);
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            e.Handled = true;
            SetFromUser(val + (e.Delta > 0 ? 2 : -2), true);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            switch (e.Key)
            {
                case Key.Left: case Key.Down: SetFromUser(val - 1, true); break;
                case Key.Right: case Key.Up: SetFromUser(val + 1, true); break;
                case Key.PageDown: SetFromUser(val - 10, true); break;
                case Key.PageUp: SetFromUser(val + 10, true); break;
                case Key.Home: SetFromUser(0, true); break;
                case Key.End: SetFromUser(100, true); break;
                default: return;
            }
            e.Handled = true;
        }
    }

    // Segmented picker with a sliding, glowing indicator. The underline style is used for tabs.
    class Segmented : Grid
    {
        readonly TextBlock[] labels;
        readonly Border indicator;
        readonly TranslateTransform shift = new TranslateTransform();
        readonly bool underline;
        int selected, hot = -1;
        public event Action<int> Changed; // user changes only

        public Segmented(bool underline, params string[] items)
        {
            this.underline = underline;
            labels = new TextBlock[items.Length];
            Height = underline ? 38 : 36;
            Cursor = Cursors.Hand;
            Background = Brushes.Transparent;
            for (int i = 0; i < items.Length; i++) ColumnDefinitions.Add(new ColumnDefinition());

            if (underline)
            {
                var line = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Background = Palette.Brush(Palette.CardStroke) };
                SetColumnSpan(line, items.Length);
                Children.Add(line);
                indicator = new Border
                {
                    Height = 3, CornerRadius = new CornerRadius(1.5), VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(30, 0, 30, 0), Background = Palette.Gradient(Palette.Accent, Palette.Accent2, false),
                    Effect = Palette.Glow(Palette.Accent, 12, 0.9)
                };
            }
            else
            {
                var bg = new Border { CornerRadius = new CornerRadius(12), Background = Palette.Brush(Palette.Track) };
                SetColumnSpan(bg, items.Length);
                Children.Add(bg);
                indicator = new Border
                {
                    CornerRadius = new CornerRadius(9), Margin = new Thickness(3),
                    Background = Palette.Gradient(Palette.Accent, Palette.Accent2, false),
                    Effect = Palette.Glow(Palette.Accent, 14, 0.45)
                };
            }
            indicator.RenderTransform = shift;
            Children.Add(indicator);

            for (int i = 0; i < items.Length; i++)
            {
                labels[i] = Ui.Text(items[i], 13, Palette.Dim, FontWeights.Normal);
                labels[i].HorizontalAlignment = HorizontalAlignment.Center;
                // Long monitor names get cut off with "..." when several share the row.
                labels[i].TextTrimming = TextTrimming.CharacterEllipsis;
                labels[i].Margin = new Thickness(6, 0, 6, 0);
                SetColumn(labels[i], i);
                Children.Add(labels[i]);
            }
            SizeChanged += delegate { Place(false); };
            Paint();
        }

        double ColumnWidth { get { return ActualWidth / labels.Length; } }

        void Place(bool animate)
        {
            double x = selected * ColumnWidth;
            if (animate) Ui.Animate(shift, TranslateTransform.XProperty, x, Ui.Medium);
            else Ui.Snap(shift, TranslateTransform.XProperty, x);
        }

        void Paint()
        {
            for (int i = 0; i < labels.Length; i++)
            {
                bool on = i == selected;
                labels[i].Foreground = Palette.Brush(on ? (underline ? Palette.Text : Palette.OnAccent) : (i == hot ? Palette.Text : Palette.Dim));
                labels[i].FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        public int Selected { get { return selected; } }

        public void SetSilently(int i)
        {
            selected = i;
            Place(false);
            Paint();
        }

        int IndexAt(Point p) { return Math.Max(0, Math.Min(labels.Length - 1, (int)(p.X / Math.Max(1, ColumnWidth)))); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i = IndexAt(e.GetPosition(this));
            if (i != hot) { hot = i; Paint(); }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            hot = -1;
            Paint();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            e.Handled = true;
            int i = IndexAt(e.GetPosition(this));
            if (i == selected) return;
            selected = i;
            Place(true);
            Paint();
            if (Changed != null) Changed(i);
        }
    }

    // Quick toggle tile: icon badge that lights up when active, a title and a status line.
    class Tile : Clickable
    {
        readonly Border badge;
        readonly TextBlock glyph, status;

        public Tile(string icon, string title) : base(Palette.CardFill, Palette.Hover, false)
        {
            CornerRadius = new CornerRadius(14);
            Padding = new Thickness(10);
            BorderBrush = Palette.Brush(Palette.CardStroke);
            BorderThickness = new Thickness(1);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            glyph = Ui.Glyph(icon, 15, Palette.Text);
            badge = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(11), Child = glyph };
            grid.Children.Add(badge);
            var text = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Ui.Text(title, 13, Palette.Text, FontWeights.SemiBold));
            status = Ui.Text("", 11, Palette.Dim, FontWeights.Normal);
            status.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Children.Add(status);
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            Child = grid;
            SetState(false, "Off");
        }

        public void SetState(bool active, string text)
        {
            status.Text = text;
            badge.Background = active ? (Brush)Palette.Gradient(Palette.Accent, Palette.Accent2, true) : Palette.Brush(Palette.Track);
            badge.Effect = active ? Palette.Glow(Palette.Accent, 16, 0.6) : null;
            glyph.Foreground = Palette.Brush(active ? Palette.OnAccent : Palette.Text);
        }
    }

    // Time of day with a big typeable readout. Arrows step 15 minutes, scrolling steps 1 minute.
    class TimeChip : Border
    {
        readonly ValueBox box;
        readonly TextBlock half;
        int minutes;
        public event Action<int> Changed; // user changes only

        public TimeChip(string caption)
        {
            CornerRadius = new CornerRadius(14);
            Background = Palette.Brush(Palette.Alpha(Palette.Text, 0.035));
            BorderBrush = Palette.Brush(Palette.CardStroke);
            BorderThickness = new Thickness(1);
            Padding = new Thickness(12, 8, 6, 8);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel();
            left.Children.Add(Ui.Caption(caption, Palette.Dim));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-4, 0, 0, 0) };
            box = new ValueBox(24, FontWeights.Light, 0);
            box.Display = delegate { return DateTime.Today.AddMinutes(minutes).ToString("h:mm"); };
            box.EditText = delegate { return Parse.Clock(minutes); };
            box.Commit = delegate(string text)
            {
                int m;
                if (Parse.TryTime(text, out m)) SetFromUser(m);
            };
            box.FocusAfter = this;
            row.Children.Add(box);
            half = Ui.Text("PM", 11, Palette.Dim, FontWeights.SemiBold);
            half.VerticalAlignment = VerticalAlignment.Bottom;
            half.Margin = new Thickness(1, 0, 0, 8);
            row.Children.Add(half);
            left.Children.Add(row);
            grid.Children.Add(left);

            var arrows = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var up = Ui.Step("", 24);
            var down = Ui.Step("", 24);
            up.Clicked += delegate { SetFromUser(minutes + 15); };
            down.Clicked += delegate { SetFromUser(minutes - 15); };
            arrows.Children.Add(up);
            arrows.Children.Add(down);
            Grid.SetColumn(arrows, 1);
            grid.Children.Add(arrows);
            Child = grid;
            Focusable = true;
            FocusVisualStyle = null;
        }

        public void Set(int m)
        {
            minutes = ((m % 1440) + 1440) % 1440;
            box.Refresh();
            half.Text = minutes >= 720 ? "PM" : "AM";
        }

        void SetFromUser(int m)
        {
            Set(m);
            if (Changed != null) Changed(minutes);
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            e.Handled = true;
            SetFromUser(minutes + (e.Delta > 0 ? 1 : -1));
        }
    }

    // 24 hour strip showing when the night light is active (with its fades) and where "now" is.
    class Timeline : FrameworkElement
    {
        public int Start, End;
        public double Fade = 20;

        public Timeline() { Height = 44; }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, y = 10, th = 10;
            var bar = new Rect(0, y, w, th);
            dc.DrawRoundedRectangle(Palette.Brush(Palette.Track), null, bar, th / 2, th / 2);
            dc.PushClip(new RectangleGeometry(bar, th / 2, th / 2));
            const int steps = 288;
            double sw = w / steps;
            for (int i = 0; i < steps; i++)
            {
                double s = Schedule.Strength(i * 5 + 2.5, Start, End, Fade);
                if (s <= 0) continue;
                Color c = Palette.Mix(Palette.Alpha(Palette.Warm, 0.25), Color.FromRgb(0xFF, 0x7A, 0x3D), s);
                dc.DrawRectangle(Palette.Brush(c), null, new Rect(i * sw, y, sw + 0.6, th));
            }
            dc.Pop();

            var face = new Typeface(Palette.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            string[] labels = { "12a", "6a", "12p", "6p", "12a" };
            for (int i = 0; i < labels.Length; i++)
            {
#pragma warning disable 618
                var ft = new FormattedText(labels[i], CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, 10, Palette.Brush(Palette.Faint));
#pragma warning restore 618
                double x = w * i / 4 - (i == 0 ? 0 : i == 4 ? ft.Width : ft.Width / 2);
                dc.DrawText(ft, new Point(x, y + th + 6));
            }

            var now = DateTime.Now;
            double nx = w * (now.Hour * 60 + now.Minute) / 1440.0;
            dc.DrawEllipse(new RadialGradientBrush(Palette.Alpha(Palette.Text, 0.45), Palette.Alpha(Palette.Text, 0)), null, new Point(nx, y + th / 2), 10, 10);
            dc.DrawRoundedRectangle(Palette.Brush(Palette.Text), null, new Rect(nx - 1.5, y - 4, 3, th + 8), 1.5, 1.5);
        }
    }

    class Popup : Window
    {
        const int WM_HOTKEY = 0x0312, WM_SETTINGCHANGE = 0x001A, WM_DWMCOLORIZATIONCOLORCHANGED = 0x0320;
        const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80;
        const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000;
        public const int HotkeyUp = 1, HotkeyDown = 2, HotkeyNight = 3;
        const double Radius = 20;

        public Dial Brightness;
        public Bar Contrast, Red, Green, Blue, Hue, Saturation, Warmth;
        public Segmented Mode;
        public TimeChip Start, End;
        public Tile NightTile;
        public Timeline Timeline;
        public Clickable Reset;
        public DateTime HiddenAt = DateTime.MinValue;
        public event Action<int> HotkeyPressed;
        public event Action ThemeChanged;
        public event Action<int> MonitorPicked; // index into the monitor list, or -1 for all monitors
        public event Action CalibrateClicked, LinkClicked;

        readonly IntPtr hwnd;
        readonly TranslateTransform slide = new TranslateTransform();
        readonly ScaleTransform zoom = new ScaleTransform(1, 1);
        Grid root;
        Border statusDot, pickerHost;
        TextBlock titleText, statusText;
        UIElement[] pages;
        int tab;
        string[] monitorNames = new string[0];
        int monitorIndex = -1;
        bool statusOk = true;
        bool canCalibrate, hasCalibration, linked;
        StackPanel pillHost;
        string statusMessage = "";

        public Popup()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            Width = 404;
            SizeToContent = SizeToContent.Height;
            UseLayoutRounding = true;

            hwnd = new WindowInteropHelper(this).EnsureHandle();
            Native.SetWindowLong(hwnd, GWL_EXSTYLE, Native.GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW);
            HwndSource.FromHwnd(hwnd).AddHook(WndProc);
            Native.RegisterHotKey(hwnd, HotkeyUp, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)WF.Keys.Up);
            Native.RegisterHotKey(hwnd, HotkeyDown, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)WF.Keys.Down);
            Native.RegisterHotKey(hwnd, HotkeyNight, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)WF.Keys.N);
            ApplyBackdrop();

            Deactivated += delegate { HideNow(); };
            KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape) HideNow(); };
            SizeChanged += delegate { ClipToShape(); };
            Build();
        }

        public void ApplyBackdrop() { Native.EnableAcrylic(hwnd, Palette.AcrylicTint); }

        // The blur covers the window's rectangle, so trim the window to the panel's rounded shape.
        void ClipToShape()
        {
            var source = HwndSource.FromHwnd(hwnd);
            if (source == null || source.CompositionTarget == null) return;
            Matrix m = source.CompositionTarget.TransformToDevice;
            int w = (int)Math.Round(ActualWidth * m.M11), h = (int)Math.Round(ActualHeight * m.M22), d = (int)Math.Round(Radius * 2 * m.M11);
            Native.SetWindowRgn(hwnd, Native.CreateRoundRectRgn(0, 0, w + 1, h + 1, d, d), true);
        }

        IntPtr WndProc(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && HotkeyPressed != null) HotkeyPressed(wParam.ToInt32());
            // Light/dark switches arrive as WM_SETTINGCHANGE "ImmersiveColorSet"; accent changes as WM_DWMCOLORIZATIONCOLORCHANGED.
            if ((msg == WM_SETTINGCHANGE && lParam != IntPtr.Zero && Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet")
                || msg == WM_DWMCOLORIZATIONCOLORCHANGED)
            {
                if (ThemeChanged != null) ThemeChanged();
            }
            return IntPtr.Zero;
        }

        // Creates every control from the current palette. Called again when the Windows theme changes.
        public void Build()
        {
            var content = new StackPanel { Margin = new Thickness(18, 18, 18, 14) };
            content.Children.Add(Header());
            pickerHost = new Border();
            content.Children.Add(pickerHost);
            FillPicker();
            content.Children.Add(Hero());

            var tabs = new Segmented(true, "Color", "Night light") { Margin = new Thickness(0, 12, 0, 12) };
            pages = new[] { ColorPage(), NightPage() };
            var pageHost = new Grid();
            foreach (var p in pages) pageHost.Children.Add(p);
            tabs.SetSilently(tab);
            ShowPage(tab, false);
            tabs.Changed += delegate(int i) { tab = i; ShowPage(i, true); };
            content.Children.Add(tabs);
            content.Children.Add(pageHost);
            content.Children.Add(Footer());

            root = new Grid { RenderTransformOrigin = new Point(0.5, 1) };
            var transforms = new TransformGroup();
            transforms.Children.Add(zoom);
            transforms.Children.Add(slide);
            root.RenderTransform = transforms;
            TextOptions.SetTextFormattingMode(root, TextFormattingMode.Display);

            var corners = new CornerRadius(Radius);
            root.Children.Add(new Border { CornerRadius = corners, Background = new LinearGradientBrush(Palette.GlassTop, Palette.GlassBottom, 90) });
            // Soft accent-colored glows in two corners of the background.
            root.Children.Add(new Border
            {
                CornerRadius = corners,
                Background = new RadialGradientBrush(Palette.Alpha(Palette.Accent, Palette.Light ? 0.14 : 0.20), Palette.Alpha(Palette.Accent, 0))
                {
                    Center = new Point(0.05, 0), GradientOrigin = new Point(0.05, 0), RadiusX = 0.95, RadiusY = 0.42
                }
            });
            root.Children.Add(new Border
            {
                CornerRadius = corners,
                Background = new RadialGradientBrush(Palette.Alpha(Palette.Accent2, Palette.Light ? 0.10 : 0.13), Palette.Alpha(Palette.Accent2, 0))
                {
                    Center = new Point(1, 1), GradientOrigin = new Point(1, 1), RadiusX = 0.85, RadiusY = 0.35
                }
            });
            root.Children.Add(new Border
            {
                CornerRadius = corners, BorderThickness = new Thickness(1),
                BorderBrush = new LinearGradientBrush(Palette.StrokeHi, Palette.StrokeLo, new Point(0, 0), new Point(1, 1))
            });
            root.Children.Add(content);
            Content = root;
        }

        UIElement Header()
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var badge = new Border
            {
                Width = 40, Height = 40, CornerRadius = new CornerRadius(12),
                Background = Palette.Gradient(Palette.Accent, Palette.Accent2, true),
                Effect = Palette.Glow(Palette.Accent, 18, 0.55),
                Child = Ui.Glyph("", 18, Palette.OnAccent)
            };
            grid.Children.Add(badge);
            var text = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            titleText = Ui.Text(HeaderTitle(), 16, Palette.Text, FontWeights.SemiBold);
            titleText.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Children.Add(titleText);
            var status = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 0) };
            statusDot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5), Margin = new Thickness(0, 1, 6, 0) };
            statusText = Ui.Text("", 11, Palette.Dim, FontWeights.Normal);
            status.Children.Add(statusDot);
            status.Children.Add(statusText);
            text.Children.Add(status);
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            ShowStatus();
            return grid;
        }

        string HeaderTitle()
        {
            if (monitorNames.Length == 0) return "No monitor found";
            if (monitorNames.Length == 1) return monitorNames[0];
            return monitorIndex < 0 ? "All monitors" : monitorNames[monitorIndex];
        }

        // With two or more monitors: "All", then one segment per monitor.
        void FillPicker()
        {
            if (monitorNames.Length < 2) { pickerHost.Child = null; return; }
            var items = new string[monitorNames.Length + 1];
            items[0] = "All";
            monitorNames.CopyTo(items, 1);
            var picker = new Segmented(false, items) { Margin = new Thickness(0, 0, 0, 12) };
            picker.SetSilently(monitorIndex + 1);
            picker.Changed += delegate(int i)
            {
                monitorIndex = i - 1;
                titleText.Text = HeaderTitle();
                if (MonitorPicked != null) MonitorPicked(monitorIndex);
            };
            pickerHost.Child = picker;
        }

        public void SetMonitors(string[] names, int index)
        {
            monitorNames = names;
            monitorIndex = names.Length > 1 ? index : -1;
            titleText.Text = HeaderTitle();
            FillPicker();
        }

        // Link and Calibrate only appear when there is more than one monitor to match.
        void FillPills()
        {
            pillHost.Children.Clear();
            if (hasCalibration)
            {
                var link = Ui.Pill("", linked ? "Linked" : "Link");
                if (linked) link.SetColors(Palette.Alpha(Palette.Accent, 0.22), Palette.Alpha(Palette.Accent, 0.34));
                link.Clicked += delegate { if (LinkClicked != null) LinkClicked(); };
                pillHost.Children.Add(link);
            }
            if (canCalibrate)
            {
                var calibrate = Ui.Pill("", "Calibrate");
                calibrate.Clicked += delegate { if (CalibrateClicked != null) CalibrateClicked(); };
                pillHost.Children.Add(calibrate);
            }
            pillHost.Children.Add(Reset);
        }

        public void SetCalibration(bool can, bool has, bool isLinked)
        {
            canCalibrate = can;
            hasCalibration = has;
            linked = isLinked;
            FillPills();
        }

        public void SetStatus(bool ok, string message)
        {
            statusOk = ok;
            statusMessage = message;
            ShowStatus();
        }

        void ShowStatus()
        {
            Color c = statusOk ? Palette.Good : Palette.Bad;
            statusDot.Background = Palette.Brush(c);
            statusDot.Effect = Palette.Glow(c, 8, 0.9);
            statusText.Text = statusMessage;
        }

        UIElement Hero()
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            Brightness = new Dial(172);
            grid.Children.Add(Brightness);
            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            NightTile = new Tile("", "Night light");
            right.Children.Add(NightTile);
            Contrast = new Bar("Contrast", 0, 100, 75, Percent) { Margin = new Thickness(0, 14, 0, 0) };
            right.Children.Add(Contrast);
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);
            return Ui.Card(grid, new Thickness(8, 8, 14, 8));
        }

        UIElement ColorPage()
        {
            var panel = new StackPanel();
            var head = new Grid { Margin = new Thickness(2, 0, 0, 4) };
            head.Children.Add(Ui.Caption("Picture", Palette.Dim));
            Reset = Ui.Pill("", "Reset");
            pillHost = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            head.Children.Add(pillHost);
            FillPills();
            panel.Children.Add(head);

            Red = new Bar("Red", 0, 100, 100, Percent) { FillFrom = Palette.Rgb(0x6B1D2B), FillTo = Palette.Rgb(0xFF4D6D) };
            Green = new Bar("Green", 0, 100, 100, Percent) { FillFrom = Palette.Rgb(0x145C3F), FillTo = Palette.Rgb(0x3DE09A) };
            Blue = new Bar("Blue", 0, 100, 100, Percent) { FillFrom = Palette.Rgb(0x1B3A7A), FillTo = Palette.Rgb(0x4DA3FF) };
            Hue = new Bar("Hue", -180, 180, 0, delegate(int v) { return v + "°"; })
            {
                Origin = 0,
                Spectrum = delegate(double t) { return Palette.FromHsl(t * 360 - 180, 0.85, 0.6); }
            };
            double h, s, l;
            Palette.ToHsl(Palette.Accent, out h, out s, out l);
            Color gray = Palette.Rgb(0x8A8F98), vivid = Palette.FromHsl(h, 1, 0.55);
            Saturation = new Bar("Saturation", 0, 200, 100, Percent)
            {
                Spectrum = delegate(double t) { return t < 0.5 ? Palette.Mix(gray, Palette.Accent, t * 2) : Palette.Mix(Palette.Accent, vivid, (t - 0.5) * 2); }
            };
            foreach (var bar in new[] { Red, Green, Blue, Hue, Saturation })
            {
                bar.Margin = new Thickness(0, 0, 0, 4);
                panel.Children.Add(bar);
            }
            return Ui.Card(panel, new Thickness(16, 12, 14, 8));
        }

        UIElement NightPage()
        {
            var panel = new StackPanel();
            Mode = new Segmented(false, "Off", "On", "Scheduled") { Margin = new Thickness(0, 2, 0, 12) };
            panel.Children.Add(Mode);
            Warmth = new Bar("Warmth", 0, 100, 50, delegate(int v) { return ColorMath.Kelvin(v) + "K"; })
            {
                Spectrum = delegate(double t) { return Palette.Kelvin(ColorMath.Kelvin((int)Math.Round(t * 100))); }
            };
            Warmth.EditText = delegate(int v) { return ColorMath.Kelvin(v).ToString(); };
            Warmth.FromTyped = delegate(int kelvin) { return (int)Math.Round((6500 - kelvin) / 46.0); };
            panel.Children.Add(Warmth);

            var schedule = new Grid { Margin = new Thickness(2, 12, 0, 2) };
            schedule.Children.Add(Ui.Caption("Schedule", Palette.Dim));
            panel.Children.Add(schedule);
            Timeline = new Timeline { Margin = new Thickness(2, 6, 2, 2) };
            panel.Children.Add(Timeline);

            var chips = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            chips.ColumnDefinitions.Add(new ColumnDefinition());
            chips.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            chips.ColumnDefinitions.Add(new ColumnDefinition());
            Start = new TimeChip("Turns on");
            End = new TimeChip("Turns off");
            Grid.SetColumn(End, 2);
            chips.Children.Add(Start);
            chips.Children.Add(End);
            panel.Children.Add(chips);
            return Ui.Card(panel, new Thickness(16, 14, 14, 10));
        }

        UIElement Footer()
        {
            var panel = new StackPanel { Margin = new Thickness(4, 14, 0, 0) };
            var keys = new WrapPanel();
            Shortcut(keys, "Brightness", "Ctrl", "Alt", "↑", "↓");
            Shortcut(keys, "Night light", "Ctrl", "Alt", "N");
            panel.Children.Add(keys);
            var hint = Ui.Text("Click any number to type it. Double click a slider to reset it.", 11, Palette.Faint, FontWeights.Normal);
            hint.Margin = new Thickness(0, 2, 0, 0);
            panel.Children.Add(hint);
            return panel;
        }

        static void Shortcut(Panel host, string label, params string[] keys)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 18, 6) };
            foreach (string k in keys)
            {
                row.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(0, 0, 3, 0),
                    BorderBrush = Palette.Brush(Palette.Alpha(Palette.Text, 0.16)), BorderThickness = new Thickness(1, 1, 1, 2),
                    Background = Palette.Brush(Palette.Alpha(Palette.Text, 0.04)),
                    Child = Ui.Text(k, 10, Palette.Dim, FontWeights.SemiBold)
                });
            }
            var text = Ui.Text(label, 11, Palette.Dim, FontWeights.Normal);
            text.Margin = new Thickness(5, 0, 0, 0);
            row.Children.Add(text);
            host.Children.Add(row);
        }

        static string Percent(int v) { return v + "%"; }

        void ShowPage(int index, bool animate)
        {
            for (int i = 0; i < pages.Length; i++) pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Hidden;
            if (!animate) return;
            var page = pages[index];
            var move = new TranslateTransform(0, 10);
            page.RenderTransform = move;
            page.Opacity = 0;
            Ui.Animate(page, OpacityProperty, 1, Ui.Medium);
            Ui.Animate(move, TranslateTransform.YProperty, 0, Ui.Medium);
        }

        public void ShowNear()
        {
            Matrix m = HwndSource.FromHwnd(hwnd).CompositionTarget.TransformToDevice;
            D.Point cursor = WF.Cursor.Position;
            D.Rectangle wa = WF.Screen.FromPoint(cursor).WorkingArea;
            root.Measure(new Size(Width, double.PositiveInfinity));
            double h = root.DesiredSize.Height;
            double left = cursor.X / m.M11 - Width / 2, top = cursor.Y / m.M22 - h - 14;
            Left = Math.Max(wa.Left / m.M11 + 10, Math.Min(left, wa.Right / m.M11 - Width - 10));
            Top = Math.Max(wa.Top / m.M22 + 10, Math.Min(top, wa.Bottom / m.M22 - h - 10));

            Ui.Snap(root, OpacityProperty, 0);
            Ui.Snap(slide, TranslateTransform.YProperty, 18);
            Ui.Snap(zoom, ScaleTransform.ScaleXProperty, 0.97);
            Ui.Snap(zoom, ScaleTransform.ScaleYProperty, 0.97);
            Show();
            Activate();
            Native.SetForegroundWindow(hwnd);
            var slow = new Duration(TimeSpan.FromMilliseconds(340));
            Ui.Animate(root, OpacityProperty, 1, Ui.Medium);
            Ui.Animate(slide, TranslateTransform.YProperty, 0, slow);
            Ui.Animate(zoom, ScaleTransform.ScaleXProperty, 1, slow);
            Ui.Animate(zoom, ScaleTransform.ScaleYProperty, 1, slow);
            Brightness.Focus();
        }

        public void HideNow()
        {
            if (!IsVisible) return;
            Hide();
            HiddenAt = DateTime.Now;
        }

        protected override void OnClosed(EventArgs e)
        {
            Native.UnregisterHotKey(hwnd, HotkeyUp);
            Native.UnregisterHotKey(hwnd, HotkeyDown);
            Native.UnregisterHotKey(hwnd, HotkeyNight);
            base.OnClosed(e);
        }
    }

    // Fullscreen test pattern on one monitor during calibration. The leftmost monitor is the reference;
    // every other monitor gets a card for nudging its colors until it looks the same.
    class CalibrationWindow : Window
    {
        public static readonly string[] Patterns =
        {
            "White", "Light gray", "Mid gray", "Dark gray", "Gray steps", "Red", "Green", "Blue",
            "Color bars", "Skin tones", "Near black"
        };

        public event Action<int> PatternStep; // -1 or +1
        public event Action Saved, Cancelled, ColorChanged;
        public event Action<int> BrightnessChanged;
        public bool IsClosed;

        readonly int[] cal;
        readonly Border patternHost = new Border();
        readonly TextBlock patternName;
        readonly UIElement[] overlays;

        public CalibrationWindow(Monitors.Info screen, bool reference, int[] cal, int brightness)
        {
            this.cal = cal;
            Title = "Brightly calibration";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            ShowInTaskbar = false;
            Background = Brushes.Black;
            UseLayoutRounding = true;
            FocusVisualStyle = null;

            // Start inside the right monitor, then maximize to fill it.
            IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
            Matrix m = HwndSource.FromHwnd(hwnd).CompositionTarget.TransformToDevice;
            Left = (screen.Bounds.Left + 40) / m.M11;
            Top = (screen.Bounds.Top + 40) / m.M22;
            Width = 400;
            Height = 300;
            Loaded += delegate { WindowState = WindowState.Maximized; Activate(); Focus(); };

            var root = new Grid();
            root.Children.Add(patternHost);

            // Top left: which monitor this is and which pattern is showing.
            var nav = new StackPanel { Orientation = Orientation.Horizontal };
            var prev = Ui.Step("", 30);
            var next = Ui.Step("", 30);
            prev.Clicked += delegate { if (PatternStep != null) PatternStep(-1); };
            next.Clicked += delegate { if (PatternStep != null) PatternStep(1); };
            patternName = Ui.Text("", 13, Palette.Text, FontWeights.SemiBold);
            patternName.MinWidth = 90;
            patternName.TextAlignment = TextAlignment.Center;
            nav.Children.Add(prev);
            nav.Children.Add(patternName);
            nav.Children.Add(next);
            var info = new StackPanel();
            info.Children.Add(Ui.Text(screen.Name, 16, Palette.Text, FontWeights.SemiBold));
            var role = Ui.Text(reference ? "Reference. Match the other monitors to this one." : "Adjust until it matches the reference.", 12, Palette.Dim, FontWeights.Normal);
            role.Margin = new Thickness(0, 2, 0, 8);
            info.Children.Add(role);
            info.Children.Add(nav);
            var label = Panel(info);
            label.HorizontalAlignment = HorizontalAlignment.Left;
            label.VerticalAlignment = VerticalAlignment.Top;
            label.Margin = new Thickness(24);
            root.Children.Add(label);

            // Bottom right: the controls.
            var controls = new StackPanel { Width = 320 };
            if (screen.Ddc)
            {
                var level = new Bar("Brightness", 0, 100, brightness, Percent) { Margin = new Thickness(0, 0, 0, 8) };
                level.Changed += delegate(int v) { if (BrightnessChanged != null) BrightnessChanged(v); };
                controls.Children.Add(level);
            }
            if (!reference)
            {
                string[] names = { "Red", "Green", "Blue" };
                Color[] from = { Palette.Rgb(0x6B1D2B), Palette.Rgb(0x145C3F), Palette.Rgb(0x1B3A7A) };
                Color[] to = { Palette.Rgb(0xFF4D6D), Palette.Rgb(0x3DE09A), Palette.Rgb(0x4DA3FF) };
                for (int i = 0; i < 3; i++)
                {
                    int c = i;
                    var gain = new Bar(names[i], 50, 150, cal[c], Percent) { FillFrom = from[i], FillTo = to[i], Default = 100 };
                    gain.Changed += delegate(int v) { cal[c] = v; Changed(); };
                    controls.Children.Add(gain);
                }
                var caption = Ui.Caption("Mid-tones", Palette.Dim);
                caption.Margin = new Thickness(2, 10, 0, 2);
                controls.Children.Add(caption);
                for (int i = 0; i < 3; i++)
                {
                    int c = i;
                    var mid = new Bar(names[i], -30, 40, cal[3 + c] - 100, Signed) { Origin = 0, Default = 0, FillFrom = from[i], FillTo = to[i] };
                    mid.Changed += delegate(int v) { cal[3 + c] = 100 + v; Changed(); };
                    controls.Children.Add(mid);
                }
            }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            var cancel = Ui.Pill("", "Cancel");
            var save = Ui.Pill("", "Save");
            save.SetColors(Palette.Alpha(Palette.Accent, 0.25), Palette.Alpha(Palette.Accent, 0.38));
            save.Margin = new Thickness(6, 0, 0, 0);
            cancel.Clicked += delegate { if (Cancelled != null) Cancelled(); };
            save.Clicked += delegate { if (Saved != null) Saved(); };
            buttons.Children.Add(cancel);
            buttons.Children.Add(save);
            controls.Children.Add(buttons);
            var hint = Ui.Text("Arrow keys change the pattern. H hides these cards. Enter saves, Esc cancels.", 11, Palette.Faint, FontWeights.Normal);
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(2, 10, 0, 0);
            controls.Children.Add(hint);
            var card = Panel(controls);
            card.HorizontalAlignment = HorizontalAlignment.Right;
            card.VerticalAlignment = VerticalAlignment.Bottom;
            card.Margin = new Thickness(24);
            root.Children.Add(card);

            overlays = new UIElement[] { label, card };
            TextOptions.SetTextFormattingMode(root, TextFormattingMode.Display);
            Content = root;
        }

        void Changed() { if (ColorChanged != null) ColorChanged(); }

        static string Percent(int v) { return v + "%"; }
        static string Signed(int v) { return v > 0 ? "+" + v : v.ToString(); }

        // Solid card so the controls stay readable on top of any pattern.
        static Border Panel(UIElement child)
        {
            return new Border
            {
                Child = child, Padding = new Thickness(18, 16, 18, 14), CornerRadius = new CornerRadius(18),
                Background = Palette.Brush(Palette.Light ? Palette.Rgb(0xF4F5F8) : Palette.Rgb(0x15181F)),
                BorderBrush = Palette.Brush(Palette.CardStroke), BorderThickness = new Thickness(1)
            };
        }

        public void ShowPattern(int index)
        {
            patternHost.Child = Pattern(index);
            patternName.Text = Patterns[index];
        }

        static Border Solid(Color c) { return new Border { Background = new SolidColorBrush(c) }; }
        static Color Gray(int v) { return Color.FromRgb((byte)v, (byte)v, (byte)v); }

        static UIElement Row(params Color[] colors)
        {
            var grid = new Grid();
            for (int i = 0; i < colors.Length; i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                var cell = Solid(colors[i]);
                Grid.SetColumn(cell, i);
                grid.Children.Add(cell);
            }
            return grid;
        }

        static UIElement Pattern(int index)
        {
            switch (index)
            {
                case 0: return Solid(Gray(255));
                case 1: return Solid(Gray(191));
                case 2: return Solid(Gray(128));
                case 3: return Solid(Gray(64));
                case 4:
                {
                    var steps = new Color[11];
                    for (int i = 0; i < 11; i++) steps[i] = Gray((int)Math.Round(i * 25.5));
                    return Row(steps);
                }
                case 5: return Solid(Color.FromRgb(255, 0, 0));
                case 6: return Solid(Color.FromRgb(0, 255, 0));
                case 7: return Solid(Color.FromRgb(0, 0, 255));
                case 8:
                    return Row(Color.FromRgb(255, 0, 0), Color.FromRgb(255, 255, 0), Color.FromRgb(0, 255, 0),
                        Color.FromRgb(0, 255, 255), Color.FromRgb(0, 0, 255), Color.FromRgb(255, 0, 255));
                case 9:
                {
                    // Skin tones on mid gray, where small color shifts are easiest to notice.
                    int[] tones = { 0xFFDBAC, 0xF1C27D, 0xE0AC69, 0xC68642, 0x8D5524, 0x5C3A21 };
                    var row = new UniformGrid { Rows = 1, Margin = new Thickness(80, 0, 80, 0), VerticalAlignment = VerticalAlignment.Center, Height = 260 };
                    foreach (int t in tones) row.Children.Add(new Border { Background = new SolidColorBrush(Palette.Rgb(t)), Margin = new Thickness(10), CornerRadius = new CornerRadius(12) });
                    return new Border { Background = new SolidColorBrush(Gray(128)), Child = row };
                }
                default:
                {
                    // Near black: squares just above black. On a well matched pair the same squares disappear on both.
                    int[] levels = { 2, 4, 6, 8, 12, 16, 20, 26 };
                    var row = new UniformGrid { Rows = 1, Margin = new Thickness(80, 0, 80, 0), VerticalAlignment = VerticalAlignment.Center, Height = 200 };
                    foreach (int v in levels) row.Children.Add(new Border { Background = new SolidColorBrush(Gray(v)), Margin = new Thickness(10) });
                    return new Border { Background = Brushes.Black, Child = row };
                }
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled) return;
            switch (e.Key)
            {
                case Key.Left: if (PatternStep != null) PatternStep(-1); break;
                case Key.Right: if (PatternStep != null) PatternStep(1); break;
                case Key.Enter: if (Saved != null) Saved(); break;
                case Key.Escape: if (Cancelled != null) Cancelled(); break;
                case Key.H:
                    foreach (var o in overlays) o.Visibility = o.Visibility == Visibility.Visible ? Visibility.Hidden : Visibility.Visible;
                    break;
                default: return;
            }
            e.Handled = true;
        }

        protected override void OnClosed(EventArgs e)
        {
            IsClosed = true;
            base.OnClosed(e);
        }
    }

    // Themed tray menu (WinForms, since WPF has no tray icon).
    class MenuRenderer : WF.ToolStripRenderer
    {
        static readonly D.Font CheckFont = new D.Font("Segoe MDL2 Assets", 8f);

        static D.Color C(Color c) { return Palette.ToDrawing(c); }

        protected override void OnRenderToolStripBackground(WF.ToolStripRenderEventArgs e)
        {
            using (var b = new D.SolidBrush(C(Palette.Menu))) e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(WF.ToolStripRenderEventArgs e)
        {
            using (var p = new D.Pen(C(Palette.Alpha(Palette.Text, 0.14)))) e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderImageMargin(WF.ToolStripRenderEventArgs e) { }

        protected override void OnRenderMenuItemBackground(WF.ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var g = e.Graphics;
            g.SmoothingMode = D2.SmoothingMode.AntiAlias;
            var r = new D.RectangleF(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            using (var path = new D2.GraphicsPath())
            using (var b = new D.SolidBrush(C(Palette.MenuHover)))
            {
                float d = 8;
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                g.FillPath(b, path);
            }
        }

        protected override void OnRenderItemText(WF.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = C(e.Item.Enabled ? Palette.Text : Palette.Dim);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(WF.ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var p = new D.Pen(C(Palette.Alpha(Palette.Text, 0.10)))) e.Graphics.DrawLine(p, 10, y, e.Item.Width - 10, y);
        }

        protected override void OnRenderItemCheck(WF.ToolStripItemImageRenderEventArgs e)
        {
            WF.TextRenderer.DrawText(e.Graphics, "", CheckFont, e.ImageRectangle, C(Palette.Accent),
                WF.TextFormatFlags.HorizontalCenter | WF.TextFormatFlags.VerticalCenter);
        }

        protected override void OnRenderArrow(WF.ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = C(Palette.Dim);
            base.OnRenderArrow(e);
        }
    }

    static class TrayArt
    {
        // The app logo (Brightly.ico, embedded by build.cmd) at the tray's icon size.
        public static D.Icon Icon()
        {
            var size = WF.SystemInformation.SmallIconSize;
            using (Stream s = typeof(TrayArt).Assembly.GetManifestResourceStream("Brightly.ico"))
                return new D.Icon(s, size.Width, size.Height);
        }
    }

    class Controller
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "Brightly";
        const double FadeMinutes = 20;

        class ScanResult
        {
            public List<Monitors.Info> List;
            public int Seen;
            public readonly Dictionary<string, int> Bright = new Dictionary<string, int>(), Contrast = new Dictionary<string, int>();
            public readonly Dictionary<string, int[]> Rgb = new Dictionary<string, int[]>();
        }

        readonly Monitors mons = new Monitors();
        readonly DdcQueue ddc;
        readonly Settings settings;
        readonly WF.NotifyIcon tray;
        readonly Popup popup;
        readonly WF.ToolStripMenuItem[] nightItems = new WF.ToolStripMenuItem[3];
        readonly DispatcherTimer fade = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        readonly DispatcherTimer schedule = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        readonly DispatcherTimer rescan = new DispatcherTimer();
        readonly Dictionary<string, int> bright = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, int> contr = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        readonly List<CalibrationWindow> calWindows = new List<CalibrationWindow>();

        List<Monitors.Info> screens = new List<Monitors.Info>(); // every monitor, left to right
        List<Monitors.Info> monitors = new List<Monitors.Info>(); // the ones that answer DDC/CI
        string selected; // monitor key the panel controls, or null for all of them
        int seen, rescanRetries, pattern;
        bool scanning, scanAgain, calibrating, endingCalibration;
        double strength, target; // night light, 0 = off, 1 = full warmth
        bool magOn, magWarned, gammaWarned;
        Dictionary<string, int[]> calBackup;
        Dictionary<string, int> brightBackup;

        public Controller()
        {
            ddc = new DdcQueue(mons);
            settings = Settings.Load();

            popup = new Popup();
            popup.HotkeyPressed += OnHotkey;
            popup.ThemeChanged += RefreshTheme;
            popup.MonitorPicked += PickMonitor;
            popup.CalibrateClicked += StartCalibration;
            popup.LinkClicked += ToggleLinked;
            popup.IsVisibleChanged += delegate { if (!popup.IsVisible) settings.Save(); };
            Wire();

            tray = new WF.NotifyIcon { Icon = TrayArt.Icon(), Visible = true };
            tray.MouseClick += OnTrayClick;
            tray.ContextMenuStrip = BuildMenu();

            fade.Tick += delegate { FadeStep(); };
            schedule.Tick += delegate { UpdateTarget(); popup.Timeline.InvalidateVisual(); };
            schedule.Start();
            rescan.Tick += delegate { rescan.Stop(); Rescan(); };

            // These can arrive on another thread, so hop over to the UI thread.
            SystemEvents.DisplaySettingsChanged += delegate { popup.Dispatcher.BeginInvoke(new Action(DisplaysChanged)); };
            SystemEvents.PowerModeChanged += delegate(object s, PowerModeChangedEventArgs e)
            {
                if (e.Mode == PowerModes.Resume) popup.Dispatcher.BeginInvoke(new Action(DisplaysChanged));
            };

            ApplyScan(Scan(new HashSet<string>(settings.Rgb.Keys, StringComparer.OrdinalIgnoreCase)));
            ApplyEffect();
            UpdateTarget();
            if (monitors.Count == 0) WaitForMonitor();
        }

        // Re-enumerates monitors and reads their current levels. Safe to run off the UI thread.
        ScanResult Scan(HashSet<string> knownColors)
        {
            mons.Refresh();
            var r = new ScanResult { List = mons.List(), Seen = mons.Seen };
            byte[] channels = { Vcp.Red, Vcp.Green, Vcp.Blue };
            foreach (var m in r.List)
            {
                double b = mons.Get(m.Key, Vcp.Brightness), c = mons.Get(m.Key, Vcp.Contrast);
                if (b >= 0) r.Bright[m.Key] = (int)Math.Round(b * 100);
                if (c >= 0) r.Contrast[m.Key] = (int)Math.Round(c * 100);
                if (knownColors.Contains(m.Key)) continue;
                // A monitor seen for the first time keeps the colors it already has.
                var rgb = new int[3];
                for (int i = 0; i < 3; i++)
                {
                    double v = mons.Get(m.Key, channels[i]);
                    rgb[i] = v >= 0 ? (int)Math.Round(v * 100) : 100;
                }
                r.Rgb[m.Key] = rgb;
            }
            return r;
        }

        async void Rescan()
        {
            if (scanning) { scanAgain = true; return; }
            scanning = true;
            var known = new HashSet<string>(settings.Rgb.Keys, StringComparer.OrdinalIgnoreCase);
            ScanResult r = await Task.Run(() => Scan(known));
            scanning = false;
            ApplyScan(r);
            if (scanAgain)
            {
                scanAgain = false;
                Rescan();
            }
            else if (r.List.Exists(delegate(Monitors.Info m) { return !m.Ddc; }) && rescanRetries < 3)
            {
                // A monitor that was just plugged in can take a few seconds to answer DDC/CI.
                rescanRetries++;
                ScheduleRescan(3);
            }
        }

        void ScheduleRescan(double seconds)
        {
            rescan.Stop();
            rescan.Interval = TimeSpan.FromSeconds(seconds);
            rescan.Start();
        }

        // Windows sends several of these per plug or unplug, so wait for them to settle.
        void DisplaysChanged()
        {
            // The patterns would land on the wrong screens, so stop calibrating.
            if (calibrating) CancelCalibration();
            rescanRetries = 0;
            ScheduleRescan(2);
        }

        void ApplyScan(ScanResult r)
        {
            screens = r.List;
            monitors = r.List.FindAll(delegate(Monitors.Info m) { return m.Ddc; });
            seen = r.Seen;
            bool changed = false;
            if (settings.Legacy != null && monitors.Count > 0)
            {
                // Settings from before colors were per monitor apply to every monitor connected now.
                foreach (var m in monitors) settings.Rgb[m.Key] = (int[])settings.Legacy.Clone();
                settings.Legacy = null;
                changed = true;
            }
            foreach (var kv in r.Rgb)
            {
                if (settings.Rgb.ContainsKey(kv.Key)) continue;
                settings.Rgb[kv.Key] = kv.Value;
                changed = true;
            }
            foreach (var kv in r.Bright) bright[kv.Key] = kv.Value;
            foreach (var kv in r.Contrast) contr[kv.Key] = kv.Value;
            if (IndexOf(selected) < 0) selected = null;

            ShowMonitors();
            ShowValues(false);
            PushGains();
            if (changed) settings.Save();
            UpdateTooltip();
        }

        // At sign-in the monitor can take a while to answer DDC/CI, so keep trying for a minute before warning.
        void WaitForMonitor()
        {
            int tries = 0;
            var retry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            retry.Tick += delegate
            {
                if (monitors.Count > 0) { retry.Stop(); return; }
                if (++tries > 20)
                {
                    retry.Stop();
                    tray.ShowBalloonTip(5000, "Brightly", "No monitor answered over DDC/CI. Check that DDC/CI is on in the monitor's menu.", WF.ToolTipIcon.Warning);
                    return;
                }
                Rescan();
            };
            retry.Start();
        }

        int IndexOf(string key)
        {
            for (int i = 0; i < monitors.Count; i++)
                if (string.Equals(monitors[i].Key, key, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        // Monitors the panel's controls apply to.
        List<string> Targets()
        {
            var keys = new List<string>();
            if (selected != null) keys.Add(selected);
            else foreach (var m in monitors) keys.Add(m.Key);
            return keys;
        }

        // The monitor whose values the panel shows: the picked one, or the leftmost when controlling all.
        string ShownKey
        {
            get { return selected ?? (monitors.Count > 0 ? monitors[0].Key : null); }
        }

        int Level(Dictionary<string, int> levels, string key, int fallback)
        {
            int v;
            return key != null && levels.TryGetValue(key, out v) ? v : fallback;
        }

        int[] RgbFor(string key)
        {
            int[] rgb;
            if (!settings.Rgb.TryGetValue(key, out rgb)) settings.Rgb[key] = rgb = new[] { 100, 100, 100 };
            return rgb;
        }

        Monitors.Info ScreenFor(string key)
        {
            foreach (var s in screens) if (string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase)) return s;
            return null;
        }

        bool HasCalibration()
        {
            foreach (var s in screens) if (settings.Cal.ContainsKey(s.Key)) return true;
            return false;
        }

        // True when the monitors are calibrated and locked together.
        bool Matched { get { return settings.Linked && HasCalibration(); } }

        // The calibration to apply to a monitor right now: its own while linked or calibrating, otherwise none.
        int[] CalibrationFor(string key)
        {
            int[] cal;
            if ((Matched || calibrating) && settings.Cal.TryGetValue(key, out cal)) return cal;
            return Settings.NoCalibration();
        }

        // How much brighter or dimmer a monitor runs than the reference to look the same.
        int Offset(string key)
        {
            int[] cal;
            return Matched && key != null && settings.Cal.TryGetValue(key, out cal) ? cal[6] : 0;
        }

        // Monitors color changes apply to. Linked, "All" also covers screens without DDC/CI.
        List<string> ColorTargets()
        {
            if (selected != null || !Matched) return Targets();
            var keys = new List<string>();
            foreach (var s in screens) keys.Add(s.Key);
            return keys;
        }

        void ShowMonitors()
        {
            var names = new string[monitors.Count];
            for (int i = 0; i < names.Length; i++) names[i] = monitors[i].Name;
            popup.SetMonitors(names, IndexOf(selected));
            popup.SetCalibration(screens.Count > 1, HasCalibration(), Matched);

            int count = monitors.Count;
            string status;
            if (count == 0) status = "Monitor not responding";
            else if (seen > count) status = count + " of " + seen + " monitors answer DDC/CI";
            else if (count == 1) status = "Connected over DDC/CI";
            else status = count + " monitors connected over DDC/CI";
            if (Matched) status += ", colors linked";
            popup.SetStatus(count > 0, status);
        }

        void ShowValues(bool animate)
        {
            string key = ShownKey;
            popup.Brightness.Set(Level(bright, key, 50), animate);
            popup.Contrast.Set(Level(contr, key, 75));
            int[] rgb = key != null ? RgbFor(key) : new[] { 100, 100, 100 };
            popup.Red.Set(rgb[0]);
            popup.Green.Set(rgb[1]);
            popup.Blue.Set(rgb[2]);
        }

        // Connects a freshly built panel to the current values.
        void Wire()
        {
            popup.Brightness.Changed += SetBrightness;
            popup.Contrast.Changed += SetContrast;
            popup.Red.Changed += delegate(int v) { SetChannel(0, v); };
            popup.Green.Changed += delegate(int v) { SetChannel(1, v); };
            popup.Blue.Changed += delegate(int v) { SetChannel(2, v); };
            popup.Hue.Set(settings.Hue);
            popup.Saturation.Set(settings.Saturation);
            popup.Hue.Changed += delegate(int v) { settings.Hue = v; ApplyEffect(); };
            popup.Saturation.Changed += delegate(int v) { settings.Saturation = v; ApplyEffect(); };
            popup.Reset.Clicked += ResetColor;

            popup.Mode.SetSilently(settings.Night);
            popup.Mode.Changed += SetNight;
            popup.NightTile.Clicked += delegate { SetNight(target > 0 ? 0 : 1); };
            popup.Warmth.Set(settings.Warmth);
            popup.Warmth.Changed += delegate(int v) { settings.Warmth = v; PushGains(); UpdateNightUi(); };
            popup.Start.Set(settings.Start);
            popup.End.Set(settings.End);
            popup.Start.Changed += delegate(int m) { settings.Start = m; UpdateTarget(); };
            popup.End.Changed += delegate(int m) { settings.End = m; UpdateTarget(); };
            ShowValues(false);
            UpdateNightUi();
        }

        WF.ContextMenuStrip BuildMenu()
        {
            var menu = new WF.ContextMenuStrip { Font = new D.Font("Segoe UI", 9.5f) };
            var open = new WF.ToolStripMenuItem("Open") { Font = new D.Font("Segoe UI Semibold", 9.5f) };
            open.Click += delegate { ShowPopup(); };
            menu.Items.Add(open);
            menu.Items.Add(new WF.ToolStripSeparator());
            var levels = new WF.ToolStripMenuItem("Brightness");
            foreach (int v in new[] { 100, 75, 50, 25, 0 })
            {
                int level = v;
                levels.DropDownItems.Add(level + "%", null, delegate { SetAllBrightness(level); });
            }
            menu.Items.Add(levels);
            var night = new WF.ToolStripMenuItem("Night light");
            string[] names = { "Off", "On", "Scheduled" };
            for (int i = 0; i < 3; i++)
            {
                int mode = i;
                nightItems[i] = new WF.ToolStripMenuItem(names[i], null, delegate { SetNight(mode); }) { Checked = settings.Night == i };
                night.DropDownItems.Add(nightItems[i]);
            }
            menu.Items.Add(night);
            var startup = new WF.ToolStripMenuItem("Start with Windows") { Checked = StartsWithWindows() };
            startup.Click += delegate { SetStartsWithWindows(!startup.Checked); startup.Checked = StartsWithWindows(); };
            menu.Items.Add(startup);
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { Quit(); });
            Pad(menu.Items);
            return menu;
        }

        static void Pad(WF.ToolStripItemCollection items)
        {
            foreach (WF.ToolStripItem item in items)
            {
                if (item is WF.ToolStripSeparator) continue;
                item.Padding = new WF.Padding(4, 5, 12, 5);
                var sub = item as WF.ToolStripMenuItem;
                if (sub != null && sub.HasDropDownItems)
                {
                    sub.DropDown.Font = new D.Font("Segoe UI", 9.5f);
                    Pad(sub.DropDownItems);
                }
            }
        }

        void OnTrayClick(object sender, WF.MouseEventArgs e)
        {
            if (e.Button != WF.MouseButtons.Left) return;
            if (popup.IsVisible) { popup.HideNow(); return; }
            // This click is what just deactivated (and hid) the popup, so leave it closed.
            if ((DateTime.Now - popup.HiddenAt).TotalMilliseconds < 300) return;
            ShowPopup();
        }

        void ShowPopup()
        {
            if (calibrating) return;
            ReadLevels(ShownKey); // picks up changes made with the monitor's own buttons
            ShowValues(false);
            // Games and other apps can replace the gamma curves, so put Brightly's back.
            GammaRamp.Forget();
            PushGains();
            popup.Timeline.InvalidateVisual();
            popup.ShowNear();
            ReadOtherLevels();
        }

        void ReadLevels(string key)
        {
            if (key == null) return;
            double b = mons.Get(key, Vcp.Brightness), c = mons.Get(key, Vcp.Contrast);
            if (b >= 0) bright[key] = (int)Math.Round(b * 100);
            if (c >= 0) contr[key] = (int)Math.Round(c * 100);
            UpdateTooltip();
        }

        // Refreshes the monitors the panel isn't showing in the background, so opening it stays quick.
        async void ReadOtherLevels()
        {
            var keys = new List<string>();
            foreach (var m in monitors) if (m.Key != ShownKey) keys.Add(m.Key);
            if (keys.Count == 0) return;
            var levels = await Task.Run(() =>
            {
                var found = new Dictionary<string, int>();
                foreach (string k in keys)
                {
                    double b = mons.Get(k, Vcp.Brightness);
                    if (b >= 0) found[k] = (int)Math.Round(b * 100);
                }
                return found;
            });
            foreach (var kv in levels) bright[kv.Key] = kv.Value;
            UpdateTooltip();
        }

        void PickMonitor(int index)
        {
            selected = index >= 0 && index < monitors.Count ? monitors[index].Key : null;
            ReadLevels(ShownKey);
            ShowValues(true);
        }

        void SendBrightness(string key, int v)
        {
            bright[key] = Math.Max(0, Math.Min(100, v));
            ddc.Set(key, Vcp.Brightness, bright[key] / 100.0);
        }

        void SetBrightness(int v)
        {
            if (selected == null && Matched)
            {
                // Linked: the dial sets the shown monitor, and the others follow with their calibrated offsets.
                int reference = v - Offset(ShownKey);
                foreach (var m in monitors) SendBrightness(m.Key, reference + Offset(m.Key));
            }
            else foreach (string k in Targets()) SendBrightness(k, v);
            UpdateTooltip();
        }

        void SetAllBrightness(int v)
        {
            foreach (var m in monitors) SendBrightness(m.Key, v + Offset(m.Key));
            popup.Brightness.Set(Level(bright, ShownKey, v), true);
            UpdateTooltip();
        }

        // Hotkeys move every monitor from its own level, so a dimmer monitor stays dimmer.
        void StepBrightness(int delta)
        {
            foreach (var m in monitors) SendBrightness(m.Key, Level(bright, m.Key, 50) + delta);
            popup.Brightness.Set(Level(bright, ShownKey, 50), true);
            UpdateTooltip();
        }

        void SetContrast(int v)
        {
            foreach (string k in Targets())
            {
                contr[k] = v;
                ddc.Set(k, Vcp.Contrast, v / 100.0);
            }
        }

        void SetChannel(int channel, int v)
        {
            foreach (string k in ColorTargets())
            {
                RgbFor(k)[channel] = v;
                PushGains(k);
            }
        }

        void OnHotkey(int id)
        {
            if (id == Popup.HotkeyUp) StepBrightness(10);
            else if (id == Popup.HotkeyDown) StepBrightness(-10);
            else if (id == Popup.HotkeyNight) SetNight(target > 0 ? 0 : 1);
        }

        // Windows sends several notifications per theme switch, so only rebuild when something actually changed.
        void RefreshTheme()
        {
            bool light = Palette.Light, taskbarLight = Palette.TaskbarLight;
            Color accent = Palette.Accent;
            Palette.Load();
            if (Palette.Light != light || Palette.Accent != accent)
            {
                popup.ApplyBackdrop();
                popup.Build();
                Wire();
            }
            if (Palette.TaskbarLight != taskbarLight)
            {
                D.Icon old = tray.Icon;
                tray.Icon = TrayArt.Icon();
                old.Dispose();
            }
        }

        void ResetColor()
        {
            foreach (string k in ColorTargets()) settings.Rgb[k] = new[] { 100, 100, 100 };
            settings.Hue = 0;
            settings.Saturation = 100;
            popup.Red.Set(100);
            popup.Green.Set(100);
            popup.Blue.Set(100);
            popup.Hue.Set(0);
            popup.Saturation.Set(100);
            PushGains();
            ApplyEffect();
        }

        void PushGains()
        {
            foreach (var s in screens) PushGains(s.Key);
        }

        // A monitor's color is its own RGB settings, times its calibration, times the night light.
        // Monitors with DDC/CI get that as hardware gains; others get it folded into their gamma curve.
        void PushGains(string key)
        {
            var screen = ScreenFor(key);
            if (screen == null) return;
            double r, g, b;
            // Calibration patterns are judged with the night light out of the way.
            ColorMath.NightFactors(calibrating ? 0 : strength, settings.Warmth, out r, out g, out b);
            int[] rgb = RgbFor(key), cal = CalibrationFor(key);
            double[] gains = { rgb[0] / 100.0 * cal[0] / 100.0 * r, rgb[1] / 100.0 * cal[1] / 100.0 * g, rgb[2] / 100.0 * cal[2] / 100.0 * b };
            double[] gamma = { cal[3] / 100.0, cal[4] / 100.0, cal[5] / 100.0 };
            double[] scale = { 1, 1, 1 };
            if (screen.Ddc)
            {
                ddc.Set(key, Vcp.Red, gains[0]);
                ddc.Set(key, Vcp.Green, gains[1]);
                ddc.Set(key, Vcp.Blue, gains[2]);
            }
            else for (int i = 0; i < 3; i++) scale[i] = Math.Min(1, gains[i]);
            if (!GammaRamp.Apply(screen.Device, gamma, scale, false) && !gammaWarned)
            {
                gammaWarned = true;
                tray.ShowBalloonTip(5000, "Brightly", "Windows refused the color curve for " + screen.Name + ". Try smaller mid-tone changes.", WF.ToolTipIcon.Warning);
            }
        }

        void StartCalibration()
        {
            if (calibrating || screens.Count < 2) return;
            popup.HideNow();
            calibrating = true;
            calBackup = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in settings.Cal) calBackup[kv.Key] = (int[])kv.Value.Clone();
            brightBackup = new Dictionary<string, int>(bright, StringComparer.OrdinalIgnoreCase);
            // The reference is the leftmost monitor and is never adjusted itself.
            settings.Cal[screens[0].Key] = Settings.NoCalibration();
            foreach (var s in screens) if (!settings.Cal.ContainsKey(s.Key)) settings.Cal[s.Key] = Settings.NoCalibration();
            ClearEffect();
            PushGains();

            pattern = 0;
            for (int i = 0; i < screens.Count; i++)
            {
                string key = screens[i].Key;
                var w = new CalibrationWindow(screens[i], i == 0, settings.Cal[key], Level(bright, key, 50));
                w.ColorChanged += delegate { PushGains(key); };
                w.BrightnessChanged += delegate(int v) { SendBrightness(key, v); };
                w.PatternStep += delegate(int d)
                {
                    int n = CalibrationWindow.Patterns.Length;
                    pattern = (pattern + d + n) % n;
                    foreach (var other in calWindows) other.ShowPattern(pattern);
                };
                w.Saved += SaveCalibration;
                w.Cancelled += CancelCalibration;
                // Closing any one window some other way (Alt+F4) counts as cancel.
                w.Closed += delegate { if (!endingCalibration) CancelCalibration(); };
                w.ShowPattern(pattern);
                calWindows.Add(w);
                w.Show();
            }
            calWindows[calWindows.Count - 1].Activate();
        }

        void SaveCalibration()
        {
            if (!calibrating) return;
            // Brightness offsets are measured from the reference, or from the leftmost DDC/CI monitor
            // if the reference can't report brightness (a laptop panel, for example).
            string baseKey = screens[0].Ddc ? screens[0].Key : (monitors.Count > 0 ? monitors[0].Key : null);
            foreach (var s in screens)
            {
                int[] cal = settings.Cal[s.Key];
                cal[6] = s.Ddc && baseKey != null ? Level(bright, s.Key, 50) - Level(bright, baseKey, 50) : 0;
            }
            settings.Linked = true;
            EndCalibration();
            settings.Save();
        }

        void CancelCalibration()
        {
            if (!calibrating) return;
            settings.Cal.Clear();
            foreach (var kv in calBackup) settings.Cal[kv.Key] = kv.Value;
            foreach (var kv in brightBackup)
                if (Level(bright, kv.Key, kv.Value) != kv.Value && monitors.Exists(delegate(Monitors.Info m) { return m.Key == kv.Key; }))
                    SendBrightness(kv.Key, kv.Value);
            EndCalibration();
        }

        void EndCalibration()
        {
            endingCalibration = true;
            foreach (var w in calWindows) if (!w.IsClosed) w.Close();
            calWindows.Clear();
            endingCalibration = false;
            calibrating = false;
            PushGains();
            ApplyEffect();
            ShowMonitors();
            ShowValues(false);
            UpdateTooltip();
        }

        // Turns the lock between calibrated monitors on or off.
        void ToggleLinked()
        {
            settings.Linked = !settings.Linked;
            if (Matched && selected == null)
            {
                // Bring the others in line with the monitor the panel shows.
                int reference = Level(bright, ShownKey, 50) - Offset(ShownKey);
                foreach (var m in monitors) SendBrightness(m.Key, reference + Offset(m.Key));
            }
            PushGains();
            settings.Save();
            ShowMonitors();
            ShowValues(true);
            UpdateTooltip();
        }

        void ApplyEffect()
        {
            if (calibrating) { ClearEffect(); return; }
            bool want = settings.Hue != 0 || settings.Saturation != 100;
            if (want)
            {
                if (!magOn) magOn = Native.MagInitialize();
                var effect = new Native.MAGCOLOREFFECT { transform = ColorMath.HueSaturation(settings.Hue, settings.Saturation) };
                if ((!magOn || !Native.MagSetFullscreenColorEffect(ref effect)) && !magWarned)
                {
                    magWarned = true;
                    tray.ShowBalloonTip(5000, "Brightly", "Windows refused the hue and saturation effect on this PC.", WF.ToolTipIcon.Warning);
                }
            }
            else ClearEffect();
        }

        // Turn the effect fully off when unused so it costs nothing.
        void ClearEffect()
        {
            if (!magOn) return;
            var effect = new Native.MAGCOLOREFFECT { transform = ColorMath.Identity() };
            Native.MagSetFullscreenColorEffect(ref effect);
            Native.MagUninitialize();
            magOn = false;
        }

        void SetNight(int mode)
        {
            settings.Night = mode;
            popup.Mode.SetSilently(mode);
            for (int i = 0; i < 3; i++) nightItems[i].Checked = i == mode;
            settings.Save();
            UpdateTarget();
        }

        double NightTarget()
        {
            if (settings.Night == 0) return 0;
            if (settings.Night == 1) return 1;
            var now = DateTime.Now;
            return Schedule.Strength(now.Hour * 60 + now.Minute + now.Second / 60.0, settings.Start, settings.End, FadeMinutes);
        }

        void UpdateTarget()
        {
            target = NightTarget();
            if (target != strength) fade.Start();
            UpdateNightUi();
            UpdateTooltip();
        }

        void UpdateNightUi()
        {
            popup.Timeline.Start = settings.Start;
            popup.Timeline.End = settings.End;
            popup.Timeline.Fade = FadeMinutes;
            popup.Timeline.InvalidateVisual();
            string status;
            if (settings.Night == 0) status = "Off";
            else if (settings.Night == 1) status = "On at " + ColorMath.Kelvin(settings.Warmth) + "K";
            else status = target > 0 ? "Until " + Parse.Clock(settings.End) : "Starts " + Parse.Clock(settings.Start);
            popup.NightTile.SetState(target > 0, status);
        }

        void FadeStep()
        {
            const double step = 0.05; // a full on/off fade takes 2 seconds
            if (Math.Abs(target - strength) <= step) strength = target;
            else strength += target > strength ? step : -step;
            PushGains();
            if (strength == target) fade.Stop();
        }

        void UpdateTooltip()
        {
            if (tray == null) return;
            string text;
            if (monitors.Count == 0) text = "Brightly\nNo monitor connected";
            else
            {
                var levels = new List<string>();
                bool same = true;
                foreach (var m in monitors)
                {
                    int v = Level(bright, m.Key, 50);
                    if (v != Level(bright, monitors[0].Key, 50)) same = false;
                    levels.Add(v + "%");
                }
                text = "Brightly\nBrightness " + (same ? levels[0] : string.Join(", ", levels.ToArray()));
                if (target > 0) text += ", night light on";
            }
            // The tray refuses tooltips longer than 63 characters.
            tray.Text = text.Length > 63 ? text.Substring(0, 63) : text;
        }

        void Quit()
        {
            if (calibrating) CancelCalibration();
            fade.Stop();
            schedule.Stop();
            settings.Save();
            // Leave each monitor at the user's own (calibrated) colors rather than stuck warm.
            foreach (var m in monitors)
            {
                int[] rgb = RgbFor(m.Key), cal = CalibrationFor(m.Key);
                mons.Set(m.Key, Vcp.Red, rgb[0] / 100.0 * cal[0] / 100.0);
                mons.Set(m.Key, Vcp.Green, rgb[1] / 100.0 * cal[1] / 100.0);
                mons.Set(m.Key, Vcp.Blue, rgb[2] / 100.0 * cal[2] / 100.0);
            }
            // Gamma curves are software only, so put the straight ones back.
            GammaRamp.ResetAll();
            ClearEffect();
            tray.Visible = false;
            tray.Dispose();
            popup.Close();
            Application.Current.Shutdown();
        }

        static bool StartsWithWindows()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key != null && key.GetValue(RunName) != null;
        }

        static void SetStartsWithWindows(bool on)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) key.SetValue(RunName, "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\"");
                else key.DeleteValue(RunName, false);
            }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool first;
            using (new Mutex(true, "BrightlyTray.SingleInstance", out first))
            {
                if (!first) return;
                WF.Application.EnableVisualStyles();
                Palette.Load();
                WF.ToolStripManager.Renderer = new MenuRenderer();
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var controller = new Controller();
                app.Run();
                GC.KeepAlive(controller);
            }
        }
    }
}
