namespace TopologyDesigner.ViewModels;

public enum BatchLinkMode
{
    ChannelsToSingleTarget,
    NodeToMultipleTargets,
    ChannelsToOrderedTargets
}

public enum BatchLinkItemStatus
{
    Create,
    Duplicate,
    Conflict,
    Invalid
}

public enum BatchCreateLayout
{
    Horizontal,
    Vertical,
    Grid
}

public sealed class BatchLinkItem
{
    public required DesignerNodeViewModel FromNode { get; init; }
    public required int FromChannelIndex { get; init; }
    public required DesignerNodeViewModel ToNode { get; init; }
    public required BatchLinkItemStatus Status { get; init; }

    public string SourceText => FromChannelIndex >= 0
        ? $"{FromNode.DeviceSn} CH{FromChannelIndex + 1}"
        : string.IsNullOrWhiteSpace(FromNode.Label) ? FromNode.Id : FromNode.Label;

    public string TargetText => string.IsNullOrWhiteSpace(ToNode.Label) ? ToNode.Id : ToNode.Label;

    public string StatusText => Status switch
    {
        BatchLinkItemStatus.Create => "新增",
        BatchLinkItemStatus.Duplicate => "重复，跳过",
        BatchLinkItemStatus.Conflict => "通道已有其他连接",
        _ => "无效"
    };
}

public sealed class BatchLinkPlan
{
    public List<BatchLinkItem> Items { get; } = new();
    public List<string> Errors { get; } = new();

    public int CreateCount => Items.Count(i => i.Status == BatchLinkItemStatus.Create);
    public int DuplicateCount => Items.Count(i => i.Status == BatchLinkItemStatus.Duplicate);
    public int ConflictCount => Items.Count(i => i.Status == BatchLinkItemStatus.Conflict);
    public int InvalidCount => Items.Count(i => i.Status == BatchLinkItemStatus.Invalid);
    public bool CanApply => Errors.Count == 0 && ConflictCount == 0 && InvalidCount == 0 && CreateCount > 0;

    public string Summary
    {
        get
        {
            var text = $"新增 {CreateCount}，重复跳过 {DuplicateCount}，冲突 {ConflictCount}，无效 {InvalidCount}";
            return Errors.Count == 0 ? text : $"{text}；{string.Join("；", Errors)}";
        }
    }
}

public sealed record BatchLinkResult(int Created, int SkippedDuplicates);
