using System;
using System.IO;
using System.Linq;

namespace PokeDesk.Checks;

internal static partial class Program
{
    private static void CheckStorage(string directory,Action<bool,string> verify)
    {
        var root=Directory.CreateDirectory(Path.Combine(directory,"storage")).FullName;
        var docs=Directory.CreateDirectory(Path.Combine(root,"Documents","iLink")).FullName;
        var local=Path.Combine(root,"Local","iLink");
        var storage=new Storage(docs,local);
        foreach(var path in new[]{"conversation.db","conversation.db-wal","conversation.db-shm","personal.txt",
            "Window/EBWebView/Preferences","Icons/People/p.png","Fonts/Han1-core.ttf","iLink.ico","start-original.bin"})
        {
            var target=Path.Combine(docs,path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target,path);
        }
        storage.Prepare();
        storage.Prepare();
        verify(Directory.GetFileSystemEntries(docs).Length==4&&Directory.GetFiles(docs).All(p=>File.ReadAllText(p)==Path.GetFileName(p)),
            "迁移触碰数据库或个人文件");
        verify(File.ReadAllText(Path.Combine(storage.Profile,"EBWebView","Preferences"))=="Window/EBWebView/Preferences"&&
            File.ReadAllText(Path.Combine(storage.Icons,"People","p.png"))=="Icons/People/p.png","缓存或浏览器配置迁移失败");
        verify(File.ReadAllText(Path.Combine(storage.Fonts,"Han1-core.ttf"))=="Fonts/Han1-core.ttf"&&
            File.ReadAllText(storage.Icon)=="iLink.ico"&&File.ReadAllText(storage.Backup)=="start-original.bin","字体、图标或恢复文件迁移失败");
        File.WriteAllText(Path.Combine(docs,"start-original.bin"),"old");
        storage.Prepare();
        verify(File.ReadAllText(storage.Backup)=="start-original.bin"&&File.ReadAllText(Path.Combine(docs,"start-original.bin"))=="old",
            "重复升级覆盖了开始菜单备份");
        Directory.Delete(root,true);
    }
}
