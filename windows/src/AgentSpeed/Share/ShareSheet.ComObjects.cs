using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AgentSpeed.App;

namespace AgentSpeed.Share;

// Hand-built COM objects in native memory, so their lifetime follows the COM reference count alone (no GC handles):
// the DataRequested delegate, and the one-item IIterable<IStorageItem> with its IIterator. Each object has a single
// vtable whose interfaces derive linearly (IUnknown, then IInspectable for the collections), so every interface it
// answers is the object pointer itself. All answer IAgileObject: they hold no thread affinity.
internal static unsafe partial class ShareSheet
{
    private enum ObjectKind
    {
        DataRequestedHandler,
        StorageItems,
        StorageItemIterator,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ComObject
    {
        public void** Vtable;
        public int References;
        public ObjectKind Kind;

        /// <summary>Handler: the share title (an owned HSTRING).</summary>
        public nint Title;

        /// <summary>Handler: IRandomAccessStreamReference* of the PNG, or 0.</summary>
        public nint Bitmap;

        /// <summary>Handler: IIterable&lt;IStorageItem&gt;* of the PNG file, or 0.</summary>
        public nint Items;

        /// <summary>Collections: the one IStorageItem*.</summary>
        public nint Item;

        /// <summary>Handler: the TryShow call that subscribed it.</summary>
        public int Session;

        /// <summary>Iterator: 0 while on the item, 1 past the end.</summary>
        public int Index;
    }

    private static class Vtables
    {
        // TypedEventHandler<DataTransferManager, DataRequestedEventArgs> (IUnknown): 3 Invoke(sender, args).
        public static readonly void** Handler = CreateHandler();

        // IIterable<IStorageItem> (IInspectable): 6 First.
        public static readonly void** Iterable = CreateIterable();

        // IIterator<IStorageItem> (IInspectable): 6 get_Current, 7 get_HasCurrent, 8 MoveNext, 9 GetMany.
        public static readonly void** Iterator = CreateIterator();

        private static void** Allocate(int slots)
        {
            var vtable = (void**)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(ShareSheet), slots * sizeof(void*));
            vtable[0] = (delegate* unmanaged[Stdcall]<ComObject*, Guid*, nint*, int>)&ObjectQueryInterface;
            vtable[1] = (delegate* unmanaged[Stdcall]<ComObject*, uint>)&ObjectAddRef;
            vtable[2] = (delegate* unmanaged[Stdcall]<ComObject*, uint>)&ObjectRelease;
            return vtable;
        }

        private static void** AllocateInspectable(int slots)
        {
            var vtable = Allocate(slots);
            vtable[3] = (delegate* unmanaged[Stdcall]<ComObject*, uint*, Guid**, int>)&ObjectGetIids;
            vtable[4] = (delegate* unmanaged[Stdcall]<ComObject*, nint*, int>)&ObjectGetRuntimeClassName;
            vtable[5] = (delegate* unmanaged[Stdcall]<ComObject*, int*, int>)&ObjectGetTrustLevel;
            return vtable;
        }

        private static void** CreateHandler()
        {
            var vtable = Allocate(4);
            vtable[3] = (delegate* unmanaged[Stdcall]<ComObject*, nint, nint, int>)&HandlerInvoke;
            return vtable;
        }

        private static void** CreateIterable()
        {
            var vtable = AllocateInspectable(7);
            vtable[6] = (delegate* unmanaged[Stdcall]<ComObject*, nint*, int>)&IterableFirst;
            return vtable;
        }

        private static void** CreateIterator()
        {
            var vtable = AllocateInspectable(10);
            vtable[6] = (delegate* unmanaged[Stdcall]<ComObject*, nint*, int>)&IteratorGetCurrent;
            vtable[7] = (delegate* unmanaged[Stdcall]<ComObject*, byte*, int>)&IteratorGetHasCurrent;
            vtable[8] = (delegate* unmanaged[Stdcall]<ComObject*, byte*, int>)&IteratorMoveNext;
            vtable[9] = (delegate* unmanaged[Stdcall]<ComObject*, uint, nint*, uint*, int>)&IteratorGetMany;
            return vtable;
        }
    }

    private static ComObject* NewObject(ObjectKind kind, void** vtable)
    {
        var instance = (ComObject*)NativeMemory.AllocZeroed((nuint)sizeof(ComObject));
        instance->Vtable = vtable;
        instance->References = 1;
        instance->Kind = kind;
        return instance;
    }

    /// <summary>The DataRequested delegate (one reference, owned by the caller); 0 when the title cannot be stored.</summary>
    private static nint CreateHandler(string title, nint bitmap, nint items, int session)
    {
        var instance = NewObject(ObjectKind.DataRequestedHandler, Vtables.Handler);
        if (!Succeeded(CreateHString(title, out instance->Title), "WindowsCreateString"))
        {
            NativeMemory.Free(instance);
            return 0;
        }

        AddRef(bitmap);
        instance->Bitmap = bitmap;
        AddRef(items);
        instance->Items = items;
        instance->Session = session;
        return (nint)instance;
    }

