using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PowerShellAnalyzer.Infrastructure;

internal static partial class NativeWorkspaceTrash
{
    internal static void Recycle(string path)
    {
        if (OperatingSystem.IsMacOS()) RecycleMac(path);
        else if (OperatingSystem.IsLinux()) RecycleLinux(path);
        else if (OperatingSystem.IsWindowsVersionAtLeast(6, 2)) RecycleWindows(path);
        else throw new PlatformNotSupportedException("The operating system's Trash is not supported here.");
    }

    private static readonly Lazy<IntPtr> Foundation = new(() =>
        NativeLibrary.Load("/System/Library/Frameworks/Foundation.framework/Foundation"));

    internal static string? RecycleMac(string path)
    {
        _ = Foundation.Value;
        var pool = ObjcCall(ObjcClass("NSAutoreleasePool"), Selector("new"));
        try
        {
            var name = ObjcString(ObjcClass("NSString"), Selector("stringWithUTF8String:"), path);
            var url = ObjcCallArg(ObjcClass("NSURL"), Selector("fileURLWithPath:"), name);
            var manager = ObjcCall(ObjcClass("NSFileManager"), Selector("defaultManager"));
            if (name == IntPtr.Zero || url == IntPtr.Zero || manager == IntPtr.Zero)
                throw new IOException("macOS could not open this path for Trash.");
            if (ObjcTrash(manager, Selector("trashItemAtURL:resultingItemURL:error:"), url, out var destination, out var error) == 0)
            {
                var description = ObjcText(ObjcCall(error, Selector("localizedDescription")));
                throw new IOException(description ?? "macOS did not move the item to Trash.");
            }
            return ObjcText(ObjcCall(destination, Selector("path")));
        }
        finally { ObjcDrain(pool, Selector("drain")); }
    }

    private static string? ObjcText(IntPtr value) => Marshal.PtrToStringUTF8(ObjcCall(value, Selector("UTF8String")));

    private static void RecycleLinux(string path)
    {
        var file = GioNewFile(path);
        if (file == IntPtr.Zero) throw new IOException("The desktop Trash could not open this path.");
        IntPtr error = IntPtr.Zero;
        try
        {
            if (GioTrash(file, IntPtr.Zero, out error) == 0)
            {
                var description = error == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(Marshal.PtrToStructure<GioError>(error).Message);
                throw new IOException(description ?? "The desktop Trash did not accept this item.");
            }
        }
        finally
        {
            if (error != IntPtr.Zero) FreeGioError(error);
            UnrefGioObject(file);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void RecycleWindows(string path)
    {
        const uint recycleOnDelete = 0x00080000, earlyFailure = 0x00100000, noErrorUi = 0x0400, silent = 0x0004;
        var fileOperation = new Guid("3ad05575-8857-4850-9277-11b85bdb8e09");
        var shellItemId = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
        var type = Type.GetTypeFromCLSID(fileOperation, throwOnError: true)!;
        var operation = (IFileOperation)Activator.CreateInstance(type)!;
        try
        {
            Marshal.ThrowExceptionForHR(CreateShellItem(path, IntPtr.Zero, in shellItemId, out var item));
            try
            {
                // Recycle-on-delete is mandatory here, not the older best-effort AllowUndo flag.
                operation.SetOperationFlags(recycleOnDelete | earlyFailure | noErrorUi | silent);
                operation.DeleteItem(item, IntPtr.Zero);
                operation.PerformOperations();
                operation.GetAnyOperationsAborted(out var aborted);
                if (aborted) throw new IOException("Windows did not move the item to the Recycle Bin.");
            }
            finally { Marshal.ReleaseComObject(item); }
        }
        finally { Marshal.ReleaseComObject(operation); }
    }

    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    [DllImport(ObjC, EntryPoint = "objc_getClass")]
    private static extern IntPtr ObjcClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC, EntryPoint = "sel_registerName")]
    private static extern IntPtr Selector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr ObjcCall(IntPtr receiver, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr ObjcCallArg(IntPtr receiver, IntPtr selector, IntPtr arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr ObjcString(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string text);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern byte ObjcTrash(IntPtr receiver, IntPtr selector, IntPtr url, out IntPtr destination, out IntPtr error);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void ObjcDrain(IntPtr receiver, IntPtr selector);

    [StructLayout(LayoutKind.Sequential)]
    private struct GioError
    {
        public uint Domain;
        public int Code;
        public IntPtr Message;
    }

    [DllImport("libgio-2.0.so.0", EntryPoint = "g_file_new_for_path")]
    private static extern IntPtr GioNewFile([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [DllImport("libgio-2.0.so.0", EntryPoint = "g_file_trash")]
    private static extern int GioTrash(IntPtr file, IntPtr cancellable, out IntPtr error);
    [DllImport("libglib-2.0.so.0", EntryPoint = "g_error_free")]
    private static extern void FreeGioError(IntPtr error);
    [DllImport("libgobject-2.0.so.0", EntryPoint = "g_object_unref")]
    private static extern void UnrefGioObject(IntPtr file);

    [DllImport("shell32.dll", EntryPoint = "SHCreateItemFromParsingName", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CreateShellItem(string path, IntPtr context, in Guid iid, out IShellItem item);

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(IntPtr progressSink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(IntPtr dialog);
        void SetProperties(IntPtr changes);
        void SetOwnerWindow(IntPtr window);
        void ApplyPropertiesToItem(IntPtr item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr sink);
        void RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void MoveItem(IntPtr item, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, IntPtr sink);
        void MoveItems(IntPtr items, IntPtr destination);
        void CopyItem(IntPtr item, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, IntPtr sink);
        void CopyItems(IntPtr items, IntPtr destination);
        void DeleteItem(IShellItem item, IntPtr sink);
        void DeleteItems(IntPtr items);
        void NewItem(IntPtr destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string? template, IntPtr sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}
