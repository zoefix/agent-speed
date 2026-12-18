using AgentSpeed.App;

namespace AgentSpeed.Share;

/// <summary>
/// The Windows share UI for a desktop window (IDataTransferManagerInterop), offering a PNG as a file and as a bitmap.
/// Calls the WinRT ABI directly because the app builds without the WinRT projections. Call it on the window's thread.
/// </summary>
internal static unsafe partial class ShareSheet
{
    private const int SupportUnknown = 0;
    private const int SupportYes = 1;
    private const int SupportNo = 2;

    private static readonly Lock Gate = new();
    private static int _support;
    private static nint _manager;
    private static long _token;
    private static int _session;

    /// <summary>True on Windows 10 1809+ / 11 where the share UI can be shown for a desktop window.</summary>
    public static bool IsSupported
    {
        get
        {
            var state = Volatile.Read(ref _support);
            if (state == SupportUnknown)
            {
                state = QuerySupport();
                if (state != SupportUnknown)
                {
                    Volatile.Write(ref _support, state);
                }
            }

            return state != SupportNo;
        }
    }

    /// <summary>
    /// Shows the share UI for <paramref name="hwnd"/> offering the PNG; returns false (and logs) when it cannot.
    /// <paramref name="pngPath"/> is a PNG the app wrote into its own temp folder; it must stay in place until the
    /// share completes, since targets read the file itself. <paramref name="title"/> is the share sheet's title.
    /// </summary>
    public static bool TryShow(nint hwnd, string pngPath, string title)
    {
        try
        {
            return Show(hwnd, pngPath, title);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Share sheet: could not show the share UI.", ex);
            return false;
        }
    }

    private static int QuerySupport()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            return SupportNo;
        }

        nint statics = 0;
        try
        {
            var hr = GetActivationFactory(DataTransferManagerClass, Iids.IDataTransferManagerStatics2, out statics);
            if (hr == CO_E_NOTINITIALIZED)
            {
                return SupportUnknown; // asked from a thread without COM: decide on the version, ask again later
            }

            byte supported = 0;
            return hr >= 0 && IsSharingSupported(statics, &supported) >= 0 && supported != 0 ? SupportYes : SupportNo;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return SupportNo;
        }
        finally
        {
            Release(statics);
        }
    }

    private static bool Show(nint hwnd, string pngPath, string title)
    {
        if (!IsSupported)
        {
            AppLog.Warn("Share sheet: sharing is not supported on this system.");
            return false;
        }

        if (hwnd == 0)
        {
            AppLog.Warn("Share sheet: no window to share from.");
            return false;
        }

        if (ReadPng(pngPath) is not { } png)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            title = Path.GetFileNameWithoutExtension(pngPath);
        }

        int session;
        lock (Gate)
        {
            Unsubscribe();
            session = ++_session;
        }

        nint bitmap = 0;
        nint item = 0;
        nint items = 0;
        nint handler = 0;
        nint interop = 0;
        nint manager = 0;
        try
        {
            bitmap = CreateBitmapReference(png);
            item = ResolveStorageItem(pngPath);
            if (item != 0)
            {
                items = CreateStorageItems(item);
            }

            if (bitmap == 0 && items == 0)
            {
                return false;
            }

            handler = CreateHandler(title, bitmap, items, session);
            if (handler == 0
                || !Succeeded(GetActivationFactory(DataTransferManagerClass, Iids.IDataTransferManagerInterop, out interop),
                    "DataTransferManager factory")
                || !Succeeded(GetForWindow(interop, hwnd, Iids.IDataTransferManager, &manager), "GetForWindow"))
            {
                return false;
            }

            long token = 0;
            if (!Succeeded(AddDataRequested(manager, handler, &token), "add_DataRequested"))
            {
                return false;
            }

            lock (Gate)
            {
                _manager = manager;
                _token = token;
                manager = 0;
            }

            if (!Succeeded(ShowShareUIForWindow(interop, hwnd), "ShowShareUIForWindow"))
            {
                lock (Gate)
                {
                    Unsubscribe();
                }

                return false;
            }

            return true;
        }
        finally
        {
            Release(manager);
            Release(interop);
            Release(handler);
            Release(items);
            Release(item);
            Release(bitmap);
        }
    }

    /// <summary>Fills the share's data package; runs on the window's thread when the share UI asks for the data.</summary>
    private static int ServeDataRequest(nint title, nint bitmap, nint items, int session, nint args)
    {
        if (args == 0)
        {
            return E_POINTER;
        }

        nint request = 0;
        nint package = 0;
        nint properties = 0;
        try
        {
            int hr;
            if (!Succeeded(hr = GetOutPointer(args, RequestedEventArgsGetRequest, &request), "DataRequestedEventArgs.Request")
                || !Succeeded(hr = GetOutPointer(request, RequestGetData, &package), "DataRequest.Data")
                || !Succeeded(hr = GetOutPointer(package, PackageGetProperties, &properties), "DataPackage.Properties")
                || !Succeeded(hr = PutPointer(properties, PropertiesPutTitle, title), "DataPackagePropertySet.Title"))
            {
                return hr;
            }

            var offered = false;
            if (items != 0 && Succeeded(PutPointer(package, PackageSetStorageItems, items), "DataPackage.SetStorageItems"))
            {
                offered = true;
            }

            if (bitmap != 0 && Succeeded(PutPointer(package, PackageSetBitmap, bitmap), "DataPackage.SetBitmap"))
            {
                offered = true;
                _ = Succeeded(PutPointer(properties, PropertiesPutThumbnail, bitmap), "DataPackagePropertySet.Thumbnail");
            }

            return offered ? S_OK : E_FAIL;
        }
        finally
        {
            Release(properties);
            Release(package);
            Release(request);

            // Unsubscribe once the handler has returned rather than from inside the event's own invocation.
            SynchronizationContext.Current?.Post(static state => EndSession((int)state!), session);
        }
    }

    private static void EndSession(int session)
    {
        lock (Gate)
        {
            if (_session == session)
            {
                Unsubscribe();
            }
        }
    }

    private static void Unsubscribe()
    {
        if (_manager == 0)
        {
            return;
        }

        _ = RemoveDataRequested(_manager, _token);
        Release(_manager);
        _manager = 0;
        _token = 0;
    }
}
