using System;
using System.Runtime.InteropServices;

namespace NoCap.Output
{
    /// <summary>Simple MAPI MAPISendMail with MAPI_DIALOG: the default mail program opens a new message with the file attached.</summary>
    internal static class SimpleMapi
    {
        public const int Success = 0, UserAbort = 1;
        private const int MAPI_LOGON_UI = 0x1, MAPI_DIALOG = 0x8;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private sealed class MapiMessageW
        {
            public int Reserved;
            public string Subject;
            public string NoteText;
            public string MessageType;
            public string DateReceived;
            public string ConversationId;
            public int Flags;
            public IntPtr Originator;
            public int RecipCount;
            public IntPtr Recips;
            public int FileCount;
            public IntPtr Files;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private sealed class MapiFileDescW
        {
            public int Reserved;
            public int Flags;
            public int Position = -1;
            public string PathName;
            public string FileName;
            public IntPtr FileType;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private sealed class MapiMessageA
        {
            public int Reserved;
            public string Subject;
            public string NoteText;
            public string MessageType;
            public string DateReceived;
            public string ConversationId;
            public int Flags;
            public IntPtr Originator;
            public int RecipCount;
            public IntPtr Recips;
            public int FileCount;
            public IntPtr Files;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private sealed class MapiFileDescA
        {
            public int Reserved;
            public int Flags;
            public int Position = -1;
            public string PathName;
            public string FileName;
            public IntPtr FileType;
        }

        [DllImport("mapi32.dll", EntryPoint = "MAPISendMailW", CharSet = CharSet.Unicode)]
        private static extern int MAPISendMailW(IntPtr session, IntPtr uiParam, MapiMessageW message, int flags, int reserved);

        [DllImport("mapi32.dll", EntryPoint = "MAPISendMail", CharSet = CharSet.Ansi)]
        private static extern int MAPISendMailA(IntPtr session, IntPtr uiParam, MapiMessageA message, int flags, int reserved);

        /// <summary>Returns the MAPI result code (0 success, 1 the user closed the message). Blocks until the mail program returns.</summary>
        public static int SendMail(IntPtr owner, string subject, string file)
        {
            try { return SendW(owner, subject, file); }
            catch (EntryPointNotFoundException) { return SendA(owner, subject, file); } // Windows 7: ANSI only
        }

        private static int SendW(IntPtr owner, string subject, string file)
        {
            var fd = new MapiFileDescW { PathName = file, FileName = System.IO.Path.GetFileName(file) };
            IntPtr p = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(MapiFileDescW)));
            try
            {
                Marshal.StructureToPtr(fd, p, false);
                var msg = new MapiMessageW { Subject = subject, NoteText = "", FileCount = 1, Files = p };
                return MAPISendMailW(IntPtr.Zero, owner, msg, MAPI_DIALOG | MAPI_LOGON_UI, 0);
            }
            finally
            {
                Marshal.DestroyStructure(p, typeof(MapiFileDescW));
                Marshal.FreeHGlobal(p);
            }
        }

        private static int SendA(IntPtr owner, string subject, string file)
        {
            var fd = new MapiFileDescA { PathName = file, FileName = System.IO.Path.GetFileName(file) };
            IntPtr p = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(MapiFileDescA)));
            try
            {
                Marshal.StructureToPtr(fd, p, false);
                var msg = new MapiMessageA { Subject = subject, NoteText = "", FileCount = 1, Files = p };
                return MAPISendMailA(IntPtr.Zero, owner, msg, MAPI_DIALOG | MAPI_LOGON_UI, 0);
            }
            finally
            {
                Marshal.DestroyStructure(p, typeof(MapiFileDescA));
                Marshal.FreeHGlobal(p);
            }
        }

        public static string Describe(int code)
        {
            switch (code)
            {
                case 0: return "sent to the mail program";
                case 1: return "closed without sending";
                case 2: return "MAPI_E_FAILURE (no default mail program, or it doesn't support Simple MAPI)";
                case 3: return "MAPI_E_LOGIN_FAILURE";
                case 11: return "MAPI_E_ATTACHMENT_NOT_FOUND";
                case 12: return "MAPI_E_ATTACHMENT_OPEN_FAILURE";
                default: return "MAPI error " + code;
            }
        }
    }
}
