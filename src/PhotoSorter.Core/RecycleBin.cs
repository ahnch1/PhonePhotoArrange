using System.Runtime.InteropServices;

namespace PhotoSorter.Core;

/// <summary>Windows 휴지통. 복구할 수 없는 영구 삭제가 될 상황이면 삭제하지 않고 예외를 낸다.</summary>
public static class RecycleBin
{
    public static void Send(string path)
    {
        path = Path.GetFullPath(path);

        // 네트워크·USB 메모리에는 휴지통이 없어 바로 영구 삭제된다
        var root = Path.GetPathRoot(path)!;
        if (root.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(root).DriveType != DriveType.Fixed)
            throw new IOException("휴지통이 없는 드라이브라서 삭제하지 않았습니다.");

        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = path + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING,
        };
        int code = SHFileOperation(ref op);
        if (code != 0 || op.fAnyOperationsAborted || File.Exists(path))
            throw new IOException($"휴지통으로 보내지 못했습니다. (코드 0x{code:X})");
    }

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;
    private const ushort FOF_WANTNUKEWARNING = 0x4000; // 영구 삭제가 되는 경우에는 사용자에게 확인

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
}
