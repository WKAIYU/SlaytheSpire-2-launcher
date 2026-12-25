using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

/// <summary>
/// 创建 / 修复「桌面快捷方式」。目标用 Environment.ProcessPath（即启动器 exe 自身），
/// 因此换电脑、改文件夹名后只要再点一次按钮就能重新指向当前位置。
/// 同名覆盖即「修复」，绝不先删除旧 .lnk；桌面其它快捷方式一概不碰。
/// 不依赖 WPF；任何一层失败都只返回可执行的手动指引，不把异常抛到 UI。
/// </summary>
public static class ShortcutService
{
    public const string LinkName = "StS2 启动器.lnk";

    private static string TargetExe =>
        Environment.ProcessPath ?? Path.Combine(Paths.Root, "Sts2Launcher.exe");

    public static string DesktopLinkPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), LinkName);

    public static (bool Ok, string Message) CreateOrRepairDesktopShortcut()
        => CreateOrRepair(DesktopLinkPath);

    /// <summary>在指定路径创建 / 修复指向本启动器的快捷方式（顶层入口与桌面共用）。</summary>
    public static (bool Ok, string Message) CreateOrRepair(string linkPath)
    {
        try
        {
            var exe = TargetExe;
            if (!File.Exists(exe)) return (false, "找不到启动器 exe：" + exe);

            var dir = Path.GetDirectoryName(exe);
            if (string.IsNullOrEmpty(dir)) return (false, "无法取得启动器所在目录");

            var linkDir = Path.GetDirectoryName(linkPath);
            if (!string.IsNullOrEmpty(linkDir) && !Directory.Exists(linkDir))
                Directory.CreateDirectory(linkDir);

            // ① 系统自带 WScript.Shell：简单可靠；Save 到同名路径即覆盖式「修复」
            try
            {
                var t = Type.GetTypeFromProgID("WScript.Shell");
                if (t != null)
                {
                    object ws = Activator.CreateInstance(t)!;
                    object sc = ws.GetType().InvokeMember("CreateShortcut",
                        BindingFlags.InvokeMethod, null, ws, new object[] { linkPath })!;
                    var st = sc.GetType();
                    st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { exe });
                    st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { dir });
                    st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { exe + ",0" });
                    st.InvokeMember("Description", BindingFlags.SetProperty, null, sc,
                        new object[] { "《杀戮尖塔2》绿色版启动器" });
                    st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
                    Release(sc);
                    Release(ws);
                    if (File.Exists(linkPath))
                        return (true, "桌面快捷方式已创建/修复：" + linkPath);
                }
            }
            catch (Exception ex)
            {
                Log.Write("WScript.Shell 创建快捷方式失败，尝试 IShellLinkW: " + ex.Message);
            }

            // ② 回退：Win32 IShellLinkW + IPersistFile（不依赖 ProgID 注册）
            try
            {
                var t = Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"));
                if (t != null)
                {
                    var sl = (IShellLinkW)Activator.CreateInstance(t)!;
                    sl.SetPath(exe);
                    sl.SetWorkingDirectory(dir);
                    sl.SetDescription("《杀戮尖塔2》绿色版启动器");
                    sl.SetIconLocation(exe, 0);   // 复用 exe 内嵌的 ∇ 图标
                    ((IPersistFile)sl).Save(linkPath, true);
                    Release(sl);
                    if (File.Exists(linkPath))
                        return (true, "桌面快捷方式已创建/修复（兼容模式）：" + linkPath);
                }
            }
            catch (Exception ex)
            {
                Log.Write("IShellLinkW 创建快捷方式失败: " + ex.Message);
            }

            return (false,
                "自动创建被环境策略拦截。请右键 " + exe + " →「发送到」→「桌面快捷方式」，" +
                "或稍后重试本按钮。未删除或改动任何文件。");
        }
        catch (Exception ex)
        {
            Log.Write("创建快捷方式异常: " + ex);
            return (false, "创建失败：" + ex.Message + "（详见 launcher.log，未改动任何文件）");
        }
    }

    private static void Release(object? com)
    {
        try { if (com != null && Marshal.IsComObject(com)) Marshal.FinalReleaseComObject(com); }
        catch { /* 释放失败不影响结果 */ }
    }

    #region Win32 COM 声明（vtable 顺序必须严格与 SDK 一致）

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile,
                     int cchMaxPath, out IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath,
                             int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, Guid("0000010B-0000-0000-C000-000000000046"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        void IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName,
                  [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFileName);
    }

    #endregion
}
