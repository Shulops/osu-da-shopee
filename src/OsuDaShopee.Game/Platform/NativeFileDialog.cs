using System.Runtime.InteropServices;
using Raylib_cs;

namespace OsuDaShopee.Game.Platform;

/// <summary>
/// Win32 P/Invoke wrapper for <c>comdlg32.dll</c> <c>GetOpenFileNameW</c> avoiding WPF/WinForms dependencies.
/// </summary>
public static class NativeFileDialog
{
    private const int OfnReadOnly = 0x00000001;
    private const int OfnHideReadOnly = 0x00000004;
    private const int OfnNoChangeDir = 0x00000008;
    private const int OfnPathMustExist = 0x00000800;
    private const int OfnFileMustExist = 0x00001000;
    private const int OfnExplorer = 0x00080000;
    private const int MaxFileChars = 4096;

    public static string? OpenMp3FileDialog(IntPtr? ownerHwnd = null, string title = "Importar Música (.mp3), Mapa osu! (.osz / .osu) ou Skin (.osk)")
    {
        const string filter = "Músicas, Mapas e Skins (*.mp3;*.osz;*.osu;*.osk)\0*.mp3;*.osz;*.osu;*.osk\0MP3 Audio (*.mp3)\0*.mp3\0osu! Beatmap (*.osz;*.osu)\0*.osz;*.osu\0osu! Skin (*.osk)\0*.osk\0All Files (*.*)\0*.*\0\0";
        return RunOpenFileDialog(filter, "mp3", title, ownerHwnd);
    }

    public static string? OpenSkinFileDialog(IntPtr? ownerHwnd = null, string title = "Importar Skin do osu! (.osk ou skin.ini da pasta)")
    {
        const string filter = "osu! Skin (*.osk;skin.ini)\0*.osk;skin.ini\0Pacote osu! Skin (*.osk)\0*.osk\0Arquivo skin.ini (importa a pasta)\0skin.ini\0All Files (*.*)\0*.*\0\0";
        return RunOpenFileDialog(filter, "osk", title, ownerHwnd);
    }

    private static string? RunOpenFileDialog(string filter, string defExt, string title, IntPtr? ownerHwnd)
    {
        IntPtr filterPtr = IntPtr.Zero;
        IntPtr filePtr = IntPtr.Zero;

        try
        {
            filterPtr = AllocateWideBuffer(filter);
            filePtr = Marshal.AllocHGlobal(MaxFileChars * sizeof(char));
            Marshal.WriteInt16(filePtr, 0);

            var ofn = new OpenFileName
            {
                lStructSize = Marshal.SizeOf<OpenFileName>(),
                hwndOwner = ResolveOwnerHwnd(ownerHwnd),
                hInstance = IntPtr.Zero,
                lpstrFilter = filterPtr,
                lpstrCustomFilter = IntPtr.Zero,
                nMaxCustFilter = 0,
                nFilterIndex = 1,
                lpstrFile = filePtr,
                nMaxFile = MaxFileChars,
                lpstrFileTitle = IntPtr.Zero,
                nMaxFileTitle = 0,
                lpstrInitialDir = null,
                lpstrTitle = title,
                Flags = OfnExplorer | OfnFileMustExist | OfnPathMustExist | OfnNoChangeDir | OfnHideReadOnly,
                lpstrDefExt = defExt
            };

            if (!GetOpenFileNameW(ref ofn))
                return null;

            string? path = Marshal.PtrToStringUni(filePtr);
            return string.IsNullOrWhiteSpace(path) ? null : path;
        }
        finally
        {
            if (filePtr != IntPtr.Zero)
                Marshal.FreeHGlobal(filePtr);
            if (filterPtr != IntPtr.Zero)
                Marshal.FreeHGlobal(filterPtr);
        }
    }

    internal static unsafe IntPtr ResolveOwnerHwnd(IntPtr? ownerHwnd)
    {
        if (ownerHwnd.HasValue)
            return ownerHwnd.Value;

        return Raylib.IsWindowReady() ? (IntPtr)Raylib.GetWindowHandle() : IntPtr.Zero;
    }

    private static IntPtr AllocateWideBuffer(string text)
    {
        int byteCount = (text.Length + 1) * sizeof(char);
        IntPtr ptr = Marshal.AllocHGlobal(byteCount);
        Marshal.Copy(text.ToCharArray(), 0, ptr, text.Length);
        Marshal.WriteInt16(ptr, text.Length * sizeof(char), 0);
        return ptr;
    }

    [DllImport("comdlg32.dll", EntryPoint = "GetOpenFileNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOpenFileNameW(ref OpenFileName lpofn);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenFileName
    {
        public int lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hInstance;
        public IntPtr lpstrFilter;
        public IntPtr lpstrCustomFilter;
        public int nMaxCustFilter;
        public int nFilterIndex;
        public IntPtr lpstrFile;
        public int nMaxFile;
        public IntPtr lpstrFileTitle;
        public int nMaxFileTitle;
        public string? lpstrInitialDir;
        public string? lpstrTitle;
        public int Flags;
        public short nFileOffset;
        public short nFileExtension;
        public string? lpstrDefExt;
        public IntPtr lCustData;
        public IntPtr lpfnHook;
        public string? lpTemplateName;
        public IntPtr pvReserved;
        public int dwReserved;
        public int FlagsEx;
    }
}
