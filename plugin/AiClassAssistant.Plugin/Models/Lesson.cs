namespace AiClassAssistant.Plugin.Models;

/// <summary>课堂状态（由 ClassIsland ILessonsService 映射而来）。</summary>
public enum LessonState
{
    None,
    OnClass,
    Breaking,
    AfterSchool
}

/// <summary>课型。</summary>
public enum LessonType
{
    New,
    Review,
    Exam
}

/// <summary>一节课的基本信息（字段名与 v3 一致，供 UI 层使用）。</summary>
public sealed class LessonInfo
{
    public string Subject { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string Start { get; set; } = "";   // "09:35"
    public string End { get; set; } = "";     // "10:15"
    public LessonType Type { get; set; } = LessonType.New;
    public int Index { get; set; }
}

/// <summary>课型识别辅助：从科目文本判定新授 / 评讲 / 考试自习。</summary>
public static class LessonTypeUtil
{
    private static readonly string[] ExamKeywords =
        { "考试", "自习", "测验", "月考", "期中", "期末", "模拟考", "周测" };

    private static readonly string[] ReviewKeywords =
        { "评讲", "讲评", "作业讲评", "试卷", "习题课", "订正", "试卷分析" };

    public static LessonType Of(string? subject)
    {
        string text = subject ?? "";
        if (ExamKeywords.Any(k => text.Contains(k, StringComparison.Ordinal)))
        {
            return LessonType.Exam;
        }

        if (ReviewKeywords.Any(k => text.Contains(k, StringComparison.Ordinal)))
        {
            return LessonType.Review;
        }

        return LessonType.New;
    }

    public static LessonType Of(LessonInfo? lesson) =>
        lesson is null ? LessonType.New : Of(lesson.Subject);

    public static string Name(LessonType type) => type switch
    {
        LessonType.New => "新授课",
        LessonType.Review => "评讲课",
        LessonType.Exam => "考试/自习课",
        _ => "新授课"
    };
}
