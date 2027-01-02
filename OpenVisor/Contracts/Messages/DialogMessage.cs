using CommunityToolkit.Mvvm.Messaging.Messages;

namespace OpenVisor.Contracts.Messages
{
    /// <summary>
    /// 通知 View 展示“关于”弹窗，由 View 回复用户是否选择继续查看第三方库。
    /// </summary>
    internal sealed class ShowAboutMessage() : AsyncRequestMessage<bool>
    {
    }

    /// <summary>
    /// 通知 View 展示“第三方库”弹窗。
    /// </summary>
    internal sealed record ShowLibrariesMessage();
}
