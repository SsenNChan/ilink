namespace PokeDesk;

// 安装目录只读。文档目录保留会话数据库，本机资源按 Windows 账户隔离。
internal sealed class Storage(string documents,string local)
{
    internal static readonly Storage Current=new(History.Home,History.LocalHome);
    internal string Profile=>Path.Combine(local,"WebView2");
    internal string Icons=>Path.Combine(local,"Cache","Icons");
    internal string Icon=>Path.Combine(local,"Cache","iLink.ico");
    internal string Fonts=>Path.Combine(local,"Fonts");
    internal string Backup=>Path.Combine(local,"State","start-original.bin");

    internal void Prepare()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Backup)!);
        Directory.CreateDirectory(Path.GetDirectoryName(Icon)!);
        // 在获取单实例锁之后、WebView2 启动之前迁移。已有目标和链接均不覆盖。
        if(Directory.Exists(Path.Combine(documents,"Window","EBWebView")))Relocate("Window",Profile);
        Relocate("Icons",Icons);
        Relocate("Fonts",Fonts);
        Relocate("iLink.ico",Icon);
        Relocate("start-original.bin",Backup);
    }

    private void Relocate(string name,string target)
    {
        string source=Path.Combine(documents,name);
        if(!Path.Exists(source)||Path.Exists(target))return;
        try
        {
            var attributes=File.GetAttributes(source);
            if(attributes.HasFlag(FileAttributes.ReparsePoint))return;
            if(attributes.HasFlag(FileAttributes.Directory))Directory.Move(source,target);
            else File.Move(source,target);
        }
        // 跨卷、同步盘占用等情况保留原件。缓存可以重建，私有字体仍允许从旧位置读取。
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            if(target==Backup&&!File.Exists(target))File.Copy(source,target);
        }
    }
}
