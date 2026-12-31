using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using WinForms = System.Windows.Forms;

namespace StS2Setup
{
    /// <summary>
    /// 安装向导：选安装位置 → 勾选桌面 / 开始菜单快捷方式 → 解压安装 → 完成（可立即运行）。
    /// 安装内容就是嵌入的 payload.zip（启动器 + 说明 + launcher_tools），
    /// 目标目录里不带任何 Mod、游戏本体和本机配置。
    /// </summary>
    public partial class InstallerWindow : Window
    {
        private bool _installing;
        private bool _done;
        private string _installDir = "";
        private string _exePath = "";

        public InstallerWindow()
        {
            InitializeComponent();
            PathBox.Text = DefaultInstallDir();
            ApplyExeIcon();
        }

        private static string DefaultInstallDir()
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(root, "Programs", "StS2 启动器");
        }

        private void ApplyExeIcon()
        {
            try
            {
                var exe = Assembly.GetExecutingAssembly().Location;
                using (var ico = System.Drawing.Icon.ExtractAssociatedIcon(exe))
                {
                    if (ico == null) return;
                    Icon = Imaging.CreateBitmapSourceFromHIcon(
                        ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                }
            }
            catch { /* 图标取不到不影响安装 */ }
        }

        private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed) DragMove();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => FinishOrClose();

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => FinishOrClose();

