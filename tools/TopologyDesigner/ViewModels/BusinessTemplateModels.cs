namespace TopologyDesigner.ViewModels;

public enum BusinessTemplateKind
{
    StandardRack,
    StationGroup,
    SplitChain,
    PdOpticalPath
}

public sealed class BusinessTemplateRequest
{
    public BusinessTemplateKind Kind { get; init; }
    public string RackPrefix { get; init; } = "机柜 ";
    public int RackNumber { get; init; } = 1;
    public IReadOnlyList<UnplacedDeviceEntry> SelectedDevices { get; init; } = Array.Empty<UnplacedDeviceEntry>();
    public DesignerNodeViewModel? SourceDevice { get; init; }
    public string ChannelExpression { get; init; } = "";
    public DesignerNodeViewModel? ExistingSplitter { get; init; }
    public string SplitterPrefix { get; init; } = "分光器 ";
    public int SplitterStart { get; init; } = 1;
    public int SplitterPortCount { get; init; } = 8;
    public string StationPrefix { get; init; } = "工位 A";
    public int StationStart { get; init; } = 1;
    public int StationCount { get; init; } = 4;
    public BatchCreateLayout StationLayout { get; init; } = BatchCreateLayout.Grid;
}

public sealed class BusinessTemplatePreview
{
    public required BusinessTemplateRequest Request { get; init; }
    public List<string> Errors { get; } = new();
    public int NewNodeCount { get; set; }
    public int NewLinkCount { get; set; }
    public string Summary { get; set; } = "";
    public bool CanApply => Errors.Count == 0;

    public string DisplayText => CanApply
        ? $"{Summary}；新增 {NewNodeCount} 节点 / {NewLinkCount} 连线，整批一步撤销。"
        : string.Join("；", Errors);
}
