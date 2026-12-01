using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiClassAssistant.Plugin.Configuration;

namespace AiClassAssistant.Plugin.Services;

/// <summary>一条隧道规则（把本机端口经 Cloudflare Tunnel 暴露出去）。</summary>
public sealed class TunnelRule
{
    public string Name { get; set; } = "";
    public int Port { get; set; }
    public string Scheme { get; set; } = "http";

    public TunnelRule Clone() => new() { Name = Name, Port = Port, Scheme = Scheme };
}

/// <summary>
/// Cloudflare Tunnel / OpenList 命令行封装：
/// token 由用户粘贴，以 --token 方式运行；可执行文件缺失、启动失败均优雅降级。
/// </summary>
public sealed class TunnelService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly PluginSettings _settings;
    private readonly object _gate = new();
    private readonly List<TunnelRule> _rules = new();

    private Process? _tunnelProcess;
    private Process? _openListProcess;
    private string _token = "";
    private bool _enabled;
    private bool _disposed;

    public TunnelService(PluginSettings settings)
    {
        _settings = settings;
        Load();
    }

    public string ConfigFile => Path.Combine(LegacyData.Dir("config"), "tunnel.json");
    public string YamlFile => Path.Combine(LegacyData.Dir("config"), "cloudflared.yml");

    /// <summary>cloudflared 可执行文件路径（可在 PATH 或系统目录）。</summary>
    public string CloudflaredExe { get; set; } = "cloudflared.exe";

    /// <summary>openlist 可执行文件路径。</summary>
    public string OpenListExe { get; set; } = "openlist.exe";

    public IReadOnlyList<TunnelRule> Rules
    {
        get { lock (_gate) { return _rules.Select(r => r.Clone()).ToList(); } }
    }

    public string Token
    {
        get { lock (_gate) { return _token; } }
    }

    public bool Enabled
    {
        get { lock (_gate) { return _enabled; } }
    }

    public bool IsRunning
    {
        get
        {
            Process? process = _tunnelProcess;
            try
            {
                return process is not null && !process.HasExited;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>供 UI 显示的隧道连接状态。</summary>
    public bool IsConnected => IsRunning;

    public void Load()
    {
        try
        {
            if (!File.Exists(ConfigFile))
            {
                _token = _settings.TunnelToken;
                _enabled = _settings.TunnelEnabled;
                return;
            }

            JsonNode? root = JsonNode.Parse(File.ReadAllText(ConfigFile, Encoding.UTF8));
            if (root is not JsonObject obj)
            {
                return;
            }

            _token = obj["token"]?.ToString() ?? _settings.TunnelToken;
            _enabled = bool.TryParse(obj["enabled"]?.ToString(), out bool enabled)
                ? enabled
                : _settings.TunnelEnabled;

            lock (_gate)
            {
                _rules.Clear();
                if (obj["rules"] is JsonArray array)
                {
                    foreach (JsonNode? node in array)
                    {
                        if (node is not JsonObject rule)
                        {
                            continue;
                        }

                        _rules.Add(new TunnelRule
                        {
                            Name = rule["name"]?.ToString() ?? "",
                            Port = int.TryParse(rule["port"]?.ToString(), out int port) ? port : 0,
                            Scheme = rule["scheme"]?.ToString() ?? "http"
                        });
                    }
                }
            }
        }
        catch
        {
            // 配置损坏：保持内存态。
        }
    }

    public void Save()
    {
        try
        {
            var rules = new JsonArray();
            lock (_gate)
            {
                foreach (TunnelRule rule in _rules)
                {
                    rules.Add(new JsonObject
                    {
                        ["name"] = rule.Name,
                        ["port"] = rule.Port,
                        ["scheme"] = rule.Scheme
                    });
                }
            }

            var root = new JsonObject
            {
                ["token"] = _token,
                ["enabled"] = _enabled,
                ["rules"] = rules
            };
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigFile)!);
            File.WriteAllText(ConfigFile, root.ToJsonString(JsonOptions), new UTF8Encoding(false));
        }
        catch
        {
            // 只读目录：忽略。
        }
    }

    public void SetToken(string token, bool enabled = true)
    {
        _token = token ?? "";
        _enabled = enabled;
        Save();
    }

    public void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        Save();
    }

    public void AddRule(string name, int port, string scheme = "http")
    {
        if (string.IsNullOrWhiteSpace(name) || port <= 0 || port > 65535)
        {
            return;
        }

        lock (_gate)
        {
            if (_rules.Any(r => r.Name == name))
            {
                return;
            }

            _rules.Add(new TunnelRule { Name = name, Port = port, Scheme = scheme });
        }

        Save();
    }

    public void RemoveRule(string name)
    {
        lock (_gate)
        {
            _rules.RemoveAll(r => r.Name == name);
        }

        Save();
    }

    /// <summary>生成 cloudflared 配置文件文本（供 OpenList 与课件端口代理）。</summary>
    public string GenerateConfigFile()
    {
        var sb = new StringBuilder();
        sb.AppendLine("tunnel: aiclassassistant");
        sb.AppendLine("credentials-file: ./aiclassassistant.json");
        sb.AppendLine("ingress:");
        IReadOnlyList<TunnelRule> snapshot = Rules;
        if (snapshot.Count == 0)
        {
            sb.AppendLine("  - service: http_status:404");
        }
        else
        {
            foreach (TunnelRule rule in snapshot)
            {
                sb.AppendLine($"  - hostname: {PathSafety.Sanitize(rule.Name).ToLowerInvariant()}.example.com");
                sb.AppendLine($"    service: {rule.Scheme}://127.0.0.1:{rule.Port}");
            }

            sb.AppendLine("  - service: http_status:404");
        }

        return sb.ToString();
    }

    /// <summary>构造 cloudflared 命令行参数（token 不写日志）。</summary>
    public string BuildArguments()
    {
        string token = Token;
        return string.IsNullOrWhiteSpace(token)
            ? "tunnel --config \"" + YamlFile + "\" run"
            : "tunnel --token \"" + token + "\" run";
    }

    /// <summary>启动隧道；cloudflared 缺失或启动失败返回 false，不影响主流程。</summary>
    public bool Start()
    {
        if (_disposed || !Enabled || IsRunning)
        {
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = CloudflaredExe,
                Arguments = BuildArguments(),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            var process = Process.Start(startInfo);
            if (process is null || process.HasExited)
            {
                return false;
            }

            _tunnelProcess = process;
            return true;
        }
        catch
        {
            // 可执行文件缺失 / 权限不足：优雅降级。
            return false;
        }
    }

    /// <summary>启动 OpenList 文件服务；失败返回 false。</summary>
    public bool StartOpenList()
    {
        if (_disposed)
        {
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = OpenListExe,
                Arguments = "server",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            var process = Process.Start(startInfo);
            if (process is null || process.HasExited)
            {
                return false;
            }

            _openListProcess = process;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>停止隧道与 OpenList。</summary>
    public void Stop()
    {
        StopProcess(ref _tunnelProcess);
        StopProcess(ref _openListProcess);
    }

    private static void StopProcess(ref Process? process)
    {
        Process? current = Interlocked.Exchange(ref process, null);
        if (current is null)
        {
            return;
        }

        try
        {
            if (!current.HasExited)
            {
                current.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // 进程已退出：忽略。
        }

        try
        {
            current.Dispose();
        }
        catch
        {
            // 忽略。
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        GC.SuppressFinalize(this);
    }
}