    /// <summary>An IIterable&lt;IStorageItem&gt; over one item (one reference, owned by the caller).</summary>
    private static nint CreateStorageItems(nint item)
    {
        var instance = NewObject(ObjectKind.StorageItems, Vtables.Iterable);
        AddRef(item);
        instance->Item = item;
        return (nint)instance;
    }

    private static bool Answers(ObjectKind kind, in Guid iid)
    {
        if (iid == Iids.IUnknown || iid == Iids.IAgileObject)
        {
            return true;
        }

        return kind switch
        {
            ObjectKind.DataRequestedHandler => iid == Iids.DataRequestedHandler,
            ObjectKind.StorageItems => iid == Iids.IInspectable || iid == Iids.StorageItemIterable,
            ObjectKind.StorageItemIterator => iid == Iids.IInspectable || iid == Iids.StorageItemIterator,
            _ => false,
        };
    }

    private static void Destroy(ComObject* instance)
    {
        DeleteHString(instance->Title);
        Release(instance->Bitmap);
        Release(instance->Items);
        Release(instance->Item);
        NativeMemory.Free(instance);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int ObjectQueryInterface(ComObject* self, Guid* iid, nint* result)
    {
        if (result == null)
        {
            return E_POINTER;
        }

        if (iid != null && Answers(self->Kind, *iid))
        {
            _ = Interlocked.Increment(ref self->References);
            *result = (nint)self;
            return S_OK;
        }

        *result = 0;
        return iid == null ? E_POINTER : E_NOINTERFACE;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint ObjectAddRef(ComObject* self) => (uint)Interlocked.Increment(ref self->References);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint ObjectRelease(ComObject* self)
    {
        var references = Interlocked.Decrement(ref self->References);
        if (references == 0)
        {
            Destroy(self);
        }

        return (uint)references;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int ObjectGetIids(ComObject* self, uint* count, Guid** iids)
    {
        if (count == null || iids == null)
        {
            return E_POINTER;
        }

        *count = 0;
        *iids = null;
        Guid* array;
        try
        {
            array = (Guid*)Marshal.AllocCoTaskMem(sizeof(Guid));
        }
        catch (OutOfMemoryException)
        {
            return E_OUTOFMEMORY;
        }

        *array = self->Kind == ObjectKind.StorageItems ? Iids.StorageItemIterable : Iids.StorageItemIterator;
        *count = 1;
        *iids = array;
        return S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int ObjectGetRuntimeClassName(ComObject* self, nint* name)
    {
        if (name == null)
        {
            return E_POINTER;
        }

        *name = 0;
        var text = self->Kind == ObjectKind.StorageItems
            ? "Windows.Foundation.Collections.IIterable`1<Windows.Storage.IStorageItem>"
            : "Windows.Foundation.Collections.IIterator`1<Windows.Storage.IStorageItem>";
        return CreateHString(text, out *name);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int ObjectGetTrustLevel(ComObject* self, int* level)
    {
        if (level == null)
        {
            return E_POINTER;
        }

        *level = 0; // BaseTrust
        return S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int HandlerInvoke(ComObject* self, nint sender, nint args)
    {
        try
        {
            return ServeDataRequest(self->Title, self->Bitmap, self->Items, self->Session, args);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Share sheet: the data request failed.", ex);
            return ex.HResult < 0 ? ex.HResult : E_FAIL;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int IterableFirst(ComObject* self, nint* iterator)
    {
        if (iterator == null)
        {
            return E_POINTER;
        }

        *iterator = 0;
        ComObject* instance;
        try
        {
            instance = NewObject(ObjectKind.StorageItemIterator, Vtables.Iterator);
        }
        catch (OutOfMemoryException)
        {
            return E_OUTOFMEMORY;
        }

        AddRef(self->Item);
        instance->Item = self->Item;
        *iterator = (nint)instance;
        return S_OK;
    }

    private static bool HasCurrent(ComObject* iterator) => iterator->Item != 0 && iterator->Index == 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int IteratorGetCurrent(ComObject* self, nint* current)
    {
        if (current == null)
        {
            return E_POINTER;
        }

        if (!HasCurrent(self))
        {
            *current = 0;
            return E_BOUNDS;
        }

        AddRef(self->Item);
        *current = self->Item;
        return S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int IteratorGetHasCurrent(ComObject* self, byte* hasCurrent)
    {
        if (hasCurrent == null)
        {
            return E_POINTER;
        }

        *hasCurrent = HasCurrent(self) ? (byte)1 : (byte)0;
        return S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int IteratorMoveNext(ComObject* self, byte* hasCurrent)
    {
        if (hasCurrent == null)
        {
            return E_POINTER;
        }

        if (HasCurrent(self))
        {
            self->Index = 1;
        }

        *hasCurrent = HasCurrent(self) ? (byte)1 : (byte)0;
        return S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int IteratorGetMany(ComObject* self, uint capacity, nint* items, uint* actual)
    {
        if (actual == null || (items == null && capacity > 0))
        {
            return E_POINTER;
        }

        *actual = 0;
        if (capacity > 0 && HasCurrent(self))
        {
            AddRef(self->Item);
            items[0] = self->Item;
            self->Index = 1;
            *actual = 1;
        }

        return S_OK;
    }
}
