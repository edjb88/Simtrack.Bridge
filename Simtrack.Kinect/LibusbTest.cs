using System;
using System.Runtime.InteropServices;

internal static class LibusbTest
{
    [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int libusb_init(out IntPtr ctx);

    [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int libusb_set_option(IntPtr ctx, int option);

    [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int libusb_get_device_list(IntPtr ctx, out IntPtr list);

    [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void libusb_free_device_list(IntPtr list, int unrefDevices);

    [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void libusb_exit(IntPtr ctx);

    private static void Main()
    {
        IntPtr ctx;
        int rc = libusb_init(out ctx);
        Console.WriteLine("init sin opciones=" + rc + " ctx=0x" + ctx.ToString("X"));

        if (rc == 0)
        {
            IntPtr list;
            int count = libusb_get_device_list(ctx, out list);
            Console.WriteLine("dispositivos=" + count);

            if (count > 0)
                libusb_free_device_list(list, 1);

            libusb_exit(ctx);
        }

        // Opcion 1 = LIBUSB_OPTION_USE_USBDK
        int rcOpt = libusb_set_option(IntPtr.Zero, 1);
        Console.WriteLine("set_option(USE_USBDK)=" + rcOpt);

        IntPtr ctx2;
        int rc2 = libusb_init(out ctx2);
        Console.WriteLine("init con UsbDk=" + rc2);

        if (rc2 == 0)
        {
            IntPtr list2;
            int count2 = libusb_get_device_list(ctx2, out list2);
            Console.WriteLine("dispositivos (UsbDk)=" + count2);

            if (count2 > 0)
                libusb_free_device_list(list2, 1);

            libusb_exit(ctx2);
        }
    }
}
