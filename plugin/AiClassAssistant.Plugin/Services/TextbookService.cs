using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiClassAssistant.Plugin.Configuration;

namespace AiClassAssistant.Plugin.Services;

/// <summary>教材条目。</summary>
public sealed class TextbookInfo
{
    public string Title { get; set; } = "";
    public string Grade { get; set; } = "";
    public string Region { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string FilePath { get; set; } = "";
}

/// <summary>教材检索命中。</summary>
public sealed class TextbookHit
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public double Score { get; set; }
}

/// <summary>PDF 文本抽取扩展点（默认空实现，避免引入契约外 NuGet）。</summary>
public interface IPdfTextExtractor
{
    string Extract(string path);
}

/// <summary>
/// 教科书本地知识库：教材目录、索引、哈希向量检索与 Ollama 问答。
/// 一切外部失败（PDF 解析、Ollama、文件权限）都优雅降级。
/// </summary>
public sealed class TextbookService
{
    private const int VectorSize = 512;
    private const int ChunkChars = 800;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly PluginSettings _settings;
    private readonly OllamaClient _ollama;
    private readonly SkillLibrary? _skills;
    private readonly object _gate = new();
    private readonly List<IndexedChunk> _chunks = new();
    private IPdfTextExtractor? _extractor;

    private sealed class IndexedChunk
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string Text { get; set; } = "";
        public double[] Vector { get; set; } = Array.Empty<double>();
    }

    public TextbookService(PluginSettings settings, OllamaClient ollama)
        : this(settings, ollama, null)
    {
    }

    public TextbookService(PluginSettings settings, OllamaClient ollama, SkillLibrary? skills)
    {
        _settings = settings;
        _ollama = ollama;
        _skills = skills;
        Load();
    }

    /// <summary>教材索引文件（旧 data/textbooks/index.json）。</summary>
    public string IndexFile => Path.Combine(LegacyData.Dir("textbooks"), "index.json");

    /// <summary>教材目录根目录。</summary>
    public string Root => LegacyData.Dir("textbooks");

    public static IReadOnlyList<string> Grades => new[]
    {
        "一年级", "二年级", "三年级", "四年级", "五年级", "六年级",
        "七年级", "八年级", "九年级", "高一", "高二", "高三"
    };

    public static IReadOnlyList<string> Regions => new[] { "全国", "广东", "江苏", "北京", "浙江", "上海" };

    /// <summary>设置 PDF 文本抽取器；未设置时不解析 PDF，仅用已有文本索引。</summary>
    public void SetExtractor(IPdfTextExtractor? extractor) => _extractor = extractor;

    /// <summary>按年级/地区生成公开教材目录（仅列常见版本，不提供盗版内容）。</summary>
    public List<TextbookInfo> GetCatalog(string grade, string region)
    {
        string g = string.IsNullOrWhiteSpace(grade) ? _settings.Grade : grade.Trim();
        string r = string.IsNullOrWhiteSpace(region) ? _settings.Region : region.Trim();
        if (string.IsNullOrWhiteSpace(g))
        {
            return new List<TextbookInfo>();
        }

        bool primary = g.Contains("年级") && !g.StartsWith("高", StringComparison.Ordinal);
        string[] subjects = primary
            ? new[] { "语文", "数学", "英语", "道德与法治", "科学" }
            : new[] { "语文", "数学", "英语", "物理", "化学", "生物", "历史", "地理", "政治" };

        var result = new List<TextbookInfo>();
        foreach (string subject in subjects)
        {
            result.Add(new TextbookInfo
            {
                Title = $"{g}{subject}（人教版）",
                Grade = g,
                Region = string.IsNullOrWhiteSpace(r) ? "全国" : r,
                Publisher = "人民教育出版社",
                FilePath = Path.Combine(Root, $"{g}-{subject}.pdf")
            });
        }

        return result;
    }

    /// <summary>按当前设置匹配教材目录。</summary>
    public List<TextbookInfo> MatchConfigured() => GetCatalog(_settings.Grade, _settings.Region);

    /// <summary>抽取 PDF 文本；无抽取器或失败时返回空串，不抛异常。</summary>
    public string ExtractPdf(string path)
    {
        try
        {
            if (!File.Exists(path) || _extractor is null)
            {
                return "";
            }

            return _extractor.Extract(path) ?? "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>按固定长度分块并写入本地索引；保留未知键，不删除用户数据。</summary>
    public void Index(string id, string title, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var added = new List<IndexedChunk>();
        int number = 0;
        for (int offset = 0; offset < text.Length; offset += ChunkChars)
        {
            int length = Math.Min(ChunkChars, text.Length - offset);
            string piece = text.Substring(offset, length).Trim();
            if (piece.Length == 0)
            {
                continue;
            }

            added.Add(new IndexedChunk
            {
                Id = $"{id}#{number++}",
                Title = title,
                Text = piece,
                Vector = Vectorize(piece)
            });
        }

        lock (_gate)
        {
            _chunks.AddRange(added);
            Save();
        }
    }

    /// <summary>哈希向量检索（余弦相似度），返回 TopK 命中。</summary>
    public List<TextbookHit> Search(string query, int topK = 4)
    {
        if (string.IsNullOrWhiteSpace(query) || topK <= 0)
        {
            return new List<TextbookHit>();
        }

        double[] vector = Vectorize(query);
        lock (_gate)
        {
            return _chunks
                .Select(c => new TextbookHit
                {
                    Id = c.Id,
                    Title = c.Title,
                    Text = c.Text,
                    Score = Cosine(vector, c.Vector)
                })
                .Where(h => h.Score > 0)
                .OrderByDescending(h => h.Score)
                .Take(topK)
                .ToList();
        }
    }

    /// <summary>基于本地教材片段回答问题；Ollama 不可用时返回统一提示文本。</summary>
    public async Task<string> AnswerAsync(string question, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(question))
        {
            return "";
        }

        List<TextbookHit> hits = Search(question);
        if (hits.Count == 0)
        {
            return "未在教材知识库中找到相关内容，请先导入并索引教材 PDF。";
        }

        var context = new StringBuilder();
        foreach (TextbookHit hit in hits)
        {
            context.AppendLine($"【{hit.Title}】{hit.Text}");
            context.AppendLine();
        }

        try
        {
            string prompt = _skills is null
                ? "你是教科书问答助手。只依据下面的教材片段回答，不要编造。\n\n" + context + "\n问题：" + question
                : _skills.BuildSystemPrompt("textbook-qa", context.ToString() + "\n问题：" + question);
            return await _ollama.GenerateAsync(_settings.Model, prompt, ct).ConfigureAwait(false);
        }
        catch
        {
            return OllamaClient.UnavailableText;
        }
    }

    /// <summary>确定性哈希向量（512 维），无需 Ollama 即可做本地检索。</summary>
    internal static double[] Vectorize(string text)
    {
        var vector = new double[VectorSize];
        if (string.IsNullOrEmpty(text))
        {
            return vector;
        }

        foreach (char c in text)
        {
            int index = Math.Abs(c.GetHashCode()) % VectorSize;
            vector[index] += 1.0;
        }

        double norm = Math.Sqrt(vector.Sum(v => v * v));
        if (norm > 0)
        {
            for (int i = 0; i < vector.Length; i++)
            {
                vector[i] /= norm;
            }
        }

        return vector;
    }

    internal static double Cosine(double[] a, double[] b)
    {
        if (a.Length == 0 || b.Length == 0)
        {
            return 0;
        }

        int length = Math.Min(a.Length, b.Length);
        double sum = 0;
        for (int i = 0; i < length; i++)
        {
            sum += a[i] * b[i];
        }

        return sum;
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(IndexFile))
            {
                return;
            }

            JsonNode? root = JsonNode.Parse(File.ReadAllText(IndexFile, Encoding.UTF8));
            if (root?["chunks"] is not JsonArray array)
            {
                return;
            }

            var loaded = new List<IndexedChunk>();
            foreach (JsonNode? node in array)
            {
                if (node is not JsonObject obj)
                {
                    continue;
                }

                var chunk = new IndexedChunk
                {
                    Id = obj["id"]?.ToString() ?? "",
                    Title = obj["title"]?.ToString() ?? "",
                    Text = obj["text"]?.ToString() ?? ""
                };

                if (obj["vector"] is JsonArray vector)
                {
                    chunk.Vector = vector.Select(v => double.TryParse(v?.ToString(), out double d) ? d : 0.0).ToArray();
                }

                loaded.Add(chunk);
            }

            lock (_gate)
            {
                _chunks.Clear();
                _chunks.AddRange(loaded);
            }
        }
        catch
        {
            // 索引损坏时保持空知识库，绝不阻断启动。
        }
    }

    private void Save()
    {
        try
        {
            var array = new JsonArray();
            lock (_gate)
            {
                foreach (IndexedChunk chunk in _chunks)
                {
                    var vector = new JsonArray();
                    foreach (double value in chunk.Vector)
                    {
                        vector.Add(value);
                    }

                    array.Add(new JsonObject
                    {
                        ["id"] = chunk.Id,
                        ["title"] = chunk.Title,
                        ["text"] = chunk.Text,
                        ["vector"] = vector
                    });
                }
            }

            var root = new JsonObject { ["version"] = 1, ["chunks"] = array };
            Directory.CreateDirectory(Root);
            File.WriteAllText(IndexFile, root.ToJsonString(JsonOptions), new UTF8Encoding(false));
        }
        catch
        {
            // 只读目录：保持内存态。
        }
    }
}
