namespace AiClassAssistant.Plugin.Models;

/// <summary>座位（字段名与 v3 一致）。</summary>
public sealed class Seat
{
    public string Id { get; set; } = "";
    public int Row { get; set; }
    public int Col { get; set; }
    public string Name { get; set; } = "";
    public string FaceId { get; set; } = "";
}
