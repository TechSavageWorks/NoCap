using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace NoCap.Output
{
    /// <summary>Late-bound COM (IDispatch) calls, so NoCap needs no Office interop assemblies and runs without Office.</summary>
    internal static class LateCom
    {
        /// <summary>True when the ProgID is registered (the program is installed). Never throws.</summary>
        public static bool IsRegistered(string progId)
        {
            try { return Type.GetTypeFromProgID(progId, false) != null; }
            catch (Exception ex) { Log.Warn("ProgID lookup " + progId + " failed: " + ex.Message); return false; }
        }

        /// <summary>The running instance if there is one, otherwise a new one.</summary>
        public static object Attach(string progId)
        {
            try { return Marshal.GetActiveObject(progId); }
            catch (COMException) { }
            var t = Type.GetTypeFromProgID(progId, false);
            if (t == null) throw new InvalidOperationException(progId + " isn't installed.");
            return Activator.CreateInstance(t);
        }

        public static object Get(object target, string name, params object[] args) =>
            Invoke(target, name, BindingFlags.GetProperty, args);

        public static void Set(object target, string name, object value) =>
            Invoke(target, name, BindingFlags.SetProperty, new[] { value });

        public static object Call(object target, string name, params object[] args) =>
            Invoke(target, name, BindingFlags.InvokeMethod, args);

        /// <summary>
        /// A method with out parameters: the returned array holds their values at the given positions. Pass "" for an
        /// out string so it travels as a by-reference BSTR, which type-library dispatch expects.
        /// </summary>
        public static object[] CallWithOut(object target, string name, object[] args, params int[] outPositions)
        {
            var mods = new ParameterModifier(args.Length);
            foreach (int p in outPositions) mods[p] = true;
            try
            {
                target.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, target, args, new[] { mods }, null, null);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null) { throw Rethrow(name, ex.InnerException); }
            return args;
        }

        private static object Invoke(object target, string name, BindingFlags flags, object[] args)
        {
            if (target == null) throw new InvalidOperationException("No object to call " + name + " on.");
            try { return target.GetType().InvokeMember(name, flags, null, target, args); }
            catch (TargetInvocationException ex) when (ex.InnerException != null) { throw Rethrow(name, ex.InnerException); }
        }

        private static Exception Rethrow(string member, Exception inner) =>
            new InvalidOperationException(member + ": " + inner.Message, inner);

        public static int ToInt(object value)
        {
            try { return Convert.ToInt32(value); } catch { return 0; }
        }

        public static double ToDouble(object value)
        {
            try { return Convert.ToDouble(value); } catch { return 0; }
        }

        /// <summary>Releases runtime callable wrappers; nulls and non-COM objects are skipped.</summary>
        public static void Release(params object[] objects)
        {
            foreach (var o in objects)
            {
                try { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
                catch { }
            }
        }
    }
}
