# DenonTray

Windows system-tray volume control for Denon and Marantz AV receivers, styled
after the built-in Windows volume flyout.

![DenonTray flyout above the Windows taskbar](Sample.png)

> DenonTray is an independent hobby project, not affiliated with, endorsed by,
> or supported by Denon, Marantz, or their parent companies (Masimo / Sound
> United / D&M Holdings). "Denon" and "Marantz" are trademarks of their
> respective owners, used here only to describe compatibility.

## Quick start (no compiling required)

1. Download `DenonTray-vX.Y.Z-win-x64.zip` from the
   [latest release](https://github.com/alamone/DenonTray/releases/latest).
2. Extract `DenonTray.exe` anywhere you like and run it. There is no installer
   and nothing else to install — the exe is fully self-contained.
3. If Windows SmartScreen shows *"Windows protected your PC"*, click
   **More info → Run anyway**. The warning appears because the binary is
   unsigned (code-signing certificates cost money), not because anything is
   wrong; you can also build from source below if you prefer.
4. A volume number appears in the system tray (check the hidden-icons **^**
   overflow and drag it onto the taskbar). On first run the app scans the
   network and connects to your receiver automatically, or shows a picker if
   it finds more than one.
5. That's it: scroll over the icon to change volume, left-click for the
   slider, right-click for mute, receiver selection, the volume limiter, and
   "Start with Windows".

## Features

- **Tray icon shows the current volume** (absolute scale; orange with a strikethrough when muted, gray `--` when the receiver is unreachable).
- **Scroll the mouse wheel over the tray icon** to nudge volume up/down in 0.5 dB steps.
- **Left-click the icon** for a flyout with a vertical slider, dB readout, and mute button. Scroll anywhere over the flyout also adjusts volume. `Esc` or clicking away closes it.
- **Right-click menu**: Mute, Volume Limiter, Select Receiver, Open Web UI, Start with Windows (HKCU Run key), Exit.
- **Auto-discovery**: on first run the app finds receivers via SSDP/UPnP. One receiver → connects automatically; several (or none) → a picker dialog with rescan and manual host entry. The choice is cached in the config, so later startups skip scanning entirely.
- **Follows IP changes**: the receiver's stable UPnP UDN is cached; if the saved address is unreachable for ~20 s, the app rescans (at most once a minute) and silently reconnects to the same device at its new address.
- **Volume limiter** (default **on**, capped at 75 ≈ −5 dB): volume requests above the cap are clamped and a notification appears. Click the notification (or right-click → Volume Limiter) to raise the cap or disable it — disabling requires accepting a you-blew-your-own-speakers disclaimer.
- **Live sync**: a single persistent telnet connection (port 23) carries commands *and* the receiver's unsolicited `MV`/`MU` events, so changes made from the remote, phone app, or front panel show up immediately — no polling. Reconnects automatically every 3 s if the receiver drops.

Note: Denon receivers accept only **one** telnet client at a time (some newer
models allow more). While DenonTray is running, other telnet-based control apps
may not be able to connect (the HTTP interface and phone apps still work).

## Compatible receivers

There is no single official compatibility list — Denon publishes its "AVR control
protocol" documents per model series — but the telnet protocol this app uses has
been stable across essentially every **network-capable Denon or Marantz receiver
since ~2010**: the AVR-x3xx/x8xx BridgeCo generation (AVR-3310 and later), the
entire AVR-X line (X1000 through X8500, including the HEOS era), and Marantz
SR/NR/AV/Cinema models with network control.

Reference points:

- Denon's official protocol PDF for the AVR-1713/1613 generation:
  [AVR control protocol v8.6.0](https://assets.denon.com/documentmaster/uk/avr1713_avr1613_protocol_v860.pdf) —
  the same `MV`/`MU` command set this app uses.
- The [openHAB Denon/Marantz binding](https://www.openhab.org/addons/bindings/denonmarantz/)
  and the [`denonavr` Python library](https://github.com/ol-iver/denonavr)
  (used by Home Assistant) target the same protocol; their tested-model lists
  span Marantz SR5008 and Denon AVR-3808 through AVR-X4800H.

Requirements: the receiver must be on the LAN with **Network Control enabled**
(Setup → Network → Network Control → Always On, on most models). Auto-discovery
additionally relies on the receiver's UPnP advertisement; if discovery comes up
empty, enter the receiver's hostname or IP manually.

## Build & run

```
dotnet build -c Release
bin\Release\net8.0-windows\DenonTray.exe
```

Requires .NET 8 SDK; the app targets `net8.0-windows` (WinForms).

## Configuration

`%APPDATA%\DenonTray\config.json`, created on first run and safe to hand-edit:

```json
{
  "host": "192.168.1.167",
  "name": "Denon AVR-X4800H",
  "udn": "uuid:...",
  "volumeLimit": 75,
  "limiterEnabled": true
}
```

Only `host` matters for connecting; `name`/`udn` come from discovery (`udn` is what
lets the app re-find the receiver after a DHCP address change). Delete the file to
re-trigger first-run discovery.

## How it talks to the receiver

Denon control protocol over telnet, port 23:

| Command | Meaning |
|---|---|
| `MV?` / `MU?` | query volume / mute |
| `MVUP` / `MVDOWN` | volume ±0.5 dB |
| `MV605` | set volume 60.5 (3 digits = half steps) |
| `MUON` / `MUOFF` | mute on/off |

Responses/events: `MV60`, `MVMAX 90`, `MUON`, `MUOFF`. Absolute display value − 80 = dB.

Discovery is SSDP: an `ssdp:all` M-SEARCH multicast from **every** local IPv4
interface (a default-route socket often picks a VPN/virtual adapter on multi-homed
machines, and the X4800H ignores targeted ST searches), then each responder's
device-description XML is fetched and filtered on manufacturer Denon/Marantz.

## License

[PolyForm Noncommercial 1.0.0](LICENSE) — free to use, modify, and share for any
noncommercial purpose. The copyright notice must stay with copies, and commercial
use is not permitted.
