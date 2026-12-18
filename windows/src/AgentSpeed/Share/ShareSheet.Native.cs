using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using AgentSpeed.App;

namespace AgentSpeed.Share;

// Raw WinRT ABI for the share sheet: the app has no WinRT projections. Slot numbers count from the start of the
// vtable; IInspectable interfaces add GetIids (3), GetRuntimeClassName (4) and GetTrustLevel (5) after IUnknown (0-2),
// so their own methods start at 6. Orders and IIDs were checked against Windows.Foundation.UniversalApiContract.winmd
// and Windows.Foundation.FoundationContract.winmd (Windows SDK 10.0.19041).
internal static unsafe partial class ShareSheet
{
    private const int S_OK = 0;
    private const int E_BOUNDS = unchecked((int)0x8000000B);
    private const int E_NOINTERFACE = unchecked((int)0x80004002);
    private const int E_POINTER = unchecked((int)0x80004003);
    private const int E_FAIL = unchecked((int)0x80004005);
    private const int E_OUTOFMEMORY = unchecked((int)0x8007000E);
    private const int CO_E_NOTINITIALIZED = unchecked((int)0x800401F0);

    private const int AsyncStarted = 0;
    private const int AsyncCompleted = 1;

    private const string DataTransferManagerClass = "Windows.ApplicationModel.DataTransfer.DataTransferManager";
    private const string StreamReferenceClass = "Windows.Storage.Streams.RandomAccessStreamReference";
    private const string StorageFileClass = "Windows.Storage.StorageFile";

    private static class Iids
    {
        public static readonly Guid IUnknown = new("00000000-0000-0000-C000-000000000046");
        public static readonly Guid IInspectable = new("AF86E2E5-B12D-4C6A-9C5A-D7AA65101E90");
        public static readonly Guid IAgileObject = new("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90");

        // shobjidl_core.h; not WinRT, so not in the metadata. Same constant as the projection's DataTransferManagerInterop.
        public static readonly Guid IDataTransferManagerInterop = new("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8");

        public static readonly Guid IDataTransferManager = new("A5CAEE9B-8708-49D1-8D36-67D25A8DA00C");
        public static readonly Guid IDataTransferManagerStatics2 = new("C54EC2EC-9F97-4D63-9868-395E271AD8F5");
        public static readonly Guid IRandomAccessStream = new("905A0FE1-BC53-11DF-8C49-001E4FC686DA");
        public static readonly Guid IRandomAccessStreamReferenceStatics = new("857309DC-3FBF-4E7D-986F-EF3B1A07A964");
        public static readonly Guid IStorageFileStatics = new("5984C710-DAF2-43C8-8BB4-A4D3EACFD03F");
        public static readonly Guid IStorageItem = new("4207A996-CA2F-42F7-BDE8-8B10457A7F30");
        public static readonly Guid IAsyncInfo = new("00000036-0000-0000-C000-000000000046");

        // TypedEventHandler<DataTransferManager, DataRequestedEventArgs> = {ec6f9cc8-46d0-5e0e-b4d2-7d7773ae37a0}
        public static readonly Guid DataRequestedHandler = Parameterized(
            "pinterface({9de1c534-6ae1-11e0-84e1-18a905bcc53f};"
            + "rc(Windows.ApplicationModel.DataTransfer.DataTransferManager;{a5caee9b-8708-49d1-8d36-67d25a8da00c});"
            + "rc(Windows.ApplicationModel.DataTransfer.DataRequestedEventArgs;{cb8ba807-6ac5-43c9-8ac5-9ba232163182}))");

        // IIterable<IStorageItem> = {bb8b8418-65d1-544b-b083-6d172f568c73}
        public static readonly Guid StorageItemIterable = Parameterized(
            "pinterface({faa585ea-6214-4217-afda-7f46de5869b3};{4207a996-ca2f-42f7-bde8-8b10457a7f30})");

        // IIterator<IStorageItem> = {05b487c2-3830-5d3c-98da-25fa11542dbd}
        public static readonly Guid StorageItemIterator = Parameterized(
            "pinterface({6a79e863-4300-459a-9966-cbb660963ee1};{4207a996-ca2f-42f7-bde8-8b10457a7f30})");

