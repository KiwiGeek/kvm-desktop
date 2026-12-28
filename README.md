# JetKVM Desktop

A native Windows 11 client for [JetKVM](https://jetkvm.com) devices on your local network.
It's written in C#/WPF with a Fluent (Mica) UI. The remote screen is the JetKVM's own web UI
running inside WebView2, so video, audio and HID behave exactly as the device intends and keep
working across firmware updates. The native shell adds what a browser tab can't do.

Unofficial: not affiliated with or endorsed by JetKVM. Product names and logos belong to their owners.

## Features

- **Device list.** Add JetKVMs by IP address or host name with their local password (encrypted
  per Windows user with DPAPI). Shows online/offline status, edit, remove, desktop shortcuts and
  "copy command line" / "copy jetkvm:// link".
- **Machine icons.** Give each device an icon: a kind of machine (desktop, laptop, server, NAS,
  router, …) or an operating system / product logo (Windows, macOS, Linux and its distributions such
  as Ubuntu, Arch and Omarchy, the BSDs, Proxmox, TrueNAS, Unraid, Raspberry Pi and more). Pick a
  tile colour, or leave it on Automatic to use the logo's own colour. The icon appears on the
  device card, the session toolbar and the taskbar.
- **Animated background.** The portraits slowly pan, zoom and crossfade behind the device list, faded.
  Turn it off or change its strength in Settings (gear button). It pauses while minimised and holds still
  when Windows animations are off.
- **Card pictures.** Every icon (machine kind or OS / product) has its own portrait, shown behind the device's card
  automatically. Or use a picture of your own, or none, with adjustable strength.
- **Command line and links.** Connect straight to a device by name or IP, optionally in full screen.
  A `jetkvm://` URL protocol is registered per user automatically.
- **Windows shortcuts go to the target.** Win, Win+<key>, Alt+Tab, Alt+Esc, Alt+Space, Alt+F4,
  Ctrl+Esc, Ctrl+Shift+Esc and PrintScreen are captured with a low-level keyboard hook and replayed
  on the target instead of acting on your PC. Toggle with the keyboard button in the toolbar.
  While the native session has keyboard focus, Caps Lock and Num Lock on this PC follow the target.
- **Real full screen.** Borderless, covers the taskbar, and the remote picture fills the monitor
  (letterboxed to its aspect ratio). Move the mouse to the top-centre edge for a control bar.
  Optionally choose the display it uses, per device or with `--display`. If that display isn't
  connected, full screen uses the display the window is on.
- **Mouse.** Absolute positioning by default, so the cursor moves freely in and out of the remote
  screen. Optional capture confines the cursor to the remote picture. You can also hide this PC's
  pointer over the remote picture, leaving only the target's own cursor (per device, or toolbar).
  Relative mouse is available from the session toolbar for BIOS screens, games, and targets that
  ignore absolute reports. Capture still works in relative mode. The windowed toolbar and title
  bar stay reachable, full screen still opens the top-edge controls, and Ctrl+Alt+Home releases
  the mouse.
- **Clipboard and files.** These use the JetKVM's **OS Services** agent on the target:
  - Paste: sends your clipboard to the target's clipboard and presses paste. Without a shared
    clipboard it falls back to the JetKVM's keyboard-layout-aware "Paste text".
  - Copy: copies the target's clipboard to this PC.
  - Send files: pick files, or drag them onto the remote screen. Official OS Services
    file transfer is one way: the files land in the target's Downloads folder, or the home
    folder if there is no Downloads folder.
  - Receive files: copy files from the target back to this PC through a private OS Services
    terminal. The target has to be signed in, and Terminal access has to be on. This can run
    beside the interactive terminal.
  - Virtual media: the native session toolbar can upload an image to the JetKVM and mount
    it on the target as a USB CD-ROM or disk, or mount an HTTP/HTTPS image URL.
  - Terminal: the native session toolbar opens a retro shell on the signed-in target user.
    The display can be normal colour, amber, or green.
  - Power: wake the computer, send Wake-on-LAN, and use ATX or DC power when that accessory
    is on. ATX, DC, and Serial Console share one accessory port, so only one can be active.
  - Serial console: the native session toolbar opens the accessory serial port when Serial
    Console is the active extension. If it is off, the client says so and can turn it on.
  - The native session toolbar can turn OS Services, clipboard sharing, file receiving,
    video streaming and terminal access on or off on the JetKVM itself.
  - The settings button opens the JetKVM settings for this session: network, video quality,
    EDID, firmware update, cloud, access, keyboard layout, and the other device pages.
  - Shared clipboard is text only. To move a picture, send it as a file.
- **Audio.** The target's HDMI audio plays on this PC; toggle it per device. The native
  session speaker button mutes local playback, and turns JetKVM audio on if it was off.
- **Hardware video.** The native session prefers a hardware H.265/H.264 decoder and presents
  GPU frames when Direct3D is available. The status line shows HW or SW.

## Usage

```text
JetKVM.exe                                   Open the device list
JetKVM.exe <name|ip>                         Connect to a device
JetKVM.exe --connect <name|ip> [--fullscreen] [--display <n|primary|name>]
JetKVM.exe jetkvm://<name|ip>[?fullscreen=1&display=2]
```

`--display` picks the display for full screen (and for the window, when a new session opens):
its number as in Windows Settings → Display, `primary`, or the monitor's name, e.g.
`--display "LG ULTRAGEAR"`. It overrides the device's saved choice. **Identify** in the device
dialog shows each display's number on it. The numbers are Windows' own display numbers
(`\\.\DISPLAYn`), which match Settings on most PCs.

Names are matched case-insensitively. An IP that isn't saved yet asks for its password and
offers to save it. If the app is already running, new launches and links open in the running
instance.

### Hotkeys in a session

| Keys            | Action                                                     |
|-----------------|------------------------------------------------------------|
| Ctrl+Alt+Enter  | Toggle full screen                                         |
| Ctrl+Alt+M      | Toggle mouse capture                                       |
| Ctrl+Alt+Home   | Release mouse capture (or, if it isn't captured, leave full screen) |
| Ctrl+Alt+End    | Send Ctrl+Alt+Del to the target                            |
| Ctrl+Shift+V    | Paste this PC's clipboard on the target (JetKVM UI)        |
| Ctrl+Shift+C    | Copy the target's clipboard to this PC (JetKVM UI)         |

## Limits

- Windows never lets apps intercept **Ctrl+Alt+Del** or **Win+L**. Use Ctrl+Alt+End or the
  toolbar button to send Ctrl+Alt+Del.
- While Windows shortcuts are captured, Alt+F4 and Alt+Tab go to the target. Use the toolbar or
  full-screen bar to close the window, or turn capture off.
- Copying from the target, file transfer, and the terminal need the JetKVM OS Services app running
  on the target computer. Official file send is one way, into Downloads. Receiving files back uses
  the OS Services terminal, so Terminal access has to be on and a user has to be signed in.
  Use the native session settings window under OS Services, or JetKVM settings → OS Services.
- Terminal-based file receive is slower than the official send path, and it is limited to 64 MB
  per file.
- ATX power, DC power, and the accessory serial console need the matching JetKVM extension.
  Only one of those accessories can be on at a time. Wake and Wake-on-LAN do not need them.
- Audio must be enabled on the JetKVM itself for there to be anything to play. The native
  speaker button can turn that on.
- The target has to play through the JetKVM USB audio device. On a Mac that output is named
  Playback Inactive.
- OS Services clipboard sharing carries text only, up to 64 KB. Clipboard images are not transferred.

## Building

Requirements: Windows 10/11, the .NET 10 SDK, and the WebView2 Runtime (built into Windows 11).

```powershell
dotnet build                 # debug build
dotnet test                  # unit tests
.\build.ps1                  # tests + self-contained single-file dist\win-x64\JetKVM.exe
.\build.ps1 -Runtime win-arm64
```

### Layout

| Path | What |
|------|------|
| `src/JetKVM.Desktop/Core` | Devices, DPAPI secrets, JetKVM HTTP API (status/login), command line, URL protocol, single instance |
| `src/JetKVM.Desktop/Input` | Low-level keyboard hook, scan-code → `KeyboardEvent.code` map, key-forwarding state machine |
| `src/JetKVM.Desktop/Web` | WebView2 environment and `bridge.js`, which is injected into the JetKVM UI |
| `src/JetKVM.Desktop/Views` | Device list, add/edit dialog, session window |
| `tests/JetKVM.Desktop.Tests` | xUnit tests |
| `tools/make-icon.ps1` | Regenerates `Assets/app.ico` |
| `src/JetKVM.Desktop/Assets/CardArt` | Built-in card portraits, one per icon (`<icon key>.jpg`, 1200 px wide), listed in `Views/CardArt.cs` |
| `tools/make-os-icons.mjs` | Regenerates `Views/OsIcons.g.cs` (OS logos from Simple Icons) and `THIRD-PARTY-NOTICES.md` |

### How a session works

1. The app checks `/device/status`, signs in with `POST /auth/login-local`, and copies the
   `authToken` cookie into WebView2.
2. It loads the device's web UI. `bridge.js` runs before the page's own scripts and talks to the
   native side through `chrome.webview` messages.
3. Keys that Windows would steal are swallowed by the hook and replayed in the page as
   `KeyboardEvent`s. The JetKVM UI maps them to USB HID by `event.code`. Ordinary typing is left
   alone, so IME and dead keys work normally.
4. Clipboard, file drop and Ctrl+Alt+Del go through the page's own features, so they use the
   same protocol as the browser UI.

### Debugging

Set `JETKVM_DEVTOOLS_PORT=9222` before starting the app to expose the Chrome DevTools protocol
(this uses a separate WebView2 profile, skips the single-instance handoff and leaves the
`jetkvm://` registration alone). Set `JETKVM_DATA_DIR` to use a separate data folder (device list,
log, icons) for testing. Logs are written to
`%LOCALAPPDATA%\JetKVMDesktop\jetkvm.log`. The device list lives in
`%LOCALAPPDATA%\JetKVMDesktop\devices.json`.

## License

MIT, see [LICENSE](LICENSE). Bundled OS and product logos keep their own licences and trademarks;
see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
