using System.Runtime.InteropServices;

namespace Anthology.Launcher;

internal static class DisplayResolutionCatalog
{
    private static readonly Lazy<IReadOnlyList<GameSettingChoice>> Supported = new(ReadSupportedModes);

    public static IReadOnlyList<GameSettingChoice> Choices => Supported.Value;

    private static GameSettingChoice[] ReadSupportedModes()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        var sizes = new HashSet<(uint Width, uint Height)>();
        var mode = new DisplayMode { Size = (ushort)Marshal.SizeOf<DisplayMode>() };
        for (var index = 0; EnumDisplaySettings(null, index, ref mode); index++)
        {
            if (mode.Width > 0 && mode.Height > 0)
            {
                sizes.Add((mode.Width, mode.Height));
            }
        }

        return sizes.OrderBy(size => size.Width).ThenBy(size => size.Height)
            .Select(size => new GameSettingChoice($"{size.Width}x{size.Height}", $"{size.Width} × {size.Height}"))
            .ToArray();
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettings(string? deviceName, int modeNumber, ref DisplayMode mode);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public ushort SpecVersion;
        public ushort DriverVersion;
        public ushort Size;
        public ushort DriverExtra;
        public uint Fields;
        public int PositionX;
        public int PositionY;
        public uint DisplayOrientation;
        public uint DisplayFixedOutput;
        public short Color;
        public short Duplex;
        public short YResolution;
        public short TTOption;
        public short Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public ushort LogPixels;
        public uint BitsPerPel;
        public uint Width;
        public uint Height;
        public uint DisplayFlags;
        public uint DisplayFrequency;
        public uint ICMMethod;
        public uint ICMIntent;
        public uint MediaType;
        public uint DitherType;
        public uint Reserved1;
        public uint Reserved2;
        public uint PanningWidth;
        public uint PanningHeight;
    }
}