        /// <summary>
        /// The WinRT parameterized interface IID: a version 5 UUID (SHA-1) over the pinterface namespace
        /// 11f47ad5-7b73-42c0-abae-878b1e16adee and the UTF-8 type signature. Reproduces the published
        /// IIterable&lt;String&gt; {e2fcc7c1-3bfc-5a0b-b2b0-72e769d1cb7e} and IVector&lt;String&gt;
        /// {98b9acc1-4b56-532e-ac73-03d5291cca90}.
        /// </summary>
        private static Guid Parameterized(string signature)
        {
            ReadOnlySpan<byte> pinterfaceNamespace =
                [0x11, 0xF4, 0x7A, 0xD5, 0x7B, 0x73, 0x42, 0xC0, 0xAB, 0xAE, 0x87, 0x8B, 0x1E, 0x16, 0xAD, 0xEE];
            var data = new byte[pinterfaceNamespace.Length + Encoding.UTF8.GetByteCount(signature)];
            pinterfaceNamespace.CopyTo(data);
            Encoding.UTF8.GetBytes(signature, data.AsSpan(pinterfaceNamespace.Length));
            Span<byte> hash = stackalloc byte[SHA1.HashSizeInBytes];
            SHA1.HashData(data, hash);
            hash[6] = (byte)((hash[6] & 0x0F) | 0x50);
            hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
            return new Guid(hash[..16], bigEndian: true);
        }
    }

    [LibraryImport("combase.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int RoGetActivationFactory(nint activatableClassId, Guid* iid, nint* factory);

    [LibraryImport("combase.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int WindowsCreateString(char* sourceString, uint length, nint* hstring);

    [LibraryImport("combase.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int WindowsDeleteString(nint hstring);

    [LibraryImport("ole32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CreateStreamOnHGlobal(nint hGlobal, int deleteOnRelease, nint* stream);

    [LibraryImport("shcore.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CreateRandomAccessStreamOverStream(nint stream, int options, Guid* iid, nint* result);

    private static bool Succeeded(int hr, string step)
    {
        if (hr >= 0)
        {
            return true;
        }

        AppLog.Warn($"Share sheet: {step} failed with 0x{hr:X8}.");
        return false;
    }

    private static void* Slot(nint instance, int index) => (*(void***)instance)[index];

    private static void AddRef(nint instance)
    {
        if (instance != 0)
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 1))(instance);
        }
    }

    private static void Release(nint instance)
    {
        if (instance != 0)
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 2))(instance);
        }
    }

    private static int QueryInterface(nint instance, Guid iid, out nint result)
    {
        nint pointer = 0;
        var hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(instance, 0))(instance, &iid, &pointer);
        result = hr >= 0 ? pointer : 0;
        return hr;
    }

    private static int CreateHString(string value, out nint hstring)
    {
        nint result = 0;
        int hr;
        fixed (char* chars = value)
        {
            hr = WindowsCreateString(chars, (uint)value.Length, &result);
        }

        hstring = hr >= 0 ? result : 0;
        return hr;
    }

    private static void DeleteHString(nint hstring)
    {
        if (hstring != 0)
        {
            _ = WindowsDeleteString(hstring);
        }
    }

    private static int GetActivationFactory(string className, Guid iid, out nint factory)
    {
        factory = 0;
        var hr = CreateHString(className, out var name);
        if (hr < 0)
        {
            return hr;
        }

        try
        {
            nint result = 0;
            hr = RoGetActivationFactory(name, &iid, &result);
            factory = hr >= 0 ? result : 0;
            return hr;
        }
        finally
        {
            DeleteHString(name);
        }
    }

    // IDataTransferManagerInterop (IUnknown): 3 GetForWindow, 4 ShowShareUIForWindow.
    private static int GetForWindow(nint interop, nint hwnd, Guid iid, nint* manager) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)Slot(interop, 3))(interop, hwnd, &iid, manager);

    private static int ShowShareUIForWindow(nint interop, nint hwnd) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(interop, 4))(interop, hwnd);

