using CommunityToolkit.Mvvm.ComponentModel;

namespace LightSourceMonitor.ViewModels;

/// <summary>设置页邮件收件人单行输入项。</summary>
public partial class EmailRecipientItem : ObservableObject
{
    [ObservableProperty] private string _address = "";
}
