using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using SinUpdateHub.App.ViewModels;
using SinUpdateHub.App.Views;
using SinUpdateHub.Core.Models;
using SinUpdateHub.Core.Services;

namespace SinUpdateHub.App.Views;

/// <summary>主窗口外壳：左侧导航 + 右侧内容区（软件列表 / 备份与恢复 / 设置，都是内嵌页面）。</summary>
public partial class MainWindow : Window
{
    private readonly AppServices _services;
    private readonly MainViewModel _viewModel;
    private bool _isClosingAfterFlush;
    private bool _pendingMaximizeOnStartup;
    private Rect _lastNormalBounds = Rect.Empty;

    public MainWindow()
    {
        InitializeComponent();

        _services = AppServices.Current;
        _viewModel = new MainViewModel(_services)
        {
            EditEntryRequested = ShowEntryEditor,
            ChooseAssetRequested = ShowAssetPicker,
            ShowMessage = (title, message) =>
                MessageBox.Show(this, message, title, MessageBoxButton.OK, MessageBoxImage.Information),
            Confirm = (title, message) =>
                MessageBox.Show(this, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes,
        };
        _viewModel.NotesPage.PromptText = ShowTextPrompt;
        _viewModel.NotesPage.PreviewImage = ShowImagePreview;
        _viewModel.NotesPage.OpenTrashRequested = ShowNoteTrash;
        _viewModel.BaiduPanPage.AuthorizeBaiduRequested = ShowBaiduAuth;
        _viewModel.BaiduPanPage.PickFolderRequested = ShowFolderPicker;
        _viewModel.BaiduPanPage.PickFilesRequested = ShowFilesPicker;
        _viewModel.BackupPage.SelectRestoreItems = ShowRestoreSelection;
        _viewModel.AppConfigPage.EditProfileRequested = ShowConfigProfileEditor;
        _viewModel.AppConfigPage.PickSaveZipRequested = ShowSaveConfigZipDialog;
        _viewModel.AppConfigPage.PickOpenZipRequested = ShowOpenConfigZipDialog;

        DataContext = _viewModel;

        try
        {
            Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/app.ico"));
        }
        catch
        {
            // 图标加载失败不影响使用
        }

        RestoreWindowState();

        SourceInitialized += (_, _) =>
        {
            AttachMaximizedWorkAreaHook();
            if (_pendingMaximizeOnStartup)
            {
                _pendingMaximizeOnStartup = false;
                WindowState = WindowState.Maximized;
            }
        };
        Loaded += async (_, _) =>
        {
            TrackNormalBounds();
            await _viewModel.InitializeAsync();
        };
        Deactivated += (_, _) => _viewModel.NotesPage.IsSearchDropdownOpen = false;
        LocationChanged += (_, _) =>
        {
            _viewModel.NotesPage.IsSearchDropdownOpen = false;
            TrackNormalBounds();
        };
        SizeChanged += (_, _) => TrackNormalBounds();
        StateChanged += (_, _) =>
        {
            _viewModel.NotesPage.IsSearchDropdownOpen = false;
            TrackNormalBounds();
        };
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        if (Application.Current is not null)
        {
            Application.Current.SessionEnding += OnSessionEnding;
        }
        Closed += (_, _) =>
        {
            if (Application.Current is not null)
            {
                Application.Current.SessionEnding -= OnSessionEnding;
            }
        };
        Closing += async (_, e) =>
        {
            if (_isClosingAfterFlush)
            {
                return;
            }

            e.Cancel = true;
            _isClosingAfterFlush = true;
            var capturedWindowState = CaptureWindowBounds();
            try
            {
                _viewModel.NotesPage.IsSearchDropdownOpen = false;
                await Task.WhenAny(_viewModel.NotesPage.FlushPendingSaveAsync(), Task.Delay(1500));
                _viewModel.NotesPage.FlushPendingSave();
                _services.FlushPendingSave();
                _viewModel.BaiduPanPage.CancelTransfer();
                SaveWindowState(capturedWindowState);
            }
            catch (Exception ex)
            {
                AppLog.Write("关闭窗口刷盘失败", ex);
            }
            finally
            {
                Close();
            }
        };
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_viewModel.IsNotesPage)
        {
            return;
        }

        // 仅当焦点位于 SinNote 视图外部（如左侧导航栏）时转发 Ctrl+F / Ctrl+E / Ctrl+V
        if (e.OriginalSource is DependencyObject source)
        {
            var current = source;
            while (current is not null)
            {
                if (ReferenceEquals(current, NotesPageView))
                {
                    return;
                }

                current = System.Windows.Media.VisualTreeHelper.GetParent(current);
            }
        }

        NotesPageView.HandleShortcut(e);
    }

