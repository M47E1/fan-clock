using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace FanClock
{
    // Only called from the user's checkbox. Never enumerate or edit unrelated items.
    internal static class StartupShortcut
    {
        private static object Call(object obj, string name, BindingFlags action, params object[] args)
        {
            return obj.GetType().InvokeMember(name, action, null, obj, args);
        }

        internal static void Set(bool enabled)
        {
            if (!Program.ApplicationMode) throw new InvalidOperationException("非应用模式禁止修改自启");
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            if (string.IsNullOrEmpty(folder)) throw new IOException("找不到当前用户的启动目录");
            string path = Path.Combine(folder, "FanClock.lnk");
            string exe = Assembly.GetExecutingAssembly().Location;
            bool exists = File.Exists(path);
            if (!enabled && !exists) return;
            object shell = null, link = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
                link = Call(shell, "CreateShortcut", BindingFlags.InvokeMethod, path);
                if (exists && (!string.Equals((string)Call(link, "TargetPath", BindingFlags.GetProperty), exe,
                    StringComparison.OrdinalIgnoreCase) || (string)Call(link, "Arguments", BindingFlags.GetProperty) != "--startup"))
                    throw new IOException("已有其他同名快捷方式，未改动");
                if (enabled)
                {
                    Call(link, "TargetPath", BindingFlags.SetProperty, exe);
                    Call(link, "Arguments", BindingFlags.SetProperty, "--startup");
                    Call(link, "Save", BindingFlags.InvokeMethod);
                }
                else File.Delete(path);
            }
            finally
            {
                if (link != null) Marshal.ReleaseComObject(link);
                if (shell != null) Marshal.ReleaseComObject(shell);
            }
        }
    }
}
