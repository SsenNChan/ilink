# iLink

在 Windows 上通过蓝牙连接 iPhone，收发一对一文字消息、同步联系人，并按应用转发手机通知。iMessage 或运营商短信由 iPhone 自动选择。

## 使用

需要 Windows x64、.NET 8 桌面运行时和 Microsoft Edge WebView2。先在 Windows 中配对 iPhone，再到 iPhone 的蓝牙设备详情中允许共享通知和同步通讯录。打开 iLink，在「设置 → 通用」中选择手机。

可在「设置 → 外观 → 聊天背景」选择图片或恢复默认。使用自定义背景时，聊天区固定为深色，边栏和设置仍跟随所选外观。背景图处理后加密保存在本机，原图不受影响。

在「设置 → 通知」中按应用选择转发范围。缺少图标时会用应用标识向 Apple 查询，不上传通知内容。隐藏预览时也隐藏来源图标。

开机自启时，iLink 在托盘中同步消息和通知，首次打开窗口时才加载界面。退回托盘约两分钟后，空闲界面会自动释放，重新打开可接着编辑已保存的草稿。正在搜索、选择文字或阅读历史消息时，界面会休眠并保留当前位置。

本机只保留最近七天的聊天记录，清理时不会删除手机上的消息。暂不支持群聊、附件和通话。

## 构建

在 Windows 上安装 .NET 8 SDK，用 PowerShell 7 在仓库根目录运行以下命令。

```powershell
dotnet publish App/PokeDesk.csproj -c Release -r win-x64 --no-self-contained -p:PublishReadyToRun=true -o publish
./Installer/build.ps1
```

程序和 MSI 安装包会生成在 `publish` 目录。仓库已包含前端构建结果。修改界面后，在 `Client` 目录依次运行 `npm ci` 和 `npm run build`，再重新发布。

## 许可

[MIT](LICENSE)。第三方组件保留各自的[许可声明](App/Web/ThirdPartyNotices.txt)。仓库不包含 Apple 字体。

## 致谢

- [Liquid Glass UI](https://github.com/bilalgursen/liquid-glass) 提供玻璃控件和渲染引擎。上游还引用了 [Glisse](https://github.com/0kzh/glisse)、[Liquid Glass](https://github.com/Glass-HQ/liquid-glass)、[Liquid Glass Studio](https://github.com/iyinchao/liquid-glass-studio) 和 [Distortion Waves](https://github.com/Jakubantalik/Libraries.dev)。
- [React](https://github.com/facebook/react)、[UI SDK](https://github.com/vercel-labs/ui) 和 [Tailwind CSS](https://github.com/tailwindlabs/tailwindcss) 用于构建界面。
- [tlds](https://github.com/stephenmathieson/node-tlds) 提供离线识别网址所用的顶级域名列表。
- [PingFangUI-VF](https://github.com/ACT-02/PingFangUI-VF) 提供可选的本地字体适配参考。
- [WebView2](https://github.com/MicrosoftEdge/WebView2Feedback)、[Microsoft.Data.Sqlite](https://github.com/dotnet/efcore)、[SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw) 和 [WiX](https://github.com/wixtoolset/wix) 支持桌面运行、数据存储和安装打包。