        private void FinishOrClose()
        {
            if (_installing) return;                 // 安装中不让关，避免装一半
            if (_done && ChkRun.IsChecked == true && File.Exists(_exePath))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(_exePath)
                    {
                        WorkingDirectory = _installDir,
                        UseShellExecute = true
                    });
                }
                catch { /* 启动失败也不影响安装结果 */ }
            }
            Close();
        }

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            using (var dlg = new WinForms.FolderBrowserDialog())
            {
                dlg.Description = "选择安装位置";
                dlg.ShowNewFolderButton = true;
                var cur = (PathBox.Text ?? "").Trim();
                if (cur.Length > 0 && Directory.Exists(cur)) dlg.SelectedPath = cur;
                if (dlg.ShowDialog() == WinForms.DialogResult.OK)
                {
                    var sel = dlg.SelectedPath;
                    // 选的就是游戏目录时直接装进去：再套一层子文件夹启动器就找不到本体了
                    PathBox.Text = File.Exists(Path.Combine(sel, "SlayTheSpire2.exe"))
                        ? sel
                        : Path.Combine(sel, "StS2 启动器");
                }
            }
        }

        private async void BtnInstall_Click(object sender, RoutedEventArgs e)
        {
            if (_installing) return;
            if (_done) { FinishOrClose(); return; }

            var dir = (PathBox.Text ?? "").Trim().Trim('"');
            if (dir.Length == 0)
            {
                Warn("请先选择安装位置。");
                return;
            }
            try { dir = Path.GetFullPath(dir); }
            catch { Warn("安装位置不是有效路径。"); return; }

            var exePath = Path.Combine(dir, "Sts2Launcher.exe");
            if (File.Exists(exePath))
            {
                var r = MessageBox.Show(this,
                    "这个目录里已经装了 StS2 启动器，继续会覆盖旧文件（Mod、本体、配置都不动）。是否继续？",
                    "确认覆盖", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (r != MessageBoxResult.Yes) return;
            }

            _installing = true;
            SetupPanel.Visibility = Visibility.Collapsed;
            ProgressPanel.Visibility = Visibility.Visible;
            BtnInstall.IsEnabled = false;
            BtnCancel.IsEnabled = false;
            BtnClose.IsEnabled = false;

            string error = null;
            try
            {
                var progress = new Progress<ProgressInfo>(p =>
                {
                    Bar.Value = p.Percent;
                    PercentText.Text = p.Percent + "%";
                    StatusText.Text = p.Text;
                });

                await ExtractAsync(dir, progress);

                StatusText.Text = "正在创建快捷方式…";
                if (ChkDesktop.IsChecked == true)
                    CreateShortcut(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), exePath, dir);
                if (ChkStartMenu.IsChecked == true)
                    CreateShortcut(Environment.GetFolderPath(Environment.SpecialFolder.Programs), exePath, dir);
            }
            catch (UnauthorizedAccessException)
            {
                error = "没有权限写入这个位置。\n请换一个目录（比如「文档」或游戏所在盘），或以管理员身份运行安装包。";
            }
            catch (IOException ex)
            {
                error = "写入文件失败：" + ex.Message + "\n可能是磁盘空间不足，或目标文件正被占用（先关掉启动器再装）。";
            }
            catch (Exception ex)
            {
                error = "安装失败：" + ex.Message;
            }

            if (error != null)
            {
                _installing = false;
                ProgressPanel.Visibility = Visibility.Collapsed;
                SetupPanel.Visibility = Visibility.Visible;
                BtnInstall.IsEnabled = true;
                BtnCancel.IsEnabled = true;
                BtnClose.IsEnabled = true;
                MessageBox.Show(this, error, "安装失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _installDir = dir;
            _exePath = exePath;
            _installing = false;
            _done = true;

            ProgressPanel.Visibility = Visibility.Collapsed;
            DonePanel.Visibility = Visibility.Visible;
            DonePathText.Text = exePath;
            DoneHint.Visibility = File.Exists(Path.Combine(dir, "SlayTheSpire2.exe"))
                ? Visibility.Collapsed
                : Visibility.Visible;
            BtnCancel.Visibility = Visibility.Collapsed;
            BtnInstall.Content = "完成";
            BtnInstall.IsEnabled = true;
            BtnClose.IsEnabled = true;
        }

        private void Warn(string message)
        {
            MessageBox.Show(this, message, "安装 StS2 启动器", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private struct ProgressInfo
        {
            public int Percent;
            public string Text;
        }

        /// <summary>把嵌入的 payload.zip 解到目标目录，按字节回报进度。</summary>
        private static Task ExtractAsync(string dir, IProgress<ProgressInfo> progress)
        {
            var asm = Assembly.GetExecutingAssembly();
            var stream = asm.GetManifestResourceStream("payload.zip");
            if (stream == null) throw new InvalidOperationException("安装包内容缺失（payload.zip 没有嵌入）。");

            return Task.Run(() =>
            {
                using (stream)
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    var entries = zip.Entries.Where(x => !string.IsNullOrEmpty(x.Name)).ToList();
                    long total = entries.Sum(x => x.Length);
                    if (total <= 0) total = 1;
                    long done = 0;
                    var lastTick = DateTime.UtcNow;

                    Directory.CreateDirectory(dir);

                    foreach (var entry in entries)
                    {
                        var target = Path.Combine(dir, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                        var parent = Path.GetDirectoryName(target);
                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                        using (var src = entry.Open())
                        using (var dst = File.Create(target))
                        {
                            var buffer = new byte[1 << 20];
                            int n;
                            while ((n = src.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                dst.Write(buffer, 0, n);
                                done += n;
                                var now = DateTime.UtcNow;
                                if ((now - lastTick).TotalMilliseconds >= 60)
                                {
                                    lastTick = now;
                                    int pct = (int)Math.Min(99, done * 100 / total);
                                    progress.Report(new ProgressInfo
                                    {
                                        Percent = pct,
                                        Text = "正在写入：" + entry.Name
                                    });
                                }
                            }
                        }
                    }

                    progress.Report(new ProgressInfo { Percent = 100, Text = "安装完成" });
                }
            });
        }

        /// <summary>用 WScript.Shell 建 .lnk（不引 COM 程序集，走晚绑定）。</summary>
        private static void CreateShortcut(string folder, string targetExe, string workDir)
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;

            Directory.CreateDirectory(folder);
            var lnkPath = Path.Combine(folder, "StS2 启动器.lnk");

            dynamic shell = Activator.CreateInstance(shellType);
            dynamic lnk = shell.CreateShortcut(lnkPath);
            lnk.TargetPath = targetExe;
            lnk.WorkingDirectory = workDir;
            lnk.IconLocation = targetExe + ",0";
            lnk.Description = "Slay the Spire 2 启动器";
            lnk.WindowStyle = 1;
            lnk.Save();
        }
    }
}
