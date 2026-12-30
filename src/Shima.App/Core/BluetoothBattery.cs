using System.Runtime.InteropServices;

namespace Shima.Core;

/// <summary>Read the battery already published by installed Windows Bluetooth drivers. No GATT connection or pairing.</summary>
internal static class BluetoothBattery
{
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Key(Guid id, uint property)
    {
        public readonly Guid Id = id;
        public readonly uint Property = property;
    }

    private static readonly Key Battery = new(new("104ea319-6ee2-4701-bd47-8ddbf425bbe5"), 2);
    private static readonly Key Life = new(new("49cd1f76-5626-4b17-a4e8-18b4aa1a2213"), 10);
    private static readonly Key Container = new(new("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);
    private const uint PresentForEnumerator = 0x101;

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint size, string filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint size, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string instance, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_DevNode_PropertyW(uint node, in Key key, out uint type,
        [Out] byte[] value, ref uint size, uint flags);

    internal static int? ReadLevel(object? raw) => raw switch
    {
        byte n when n <= 100 => n,
        int n when n is >= 0 and <= 100 => n,
        uint n when n <= 100 => (int)n,
        ushort n when n <= 100 => n,
        _ => null
    };

    private static int? Level(uint node, in Key key, byte[] buffer)
    {
        uint length = (uint)buffer.Length;
        if (CM_Get_DevNode_PropertyW(node, in key, out uint type, buffer, ref length, 0) != 0)
            return null;
        return (type, length) switch
        {
            (3, 1) => ReadLevel(buffer[0]), // DEVPROP_TYPE_BYTE
            (7, 4) => ReadLevel(BitConverter.ToUInt32(buffer)),
            _ => null
        };
    }

    // A classic headset can expose the battery on its hands-free profile. Match the container,
    // never a display name, so two identically named peripherals cannot exchange percentages.
    internal static Dictionary<Guid, int> ReadFor(IReadOnlySet<Guid> connected)
    {
        var levels = new Dictionary<Guid, int>();
        if (connected.Count == 0) return levels;
        var value = new byte[16];
        foreach (var bus in new[] { "BTHLE", "BTHENUM", "BTHHFENUM", "BTHLEDEVICE", "BTH" })
        {
            if (CM_Get_Device_ID_List_SizeW(out uint size, bus, PresentForEnumerator) != 0
                || size is <= 1 or > 1_048_576) continue;
            var data = new char[size];
            if (CM_Get_Device_ID_ListW(bus, data, size, PresentForEnumerator) != 0) continue;
            foreach (var instance in new string(data).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (CM_Locate_DevNodeW(out uint node, instance, 0) != 0) continue;
                uint length = 16;
                if (CM_Get_DevNode_PropertyW(node, in Container, out uint type, value, ref length, 0) != 0
                    || type != 13 || length != 16) continue; // DEVPROP_TYPE_GUID
                var id = new Guid(value);
                if (!connected.Contains(id) || levels.ContainsKey(id)) continue;
                if ((Level(node, Battery, value) ?? Level(node, Life, value)) is not int pct) continue;
                levels[id] = pct;
                if (levels.Count == connected.Count) return levels;
            }
        }
        return levels;
    }
}
