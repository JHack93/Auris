using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Devices.Usb;
using Windows.Win32.Foundation;

namespace Auris.Service.Discovery.Usb;

/// <summary>
/// Exactly the native calls <see cref="WinUsbPodTransport"/> makes on a Pod's control pipes, and nothing more. A seam so
/// the transport's overlapped completion, cancellation and close-drain logic can be driven by tests in any order —
/// including orderings hardware cannot be made to produce (docs/service/03-macro-architecture.md §3.2).
/// </summary>
internal unsafe interface IWinUsbPipes
{
    /// <summary>
    /// Starts one overlapped transfer on the Interrupt IN (<paramref name="read"/>) or OUT pipe. Returns
    /// <c>ERROR_SUCCESS</c> or <c>ERROR_IO_PENDING</c> when the completion will be delivered through the completion
    /// port, any other code when the transfer never started.
    /// </summary>
    WIN32_ERROR Submit(bool read, byte* data, uint length, NativeOverlapped* overlapped);

    /// <summary>Cancels every transfer outstanding on the device handle.</summary>
    void CancelAll();

    /// <summary>Cancels one outstanding transfer.</summary>
    void Cancel(NativeOverlapped* overlapped);

    /// <summary>Closes the WinUSB and device handles, completing anything the driver did not cancel. Idempotent.</summary>
    void Close();
}

/// <summary>The real <see cref="IWinUsbPipes"/>: one opened WinUSB interface and its Interrupt IN/OUT pipe pair.</summary>
internal sealed class WinUsbPipes(SafeFileHandle file, WinUsb_FreeSafeHandle usb, UsbPipeInfo interruptIn, UsbPipeInfo interruptOut) : IWinUsbPipes
{
    public unsafe WIN32_ERROR Submit(bool read, byte* data, uint length, NativeOverlapped* overlapped)
    {
        var addedRef = false;
        usb.DangerousAddRef(ref addedRef);
        try
        {
            var handle = (WINUSB_INTERFACE_HANDLE)usb.DangerousGetHandle();
            BOOL started = read
                ? PInvoke.WinUsb_ReadPipe(handle, interruptIn.EndpointAddress, data, length, null, overlapped)
                : PInvoke.WinUsb_WritePipe(handle, interruptOut.EndpointAddress, data, length, null, overlapped);

            return started ? WIN32_ERROR.ERROR_SUCCESS : (WIN32_ERROR)Marshal.GetLastPInvokeError();
        }
        finally
        {
            if (addedRef)
            {
                usb.DangerousRelease();
            }
        }
    }

    public unsafe void CancelAll() => PInvoke.CancelIoEx(file, null);

    public unsafe void Cancel(NativeOverlapped* overlapped) => PInvoke.CancelIoEx(file, overlapped);

    public void Close()
    {
        usb.Dispose();
        file.Dispose();
    }
}
