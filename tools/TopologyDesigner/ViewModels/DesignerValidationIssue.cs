using TopologyDesigner.Contract;

namespace TopologyDesigner.ViewModels;

public enum DesignerIssueSeverity
{
    Error,
    Warning
}

public enum DesignerValidationIssueFilter
{
    All,
    Errors,
    Warnings
}

public sealed class DesignerValidationIssue
{
    public required DesignerIssueSeverity Severity { get; init; }
    public required string Message { get; init; }
    public string? NodeId { get; init; }
    public int? LinkIndex { get; init; }
    public string? DeviceSn { get; init; }

    public string SeverityText => Severity == DesignerIssueSeverity.Error ? "错误" : "提示";

    public string LocationText => LinkIndex is int linkIndex
        ? $"连线 #{linkIndex + 1}"
        : !string.IsNullOrWhiteSpace(NodeId)
            ? $"节点 · {NodeId}"
            : !string.IsNullOrWhiteSpace(DeviceSn)
                ? $"设备 · {DeviceSn}"
                : "全局";

    public static DesignerValidationIssue FromContract(TopologyValidationIssue issue) => new()
    {
        Severity = issue.Severity == TopologyValidationSeverity.Error
            ? DesignerIssueSeverity.Error
            : DesignerIssueSeverity.Warning,
        Message = issue.Message,
        NodeId = issue.NodeId,
        LinkIndex = issue.LinkIndex,
        DeviceSn = issue.DeviceSn
    };

    public static DesignerValidationIssue Warning(
        string message,
        string? nodeId = null,
        int? linkIndex = null,
        string? deviceSn = null) => new()
    {
        Severity = DesignerIssueSeverity.Warning,
        Message = message,
        NodeId = nodeId,
        LinkIndex = linkIndex,
        DeviceSn = deviceSn
    };
}
