using System.ComponentModel;
using System.Runtime.Versioning;
using Auris.Contracts.Protocol;
using Auris.Service.Pods;
using Auris.Service.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;

namespace Auris.Service.Discovery.Usb;

/// <summary>
/// Opens a WinUSB device interface and reads its identity from the device and serial-number string descriptors — the
/// only place a real Pod's serial comes from, since <c>Handshake</c> does not carry it (docs/service/16-pod-protocol.md §16.2).
/// </summary>
[SupportedOSPlatform("windows8.0")] // CM_Register_Notification on the device handle (docs/service/03-macro-architecture.md §3.2); DI registers this behind the same guard as the monitor
internal sealed class WinUsbPodDeviceOpener(ILogger<WinUsbPodDeviceOpener> logger, ISettingsManager? serviceSettings = null) : IUsbPodDeviceOpener
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;

    public IUsbPodDeviceHandle Open(string devicePath)
    {
        var file = PInvoke.CreateFile(
            devicePath,
            GenericRead | GenericWrite,
            FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE,
            null,
            FILE_CREATION_DISPOSITION.OPEN_EXISTING,
            FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_NORMAL | FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OVERLAPPED,
            null);
        if (file.IsInvalid)
        {
            var error = new Win32Exception();
            file.Dispose();
            throw error;
        }

        WinUsb_FreeSafeHandle? usb = null;
        try
        {
            if (!PInvoke.WinUsb_Initialize(file, out usb))
            {
                throw new Win32Exception();
            }

            return new Handle(
                file, usb, ReadIdentity(usb), logger,
                serviceSettings is null ? null : () => TimeSpan.FromMilliseconds(serviceSettings.Current.UsbCloseDrainMs));
        }
        catch
        {
            usb?.Dispose();
            file.Dispose();
            throw;
        }
    }

    private static PodIdentity ReadIdentity(WinUsb_FreeSafeHandle usb)
    {
        Span<byte> buffer = stackalloc byte[255];
        if (!PInvoke.WinUsb_GetDescriptor(usb, UsbDescriptorParser.DeviceDescriptorType, 0, 0, buffer, out var length)
            || !UsbDescriptorParser.TryParseDeviceDescriptor(buffer[..(int)length], out var device))
        {
            throw new InvalidDataException("Unreadable USB device descriptor.");
        }

        var serial = "";
        if (device.SerialNumberIndex != 0)
        {
            var languageId = PInvoke.WinUsb_GetDescriptor(usb, UsbDescriptorParser.StringDescriptorType, 0, 0, buffer, out length)
                ? UsbDescriptorParser.FirstLanguageId(buffer[..(int)length])
                : UsbDescriptorParser.DefaultLanguageId;

            if (PInvoke.WinUsb_GetDescriptor(usb, UsbDescriptorParser.StringDescriptorType, device.SerialNumberIndex, languageId, buffer, out length))
            {
                UsbDescriptorParser.TryParseString(buffer[..(int)length], out serial);
            }
        }

        return new PodIdentity(device.VendorId, device.ProductId, serial);
    }

    private sealed class Handle(
        SafeFileHandle file, WinUsb_FreeSafeHandle usb, PodIdentity identity, ILogger logger, Func<TimeSpan>? closeDrain)
        : IUsbPodDeviceHandle
    {
        public PodIdentity Identity { get; } = identity;

        public IPodTransport CreateTransport(TimeSpan handshakeTimeout, Action<UsbDeviceLifecycle> onLifecycle)
        {
            if (!PInvoke.WinUsb_QueryInterfaceSettings(usb, 0, out var settings))
            {
                throw new Win32Exception();
            }

            var pipes = new List<UsbPipeInfo>(settings.bNumEndpoints);
            for (byte i = 0; i < settings.bNumEndpoints; i++)
            {
                if (!PInvoke.WinUsb_QueryPipe(usb, 0, i, out var pipe))
                {
                    throw new Win32Exception();
                }

                pipes.Add(new UsbPipeInfo((UsbPipeType)pipe.PipeType, pipe.PipeId, pipe.MaximumPacketSize));
            }

            if (!UsbDescriptorParser.TrySelectControlPipes(pipes, out var interruptIn, out var interruptOut))
            {
                throw new InvalidDataException("The interface has no Interrupt IN/OUT endpoint pair.");
            }

            // The Data channel is optional at this level: every Auris Pod declares it, and one that did not would simply
            // receive no Bulk transfer (docs/root/05-interoperability.md §5.3).
            var hasData = UsbDescriptorParser.TrySelectDataPipes(pipes, out var bulkIn, out var bulkOut);
            var transport = new WinUsbPodTransport(
                file,
                new WinUsbPipes(file, usb, interruptIn, interruptOut, hasData ? bulkIn : null, hasData ? bulkOut : null),
                interruptIn.MaxPacketSize,
                handshakeTimeout, logger, Identity.Serial, closeDrain, hasData);

            // docs/service/03-macro-architecture.md §3.2: registered only once the transport exists, because answering a query-remove means closing *its*
            // handles. Best-effort — a refused registration costs the reboot prompt, not the Pod.
            var notification = DeviceHandleNotification.TryRegister(
                file,
                lifecycle =>
                {
                    if (lifecycle is UsbDeviceLifecycle.QueryRemove or UsbDeviceLifecycle.RemovePending)
                    {
                        transport.CloseForQueryRemove(); // the answer itself, given before Windows is told anything
                    }

                    onLifecycle(lifecycle);
                },
                out var result);

            if (notification is not null)
            {
                transport.Attach(notification);
            }
            else
            {
                // Not fatal, but worth saying out loud: this Pod is back to the pre-2026-09-21 behaviour where
                // disabling it in Device Manager may ask for a reboot instead of closing the handle.
                logger.LogWarning("Device-handle notifications unavailable for this Pod ({Result}); a Device Manager disable may require a reboot", result);
            }

            return transport;
        }

        public void Dispose()
        {
            usb.Dispose();
            file.Dispose();
        }
    }
}
