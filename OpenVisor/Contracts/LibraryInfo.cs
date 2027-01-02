namespace OpenVisor.Contracts
{
    /// <summary>第三方依赖库信息：库名称、版本及其开源协议。</summary>
    /// <param name="Name">库名称。</param>
    /// <param name="Version">库版本（回退数据可能为空）。</param>
    /// <param name="License">开源协议名称。</param>
    public record LibraryInfo(string Name, string Version, string License);
}