    private void RestoreWindowState()
    {
        var s = _services.Settings;
        var (monitors, primary) = GetMonitorWorkAreasInDips();
        var resolved = WindowPlacementHelper.Resolve(
            s.WindowWidth,
            s.WindowHeight,
            s.WindowLeft,
            s.WindowTop,
            Width,
            Height,
            MinWidth,
            MinHeight,
            monitors,
            primary);

        Width = resolved.Width;
        Height = resolved.Height;

        if (resolved.HasPosition && resolved.Left.HasValue && resolved.Top.HasValue)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = resolved.Left.Value;
            Top = resolved.Top.Value;
            _lastNormalBounds = new Rect(Left, Top, Width, Height);
        }

        // 最大化延后到 SourceInitialized（AttachMaximizedWorkAreaHook 挂载后）再应用，
        // 避免无边框窗口启动时贴合错误显示器或遮挡任务栏。
        _pendingMaximizeOnStartup = s.WindowMaximized;
    }

    private void TrackNormalBounds()
    {
        if (!IsLoaded || WindowState != WindowState.Normal)
        {
            return;
        }

        if (double.IsFinite(Left) && double.IsFinite(Top)
            && double.IsFinite(Width) && double.IsFinite(Height)
            && Width > 0 && Height > 0)
        {
            _lastNormalBounds = new Rect(Left, Top, Width, Height);
        }
    }

    private (Rect Bounds, bool Maximized) CaptureWindowBounds()
    {
        var maximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal
            && double.IsFinite(Left) && double.IsFinite(Top)
            && double.IsFinite(Width) && double.IsFinite(Height)
            && Width > 0 && Height > 0)
        {
            return (new Rect(Left, Top, Width, Height), false);
        }

        var restore = RestoreBounds;
        if (!restore.IsEmpty
            && double.IsFinite(restore.Left) && double.IsFinite(restore.Top)
            && double.IsFinite(restore.Width) && double.IsFinite(restore.Height)
            && restore.Width > 0 && restore.Height > 0)
        {
            return (restore, maximized);
        }

        return (_lastNormalBounds, maximized);
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        SaveWindowState(CaptureWindowBounds());
    }

    private void SaveWindowState((Rect Bounds, bool Maximized)? captured = null)
    {
        try
        {
            var s = _services.Settings;
            var (bounds, maximized) = captured ?? CaptureWindowBounds();
            if (!bounds.IsEmpty
                && double.IsFinite(bounds.Left) && double.IsFinite(bounds.Top)
                && double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height)
                && bounds.Width > 0 && bounds.Height > 0)
            {
                s.WindowLeft = bounds.Left;
                s.WindowTop = bounds.Top;
                s.WindowWidth = bounds.Width;
                s.WindowHeight = bounds.Height;
            }

            s.WindowMaximized = maximized;
            s.LastMainPage = _viewModel.CurrentPage.ToString();
            s.LastNoteSectionId = _viewModel.NotesPage.SelectedSection?.Id ?? string.Empty;
            s.LastNotePageId = _viewModel.NotesPage.SelectedPage?.Id ?? string.Empty;
            _services.FlushPendingSave();
            _services.SaveSettings();
        }
        catch
        {
            // ignore
        }
    }

    private AppEntry? ShowEntryEditor(AppEntry? existing, SourceKind defaultSource)
    {
        var vm = new EntryEditorViewModel(_services, existing, defaultSource)
        {
            SearchWingetPackagesRequested = keyword => _services.WingetCatalog.SearchAsync(keyword),
            PickWingetPackageRequested = ShowPackageSearch,
        };

        var window = new EntryEditorWindow(vm) { Owner = this };
        return window.ShowDialog() == true ? vm.Result : null;
    }

    private WingetPackageInfo? ShowPackageSearch(string keyword)
    {
        var window = new PackageSearchWindow(
            keyword,
            kw => _services.WingetCatalog.SearchAsync(kw)) { Owner = this };

        return window.ShowDialog() == true ? window.SelectedPackage : null;
    }

    private AssetCandidate? ShowAssetPicker(AvailableUpdate update)
    {
        var window = new AssetPickerWindow(update) { Owner = this };
        return window.ShowDialog() == true ? window.SelectedCandidate : null;
    }

    private string? ShowTextPrompt(string title, string label, string initialValue)
    {
        var window = new TextPromptWindow(title, label, initialValue) { Owner = this };
        return window.ShowDialog() == true ? window.ResultText : null;
    }

    private void ShowImagePreview(BitmapSource image, string? caption, string? base64)
    {
        var window = new ImagePreviewWindow(image, caption, base64) { Owner = this };
        window.ShowDialog();
    }

    private void ShowNoteTrash()
    {
        var window = new NoteTrashWindow(_viewModel.NotesPage) { Owner = this };
        window.ShowDialog();
    }

    private string? ShowBaiduAuth(string appKey)
    {
        var window = new BaiduAuthWindow(appKey) { Owner = this };
        return window.ShowDialog() == true ? window.AuthCode : null;
    }

    private string? ShowFolderPicker(string initialDirectory)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择百度网盘下载保存目录",
            InitialDirectory = System.IO.Directory.Exists(initialDirectory) ? initialDirectory : string.Empty,
        };
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    private string[]? ShowFilesPicker()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择要上传到百度网盘的本地文件",
            Multiselect = true,
            CheckFileExists = true,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileNames : null;
    }

    private RestoreSelectionResult? ShowRestoreSelection(string sourceName, AppData incomingData)
    {
        var window = new RestoreSelectionWindow(sourceName, incomingData) { Owner = this };
        return window.ShowDialog() == true ? window.Result : null;
    }

    // ---------- 自绘标题栏 ----------

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch
            {
                // 拖拽过程中窗口状态变化会抛异常，忽略
            }
        }
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void BtnMaximize_Click(object sender, RoutedEventArgs e)
        => ToggleMaximize();

    private void BtnClose_Click(object sender, RoutedEventArgs e)
        => Close();

    private void ToggleMaximize()
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    // ---------- 无边框窗口最大化精确贴合工作区（防止底部被任务栏/开始菜单遮挡） ----------

    private void AttachMaximizedWorkAreaHook()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero && HwndSource.FromHwnd(handle) is HwndSource source)
        {
            source.AddHook(WndProc);
        }
    }

    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_GETMINMAXINFO = 0x0024;
        if (msg == WM_GETMINMAXINFO)
        {
            ApplyWorkAreaMinMaxInfo(hwnd, lParam);
            handled = true;
        }

        return IntPtr.Zero;
    }

    private static void ApplyWorkAreaMinMaxInfo(IntPtr hwnd, IntPtr lParam)
    {
        const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero)
        {
            return;
        }

        var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            return;
        }

        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        var rcWork = monitorInfo.rcWork;
        var rcMonitor = monitorInfo.rcMonitor;

        mmi.ptMaxPosition.x = Math.Abs(rcWork.left - rcMonitor.left);
        mmi.ptMaxPosition.y = Math.Abs(rcWork.top - rcMonitor.top);
        mmi.ptMaxSize.x = Math.Abs(rcWork.right - rcWork.left);
        mmi.ptMaxSize.y = Math.Abs(rcWork.bottom - rcWork.top);

        Marshal.StructureToPtr(mmi, lParam, fDeleteOld: true);
    }

    private static (List<ScreenRect> Monitors, ScreenRect Primary) GetMonitorWorkAreasInDips()
    {
        var primary = new ScreenRect(
            SystemParameters.WorkArea.Left,
            SystemParameters.WorkArea.Top,
            SystemParameters.WorkArea.Width,
            SystemParameters.WorkArea.Height);
        var monitors = new List<ScreenRect>();

        try
        {
            const uint MONITORINFOF_PRIMARY = 0x00000001;
            var (scaleX, scaleY) = GetSystemDpiScale();
            EnumDisplayMonitors(
                IntPtr.Zero,
                IntPtr.Zero,
                (IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData) =>
                {
                    var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                    if (GetMonitorInfo(hMonitor, ref info))
                    {
                        var work = info.rcWork;
                        var rect = new ScreenRect(
                            work.left / scaleX,
                            work.top / scaleY,
                            (work.right - work.left) / scaleX,
                            (work.bottom - work.top) / scaleY);
                        if (rect.IsValid)
                        {
                            monitors.Add(rect);
                            if ((info.dwFlags & MONITORINFOF_PRIMARY) != 0)
                            {
                                primary = rect;
                            }
                        }
                    }

                    return true;
                },
                IntPtr.Zero);
        }
        catch
        {
            // 回退到 SystemParameters.WorkArea
        }

        if (monitors.Count == 0 && primary.IsValid)
        {
            monitors.Add(primary);
        }

        return (monitors, primary);
    }

    private AppConfigProfile? ShowConfigProfileEditor(AppConfigProfile? existing)
    {
        var win = new AppConfigProfileEditorWindow(existing)
        {
            Owner = this,
        };
        return win.ShowDialog() == true ? win.Result : null;
    }

    private string? ShowSaveConfigZipDialog(string defaultFileName)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出软件配置备份包",
            Filter = "ZIP 备份包 (*.zip)|*.zip",
            FileName = defaultFileName,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private string? ShowOpenConfigZipDialog()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择软件配置备份包",
            Filter = "ZIP 备份包 (*.zip)|*.zip",
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private static (double ScaleX, double ScaleY) GetSystemDpiScale()
    {
        var hdc = GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero)
        {
            return (1.0, 1.0);
        }

        try
        {
            const int LOGPIXELSX = 88;
            const int LOGPIXELSY = 90;
            var dpiX = GetDeviceCaps(hdc, LOGPIXELSX);
            var dpiY = GetDeviceCaps(hdc, LOGPIXELSY);
            return (dpiX > 0 ? dpiX / 96.0 : 1.0, dpiY > 0 ? dpiY / 96.0 : 1.0);
        }
        finally
        {
            _ = ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }
}
