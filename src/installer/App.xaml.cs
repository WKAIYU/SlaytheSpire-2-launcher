using System;
using System.Windows;

namespace StS2Setup
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // 可选参数：--dir "<安装目录>"（启动器内更新时传入当前启动器所在目录作为默认安装位置）
            string dir = null;
            for (int i = 0; i < e.Args.Length; i++)
            {
                if (e.Args[i] == "--dir" && i + 1 < e.Args.Length)
                {
                    dir = e.Args[i + 1];
                    break;
                }
                if (e.Args[i].StartsWith("--dir=", StringComparison.OrdinalIgnoreCase))
                {
                    dir = e.Args[i].Substring("--dir=".Length);
                    break;
                }
            }

            var w = new InstallerWindow(dir);
            MainWindow = w;
            w.Show();
        }
    }
}
