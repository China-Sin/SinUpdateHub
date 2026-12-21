using SinUpdateHub.Core.Models;

namespace SinUpdateHub.Core.Services;

/// <summary>
/// 内置常用软件配置备份规则库：
/// 每条规则均针对真实目录结构与缓存体积做过精细过滤，避免把日志、媒体缓存、浏览器缓存打包进去。
/// </summary>
public static class BuiltInAppConfigCatalog
{
    public static IReadOnlyList<AppConfigProfile> GetAll() => new List<AppConfigProfile>
    {
        new()
        {
            Id = "obs-studio",
            Name = "OBS Studio",
            Category = "创作与直播",
            IsBuiltIn = true,
            ProcessNames = new() { "obs64", "obs32" },
            Paths = new()
            {
                new AppConfigPathRule
                {
                    Root = "%APPDATA%\\obs-studio",
                    Include = new()
                    {
                        "global.ini",
                        "user.ini",
                        "basic\\**",
                        "plugin_config\\**",
                    },
                    Exclude = new()
                    {
                        "logs\\**",
                        "crashes\\**",
                        "profiler_data\\**",
                        "updates\\**",
                        ".sentinel\\**",
                        "plugin_config\\obs-browser\\**",
                        "plugin_config\\**\\Cache\\**",
                        "**\\*cookies*",
                        "**\\*.bak",
                    },
                },
            },
            SensitivePatterns = new()
            {
                "basic\\profiles\\**\\service.json",
                "plugin_config\\obs-websocket\\config.json",
            },
            Notes = "已自动排除 obs-browser 缓存与日志；场景中引用的本地图片/视频素材不会随配置打包，换盘符后需重新定位素材。",
        },
        new()
        {
            Id = "adobe-premiere-pro",
            Name = "Adobe Premiere Pro (PR)",
            Category = "创作与直播",
            IsBuiltIn = true,
            ProcessNames = new() { "Adobe Premiere Pro" },
            Paths = new()
            {
                new AppConfigPathRule
                {
                    Root = "%DOCUMENTS%\\Adobe\\Premiere Pro",
                    Include = new()
                    {
                        "**\\Profile-*\\**",
                        "**\\*.prfpset",
                        "**\\*.kys",
                    },
                    Exclude = new()
                    {
                        "**\\Logs\\**",
                        "**\\Cache\\**",
                        "**\\Adobe Premiere Pro Auto-Save\\**",
                    },
                    MapUserProfileSubdir = true,
                },
                new AppConfigPathRule
                {
                    Root = "%APPDATA%\\Adobe\\Premiere Pro",
                    Exclude = new()
                    {
                        "Logs\\**",
                        "**\\Logs\\**",
                        "**\\Cache\\**",
                    },
                },
                new AppConfigPathRule
                {
                    Root = "%APPDATA%\\Adobe\\Common",
                    Include = new()
                    {
                        "Essential Graphics\\**",
                        "ExportSettings\\**",
                        "LUTs\\**",
                    },
                    Exclude = new()
                    {
                        "Peak Files\\**",
                        "Analyzer Cache Files\\**",
                        "Media Cache\\**",
                        "Media Cache Files\\**",
                        "Metadata Cache\\**",
                        "Motion Graphics Templates\\**",
                    },
                },
            },
            Notes = "包含工作区布局、快捷键、效果预设、偏好设置与 LUTs；已排除 Peak Files / Media Cache 等超大缓存，支持跨用户名自动映射 Profile 目录。",
        },
        new()
        {
            Id = "elgato-wave-link",
            Name = "Elgato Wave Link",
            Category = "音频与外设",
            IsBuiltIn = true,
            ProcessNames = new() { "WaveLink" },
            Paths = new()
            {
                new AppConfigPathRule
                {
                    Root = "%APPDATA%\\Elgato\\WaveLink",
                    Exclude = new()
                    {
                        "Logs\\**",
                        "**\\Logs\\**",
                        "**\\Cache\\**",
                    },
                },
                new AppConfigPathRule
                {
                    Root = "%DOCUMENTS%\\VST3 Presets\\Elgato",
                },
            },
            RegistryKeys = new()
            {
                @"HKCU\Software\Elgato Systems GmbH\WaveLink",
            },
            Notes = "包含混音器路由、音频通道设置与 VST3 预设；换新电脑还原后需先安装对应的第三方 VST 插件才会生效。",
        },
        new()
        {
            Id = "douyin-webcast-mate",
            Name = "抖音直播伴侣",
            Category = "创作与直播",
            IsBuiltIn = true,
            ProcessNames = new() { "直播伴侣", "webcast_mate" },
            Paths = new()
            {
                new AppConfigPathRule
                {
                    Root = "%APPDATA%\\webcast_mate",
                    Include = new()
                    {
                        "config.json",
                        "appSettings\\**",
                        "globalStore\\**",
                        "WBStore\\**",
                    },
                    Exclude = new()
                    {
                        "gecko_cache\\**",
                        "Cache\\**",
                        "gift\\**",
                        "model\\**",
                        "logs\\**",
                        "biz-logs\\**",
                        "mediasdk_log\\**",
                        "loki\\**",
                    },
                },
                new AppConfigPathRule
                {
                    Root = "%APPDATA%\\直播伴侣",
                    Include = new() { "ttnet.json" },
                },
            },
            Notes = "仅备份直播伴侣核心设置与场景存储，已自动排除数 GB 的礼物资源、模型与日志缓存。",
        },
        new()
        {
            Id = "adobe-photoshop",
            Name = "Adobe Photoshop (PS)",
            Category = "创作与直播",
            IsBuiltIn = true,
            ProcessNames = new() { "Photoshop" },
            Paths = new()
            {
                new AppConfigPathRule
                {
                    Root = "%APPDATA%\\Adobe",
                    Include = new()
                    {
                        "Adobe Photoshop *\\Adobe Photoshop * Settings\\**",
                        "Adobe Photoshop *\\Presets\\**",
                    },
                    Exclude = new()
                    {
                        "**\\Logs\\**",
                        "**\\Cache\\**",
                        "**\\*.psp",
                    },
                },
            },
            Notes = "备份首选项、工作区、动作与自定义预设；若使用绿色便携版 PS，请添加自定义规则指向便携目录。",
        },
        new()
        {
            Id = "adobe-after-effects",
            Name = "Adobe After Effects (AE)",
            Category = "创作与直播",
            IsBuiltIn = true,
            ProcessNames = new() { "AfterFX" },
            Paths = new()
            {
                new AppConfigPathRule
                {
                    Root = "%APPDATA%\\Adobe\\After Effects",
                    Exclude = new()
                    {
                        "**\\Logs\\**",
                        "**\\Disk Cache\\**",
                        "**\\Cache\\**",
                    },
                },
            },
            Notes = "备份偏好设置、工作区与脚本配置，已排除磁盘缓存。",
        },
        new()
        {
            Id = "clash-verge-rev",
            Name = "Clash Verge Rev",
            Category = "网络与下载",
            IsBuiltIn = true,
            ProcessNames = new() { "clash-verge" },
            Paths = new()
            {
                new AppConfigPathRule
                {
                    Root = "%APPDATA%\\io.github.clash-verge-rev.clash-verge-rev",
                    Include = new()
                    {
                        "profiles\\**",
                        "clash-verge.yaml",
                        "verge.yaml",
                        "profiles.yaml",
                        "dns_config.yaml",
                        "config.yaml",
                        "window_state.json",
                    },
                    Exclude = new()
                    {
                        "Rules\\**",
                        "update_cache\\**",
                        "logs\\**",
                        "*.mmdb",
                        "*.dat",
                        "cache.db",
                        "*.lock",
                    },
                },
            },
            SensitivePatterns = new()
            {
                "profiles\\**",
            },
            Notes = "仅备份核心配置文件与订阅配置，已自动排除 200+ MB 的规则缓存与 GeoIP 数据库；勾选「排除敏感凭证」可跳过订阅节点文件。",
        },
        new()
        {
            Id = "potplayer",
            Name = "PotPlayer",
            Category = "效率与工具",
            IsBuiltIn = true,
            ProcessNames = new() { "PotPlayerMini64", "PotPlayerMini", "PotPlayer64", "PotPlayer" },
            Paths = new()
            {
                new AppConfigPathRule
                {
                    Root = "%APPDATA%\\Daum\\PotPlayer",
                },
            },
            RegistryKeys = new()
            {
                @"HKCU\Software\DAUM\PotPlayer64",
                @"HKCU\Software\DAUM\PotPlayer",
            },
            Notes = "同时备份注册表（快捷键、渲染器、字幕样式等核心配置）与应用数据目录。",
        },
        new()
        {
            Id = "everything",
            Name = "Everything",
            Category = "效率与工具",
            IsBuiltIn = true,
            ProcessNames = new() { "Everything" },
            Paths = new()
            {
                new AppConfigPathRule
                {
                    Root = "%APPDATA%\\Everything",
                    Include = new()
                    {
                        "Everything.ini",
                        "Filters.csv",
                        "Bookmarks.csv",
                        "Run History.csv",
                        "Search History.csv",
                        "Macros.csv",
                    },
                },
            },
            Notes = "备份筛选器、书签、快捷键与运行历史，已自动排除索引数据库 Everything.db。",
        },
        new()
        {
            Id = "notepad-plus-plus",
            Name = "Notepad++",
            Category = "效率与工具",
            IsBuiltIn = true,
            ProcessNames = new() { "notepad++" },
            Paths = new()
            {
                new AppConfigPathRule
                {
                    Root = "%APPDATA%\\Notepad++",
                    Include = new()
                    {
                        "config.xml",
                        "shortcuts.xml",
                        "stylers.xml",
                        "langs.xml",
                        "contextMenu.xml",
                        "nativeLang.xml",
                        "userDefineLangs\\**",
                        "themes\\**",
                    },
                    Exclude = new()
                    {
                        "backup\\**",
                        "session.xml*",
                    },
                },
            },
            Notes = "备份编辑器设置、快捷键、主题与自定义语言高亮，不包含未保存临时会话。",
        },
        new()
        {
            Id = "imageglass",
            Name = "ImageGlass",
            Category = "效率与工具",
            IsBuiltIn = true,
            ProcessNames = new() { "ImageGlass" },
            Paths = new()
            {
                new AppConfigPathRule
                {
                    Root = "%LOCALAPPDATA%\\ImageGlass",
                    Include = new()
                    {
                        "igconfig.json",
                        "_themes\\**",
                        "_plugins\\**",
                    },
                    Exclude = new()
                    {
                        "_cache\\**",
                    },
                },
            },
            Notes = "备份 igconfig.json 与自定义主题/插件。",
        },
        new()
        {
            Id = "sunshine",
            Name = "Sunshine 串流",
            Category = "创作与直播",
            IsBuiltIn = true,
            ProcessNames = new() { "sunshine" },
            Paths = new()
            {
                new AppConfigPathRule
                {
                    Root = "%PROGRAMFILES%\\Sunshine\\config",
                    Exclude = new() { "sunshine.log", "*.log" },
                },
                new AppConfigPathRule
                {
                    Root = "%PROGRAMDATA%\\Sunshine",
                    Exclude = new() { "sunshine.log", "*.log" },
                },
            },
            SensitivePatterns = new()
            {
                "sunshine_state.json",
                "credentials\\**",
            },
            Notes = "备份串流应用列表与编码器配置；若还原到 Program Files 可能需要以管理员身份运行 SinUpdateHub。",
        },
        new()
        {
            Id = "vscode",
            Name = "Visual Studio Code",
            Category = "开发与终端",
            IsBuiltIn = true,
            ProcessNames = new() { "Code" },
            Paths = new()
            {
                new AppConfigPathRule
                {
                    Root = "%APPDATA%\\Code\\User",
                    Include = new()
                    {
                        "settings.json",
                        "keybindings.json",
                        "tasks.json",
                        "snippets\\**",
                    },
                    Exclude = new()
                    {
                        "globalStorage\\**",
                        "workspaceStorage\\**",
                        "History\\**",
                    },
                },
            },
            Notes = "备份用户设置、快捷键与代码片段，不包含扩展二进制与工作区缓存。",
        },
        new()
        {
            Id = "windows-terminal",
            Name = "Windows Terminal",
            Category = "开发与终端",
            IsBuiltIn = true,
            ProcessNames = new() { "WindowsTerminal" },
            Paths = new()
            {
                new AppConfigPathRule
                {
                    Root = "%LOCALAPPDATA%\\Packages\\Microsoft.WindowsTerminal_8wekyb3d8bbwe\\LocalState",
                    Include = new() { "settings.json" },
                },
            },
            Notes = "备份终端配色方案、字体与标签页配置。",
        },
        new()
        {
            Id = "github-cli",
            Name = "GitHub CLI (gh)",
            Category = "开发与终端",
            IsBuiltIn = true,
            ProcessNames = new() { "gh" },
            Paths = new()
            {
                new AppConfigPathRule
                {
                    Root = "%APPDATA%\\GitHub CLI",
                    Include = new() { "config.yml", "hosts.yml" },
                },
            },
            SensitivePatterns = new() { "hosts.yml" },
            Notes = "备份 GitHub CLI 配置；勾选「排除敏感凭证」时自动跳过 hosts.yml 登录令牌。",
        },
        new()
        {
            Id = "freetype",
            Name = "FreeType",
            Category = "效率与工具",
            IsBuiltIn = true,
            ProcessNames = new() { "FreeType" },
            Paths = new()
            {
                new AppConfigPathRule
                {
                    Root = "%APPDATA%\\FreeType",
                },
            },
            Notes = "备份 FreeType 用户配置文件。",
        },
        new()
        {
            Id = "citepix",
            Name = "CitePix",
            Category = "效率与工具",
            IsBuiltIn = true,
            ProcessNames = new() { "CitePix" },
            Paths = new()
            {
                new AppConfigPathRule
                {
                    Root = "%LOCALAPPDATA%\\CitePix",
                },
            },
            Notes = "备份 CitePix 本地配置。",
        },
        new()
        {
            Id = "mister-download-manager",
            Name = "Mister Download Manager",
            Category = "网络与下载",
            IsBuiltIn = true,
            ProcessNames = new() { "misterdownloadmanager" },
            Paths = new()
            {
                new AppConfigPathRule
                {
                    Root = "%APPDATA%\\misterdownloadmanager",
                    Exclude = new() { "**\\Cache\\**", "**\\GPUCache\\**", "**\\Code Cache\\**", "**\\logs\\**" },
                },
            },
            Notes = "备份下载器偏好与规则配置。",
        },
    };
}
