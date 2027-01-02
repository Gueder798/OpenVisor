namespace OpenVisor.Contracts
{
    /// <summary>
    /// 画布当前使用的工具。
    /// </summary>
    public enum ToolMode
    {
        /// <summary>移动 / 选择。</summary>
        Move,

        /// <summary>批注（画笔）。</summary>
        Annotate,

        /// <summary>橡皮擦。</summary>
        Eraser
    }
}
