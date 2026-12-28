using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using OleDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;
using WpfDataObject = System.Windows.IDataObject;

namespace NoCap.Editor
{
    internal static class ImageDropData
    {
        private const int MaxBytes = 128 * 1024 * 1024;
        private const string Descriptor = "FileGroupDescriptorW";
        private const string Contents = "FileContents";
        private const int NameOffset = 4 + 72;
        private const int NameBytes = 520;
        private static readonly string[] ImageFormats = { "PNG", "image/png", "image/jpeg", "image/webp", "image/gif", "image/bmp" };

        public static bool HasImage(WpfDataObject data)
        {
            try
            {
                return data != null && (ImageFormats.Any(format => data.GetDataPresent(format, false))
                    || data.GetDataPresent(DataFormats.Bitmap)
                    || VirtualImageName(data) != null);
            }
            catch (Exception ex) when (ex is COMException || ex is IOException || ex is ArgumentException) { return false; }
        }

        public static byte[] ReadImage(WpfDataObject data, out string name)
        {
            name = null;
            if (data == null) return null;
            foreach (string format in ImageFormats)
            {
                if (!data.GetDataPresent(format, false)) continue;
                var bytes = ReadBytes(data.GetData(format, false));
                if (bytes?.Length > 0) return bytes;
            }

            name = VirtualImageName(data);
            if (name == null) return null;
            try
            {
                var bytes = ReadBytes(data.GetData(Contents, false));
                if (bytes?.Length > 0) return bytes;
            }
            catch (COMException) { } // Shell sources can require the file index in FORMATETC.

            if (data is OleDataObject ole)
            {
                var format = new FORMATETC
                {
                    cfFormat = unchecked((short)DataFormats.GetDataFormat(Contents).Id),
                    dwAspect = DVASPECT.DVASPECT_CONTENT,
                    lindex = 0,
                    tymed = TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL
                };
                if (ole.QueryGetData(ref format) == 0)
                {
                    ole.GetData(ref format, out var medium);
                    try
                    {
                        if (medium.tymed == TYMED.TYMED_ISTREAM) return ReadComStream(medium.unionmember);
                        if (medium.tymed == TYMED.TYMED_HGLOBAL) return ReadGlobal(medium.unionmember);
                    }
                    finally { ReleaseStgMedium(ref medium); }
                }
            }
            return null;
        }

        private static string VirtualImageName(WpfDataObject data)
        {
            if (!data.GetDataPresent(Descriptor, false)) return null;
            var descriptor = ReadBytes(data.GetData(Descriptor, false), 64 * 1024);
            if (descriptor == null || descriptor.Length < NameOffset + NameBytes || BitConverter.ToUInt32(descriptor, 0) != 1) return null;
            string name = Encoding.Unicode.GetString(descriptor, NameOffset, NameBytes).Split('\0')[0];
            string extension = Path.GetExtension(name);
            return extension != null && !extension.Equals(".nocap", StringComparison.OrdinalIgnoreCase)
                && EditorWindow.OpenableExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase)
                ? Path.GetFileName(name) : null;
        }

        private static byte[] ReadBytes(object data, int limit = MaxBytes)
        {
            if (data is byte[] bytes) return bytes.Length <= limit ? bytes : null;
            if (!(data is Stream stream)) return null;
            if (stream.CanSeek)
            {
                if (stream.Length > limit) return null;
                stream.Position = 0;
            }
            using (var output = new MemoryStream())
            {
                var buffer = new byte[32768];
                int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (output.Length + count > limit) return null;
                    output.Write(buffer, 0, count);
                }
                return output.ToArray();
            }
        }

        private static byte[] ReadComStream(IntPtr pointer)
        {
            if (pointer == IntPtr.Zero) return null;
            var stream = (IStream)Marshal.GetObjectForIUnknown(pointer);
            IntPtr read = Marshal.AllocHGlobal(sizeof(int));
            try
            {
                using (var output = new MemoryStream())
                {
                    var buffer = new byte[32768];
                    while (true)
                    {
                        stream.Read(buffer, buffer.Length, read);
                        int count = Marshal.ReadInt32(read);
                        if (count == 0) return output.ToArray();
                        if (count < 0 || count > buffer.Length || output.Length + count > MaxBytes) return null;
                        output.Write(buffer, 0, count);
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(read);
                Marshal.ReleaseComObject(stream);
            }
        }

        private static byte[] ReadGlobal(IntPtr handle)
        {
            ulong length = GlobalSize(handle).ToUInt64();
            if (length == 0 || length > MaxBytes) return null;
            IntPtr data = GlobalLock(handle);
            if (data == IntPtr.Zero) return null;
            try
            {
                var bytes = new byte[(int)length];
                Marshal.Copy(data, bytes, 0, bytes.Length);
                return bytes;
            }
            finally { GlobalUnlock(handle); }
        }

        [DllImport("ole32.dll")] private static extern void ReleaseStgMedium(ref STGMEDIUM medium);
        [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr handle);
    }
}
