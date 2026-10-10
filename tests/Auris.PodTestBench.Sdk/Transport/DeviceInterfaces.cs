using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;

namespace Auris.PodTestBench.Transport;

/// <summary>Present device interfaces of a class, through the Configuration Manager.</summary>
internal static unsafe class DeviceInterfaces
{
    public static IReadOnlyList<string> Present(Guid interfaceClass)
    {
        while (true)
        {
            var result = PInvoke.CM_Get_Device_Interface_List_Size(
                out var length, in interfaceClass, default, CM_GET_DEVICE_INTERFACE_LIST_FLAGS.CM_GET_DEVICE_INTERFACE_LIST_PRESENT);
            if (result != CONFIGRET.CR_SUCCESS)
            {
                throw new BenchException($"device interfaces of {interfaceClass} could not be listed: {result}");
            }

            var buffer = new char[Math.Max(length, 1)];
            fixed (char* chars = buffer)
            {
                result = PInvoke.CM_Get_Device_Interface_List(
                    in interfaceClass, default, chars, (uint)buffer.Length, CM_GET_DEVICE_INTERFACE_LIST_FLAGS.CM_GET_DEVICE_INTERFACE_LIST_PRESENT);
            }

            if (result == CONFIGRET.CR_BUFFER_SMALL)
            {
                continue; // an interface arrived between the two calls
            }

            if (result != CONFIGRET.CR_SUCCESS)
            {
                throw new BenchException($"device interfaces of {interfaceClass} could not be listed: {result}");
            }

            return ParseMultiString(buffer);
        }
    }

    internal static IReadOnlyList<string> ParseMultiString(ReadOnlySpan<char> buffer)
    {
        var paths = new List<string>();
        while (!buffer.IsEmpty && buffer[0] != '\0')
        {
            var end = buffer.IndexOf('\0');
            if (end < 0)
            {
                end = buffer.Length;
            }

            paths.Add(new string(buffer[..end]));
            buffer = buffer[Math.Min(end + 1, buffer.Length)..];
        }

        return paths;
    }
}