    // IDataTransferManagerStatics2: 6 IsSupported.
    private static int IsSharingSupported(nint statics, byte* supported) =>
        ((delegate* unmanaged[Stdcall]<nint, byte*, int>)Slot(statics, 6))(statics, supported);

    // IDataTransferManager: 6 add_DataRequested, 7 remove_DataRequested, 8 add_TargetApplicationChosen,
    // 9 remove_TargetApplicationChosen. EventRegistrationToken is a struct holding one Int64.
    private static int AddDataRequested(nint manager, nint handler, long* token) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, long*, int>)Slot(manager, 6))(manager, handler, token);

    private static int RemoveDataRequested(nint manager, long token) =>
        ((delegate* unmanaged[Stdcall]<nint, long, int>)Slot(manager, 7))(manager, token);

    // IDataRequestedEventArgs: 6 get_Request.
    // IDataRequest: 6 get_Data, 7 put_Data, 8 get_Deadline, 9 FailWithDisplayText, 10 GetDeferral.
    // IDataPackage: 6 GetView, 7 get_Properties, 8/9 RequestedOperation, 10/11 OperationCompleted, 12/13 Destroyed,
    // 14 SetData, 15 SetDataProvider, 16 SetText, 17 SetUri, 18 SetHtmlFormat, 19 get_ResourceMap, 20 SetRtf,
    // 21 SetBitmap, 22 SetStorageItems(items), 23 SetStorageItems(items, readOnly).
    // IDataPackagePropertySet: 6/7 Title, 8/9 Description, 10/11 Thumbnail, 12 get_FileTypes, 13/14 ApplicationName,
    // 15/16 ApplicationListingUri.
    private static int GetOutPointer(nint instance, int slot, nint* result) =>
        ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(instance, slot))(instance, result);

    private static int PutPointer(nint instance, int slot, nint value) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(instance, slot))(instance, value);

    private const int RequestedEventArgsGetRequest = 6;
    private const int RequestGetData = 6;
    private const int PackageGetProperties = 7;
    private const int PackageSetBitmap = 21;
    private const int PackageSetStorageItems = 22;
    private const int PropertiesPutTitle = 7;
    private const int PropertiesPutThumbnail = 11;

    // ISequentialStream/IStream: 3 Read, 4 Write, 5 Seek, 6 SetSize, 7 CopyTo, 8 Commit, 9 Revert, 10 LockRegion,
    // 11 UnlockRegion, 12 Stat, 13 Clone.
    private static int StreamWrite(nint stream, byte* data, uint size, uint* written) =>
        ((delegate* unmanaged[Stdcall]<nint, byte*, uint, uint*, int>)Slot(stream, 4))(stream, data, size, written);

    private static int StreamRewind(nint stream) =>
        ((delegate* unmanaged[Stdcall]<nint, long, uint, ulong*, int>)Slot(stream, 5))(stream, 0, 0, null);

    // IRandomAccessStreamReferenceStatics: 6 CreateFromFile, 7 CreateFromUri, 8 CreateFromStream.
    private static int CreateFromStream(nint statics, nint stream, nint* reference) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(statics, 8))(statics, stream, reference);

    // IStorageFileStatics: 6 GetFileFromPathAsync, 7 GetFileFromApplicationUriAsync, 8-11 streamed files.
    private static int GetFileFromPathAsync(nint statics, nint path, nint* operation) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(statics, 6))(statics, path, operation);

    // IAsyncInfo: 6 get_Id, 7 get_Status, 8 get_ErrorCode, 9 Cancel, 10 Close.
    private static int GetAsyncStatus(nint info, int* status) =>
        ((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(info, 7))(info, status);

    private static int GetAsyncErrorCode(nint info, int* error) =>
        ((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(info, 8))(info, error);

    private static int CancelAsync(nint info) =>
        ((delegate* unmanaged[Stdcall]<nint, int>)Slot(info, 9))(info);

    // IAsyncOperation<StorageFile>: 6 put_Completed, 7 get_Completed, 8 GetResults (an IStorageFile*).
    private static int GetAsyncResults(nint operation, nint* result) =>
        ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(operation, 8))(operation, result);
}
