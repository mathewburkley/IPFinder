# IP Finder

A free, single-file Windows tool for low-voltage and security technicians that finds the IP address of a
camera, access panel or controller plugged into the laptop — **without changing the
laptop's network settings**. It works on any IP range.

## Tracing a camera cable

When it's OK to take the camera offline, unplug it and connect the building cable
to your laptop. Choose **Switch** and **Find switch**. Allow about two minutes
for an LLDP or CDP announcement. Check **More details** for the full information.
An intermediate switch can hide announcements or pass along an upstream port.
**Switch unidentified** means no usable announcement arrived.

**Try blinking port** sends short bursts of local multicast traffic for up to
five minutes without changing network settings. It needs a local IPv4 or IPv6
link-local address. Watch for a repeating flash and pause. Other ports may
flash too. Stop blinking and reconnect the camera when you're finished.

## What it does

- Listens to the device's own network chatter with Windows' built-in packet monitor
  (`pktmon`): ARP announcements, DHCP requests, ONVIF, mDNS, UPnP and LLDP.
- Sends discovery probes (ONVIF / UPnP / mDNS) and checks common factory-default
  addresses (Hikvision, Dahua, Axis, Mercury, etc.) by raw ARP.
- Shows each device with its IP, manufacturer (from its MAC), model name, and the
  gateway it's looking for.
- **Connect** gives the laptop a temporary free address next to the device and opens its
  web page, then restores the laptop's original settings on exit.
- **Default login** panel shows the common default username/password for the detected
  maker, from an editable list (see below).

## Download

Get the newest **IPFinder.exe** from
[Releases → Latest](https://github.com/mathewburkley/IPFinder/releases/latest), then
right-click it → **Run as administrator**. It's one file; nothing to install.
See [CHANGELOG.md](CHANGELOG.md) for what changed in each version.

## Requirements

- Windows 10 version 2004 or newer, or Windows 11 (older Windows: factory-default check only).
- Administrator rights (needed to capture packets and set a temporary IP).

## Build

**VS Code:** install the [.NET SDK](https://dotnet.microsoft.com/download), open this folder, then in the terminal run:

    dotnet build -c Release

The .exe lands in `bin\Release\net48\IPFinder.exe`.

**Visual Studio 2022** (Community is free, ".NET desktop development" workload): open
`IPFinder.csproj` and press **Build**.

## Project layout

| File          | What's in it                                                            |
|---------------|-------------------------------------------------------------------------|
| `Program.cs`  | Startup: admin check, single-instance, launches the window.             |
| `Core.cs`     | The engine: packet capture & parsing, ARP, device table, network config, default-logins. No UI. |
| `UI.cs`       | The interface: all the custom-drawn controls and the main window.       |
| `app.ico`     | Taskbar / window icon.                                                  |
| `oui.gz`      | Compressed MAC-prefix → manufacturer table, embedded in the .exe.       |

Colours and fonts are all defined in the `Theme` section at the top of `UI.cs` — change
the look there first.

## Default logins

The app writes an editable list to `C:\ProgramData\IPFinder\default-logins.txt` on first
run and reads from it. Edit that file to correct or add devices; the format is one line
per device: `match-keyword | vendor | username | password | note`. These are **common
defaults only** — verify them, and note that many newer devices force you to set a
password on first login.

## Status

Tested on a real Windows laptop with Axis cameras. Other makers haven't been tried on real
hardware yet. The .exe is not code-signed, so Windows SmartScreen may warn on first run
(click **More info** → **Run anyway**).

## Handy flags

- `IPFinder.exe --demo` — fake devices, no admin needed. Good for training/screenshots.
- `IPFinder.exe --parse <capture.pcapng>` — parse a saved capture and print what it finds (dev/test).
