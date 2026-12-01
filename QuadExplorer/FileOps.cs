using System.Runtime.InteropServices;
using System.Text;

namespace QuadExplorer;

/// <summary>복사·이동. 윈도 기본 파일 작업(IFileOperation)을 그대로 씀 → 진행 창, 이름 충돌 대화상자, 탐색기 Ctrl+Z 실행 취소, 휴대폰(MTP) 경로까지 탐색기와 같게.</summary>
public static class FileOps
{
    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem { }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        uint Advise(IntPtr pfops);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string msg);
        void SetProgressDialog(IntPtr popd);
        void SetProperties(IntPtr pproparray);
        void SetOwnerWindow(IntPtr hwnd);
        void ApplyPropertiesToItem(IShellItem item);
        void ApplyPropertiesToItems([MarshalAs(UnmanagedType.IUnknown)] object items);
        void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName, IntPtr sink);
        void RenameItems([MarshalAs(UnmanagedType.IUnknown)] object items, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        void MoveItem(IShellItem item, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string? newName, IntPtr sink);
        void MoveItems([MarshalAs(UnmanagedType.IUnknown)] object items, IShellItem dest);
        void CopyItem(IShellItem item, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string? newName, IntPtr sink);
        void CopyItems([MarshalAs(UnmanagedType.IUnknown)] object items, IShellItem dest);
        void DeleteItem(IShellItem item, IntPtr sink);
        void DeleteItems([MarshalAs(UnmanagedType.IUnknown)] object items);
        void NewItem(IShellItem dest, uint attrs, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? template, IntPtr sink);
        void PerformOperations();
        [return: MarshalAs(UnmanagedType.Bool)] bool GetAnyOperationsAborted();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItem item);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHParseDisplayName(string name, IntPtr pbc, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);
    [DllImport("shell32.dll")]
    static extern int SHCreateShellItemArrayFromIDLists(uint cidl, IntPtr[] pidls, out IntPtr ppsiItemArray);
    [DllImport("shell32.dll")] static extern void ILFree(IntPtr pidl);

    const uint FOF_RENAMEONCOLLISION = 0x8, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOCONFIRMMKDIR = 0x200, FOF_WANTNUKEWARNING = 0x4000,
        FOFX_RECYCLEONDELETE = 0x80000, FOFX_ADDUNDORECORD = 0x20000000;
    const int COPYENGINE_E_USER_CANCELLED = unchecked((int)0x80270000), ERROR_CANCELLED = unchecked((int)0x800704C7);

    /// <summary>진행 창이 떠 있는 동안 다른 셸 작업(아이콘·즐겨찾기)이 막히지 않게 전용 STA 스레드</summary>
    static readonly StaWorker Worker = new("FileOps");

    public enum Result { Done, Cancelled, Nothing }

    /// <summary>sources를 destFolder로 복사(move=false) 또는 이동. 끝나면(취소 포함) 돌아옴.</summary>
    public static async Task<Result> Run(IReadOnlyList<string> sources, string destFolder, bool move)
    {
        var src = sources.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // 같은 폴더로 이동은 할 일이 없음, 폴더를 자기 안으로 넣는 것도 막음
        if (move) src = src.Where(s => !Places.Same(ParentOf(s), destFolder)).ToList();
        src = src.Where(s => !IsSelfOrInside(destFolder, s)).ToList();
        if (src.Count == 0) return Result.Nothing;
        bool sameFolderCopy = !move && src.Any(s => Places.Same(ParentOf(s), destFolder));
        IntPtr owner = App.Main != null ? WinRT.Interop.WindowNative.GetWindowHandle(App.Main) : IntPtr.Zero;
        Log.Trace($"fileop {(move ? "move" : "copy")} {src.Count} → {destFolder}: {string.Join(" | ", src.Take(5))}");
        return await Worker.Run(() =>
        {
            var op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3ad05575-8857-4850-9277-11b85bdb8e09"))!)!;
            var pidls = new List<IntPtr>();
            try
            {
                // 같은 폴더에 복사하면 탐색기처럼 "- 복사본"으로
                op.SetOperationFlags(FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR | FOFX_ADDUNDORECORD | (sameFolderCopy ? FOF_RENAMEONCOLLISION : 0));
                if (owner != IntPtr.Zero) op.SetOwnerWindow(owner);
                SHCreateItemFromParsingName(destFolder, IntPtr.Zero, typeof(IShellItem).GUID, out var dest);
                // 탐색기처럼 한 번에 묶어서 넘김 (항목마다 MoveItem을 부르면 파일 수만큼 따로 처리돼 수천 개일 때 몇 배 느림)
                foreach (var s in src)
                    if (SHParseDisplayName(s, IntPtr.Zero, out var pidl, 0, out _) == 0 && pidl != IntPtr.Zero) pidls.Add(pidl);
                if (pidls.Count == 0) return Result.Nothing;
                Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromIDLists((uint)pidls.Count, pidls.ToArray(), out var arrPtr));
                var arr = Marshal.GetObjectForIUnknown(arrPtr);
                Marshal.Release(arrPtr);
                try
                {
                    if (move) op.MoveItems(arr, dest);
                    else op.CopyItems(arr, dest);
                    try { op.PerformOperations(); }
                    catch (COMException ex) when (ex.HResult is COPYENGINE_E_USER_CANCELLED or ERROR_CANCELLED) { return Result.Cancelled; }
                }
                finally { Marshal.ReleaseComObject(arr); }
                return op.GetAnyOperationsAborted() ? Result.Cancelled : Result.Done;
            }
            finally
            {
                foreach (var p in pidls) ILFree(p);
                Marshal.ReleaseComObject(op);
            }
        });
    }

    /// <summary>삭제: 기본은 탐색기처럼 확인 없이 휴지통으로 (휴지통에 못 넣는 항목은 경고), permanent면 확인 후 영구 삭제 (Shift+Delete)</summary>
    public static async Task<Result> Delete(IReadOnlyList<string> sources, bool permanent)
    {
        var src = sources.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (src.Count == 0) return Result.Nothing;
        IntPtr owner = App.Main != null ? WinRT.Interop.WindowNative.GetWindowHandle(App.Main) : IntPtr.Zero;
        Log.Trace($"fileop delete{(permanent ? " permanent" : "")} {src.Count}: {string.Join(" | ", src.Take(5))}");
        return await Worker.Run(() =>
        {
            var op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3ad05575-8857-4850-9277-11b85bdb8e09"))!)!;
            var pidls = new List<IntPtr>();
            try
            {
                op.SetOperationFlags(permanent ? FOF_WANTNUKEWARNING : FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING | FOFX_RECYCLEONDELETE | FOFX_ADDUNDORECORD);
                if (owner != IntPtr.Zero) op.SetOwnerWindow(owner);
                foreach (var s in src)
                    if (SHParseDisplayName(s, IntPtr.Zero, out var pidl, 0, out _) == 0 && pidl != IntPtr.Zero) pidls.Add(pidl);
                if (pidls.Count == 0) return Result.Nothing;
                Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromIDLists((uint)pidls.Count, pidls.ToArray(), out var arrPtr));
                var arr = Marshal.GetObjectForIUnknown(arrPtr);
                Marshal.Release(arrPtr);
                try
                {
                    op.DeleteItems(arr);
                    try { op.PerformOperations(); }
                    catch (COMException ex) when (ex.HResult is COPYENGINE_E_USER_CANCELLED or ERROR_CANCELLED) { return Result.Cancelled; }
                }
                finally { Marshal.ReleaseComObject(arr); }
                return op.GetAnyOperationsAborted() ? Result.Cancelled : Result.Done;
            }
            finally
            {
                foreach (var p in pidls) ILFree(p);
                Marshal.ReleaseComObject(op);
            }
        });
    }

    [DllImport("shell32.dll")] static extern IntPtr ILClone(IntPtr pidl);
    public static IntPtr Clone(IntPtr pidl) => ILClone(pidl);
    public static void Free(IEnumerable<IntPtr> pidls) { foreach (var p in pidls) if (p != IntPtr.Zero) ILFree(p); }

    /// <summary>PIDL로 삭제 (휴대폰 USB(MTP) 항목처럼 경로 문자열로는 다시 못 찾는 항목). 휴지통에 못 넣으면 윈도가 영구 삭제 확인을 띄움. PIDL은 호출한 쪽이 해제.</summary>
    public static async Task<Result> DeleteIdLists(IReadOnlyList<IntPtr> pidls)
    {
        if (pidls.Count == 0) return Result.Nothing;
        IntPtr owner = App.Main != null ? WinRT.Interop.WindowNative.GetWindowHandle(App.Main) : IntPtr.Zero;
        Log.Trace($"fileop delete idlists {pidls.Count}");
        return await Worker.Run(() =>
        {
            var op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3ad05575-8857-4850-9277-11b85bdb8e09"))!)!;
            try
            {
                op.SetOperationFlags(FOF_ALLOWUNDO | FOF_WANTNUKEWARNING | FOFX_RECYCLEONDELETE);
                if (owner != IntPtr.Zero) op.SetOwnerWindow(owner);
                Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromIDLists((uint)pidls.Count, pidls.ToArray(), out var arrPtr));
                var arr = Marshal.GetObjectForIUnknown(arrPtr);
                Marshal.Release(arrPtr);
                try
                {
                    op.DeleteItems(arr);
                    try { op.PerformOperations(); }
                    catch (COMException ex) when (ex.HResult is COPYENGINE_E_USER_CANCELLED or ERROR_CANCELLED) { return Result.Cancelled; }
                }
                finally { Marshal.ReleaseComObject(arr); }
                return op.GetAnyOperationsAborted() ? Result.Cancelled : Result.Done;
            }
            finally { Marshal.ReleaseComObject(op); }
        });
    }

    public static string ParentOf(string p)
    {
        if (ShellNs.Is(p)) return ShellNs.Parent(p);
        return Path.GetDirectoryName(p.TrimEnd('\\')) ?? "";
    }
    static bool IsSelfOrInside(string folder, string item)
    {
        var a = folder.TrimEnd('\\') + "\\";
        var b = item.TrimEnd('\\') + "\\";
        return a.StartsWith(b, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>윈도 클립보드의 파일 목록(CF_HDROP + Preferred DropEffect). 탐색기·다른 앱과 그대로 주고받음.</summary>
public static class FileClip
{
    [DllImport("user32.dll", SetLastError = true)] static extern bool OpenClipboard(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint fmt, IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint fmt);
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint fmt);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr h);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern uint DragQueryFile(IntPtr hDrop, uint i, StringBuilder? buf, uint cch);

    const uint CF_HDROP = 15, GMEM_MOVEABLE = 0x2, DROPEFFECT_COPY = 1, DROPEFFECT_MOVE = 2, DROPEFFECT_LINK = 4;
    static readonly uint CF_DROPEFFECT = RegisterClipboardFormat("Preferred DropEffect");

    /// <summary>잘라낸 항목 (흐리게 표시용). 클립보드가 다른 데서 바뀌면 무효.</summary>
    static HashSet<string> cut = new(StringComparer.OrdinalIgnoreCase);
    static uint cutSeq;
    public static event Action? CutChanged;

    public static bool IsCut(string path) => cut.Count > 0 && GetClipboardSequenceNumber() == cutSeq && cut.Contains(path);
    /// <summary>클립보드가 다른 곳에서 바뀌었으면 잘라내기 표시를 지움</summary>
    public static void CheckStale()
    {
        if (cut.Count > 0 && GetClipboardSequenceNumber() != cutSeq) { cut.Clear(); CutChanged?.Invoke(); }
    }

    static IntPtr Owner => App.Main != null ? WinRT.Interop.WindowNative.GetWindowHandle(App.Main) : IntPtr.Zero;

    static bool Open()
    {
        for (int i = 0; i < 10; i++) { if (OpenClipboard(Owner)) return true; Thread.Sleep(15); }
        return false;
    }

    /// <summary>파일 목록을 클립보드에 (move=true면 잘라내기)</summary>
    public static bool Set(IReadOnlyList<string> paths, bool move)
    {
        if (paths.Count == 0 || !Open()) return false;
        try
        {
            EmptyClipboard();
            // DROPFILES { DWORD pFiles; POINT pt; BOOL fNC; BOOL fWide; } + 이중 null로 끝나는 UTF-16 목록
            var text = string.Join("\0", paths) + "\0\0";
            var bytes = Encoding.Unicode.GetBytes(text);
            var h = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)(20 + bytes.Length));
            var p = GlobalLock(h);
            Marshal.WriteInt32(p, 0, 20);
            Marshal.WriteInt32(p, 4, 0); Marshal.WriteInt32(p, 8, 0); Marshal.WriteInt32(p, 12, 0);
            Marshal.WriteInt32(p, 16, 1);
            Marshal.Copy(bytes, 0, p + 20, bytes.Length);
            GlobalUnlock(h);
            if (SetClipboardData(CF_HDROP, h) == IntPtr.Zero) { GlobalFree(h); return false; }

            var he = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)4);
            Marshal.WriteInt32(GlobalLock(he), (int)(move ? DROPEFFECT_MOVE : DROPEFFECT_COPY | DROPEFFECT_LINK));
            GlobalUnlock(he);
            if (SetClipboardData(CF_DROPEFFECT, he) == IntPtr.Zero) GlobalFree(he);
        }
        finally { CloseClipboard(); }
        cut = move ? new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
        cutSeq = GetClipboardSequenceNumber();
        CutChanged?.Invoke();
        Log.Trace($"clip set {(move ? "cut" : "copy")} {paths.Count}");
        return true;
    }

    public static bool HasFiles() => IsClipboardFormatAvailable(CF_HDROP);

    /// <summary>클립보드의 파일 목록과 잘라내기 여부. 없으면 null.</summary>
    public static (List<string> Paths, bool Move)? Get()
    {
        if (!HasFiles() || !Open()) return null;
        try
        {
            var h = GetClipboardData(CF_HDROP);
            if (h == IntPtr.Zero) return null;
            var list = new List<string>();
            uint n = DragQueryFile(h, 0xFFFFFFFF, null, 0);
            for (uint i = 0; i < n; i++)
            {
                uint len = DragQueryFile(h, i, null, 0);
                var sb = new StringBuilder((int)len + 1);
                DragQueryFile(h, i, sb, len + 1);
                list.Add(sb.ToString());
            }
            bool move = false;
            var he = GetClipboardData(CF_DROPEFFECT);
            if (he != IntPtr.Zero)
            {
                var p = GlobalLock(he);
                if (p != IntPtr.Zero) { move = (Marshal.ReadInt32(p) & DROPEFFECT_MOVE) != 0; GlobalUnlock(he); }
            }
            return (list, move);
        }
        finally { CloseClipboard(); }
    }

    /// <summary>잘라내서 붙여 넣은 뒤에는 탐색기처럼 클립보드를 비움</summary>
    public static void ClearAfterMove()
    {
        if (Open()) { try { EmptyClipboard(); } finally { CloseClipboard(); } }
        cut.Clear();
        CutChanged?.Invoke();
    }
}
