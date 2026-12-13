# MonCtl: control your LG monitor without the LG app

**MonCtl** is a small Windows tray app for controlling LG monitor settings from your PC. It handles brightness, contrast, volume, presets, input switching and global hotkeys.
It replaces LG OnScreen Control / LG Switch, which is slow, bloated and sends unknown data (telemetry).

**Who it is for:** owners of LG monitors on Windows 10/11 who want to control the monitor from the PC without LG's software.
It was written and tested on an **LG UltraGear 32GX850A**.
- The core features use DDC/CI and work with any monitor that supports it.
- USB input switching works with LG monitors that expose the "HID I2C" USB bridge.

> Unofficial project, not affiliated with LG Electronics. "LG" and "UltraGear" are trademarks of LG Electronics.
>
> The user interface is currently in Latvian.

## Features

- **~67 KB** single `.exe` that starts instantly and uses about 30 MB of RAM
- **No network code at all**: there is no `System.Net`, no HTTP and no telemetry. Check it yourself: `Select-String -Path src\*.cs -Pattern 'Net|Http|Socket|Web'`
- Built with the C# compiler that ships with Windows, so nothing has to be installed or downloaded
- Controls the monitor via **DDC/CI** over the video cable (Windows `dxva2.dll`), and over the monitor's USB cable when it is connected

## Build

```powershell
pwsh -File .\build.ps1
```

Windows PowerShell 5 blocks scripts by default. There, use `powershell -ExecutionPolicy Bypass -File .\build.ps1` instead.

The build produces `bin\MonCtl.exe` (the tray app) and `bin\MonCtlCli.exe` (the command line tool).

## Usage

- **Left-click** the tray icon to open a panel with brightness, contrast and volume sliders, input buttons and presets. Arrow keys and the mouse wheel change brightness straight away.
- **Right-click** the tray icon for a menu with these items:
  - presets and inputs
  - turn displays off
  - a VCP code window
  - the settings file
  - *start with Windows*
  - exit

Default hotkeys, which you can change in `%APPDATA%\MonCtl\settings.ini`:

| Keys | Action |
|---|---|
| Ctrl+Alt+PageUp / PageDown | brightness ±10 |
| Ctrl+Alt+M | open the panel |
| Ctrl+Alt+1 / 2 | presets "Diena" (day) / "Nakts" (night) |

### Presets

Presets are plain lines in the settings file, e.g. `preset.Nakts=10:25,12:60` (VCP code in hex : value).
The "+ Saglabāt" (save) button in the panel stores the current values of the codes listed in `presetCodes` as a new preset.

## Command line

```powershell
bin\MonCtlCli.exe list
bin\MonCtlCli.exe brightness 40
bin\MonCtlCli.exe brightness +10
bin\MonCtlCli.exe preset Nakts
bin\MonCtlCli.exe get 12
bin\MonCtlCli.exe dump
bin\MonCtlCli.exe input "HDMI 1"     # via USB
bin\MonCtlCli.exe usb caps
```

## Safety

- Factory reset codes (0x00–0x0A) are **blocked** everywhere.
- Power, input, OSD and manufacturer codes (0xE0–0xFF) can only be written after a confirmation in the VCP window. In the CLI they need `--force`.

## USB channel (input switching)

If the monitor is also connected to the PC with a USB cable, MonCtl uses LG's **"HID I2C"** bridge (`VID_043E&PID_9A39`, vendor usage page 0xFF00).
It carries the same DDC/CI commands, but over USB. Its main advantage is that it can also send LG-specific commands (source address 0x50), including **input switching** (VCP 0xF4). Windows cannot send these over the video cable.

### Using it

- The panel and the tray menu have an input section, and you can bind hotkeys with `hotkey.input.<name>=...`.
- Inputs are defined in `settings.ini`, e.g. `input.HDMI 1=90`. Known values are D0=DP1, D1=DP2, D2=USB-C, 90=HDMI1 and 91=HDMI2.

### Tested on the 32GX850A

- Reading values, reading the capabilities string and setting brightness all work.
- The bridge sometimes returns corrupted replies, so every reply is verified by its checksum and retried if needed.
- `D0` is DisplayPort. Selecting the input that is already active blanks the screen for a moment while the monitor resyncs.
- The monitor does not allow reads with source 0x50, so the current input cannot be queried. VCP 0x60 always returns 0 as well.
- The second USB interface (a COM port) is most likely for firmware updates. MonCtl does not touch it.

### Credits

The protocol was reverse-engineered by others:
- [shinyquagsire23 gist](https://gist.github.com/shinyquagsire23/f6b2adef253c6c3ab557a4852bf3abad)
- [Jaynik-S/LG-Monitor-Input-Switch](https://github.com/Jaynik-S/LG-Monitor-Input-Switch)
- [cmorche/luxpane](https://github.com/cmorche/luxpane)

### Monitor capabilities (read over USB)

```
vcp(02 04 05 08 10 12 14(05 08 0B) 16 18 1A 52 60(11 12 0F 10) AC AE B2 B6 C0 C6 C8 C9 D6(01 04) DF 62 8D
    F4 F5(01 02 03 04) F6(00 01 02) 4D 4E 4F 15(01 06 11 13 14 15 18 19 20 22 23 24 28 29 32 48)
    F7(00 01 02 03) F8(00 01) F9 E4 E5 E6 E7 E8 E9 EA EB EF FA(00 01) FD(00 01) FE(00 01 02) FF)
```

`15(...)` are LG picture modes. Which number maps to which mode has not been worked out yet.

## Troubleshooting

- **DDC/CI** must be enabled in the monitor's OSD menu.
- Close or uninstall the LG app. Two programs talking on the same DDC channel get in each other's way.
- LG monitors also reply to codes they don't actually support, so `dump` will list some junk.

## License

[MIT](LICENSE). Free to use, modify and distribute. It is provided as is, without warranty: you control your monitor at your own risk.
