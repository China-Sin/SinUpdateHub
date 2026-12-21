using System.Text.Json;
using SinUpdateHub.Core.Abstractions;
using SinUpdateHub.Core.Models;
using SinUpdateHub.Core.Services;

namespace SinUpdateHub.App;

/// <summary>
/// 极简服务容器：集中 new 各服务，供 ViewModel 使用。
/// 想扩展新功能时，在这里加一个服务字段即可。
/// </summary>
public sealed class AppServices
{
    public static AppServices Current { get; private set; } = null!;

    private AppServices()
    {
    }

    public static AppServices Initialize()
    {
        var svc = new AppServices();

        svc.SettingsStore = new SettingsStore();
        svc.Settings = svc.SettingsStore.Load();

        svc.AppStore = new AppStore();
        svc.Data = svc.AppStore.Load();

        svc.Network = new NetworkClientFactory(() => svc.Settings);
        svc.WingetCatalog = new WingetCatalogService(svc.Network);

        svc.GitHub = new GitHubSourceProvider(svc.Network, () => svc.Settings);
        svc.Winget = new WingetSourceProvider(svc.Network, () => svc.Settings, svc.WingetCatalog);
        svc.BaiduPan = new BaiduPanService(svc.Network);
        svc.Checker = new UpdateChecker(new IUpdateSourceProvider[]
        {
            svc.GitHub,
            svc.Winget,
            new ManualSourceProvider(svc.Network),
            new BaiduPanSourceProvider(svc.BaiduPan, () => svc.Settings),
        });

        svc.Detector = new InstalledAppDetector();
        svc.Downloader = new DownloadService(svc.Network, () => svc.Settings);
        svc.Installer = new InstallerRunner(() => svc.Settings);
        svc.WebDav = new WebDavBackupService(svc.Network, () => svc.Settings);
        svc.AppConfigBackup = new AppConfigBackupService();

        AppPaths.EnsureAll(svc.Settings.DownloadDir);
        Current = svc;
        return svc;
    }

    public ISettingsStore SettingsStore { get; private set; } = null!;
    public IAppStore AppStore { get; private set; } = null!;
    public SettingsStore ConcreteSettingsStore => (SettingsStore)SettingsStore;
    public AppStore ConcreteAppStore => (AppStore)AppStore;

    private readonly object _bgSaveLock = new();
    private byte[]? _pendingSaveBytes;
    private string? _pendingSaveSummary;
    private Task _bgSaveTask = Task.CompletedTask;

    public AppSettings Settings { get; set; } = new();
    public AppData Data { get; set; } = new();

    public NetworkClientFactory Network { get; private set; } = null!;
    public WingetCatalogService WingetCatalog { get; private set; } = null!;
    public GitHubSourceProvider GitHub { get; private set; } = null!;
    public WingetSourceProvider Winget { get; private set; } = null!;
    public UpdateChecker Checker { get; private set; } = null!;
    public IInstalledAppDetector Detector { get; private set; } = null!;
    public IDownloadService Downloader { get; private set; } = null!;
    public IInstallerRunner Installer { get; private set; } = null!;
    public IWebDavBackupService WebDav { get; private set; } = null!;
    public BaiduPanService BaiduPan { get; private set; } = null!;
    public AppConfigBackupService AppConfigBackup { get; private set; } = null!;

    public void SaveSettings()
    {
        SettingsStore.Save(Settings);
    }

    public void ApplySettings(AppSettings settings)
    {
        Settings = settings;
        GitHub?.ClearCache();
        Winget?.ClearCache();
        SaveSettings();
    }

    public void SaveData()
    {
        FlushPendingSave();
        Data.UpdatedAt = DateTimeOffset.Now;
        AppStore.Save(Data);
    }

    /// <summary>
    /// 在调用线程快照序列化 UTF-8 JSON（避免跨线程并发读写集合），随后在后台单飞队列异步原子落盘，
    /// 避免大体积笔记截图自动保存时阻塞 UI 线程磁盘 I/O。
    /// </summary>
    public void SaveDataInBackground()
    {
        Data.UpdatedAt = DateTimeOffset.Now;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(Data, JsonConfig.Options);
        var notePageCount = Data.NoteSections.Sum(s => s.Pages.Count);
        var noteSummary = Data.NoteSections.Count > 0
            ? $"，SinNote {Data.NoteSections.Count} 分区 / {notePageCount} 页"
            : string.Empty;
        var summary = $"{Data.Entries.Count} 条{noteSummary}";

        lock (_bgSaveLock)
        {
            _pendingSaveBytes = bytes;
            _pendingSaveSummary = summary;
            if (_bgSaveTask.IsCompleted)
            {
                _bgSaveTask = Task.Run(DrainBackgroundSaves);
            }
        }
    }

    /// <summary>同步等待并刷盘所有尚未完成的后台保存（退出、备份前调用）。</summary>
    public void FlushPendingSave()
    {
        Task active;
        lock (_bgSaveLock)
        {
            active = _bgSaveTask;
        }

        try
        {
            active.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            AppLog.Write("等待后台保存任务失败", ex);
        }

        DrainBackgroundSaves();
    }

    private void DrainBackgroundSaves()
    {
        while (true)
        {
            byte[]? bytes;
            string? summary;
            lock (_bgSaveLock)
            {
                bytes = _pendingSaveBytes;
                summary = _pendingSaveSummary;
                _pendingSaveBytes = null;
                _pendingSaveSummary = null;
            }

            if (bytes is null)
            {
                return;
            }

            try
            {
                if (AppStore is AppStore concrete)
                {
                    concrete.SaveUtf8Bytes(bytes, summary);
                }
                else
                {
                    AppStore.Save(Data);
                }
            }
            catch (Exception ex)
            {
                AppLog.Write("后台保存清单失败", ex);
            }
        }
    }
}
