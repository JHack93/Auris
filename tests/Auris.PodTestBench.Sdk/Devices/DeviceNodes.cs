using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;
using Windows.Win32.Foundation;

namespace Auris.PodTestBench.Devices;

/// <summary>Device-instance facts from the Configuration Manager: whether a node is present, disabled, and its parent.</summary>
internal static unsafe class DeviceNodes
{
    private const uint ProblemDisabled = 0x16; // CM_PROB_DISABLED

    /// <summary><c>\\?\USB#VID_1209&amp;PID_4155#SERIAL#{guid}</c> → <c>USB\VID_1209&amp;PID_4155\SERIAL</c>.</summary>
    public static string? InstanceIdFromPath(string path)
    {
        var parts = path.TrimStart('\\', '?').Split('#');
        return parts.Length >= 3 ? $@"{parts[0]}\{parts[1]}\{parts[2]}" : null;
    }

    /// <summary>The node's state: absent, present and disabled, or present with another problem (its number), or fine.</summary>
    public static (bool Present, bool Disabled, uint Problem) Status(string instanceId)
    {
        if (Locate(instanceId) is not { } node)
        {
            return (false, false, 0);
        }

        if (PInvoke.CM_Get_DevNode_Status(out _, out var problem, node, 0) != CONFIGRET.CR_SUCCESS)
        {
            return (true, false, 0);
        }

        return (true, (uint)problem == ProblemDisabled, (uint)problem);
    }

    public static string? ParentId(string instanceId)
    {
        if (Locate(instanceId) is not { } node || PInvoke.CM_Get_Parent(out var parent, node, 0) != CONFIGRET.CR_SUCCESS)
        {
            return null;
        }

        if (PInvoke.CM_Get_Device_ID_Size(out var length, parent, 0) != CONFIGRET.CR_SUCCESS)
        {
            return null;
        }

        Span<char> chars = stackalloc char[(int)length + 1];
        return PInvoke.CM_Get_Device_IDW(parent, chars, 0) == CONFIGRET.CR_SUCCESS ? new string(chars[..(int)length]) : null;
    }

    private static uint? Locate(string instanceId)
    {
        fixed (char* id = instanceId)
        {
            return PInvoke.CM_Locate_DevNode(out var node, new PWSTR(id), CM_LOCATE_DEVNODE_FLAGS.CM_LOCATE_DEVNODE_NORMAL) == CONFIGRET.CR_SUCCESS
                ? node
                : null;
        }
    }
}
