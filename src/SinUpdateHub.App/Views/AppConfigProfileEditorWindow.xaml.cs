using System.Windows;
using Microsoft.Win32;
using SinUpdateHub.Core.Models;
using SinUpdateHub.Core.Services;

namespace SinUpdateHub.App.Views;

public partial class AppConfigProfileEditorWindow : Window
{
    private readonly string _existingId;

    public AppConfigProfileEditorWindow(AppConfigProfile? existing = null)
    {
        InitializeComponent();
        _existingId = existing?.Id ?? string.Empty;

        if (existing is not null)
        {
            TxtName.Text = existing.Name;
            CmbCategory.Text = string.IsNullOrWhiteSpace(existing.Category) ? "自定义" : existing.Category;
            TxtRoots.Text = string.Join(Environment.NewLine, existing.Paths.Select(p => p.Root));
            TxtInclude.Text = string.Join(Environment.NewLine, existing.Paths.SelectMany(p => p.Include).Distinct());
            TxtExclude.Text = string.Join(Environment.NewLine, existing.Paths.SelectMany(p => p.Exclude).Distinct());
            TxtRegistry.Text = string.Join(Environment.NewLine, existing.RegistryKeys);
            TxtProcesses.Text = string.Join(", ", existing.ProcessNames);
            TxtNotes.Text = existing.Notes;
        }
        else
        {
            CmbCategory.Text = "自定义";
        }
    }

    public AppConfigProfile? Result { get; private set; }

    private void BtnBrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择软件配置目录",
        };
        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return;
        }

        var normalized = AppConfigBackupService.NormalizeToLogicalRoot(dialog.FolderName);
        var current = TxtRoots.Text.Trim();
        TxtRoots.Text = string.IsNullOrEmpty(current)
            ? normalized
            : current + Environment.NewLine + normalized;
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        var name = TxtName.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            MessageBox.Show(this, "请填写软件名称。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var roots = SplitLines(TxtRoots.Text);
        var regKeys = SplitLines(TxtRegistry.Text);
        if (roots.Count == 0 && regKeys.Count == 0)
        {
            MessageBox.Show(this, "请至少填写一个配置目录或注册表路径。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var include = SplitLines(TxtInclude.Text);
        var exclude = SplitLines(TxtExclude.Text);
        var processes = (TxtProcesses.Text ?? string.Empty)
            .Split(new[] { ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        Result = new AppConfigProfile
        {
            Id = string.IsNullOrWhiteSpace(_existingId)
                ? "custom-" + Guid.NewGuid().ToString("N")[..8]
                : _existingId,
            Name = name,
            Category = string.IsNullOrWhiteSpace(CmbCategory.Text) ? "自定义" : CmbCategory.Text.Trim(),
            IsBuiltIn = false,
            Paths = roots.Select(r => new AppConfigPathRule
            {
                Root = r,
                Include = new List<string>(include),
                Exclude = new List<string>(exclude),
            }).ToList(),
            RegistryKeys = regKeys,
            ProcessNames = processes,
            Notes = TxtNotes.Text.Trim(),
        };

        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private static List<string> SplitLines(string? text)
        => (text ?? string.Empty)
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}
