using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace H08Multispectral;

public sealed record VideoDevice(int Index, string Name, string Id)
{
    public override string ToString() => Name;
}

public static class VideoDeviceCatalog
{
    // Use the same DirectShow order as OpenCV CAP_DSHOW, and persist moniker IDs,
    // since numeric indexes can change when a USB capture device is reconnected.
    public static IReadOnlyList<VideoDevice> GetDevices()
    {
        var devices = new List<VideoDevice>();
        var enumerator = (ICreateDevEnum)Activator.CreateInstance(Type.GetTypeFromCLSID(
            new Guid("62BE5D10-60EB-11D0-BD3B-00A0C911CE86"), true)!)!;
        IEnumMoniker? monikers = null;
        try
        {
            var category = new Guid("860BB310-5D01-11D0-BD3B-00A0C911CE86");
            var result = enumerator.CreateClassEnumerator(ref category, out monikers, 0);
            if (result == 1) return devices; // S_FALSE means no capture devices.
            Marshal.ThrowExceptionForHR(result);
            if (monikers is null) return devices;
            var current = new IMoniker[1];
            while (monikers.Next(1, current, IntPtr.Zero) == 0)
            {
                var moniker = current[0];
                object? bag = null;
                try
                {
                    moniker.GetDisplayName(null!, null, out var id);
                    var bagId = typeof(IPropertyBag).GUID;
                    moniker.BindToStorage(null!, null, ref bagId, out bag);
                    var name = $"Video {devices.Count + 1}";
                    if (((IPropertyBag)bag).Read("FriendlyName", out var value, IntPtr.Zero) == 0)
                        name = value?.ToString() ?? name;
                    devices.Add(new VideoDevice(devices.Count, name, id));
                }
                finally
                {
                    if (bag is not null) Marshal.ReleaseComObject(bag);
                    Marshal.ReleaseComObject(moniker);
                }
            }
            return devices;
        }
        finally
        {
            if (monikers is not null) Marshal.ReleaseComObject(monikers);
            Marshal.ReleaseComObject(enumerator);
        }
    }

    [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICreateDevEnum
    {
        [PreserveSig] int CreateClassEnumerator(ref Guid category, out IEnumMoniker? enumerator, int flags);
    }

    [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyBag
    {
        [PreserveSig] int Read([MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.Struct)] out object value, IntPtr errorLog);
        [PreserveSig] int Write([MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.Struct)] ref object value);
    }
}
