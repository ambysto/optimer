using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Threading;
using Ambysto.Kit.Safety;

namespace Ambysto.Optimer.Core.Cleanup;

public sealed partial class ShellRecycler : IShellRecycler
{
    internal const uint FofSilent = 0x0004;
    internal const uint FofNoConfirmation = 0x0010;
    internal const uint FofAllowUndo = 0x0040;
    internal const uint FofNoErrorUi = 0x0400;
    internal const uint OperationFlags = FofAllowUndo | FofNoConfirmation | FofNoErrorUi | FofSilent;

    internal const uint RecycleIfPossible = 0x0080;
    internal const int EAbort = unchecked((int)0x80004004);
    private const int SOk = 0;
    private const uint ClsctxInprocServer = 1;
    private const uint SigdnFileSysPath = 0x80058000;

    private static readonly Guid ClsidFileOperation = new("3AD05575-8857-4850-9277-11B85BDB8E09");
    private static readonly Guid IidFileOperation = new("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8");
    private static readonly Guid IidShellItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");

    internal static int PreDeleteAnswer(uint flags) =>
        (flags & RecycleIfPossible) != 0 ? SOk : EAbort;

    internal static RecycleOperationResult VerifyRecycledItem(ApprovedItem approved, string? recycledPath)
    {
        ArgumentNullException.ThrowIfNull(approved);

        if (string.IsNullOrWhiteSpace(recycledPath))
        {
            return new RecycleOperationResult(
                RecycleVerifyStatus.LostItemMissingOrMismatched,
                recycledPath,
                "Recycle Bin operation did not report a recycled destination path.");
        }

        var facts = FileFacts.Read(recycledPath);
        if (!facts.Succeeded || facts.Stamp is not FileStamp stamp)
        {
            return new RecycleOperationResult(
                RecycleVerifyStatus.LostItemMissingOrMismatched,
                recycledPath,
                "Recycled item could not be opened for post-delete verification.");
        }

        if (!stamp.Identity.Equals(approved.Stamp.Identity))
        {
            return new RecycleOperationResult(
                RecycleVerifyStatus.LostItemMissingOrMismatched,
                recycledPath,
                "Recycled item FileIdentity did not match the approved item.");
        }

        if (stamp.Length is long fileBytes)
        {
            if (fileBytes != approved.LogicalBytes || approved.FileCount != 1)
            {
                return new RecycleOperationResult(
                    RecycleVerifyStatus.LostItemMissingOrMismatched,
                    recycledPath,
                    "Recycled file size or count did not match the approved item.");
            }
        }
        else
        {
            var (dirLogicalBytes, dirFileCount) = MeasureDirectoryLogicalAndCount(recycledPath);
            if (dirLogicalBytes != approved.LogicalBytes || dirFileCount != approved.FileCount)
            {
                return new RecycleOperationResult(
                    RecycleVerifyStatus.LostItemMissingOrMismatched,
                    recycledPath,
                    "Recycled directory size or file count did not match the approved item.");
            }
        }

        return new RecycleOperationResult(RecycleVerifyStatus.RecycledAndVerified, recycledPath, null);
    }

    public RecycleOperationResult MoveToRecycleBinAndVerify(ApprovedItem approved)
    {
        ArgumentNullException.ThrowIfNull(approved);

        var rawReport = RecycleViaComSta(approved.CanonicalPath);
        if (!rawReport.Performed)
        {
            if (rawReport.AbortedNonRecycle)
            {
                return new RecycleOperationResult(
                    RecycleVerifyStatus.RefusedByOperation,
                    rawReport.NewItemPath,
                    "Recycle Bin operation was aborted because Windows attempted a permanent delete.");
            }

            return new RecycleOperationResult(
                RecycleVerifyStatus.RefusedByOperation,
                rawReport.NewItemPath,
                $"Shell IFileOperation refused or failed (HRESULT 0x{rawReport.HResult:X8}).");
        }

        return VerifyRecycledItem(approved, rawReport.NewItemPath);
    }

    private static (long LogicalBytes, int FileCount) MeasureDirectoryLogicalAndCount(string rootPath)
    {
        if (!Directory.Exists(rootPath) || DiskMeasurer.IsReparseOrCloudAttributes(rootPath))
        {
            return (-1L, -1);
        }

        long totalBytes = 0L;
        int fileCount = 0;
        var stack = new Stack<string>();
        stack.Push(rootPath);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(current);
            }
            catch (IOException)
            {
                return (-1L, -1);
            }
            catch (UnauthorizedAccessException)
            {
                return (-1L, -1);
            }

