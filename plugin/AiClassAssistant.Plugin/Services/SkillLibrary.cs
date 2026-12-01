using System.Text;

namespace AiClassAssistant.Plugin.Services;

/// <summary>一个技能（skills/*.md，含 frontmatter）。</summary>
public sealed class SkillInfo
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Body { get; set; } = "";
    public string FilePath { get; set; } = "";
}

/// <summary>
/// 技能库：加载插件 Assets/skills/*.md，解析 frontmatter，拼装系统提示词。
/// 文件缺失时回退到通用提示词，绝不抛异常。
/// </summary>
public sealed class SkillLibrary
{
    private readonly Dictionary<string, SkillInfo> _skills = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>DI 构造：自动探测技能目录。</summary>
    public SkillLibrary()
    {
        Load(FindSkillsDirectory());
    }

    /// <summary>显式指定技能目录（测试/自定义场景）。</summary>
    public SkillLibrary(string skillsDirectory)
    {
        Load(skillsDirectory);
    }

    public IReadOnlyCollection<SkillInfo> Skills => _skills.Values;

    public SkillInfo? Get(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        _skills.TryGetValue(name.Trim(), out SkillInfo? skill);
        return skill;
    }

    /// <summary>拼装指定技能的系统提示词；技能不存在时返回通用提示词。</summary>
    public string BuildSystemPrompt(string skillName) => BuildSystemPrompt(skillName, "");

    /// <summary>拼装系统提示词并附加本次任务上下文。</summary>
    public string BuildSystemPrompt(string skillName, string context)
    {
        SkillInfo? skill = Get(skillName);
        var sb = new StringBuilder();

        if (skill is null)
        {
            sb.AppendLine("你是 AI 课堂助手，服务于中小学课堂教学场景。");
            sb.AppendLine("请依据用户提供的课堂素材完成任务，输出结构清晰的中文 Markdown，不要编造不存在的事实。");
            if (!string.IsNullOrWhiteSpace(skillName))
            {
                sb.AppendLine();
                sb.AppendLine($"提示：技能“{skillName}”未找到，已使用通用提示词。");
            }
        }
        else
        {
            sb.AppendLine("你是 AI 课堂助手。请严格遵循以下技能说明完成本次任务。");
            sb.AppendLine();
            sb.AppendLine($"# 技能：{skill.Name}");
            if (!string.IsNullOrWhiteSpace(skill.Description))
            {
                sb.AppendLine($"技能描述：{skill.Description}");
            }

            sb.AppendLine();
            sb.AppendLine(skill.Body);
            sb.AppendLine();
            sb.AppendLine("输出要求：使用中文 Markdown，层次清楚、内容具体；只输出任务要求的文档，不要解释你的工作方式。");
        }

        if (!string.IsNullOrWhiteSpace(context))
        {
            sb.AppendLine();
            sb.AppendLine("## 本次任务上下文");
            sb.AppendLine(context);
        }

        return sb.ToString();
    }

    /// <summary>重新从磁盘加载技能（技能文件更新后调用）。</summary>
    public int Reload()
    {
        _skills.Clear();
        Load(FindSkillsDirectory());
        return _skills.Count;
    }

    private void Load(string? explicitDirectory)
    {
        if (string.IsNullOrWhiteSpace(explicitDirectory) || !Directory.Exists(explicitDirectory!))
        {
            return;
        }

        try
        {
            foreach (string file in Directory.GetFiles(explicitDirectory!, "*.md", SearchOption.TopDirectoryOnly))
            {
                Add(Parse(File.ReadAllText(file, Encoding.UTF8), Path.GetFileNameWithoutExtension(file), file));
            }
        }
        catch
        {
            // 单个文件读取失败：保留已加载的技能。
        }
    }

    private void Add(SkillInfo skill)
    {
        if (!string.IsNullOrWhiteSpace(skill.Name))
        {
            _skills[skill.Name.Trim()] = skill;
        }
    }

    private static SkillInfo Parse(string text, string fallbackName, string filePath)
    {
        var skill = new SkillInfo { Name = fallbackName, Body = text.Trim(), FilePath = filePath };
        if (!text.StartsWith("---", StringComparison.Ordinal))
        {
            return skill;
        }

        int end = text.IndexOf("\n---", 3, StringComparison.Ordinal);
        if (end <= 0)
        {
            return skill;
        }

        string front = text[3..end];
        string rest = text[(end + 4)..].TrimStart('\r', '\n');
        skill.Body = rest.Trim();

        foreach (string rawLine in front.Split('\n'))
        {
            string line = rawLine.Trim().TrimStart('\r');
            if (line.StartsWith("name:", StringComparison.OrdinalIgnoreCase))
            {
                string name = line[5..].Trim().Trim('"', '\'');
                if (name.Length > 0)
                {
                    skill.Name = name;
                }
            }
            else if (line.StartsWith("description:", StringComparison.OrdinalIgnoreCase))
            {
                skill.Description = line[11..].Trim().Trim('"', '\'');
            }
        }

        return skill;
    }

    /// <summary>
    /// 依次探测：程序目录 Assets/skills、程序目录 skills、当前目录及上级的插件 Assets/skills、源码目录。
    /// </summary>
    private static string? FindSkillsDirectory()
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "Assets", "skills"),
            Path.Combine(AppContext.BaseDirectory, "skills")
        };

        var roots = new List<string>();
        string? dir = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++, dir = Path.GetDirectoryName(dir))
        {
            roots.Add(dir!);
        }

        dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++, dir = Path.GetDirectoryName(dir))
        {
            if (!roots.Contains(dir!, StringComparer.OrdinalIgnoreCase))
            {
                roots.Add(dir!);
            }
        }

        foreach (string root in roots)
        {
            candidates.Add(Path.Combine(root, "plugin", "AiClassAssistant.Plugin", "Assets", "skills"));
            candidates.Add(Path.Combine(root, "Assets", "skills"));
            candidates.Add(Path.Combine(root, "src", "Core", "Assets", "skills"));
        }

        foreach (string candidate in candidates)
        {
            try
            {
                if (Directory.Exists(candidate) && Directory.GetFiles(candidate, "*.md").Length > 0)
                {
                    return candidate;
                }
            }
            catch
            {
                // 忽略无效目录。
            }
        }

        return null;
    }
}
