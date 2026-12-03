#if WB_WINDOWS
using System.Reflection;
using System.Runtime.InteropServices;
using WheelBridge.Core;

namespace WheelBridge.Host;

/// <summary>
/// Feeds a vJoy virtual joystick, which games see as an ordinary DirectInput device.
/// vJoy must be installed and the target device configured with axes X, Y, Z, Rx, Ry.
/// </summary>
internal sealed class VJoyBackend : IOutputBackend
{
    // HID usages of the axes we drive.
    private const uint HidX = 0x30, HidY = 0x31, HidZ = 0x32, HidRx = 0x33, HidRy = 0x34;

    private static readonly (string Name, uint Usage)[] AxisTable =
    {
        ("X (steering)", HidX), ("Y (throttle)", HidY), ("Z (brake)", HidZ), ("Rx (clutch)", HidRx), ("Ry (handbrake)", HidRy),
    };

    private readonly uint _id;
    private readonly int[] _max = new int[5];
    private readonly int[] _last = { -1, -1, -1, -1, -1 };
    private readonly int _buttonCount;
    private uint _lastButtons;
    private bool _firstSend = true;
    private bool _disposed;

    public string Description { get; }

    public VJoyBackend(int deviceId)
    {
        _id = (uint)deviceId;

        bool enabled;
        try
        {
            enabled = Native.vJoyEnabled();
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            throw new InvalidOperationException(
                "vJoy is not installed (vJoyInterface.dll was not found). Install vJoy (see the README for where to get a signed build), then WheelBridge will connect automatically.");
        }
        if (!enabled)
            throw new InvalidOperationException("The vJoy driver is installed but not enabled. Open 'Configure vJoy' and check that a device exists, or reinstall vJoy.");

        switch (Native.GetVJDStatus(_id))
        {
            case Native.VjdStat.Own:
            case Native.VjdStat.Free:
                break;
            case Native.VjdStat.Busy:
                throw new InvalidOperationException($"vJoy device {deviceId} is being used by another program. Close it (or pick a different device number).");
            case Native.VjdStat.Missing:
                throw new InvalidOperationException($"vJoy device {deviceId} is not set up. Open 'Configure vJoy' and enable device {deviceId}.");
            default:
                throw new InvalidOperationException($"vJoy device {deviceId} is in an unknown state.");
        }

        if (!Native.AcquireVJD(_id))
            throw new InvalidOperationException($"Could not take control of vJoy device {deviceId}. Is another program using it?");

        try
        {
            var missing = new List<string>();
            for (int i = 0; i < AxisTable.Length; i++)
            {
                if (!Native.GetVJDAxisExist(_id, AxisTable[i].Usage)) { missing.Add(AxisTable[i].Name); continue; }
                int max = 0;
                if (!Native.GetVJDAxisMax(_id, AxisTable[i].Usage, ref max) || max <= 0) max = 32767;
                _max[i] = max;
            }
            // Clutch and handbrake are optional; steering, throttle and brake are not.
            var required = missing.Where(m => m.StartsWith("X") || m.StartsWith("Y") || m.StartsWith("Z")).ToList();
            if (required.Count > 0)
                throw new InvalidOperationException(
                    $"vJoy device {deviceId} is missing axes: {string.Join(", ", required)}. Enable them in 'Configure vJoy'.");

            _buttonCount = Native.GetVJDButtonNumber(_id);
            Native.ResetVJD(_id);
            // Real wheels have up to 12 buttons, mapped to vJoy 1..12 by default; vJoy's own default is 8.
            string fewButtons = _buttonCount < 12
                ? $". Only {_buttonCount} buttons: some wheel buttons will do nothing. In 'Configure vJoy' set device {deviceId} to 32 buttons"
                : "";
            Description = $"vJoy device {deviceId} ({_buttonCount} buttons{fewButtons})" +
                          (missing.Count > 0 ? $"; optional axes not enabled: {string.Join(", ", missing)}" : "");
        }
        catch
        {
            Native.RelinquishVJD(_id);
            throw;
        }
    }

    public void Send(in OutputState s)
    {
        SetAxis(0, (s.Steering + 1f) * 0.5f);
        SetAxis(1, s.Throttle);
        SetAxis(2, s.Brake);
        SetAxis(3, s.Clutch);
        SetAxis(4, s.Handbrake);

        uint changed = _firstSend ? uint.MaxValue : (s.VJoyButtons ^ _lastButtons);
        for (int bit = 0; changed != 0 && bit < 32; bit++, changed >>= 1)
        {
            if ((changed & 1u) == 0 || bit + 1 > _buttonCount) continue;
            Native.SetBtn(((s.VJoyButtons >> bit) & 1u) != 0, _id, (byte)(bit + 1));
        }
        _lastButtons = s.VJoyButtons;
        _firstSend = false;
    }

    private void SetAxis(int index, float value01)
    {
        if (_max[index] == 0) return; // axis not present on this device
        int v = (int)MathF.Round(Math.Clamp(value01, 0f, 1f) * _max[index]);
        if (v == _last[index]) return;
        Native.SetAxis(v, _id, AxisTable[index].Usage);
        _last[index] = v;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { Native.RelinquishVJD(_id); } catch { }
    }

    private static class Native
    {
        private const string Dll = "vJoyInterface";

        static Native()
        {
            // The vJoy installer does not always put its folder on PATH, so look in the usual place too.
            NativeLibrary.SetDllImportResolver(typeof(Native).Assembly, Resolve);
        }

        private static IntPtr Resolve(string name, Assembly asm, DllImportSearchPath? path)
        {
            if (!name.Equals(Dll, StringComparison.OrdinalIgnoreCase)) return IntPtr.Zero;
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "vJoyInterface.dll"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "vJoy", "x64", "vJoyInterface.dll"),
            };
            foreach (var c in candidates)
                if (File.Exists(c) && NativeLibrary.TryLoad(c, out var handle)) return handle;
            return IntPtr.Zero; // fall back to the default search
        }

        public enum VjdStat { Own = 0, Free = 1, Busy = 2, Missing = 3, Unknown = 4 }

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool vJoyEnabled();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern VjdStat GetVJDStatus(uint rId);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AcquireVJD(uint rId);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void RelinquishVJD(uint rId);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ResetVJD(uint rId);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetAxis(int value, uint rId, uint axis);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetBtn([MarshalAs(UnmanagedType.Bool)] bool value, uint rId, byte button);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetVJDAxisExist(uint rId, uint axis);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetVJDAxisMax(uint rId, uint axis, ref int max);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int GetVJDButtonNumber(uint rId);
    }
}
#endif