            foreach (var file in files)
            {
                if (DiskMeasurer.IsReparseOrCloudAttributes(file))
                {
                    continue;
                }

                var facts = FileFacts.Read(file);
                if (!facts.Succeeded || facts.Stamp?.Length is not long len)
                {
                    return (-1L, -1);
                }

                totalBytes += len;
                fileCount++;
            }

            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(current);
            }
            catch (IOException)
            {
                return (-1L, -1);
            }
            catch (UnauthorizedAccessException)
            {
                return (-1L, -1);
            }

            foreach (var subDir in subDirs)
            {
                if (DiskMeasurer.IsReparseOrCloudAttributes(subDir))
                {
                    continue;
                }

                stack.Push(subDir);
            }
        }

        return (totalBytes, fileCount);
    }

    private static RawRecycleReport RecycleViaComSta(string approvedCanonicalPath)
    {
        var report = new RawRecycleReport(false, null, false, EAbort);
        Exception? failure = null;

        var thread = new Thread(() =>
        {
            try
            {
                report = RecycleOnCurrentStaThread(approvedCanonicalPath);
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
            {
                failure = ex;
            }
        })
        {
            IsBackground = true,
            Name = "Optimer shell recycler STA"
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        return failure is null
            ? report
            : new RawRecycleReport(false, null, false, failure.HResult);
    }

    private static RawRecycleReport RecycleOnCurrentStaThread(string path)
    {
        var wrappers = new StrategyBasedComWrappers();
        var hr = CoCreateInstance(in ClsidFileOperation, 0, ClsctxInprocServer, in IidFileOperation, out var operationPtr);
        if (hr < 0)
        {
            return new RawRecycleReport(false, null, false, hr);
        }

        var operation = (IFileOperation)wrappers.GetOrCreateObjectForComInstance(operationPtr, CreateObjectFlags.UniqueInstance);
        Marshal.Release(operationPtr);
        try
        {
            return PerformDeleteToRecycleBin(operation, path);
        }
        finally
        {
            ((ComObject)(object)operation).FinalRelease();
        }
    }

    private static RawRecycleReport PerformDeleteToRecycleBin(IFileOperation operation, string path)
    {
        int hr = SHCreateItemFromParsingName(path, 0, in IidShellItem, out var itemPtr);
        if (hr < 0)
        {
            return new RawRecycleReport(false, null, false, hr);
        }

        try
        {
            var sink = new Sink(path);
            hr = operation.Advise(sink, out var cookie);
            if (hr < 0)
            {
                return new RawRecycleReport(false, null, false, hr);
            }

            try
            {
                hr = operation.SetOperationFlags(OperationFlags);
                if (hr >= 0)
                {
                    hr = operation.DeleteItem(itemPtr, 0);
                }

                if (hr >= 0)
                {
                    hr = operation.PerformOperations();
                }

                bool aborted = false;
                if (operation.GetAnyOperationsAborted(out var anyAborted) >= 0)
                {
                    aborted = anyAborted;
                }

                bool performed = hr >= 0 && !aborted && !sink.AbortedNonRecycle;
                return new RawRecycleReport(
                    performed,
                    sink.NewItemPath,
                    sink.AbortedNonRecycle,
                    performed ? 0 : (hr < 0 ? hr : EAbort));
            }
            finally
            {
                _ = operation.Unadvise(cookie);
            }
        }
        finally
        {
            Marshal.Release(itemPtr);
        }
    }

    private static string? PathOf(IShellItem? item)
    {
        if (item is null || item.GetDisplayName(SigdnFileSysPath, out var namePtr) < 0 || namePtr == 0)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(namePtr);
        }
        finally
        {
            Marshal.FreeCoTaskMem(namePtr);
        }
    }

    private sealed record RawRecycleReport(bool Performed, string? NewItemPath, bool AbortedNonRecycle, int HResult);

    [GeneratedComClass]
    internal sealed partial class Sink(string approvedPath) : IFileOperationProgressSink
    {
        private string? _matched;
        private string? _only;
        private int _reported;

        internal bool AbortedNonRecycle { get; private set; }
        internal string? NewItemPath => _matched ?? (_reported == 1 ? _only : null);

        public int PreDeleteItem(uint flags, IShellItem? item)
        {
            var answer = PreDeleteAnswer(flags);
            if (answer != SOk)
            {
                AbortedNonRecycle = true;
            }

            return answer;
        }

        public int PostDeleteItem(uint flags, IShellItem? item, int hrDelete, IShellItem? newlyCreated)
        {
            if (hrDelete >= 0 && PathOf(newlyCreated) is { } created)
            {
                _reported++;
                _only = created;
                if (string.Equals(PathOf(item), approvedPath, StringComparison.OrdinalIgnoreCase))
                {
                    _matched = created;
                }
            }

            return SOk;
        }

        public int StartOperations() => SOk;
        public int FinishOperations(int result) => SOk;
        public int PreRenameItem(uint flags, nint item, nint newName) => SOk;
        public int PostRenameItem(uint flags, nint item, nint newName, int hrRename, nint newlyCreated) => SOk;
        public int PreMoveItem(uint flags, nint item, nint destinationFolder, nint newName) => SOk;
        public int PostMoveItem(uint flags, nint item, nint destinationFolder, nint newName, int hrMove, nint newlyCreated) => SOk;
        public int PreCopyItem(uint flags, nint item, nint destinationFolder, nint newName) => SOk;
        public int PostCopyItem(uint flags, nint item, nint destinationFolder, nint newName, int hrCopy, nint newlyCreated) => SOk;
        public int PreNewItem(uint flags, nint destinationFolder, nint newName) => SOk;
        public int PostNewItem(uint flags, nint destinationFolder, nint newName, nint templateName, uint fileAttributes, int hrNew, nint newItem) => SOk;
        public int UpdateProgress(uint workTotal, uint workSoFar) => SOk;
        public int ResetTimer() => SOk;
        public int PauseTimer() => SOk;
        public int ResumeTimer() => SOk;
    }

    [GeneratedComInterface]
    [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
    internal partial interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint bindContext, in Guid handler, in Guid riid, out nint result);
        [PreserveSig] int GetParent(out nint parent);
        [PreserveSig] int GetDisplayName(uint sigdn, out nint name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(nint other, uint hint, out int order);
    }

    [GeneratedComInterface]
    [Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8")]
    internal partial interface IFileOperation
    {
        [PreserveSig] int Advise(IFileOperationProgressSink sink, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOperationFlags(uint flags);
        [PreserveSig] int SetProgressMessage(nint message);
        [PreserveSig] int SetProgressDialog(nint dialog);
        [PreserveSig] int SetProperties(nint properties);
        [PreserveSig] int SetOwnerWindow(nint window);
        [PreserveSig] int ApplyPropertiesToItem(nint item);
        [PreserveSig] int ApplyPropertiesToItems(nint items);
        [PreserveSig] int RenameItem(nint item, nint newName, nint sink);
        [PreserveSig] int RenameItems(nint items, nint newName);
        [PreserveSig] int MoveItem(nint item, nint destinationFolder, nint newName, nint sink);
        [PreserveSig] int MoveItems(nint items, nint destinationFolder);
        [PreserveSig] int CopyItem(nint item, nint destinationFolder, nint copyName, nint sink);
        [PreserveSig] int CopyItems(nint items, nint destinationFolder);
        [PreserveSig] int DeleteItem(nint item, nint sink);
        [PreserveSig] int DeleteItems(nint items);
        [PreserveSig] int NewItem(nint destinationFolder, uint fileAttributes, nint name, nint templateName, nint sink);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [GeneratedComInterface]
    [Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2")]
    internal partial interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags, nint item, nint newName);
        [PreserveSig] int PostRenameItem(uint flags, nint item, nint newName, int hrRename, nint newlyCreated);
        [PreserveSig] int PreMoveItem(uint flags, nint item, nint destinationFolder, nint newName);
        [PreserveSig] int PostMoveItem(uint flags, nint item, nint destinationFolder, nint newName, int hrMove, nint newlyCreated);
        [PreserveSig] int PreCopyItem(uint flags, nint item, nint destinationFolder, nint newName);
        [PreserveSig] int PostCopyItem(uint flags, nint item, nint destinationFolder, nint newName, int hrCopy, nint newlyCreated);
        [PreserveSig] int PreDeleteItem(uint flags, IShellItem? item);
        [PreserveSig] int PostDeleteItem(uint flags, IShellItem? item, int hrDelete, IShellItem? newlyCreated);
        [PreserveSig] int PreNewItem(uint flags, nint destinationFolder, nint newName);
        [PreserveSig] int PostNewItem(uint flags, nint destinationFolder, nint newName, nint templateName, uint fileAttributes, int hrNew, nint newItem);
        [PreserveSig] int UpdateProgress(uint workTotal, uint workSoFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint result);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string path, nint bindContext, in Guid iid, out nint result);
}
