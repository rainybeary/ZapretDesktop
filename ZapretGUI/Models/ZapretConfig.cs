using System;

namespace ZapretGUI.Models;

public class ZapretConfig
{
    public string Id { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Tag { get; set; } = "Пресет";
    public string Category
    {
        get => Tag;
        set => Tag = value;
    }
    public string TagColor { get; set; } = "#3B82F6"; // Blue default
    public string RawArguments { get; set; } = string.Empty;
    public int PingLatencyMs { get; set; } = -1;
    public string TestStatus { get; set; } = "Не тестировался";
    public bool IsPopular { get; set; } = false;

    public override string ToString() => DisplayName;
}
