using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace NoCap.Editor
{
    internal sealed partial class EditorWindow
    {
        private const int WmDropFiles = 0x0233;

        private void EnableShellFileDrop()
        {
            var source = (HwndSource)PresentationSource.FromVisual(this);
            source.AddHook(ShellFileDrop);
            DragAcceptFiles(source.Handle, true);
        }

        private IntPtr ShellFileDrop(IntPtr window, int message, IntPtr drop, IntPtr unused, ref bool handled)
        {
            if (message != WmDropFiles) return IntPtr.Zero;
            handled = true;
            var files = new List<string>();
            try
            {
                uint count = DragQueryFile(drop, uint.MaxValue, null, 0);
                for (uint i = 0; i < count; i++)
                {
                    uint length = DragQueryFile(drop, i, null, 0);
                    if (length == 0 || length > 32767) continue;
                    var path = new StringBuilder((int)length + 1);
                    if (DragQueryFile(drop, i, path, (uint)path.Capacity) != 0) files.Add(path.ToString());
                }
            }
            finally { DragFinish(drop); }
            if (files.Count > 0)
                Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                {
                    if (!_closing) ImportDrop(new DataObject(DataFormats.FileDrop, files.ToArray()));
                }));
            return IntPtr.Zero;
        }

        [DllImport("shell32.dll")] private static extern void DragAcceptFiles(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool accept);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint DragQueryFile(IntPtr drop, uint file, StringBuilder path, uint size);
        [DllImport("shell32.dll")] private static extern void DragFinish(IntPtr drop);
    }
}
