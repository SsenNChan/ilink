# iLink

[Download the Windows x64 installer](https://github.com/SsenNChan/ilink/releases/latest/download/iLink-x64.msi) | [All releases](https://github.com/SsenNChan/ilink/releases)

Use your iPhone to send and receive texts on Windows over Bluetooth. iLink also syncs contacts and forwards notifications from the apps you choose. Your iPhone chooses the delivery service.

## Getting started

1. Install the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) for Windows x64 and [Microsoft Edge WebView2](https://developer.microsoft.com/microsoft-edge/webview2/) if you don't already have them.
2. Install iLink, then pair your iPhone with your PC in Windows Bluetooth settings.
3. On your iPhone, open **Settings → Bluetooth**, tap the info button next to your PC, and enable **Show Notifications** and **Sync Contacts**.
4. Open iLink and select your phone under **Settings → General**. The app interface is currently in Simplified Chinese.

iLink supports one-to-one text conversations. Group chats, attachments, and calls are currently unsupported.

## Using iLink

- **Addresses.** Enter a phone number or iMessage email address. iLink also passes full RCS service addresses to the phone. Some services may reject replies. Your iPhone chooses your sending identity. You can [set the default for new iMessage conversations](https://support.apple.com/en-us/101744) on the phone. A checkmark means the iPhone accepted the request. It does not confirm delivery.
- **Linked conversations.** Messages from a phone number and email on the same iPhone contact card appear together. By default, replies follow the address the contact last messaged you from, even while you type. Click their name or photo to choose a fixed address or turn automatic switching back on. Each address keeps its own draft. Notification replies always go to the original sender.
- **Notifications.** Choose which apps to forward under **Settings → Notifications**. Each app appears after its first notification. Hiding previews also hides source icons. To look up a missing icon, iLink sends only the app identifier to Apple.
- **Chat wallpaper.** Choose or reset an image under **Settings → Appearance → Chat Wallpaper**. A custom wallpaper switches the chat area to dark mode. The sidebar and settings keep your chosen theme. iLink encrypts a local copy and leaves the original image untouched.
- **System tray.** When set to start at sign-in, iLink syncs in the background and loads the interface when you first open it. After about two idle minutes in the tray, it releases the interface and saves your draft. If you're searching, selecting text, or reading older messages, it suspends the view to preserve your place.
- **Phone Link.** By default, iLink automatically closes Microsoft Phone Link in your Windows session, even while iLink is in the tray. You can turn this off under **Settings → General** or quit iLink to use Phone Link again.
- **Start menu.** If Windows already has a compatible phone panel, iLink backs up its original card and keeps the panel updated. Disable the panel under **Settings → Notifications** or quit iLink normally to restore the original card. Windows updates may change the panel format.

iLink keeps seven days of messages on your PC. Clearing local history leaves the messages on your iPhone intact.

Use `iLink.exe --tray` to start in the background and `iLink.exe --quit` to save drafts and exit without opening the window.

## Building from source

Install the .NET 8 SDK and PowerShell 7 on Windows. From the repository root, run the following commands.

```powershell
dotnet publish App/PokeDesk.csproj -c Release -r win-x64 --no-self-contained -p:PublishReadyToRun=true -o publish
./Installer/build.ps1
```

You'll find `iLink.exe` and `iLink-x64.msi` in `publish`. The repository includes the compiled interface. If you edit the frontend, run `npm ci`, `npm run check`, and `npm run build` in `Client` before publishing.

Run the offline tests with `dotnet run --project Checks/Checks.csproj -c Release -- test`. They don't require a paired phone or send messages.

## Releases

Push day-to-day changes to `dev`. [GitHub Actions](https://github.com/SsenNChan/ilink/actions/workflows/windows.yml) builds the interface, runs the offline tests, and packages the Windows installer. Development builds and pull requests produce temporary artifacts without creating tags or releases.

Merge `dev` into `main` to publish an unsigned x64 MSI and its SHA-256 checksum. A successful build publishes only when the app, frontend, installer, or build configuration has changed since the last stable tag. Documentation, test, and workflow edits alone leave the latest release unchanged. The patch number advances from the last stable tag unless the project specifies a higher version.

## License

[MIT](LICENSE). Third-party components retain their [original licenses](App/Web/ThirdPartyNotices.txt). Apple fonts are not included.

## Acknowledgments

- [Liquid Glass UI](https://github.com/bilalgursen/liquid-glass) provides the glass controls and rendering engine. It also credits [Glisse](https://github.com/0kzh/glisse), [Liquid Glass](https://github.com/Glass-HQ/liquid-glass), [Liquid Glass Studio](https://github.com/iyinchao/liquid-glass-studio), and [Distortion Waves](https://github.com/Jakubantalik/Libraries.dev).
- [React](https://github.com/facebook/react), [UI SDK](https://github.com/vercel-labs/ui), and [Tailwind CSS](https://github.com/tailwindlabs/tailwindcss) power the interface.
- [tlds](https://github.com/stephenmathieson/node-tlds) supplies the domain list for offline link detection.
- [PingFangUI-VF](https://github.com/ACT-02/PingFangUI-VF) informed support for locally installed fonts.
- [BlueFerry's protocol notes](https://github.com/erikwb/blueferry/blob/main/PROTOCOL.md#map-send-behavior) helped verify the Bluetooth message format for Apple ID addresses.
- [WebView2](https://github.com/MicrosoftEdge/WebView2Feedback), [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore), [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw), and [WiX](https://github.com/wixtoolset/wix) support the desktop app, local storage, and installer.
