using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using RepoDeck.Core.Deleting;

namespace RepoDeck;

/// <summary>
/// Sends a folder to the Windows Recycle Bin through the shell's IFileOperation, which (unlike
/// the old SHFileOperation) handles paths longer than 260 characters. If Windows can't recycle it
/// (too big for the bin, or a network drive), the shell warns before deleting it for good.
/// </summary>
public sealed class ShellRecycler : IFolderRecycler
{
    private const uint FofNoConfirmation = 0x0010;
    private const uint FofAllowUndo = 0x0040;
    private const uint FofWantNukeWarning = 0x4000;
    private const uint FofxRecycleOnDelete = 0x00080000;

    private const int HResultCancelled = unchecked((int)0x800704C7); // HRESULT_FROM_WIN32(ERROR_CANCELLED)

    private static readonly Guid ClsidFileOperation = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    private static readonly Guid IidShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    private readonly Func<IntPtr> _ownerHandle;

    public ShellRecycler(Window owner)
        : this(() => new WindowInteropHelper(owner).Handle)
    {
    }

    /// <param name="ownerHandle">Supplies the window handle that shell dialogs are modal to (may be zero).</param>
    public ShellRecycler(Func<IntPtr> ownerHandle)
    {
        _ownerHandle = ownerHandle;
    }

    public bool Recycle(string fullPath)
    {
        var owner = _ownerHandle();

        // The shell's file operation needs a single-threaded apartment. WPF's UI thread is one;
        // from any other thread, do the work on a short-lived STA thread.
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            return RecycleOnStaThread(fullPath, owner);
        }

        var result = false;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = RecycleOnStaThread(fullPath, owner);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        return result;
    }

    private static bool RecycleOnStaThread(string fullPath, IntPtr owner)
    {
        IFileOperation? operation = null;
        IShellItem? item = null;
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidFileOperation)
                ?? throw new InvalidOperationException("Windows file operations aren't available on this PC.");
            operation = (IFileOperation)Activator.CreateInstance(type)!;

            operation.SetOperationFlags(FofAllowUndo | FofxRecycleOnDelete | FofNoConfirmation | FofWantNukeWarning);
            if (owner != IntPtr.Zero)
            {
                operation.SetOwnerWindow(owner);
            }

            var iid = IidShellItem;
            var hr = SHCreateItemFromParsingName(fullPath, IntPtr.Zero, ref iid, out item);
            if (hr != 0)
            {
                throw new InvalidOperationException($"Windows couldn't open this folder (error 0x{hr:X}).");
            }

            operation.DeleteItem(item, IntPtr.Zero);
            try
            {
                operation.PerformOperations();
            }
            catch (COMException ex) when (ex.HResult == HResultCancelled)
            {
                return false;
            }

            operation.GetAnyOperationsAborted(out var aborted);
            return !aborted;
        }
        catch (COMException ex)
        {
            throw new InvalidOperationException($"Windows reported error 0x{ex.HResult:X}.", ex);
        }
        finally
        {
            if (item is not null)
            {
                Marshal.FinalReleaseComObject(item);
            }

            if (operation is not null)
            {
                Marshal.FinalReleaseComObject(operation);
            }
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(
        string path, IntPtr bindContext, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    // Method order below must match the vtable in shobjidl_core.h exactly. Methods we never call
    // are declared with IntPtr parameters purely to keep the slots in place.

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr bindContext, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IntPtr parent);
        void GetDisplayName(uint sigdn, out IntPtr name);
        void GetAttributes(uint mask, out uint attributes);
        void Compare(IntPtr other, uint hint, out int order);
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(IntPtr sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(IntPtr dialog);
        void SetProperties(IntPtr properties);
        void SetOwnerWindow(IntPtr owner);
        void ApplyPropertiesToItem(IntPtr item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string newName, IntPtr sink);
        void RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        void MoveItem(IntPtr item, IntPtr destinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? newName, IntPtr sink);
        void MoveItems(IntPtr items, IntPtr destinationFolder);
        void CopyItem(IntPtr item, IntPtr destinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? copyName, IntPtr sink);
        void CopyItems(IntPtr items, IntPtr destinationFolder);
        void DeleteItem(IShellItem item, IntPtr sink);
        void DeleteItems(IntPtr items);
        void NewItem(IntPtr destinationFolder, uint fileAttributes, [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string? templateName, IntPtr sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}
