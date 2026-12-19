using System;
using System.Runtime.InteropServices;

namespace VRoidValheim
{
    /// <summary>Native Windows "Open file" dialog (also works under Proton/Wine).</summary>
    internal static class FileDialog
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private sealed class OpenFileName
        {
            public int structSize = Marshal.SizeOf(typeof(OpenFileName));
            public IntPtr dlgOwner = IntPtr.Zero;
            public IntPtr instance = IntPtr.Zero;
            public string filter;
            public string customFilter;
            public int maxCustFilter;
            public int filterIndex;
            public string file;
            public int maxFile;
            public string fileTitle;
            public int maxFileTitle;
            public string initialDir;
            public string title;
            public int flags;
            public short fileOffset;
            public short fileExtension;
            public string defExt;
            public IntPtr custData = IntPtr.Zero;
            public IntPtr hook = IntPtr.Zero;
            public string templateName;
            public IntPtr reservedPtr = IntPtr.Zero;
            public int reservedInt;
            public int flagsEx;
        }

        [DllImport("comdlg32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool GetOpenFileNameW([In, Out] OpenFileName ofn);

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();

        private const int OFN_FILEMUSTEXIST = 0x00001000;
        private const int OFN_PATHMUSTEXIST = 0x00000800;
        private const int OFN_NOCHANGEDIR = 0x00000008;
        private const int OFN_EXPLORER = 0x00080000;

        /// <summary>Returns the chosen path, or null if cancelled / not supported.</summary>
        public static string OpenVrm(string initialDir)
        {
            try
            {
                var ofn = new OpenFileName
                {
                    filter = "VRoid / VRM avatar (*.vrm)\0*.vrm\0All files (*.*)\0*.*\0\0",
                    file = new string('\0', 4096),
                    fileTitle = new string('\0', 512),
                    initialDir = initialDir,
                    title = "Choose a VRoid avatar (.vrm)",
                    defExt = "vrm",
                    flags = OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR | OFN_EXPLORER,
                };
                ofn.maxFile = ofn.file.Length;
                ofn.maxFileTitle = ofn.fileTitle.Length;
                try { ofn.dlgOwner = GetActiveWindow(); } catch { /* not fatal */ }
                if (!GetOpenFileNameW(ofn)) return null;
                string path = ofn.file;
                int nul = path.IndexOf('\0');
                return nul >= 0 ? path.Substring(0, nul) : path;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("File dialog not available: " + e.Message);
                return null;
            }
        }
    }
}
