using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace OBShadow
{
    public sealed class AudioDevice
    {
        public string Id { get; set; }
        public string Name { get; set; }

        // just the endpoint's own name, like "Game", without the hardware in brackets
        public string Endpoint { get; set; }

        // the hardware it belongs to, like "TC-HELICON GoXLR"
        public string Adapter { get; set; }
    }

    public static class AudioDevices
    {
        private const int Render = 0;
        private const int Capture = 1;
        private const int StateActive = 1;
        private const int StoreRead = 0;
        private const ushort VtLpwstr = 31;
        private const int FriendlyNameId = 14;
        private const int DescriptionId = 2;
        private const int InterfaceNameId = 2;

        private static readonly Guid DeviceProperties = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0");
        private static readonly Guid InterfaceProperties = new Guid("026e516e-b814-414b-83cd-856d6fef4822");

        public static List<AudioDevice> Outputs()
        {
            return List(Render);
        }

        public static List<AudioDevice> Microphones()
        {
            return List(Capture);
        }

        // the ids here are the same ones obs saves as device_id
        private static List<AudioDevice> List(int flow)
        {
            var devices = new List<AudioDevice>();
            try
            {
                var enumerator = (IDeviceEnumerator)new DeviceEnumerator();
                Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(flow, StateActive, out IDeviceCollection collection));
                Marshal.ThrowExceptionForHR(collection.GetCount(out int count));
                for (int i = 0; i < count; i++)
                {
                    Marshal.ThrowExceptionForHR(collection.Item(i, out IDevice device));
                    Marshal.ThrowExceptionForHR(device.GetId(out string id));
                    devices.Add(Describe(device, id));
                }
            }
            catch (COMException)
            {
            }
            catch (InvalidCastException)
            {
            }
            return devices;
        }

        // everything that talks to windows audio goes through here: .net reuses the first wrapper it made for the
        // enumerator, so a second [ComImport] class with the same guid elsewhere fails to cast
        internal static IDevice Open(string id)
        {
            var enumerator = (IDeviceEnumerator)new DeviceEnumerator();
            Marshal.ThrowExceptionForHR(enumerator.GetDevice(id, out IDevice device));
            return device;
        }

        // console for outputs and communications for mics, null when there's no such device
        internal static string DefaultId(bool output)
        {
            try
            {
                var enumerator = (IDeviceEnumerator)new DeviceEnumerator();
                if (enumerator.GetDefaultAudioEndpoint(output ? Render : Capture, output ? 0 : 2, out IDevice device) != 0)
                {
                    return null;
                }
                try
                {
                    return device.GetId(out string id) == 0 ? id : null;
                }
                finally
                {
                    Marshal.ReleaseComObject(device);
                }
            }
            catch (Exception e) when (e is COMException || e is InvalidCastException)
            {
                return null;
            }
        }

        private static AudioDevice Describe(IDevice device, string id)
        {
            var described = new AudioDevice { Id = id, Name = id };
            if (device.OpenPropertyStore(StoreRead, out IPropertyStore store) != 0)
            {
                return described;
            }
            try
            {
                described.Name = ReadText(store, DeviceProperties, FriendlyNameId) ?? id;
                described.Endpoint = ReadText(store, DeviceProperties, DescriptionId);
                described.Adapter = ReadText(store, InterfaceProperties, InterfaceNameId);
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
            return described;
        }

        private static string ReadText(IPropertyStore store, Guid format, int id)
        {
            var key = new PropertyKey { Format = format, Id = id };
            if (store.GetValue(ref key, out PropVariant value) != 0)
            {
                return null;
            }
            try
            {
                return value.Type == VtLpwstr ? Marshal.PtrToStringUni(value.Pointer) : null;
            }
            finally
            {
                PropVariantClear(ref value);
            }
        }

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PropVariant value);

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class DeviceEnumerator
        {
        }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(int flow, int stateMask, out IDeviceCollection devices);

            [PreserveSig]
            int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);

            [PreserveSig]
            int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceCollection
        {
            [PreserveSig]
            int GetCount(out int count);

            [PreserveSig]
            int Item(int index, out IDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);

            [PreserveSig]
            int OpenPropertyStore(int access, out IPropertyStore store);

            [PreserveSig]
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IPropertyStore
        {
            [PreserveSig]
            int GetCount(out int count);

            [PreserveSig]
            int GetAt(int index, out PropertyKey key);

            [PreserveSig]
            int GetValue(ref PropertyKey key, out PropVariant value);
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PropertyKey
        {
            public Guid Format;
            public int Id;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PropVariant
        {
            public ushort Type;
            public ushort Reserved1;
            public ushort Reserved2;
            public ushort Reserved3;
            public IntPtr Pointer;
            public IntPtr Padding;
        }
    }
}
