using AiClassAssistant.Plugin.Configuration;

namespace AiClassAssistant.Plugin.Services;

/// <summary>
/// 课件上传：按科目自动分类建文件夹，文件名/科目名做路径穿越防护。
/// 数据落在旧 data/courseware/，与网页端挂载目录兼容。
/// </summary>
public sealed class CoursewareService
{
    private readonly PluginSettings _settings;

    public CoursewareService(PluginSettings settings)
    {
        _settings = settings;
    }

    /// <summary>课件根目录（旧 data/courseware）。</summary>
    public string Root => LegacyData.Dir("courseware");

    /// <summary>当前设置的科目列表（供 UI 显示胶囊）。</summary>
    public IReadOnlyList<string> ConfiguredSubjects => _settings.CoursewareSubjects;

    /// <summary>已有科目：配置科目 + 磁盘目录的并集。</summary>
    public List<string> ListSubjects()
    {
        var result = new List<string>();
        try
        {
            foreach (string subject in _settings.CoursewareSubjects)
            {
                if (!string.IsNullOrWhiteSpace(subject) && !result.Contains(subject, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(subject);
                }
            }

            foreach (string dir in Directory.GetDirectories(Root))
            {
                string name = Path.GetFileName(dir);
                if (!result.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(name);
                }
            }
        }
        catch
        {
            // 目录不可读：返回配置科目。
        }

        return result;
    }

    /// <summary>确保科目目录存在，返回安全路径。</summary>
    public string EnsureSubject(string subject)
    {
        string dir = PathSafety.Combine(Root, PathSafety.Sanitize(subject));
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch
        {
            // 只读目录：保持路径，上传时降级。
        }

        return dir;
    }

    /// <summary>保存上传的课件，返回写入路径；失败返回空串。</summary>
    public async Task<string> SaveAsync(string subject, string fileName, Stream content, CancellationToken ct = default)
    {
        try
        {
            string dir = EnsureSubject(subject);
            string safeName = PathSafety.Sanitize(fileName, "课件");
            if (!safeName.Contains('.', StringComparison.Ordinal))
            {
                safeName += ".pdf";
            }

            string path = PathSafety.Combine(dir, safeName);
            await using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await content.CopyToAsync(output, ct).ConfigureAwait(false);
            }

            return path;
        }
        catch
        {
            // 磁盘只读 / 流已关闭 / 取消：优雅降级。
            return "";
        }
    }

    /// <summary>列出某科目的课件文件名。</summary>
    public List<string> ListFiles(string subject)
    {
        try
        {
            return Directory.GetFiles(EnsureSubject(subject))
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!)
                .ToList();
        }
        catch
        {
            return new List<string>();
        }
    }

    /// <summary>获取课件完整路径；路径穿越时返回科目根目录。</summary>
    public string GetFilePath(string subject, string fileName)
    {
        string dir = EnsureSubject(subject);
        return PathSafety.Combine(dir, PathSafety.Sanitize(fileName, "课件"));
    }
}
