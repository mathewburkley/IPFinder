# IP Finder

A free, single-file Windows tool for low-voltage and security technicians. Find the IP address of a
camera, access panel or controller connected to your laptop or on a Wi-Fi network, or trace the switch port at the other
end of a cable. Discovery leaves the laptop's IP address alone.

## Device Discovery

1. Plug into a device or switch. A directly connected PoE device needs power from an injector.
   To search a Wi-Fi network instead, join it in Windows first.
2. Choose your Ethernet or Wi-Fi adapter and press **Discover Devices**.
   Press **Stop** to finish early. **Scan again** starts a fresh list.
3. Pick a row. **Device Details** shows its IP addresses, manufacturer, model, discovery methods
   and any available default login. Click a column heading to sort, drag its edge to resize, or
   right-click a row to copy a value.
   Tick the box beside each device you want to export. **Space** ticks the highlighted row and the box
   in the heading ticks every row shown. **Export** beside the search box copies the ticked devices to the
   clipboard, or saves them as a CSV file for Excel or a lined-up text file for Notepad. With nothing
   ticked, it exports every device. The list has IP, MAC, maker, model, subnet mask, gateway, other
   IPs and status. A tick only chooses what to export. Connect and the details use the highlighted row.
   If you ticked a row before its MAC appeared and another device later claims that IP, **Review ticks**
   appears. Check the MAC addresses and tick the devices you want before exporting.
4. Press **Ctrl+F** to search by IP, manufacturer, model or MAC. **Esc** in the search box clears it.
   If the search hides your selection, pick a visible row before connecting.
5. **Copy IP address** puts the address on the clipboard. **Connect & open web interface** may
   temporarily put your laptop on the device's subnet. The bottom bar shows the selected adapter's
   connection and local IP. If you see **Network settings modified**, select **Restore**
   on either tab or close IP Finder with the **X** to restore the saved settings.
   If Connect fails after changing Ethernet, IP Finder tries to undo just that attempt. If a
   previous connection was working, **Restore** still takes you back to the original settings.

### Searching over Wi-Fi

- IP Finder never picks Wi-Fi by itself. Choose it from the adapter list.
- If your selected adapter disappears, reconnect it or choose another one. Changing Wi-Fi networks
  clears the results, even after you press Stop. Scan again on the new network.
- If Hyper-V shares the laptop's Wi-Fi with virtual machines, **Wi-Fi (Hyper-V)** appears once
  Windows reports a link to the connected radio and an IPv4 address. A gateway isn't required.
- It checks every address on the network your laptop joined. On a network larger than
  255.255.252.0, it checks the 1,022 addresses around your laptop.
- Everything on the network can appear, including phones and laptops.
- Connect never changes Wi-Fi settings. If the device reports its mask, both ends must be on
  each other's subnet. A new device on a factory-default address usually needs a cable.
- If another adapter covers the same device address, IP Finder skips Wi-Fi model lookup and blocks
  Connect. This includes VPNs. If the overlap clears during the scan, model lookup retries automatically.
- Guest networks often stop devices from seeing each other, so the list may be empty. Devices behind
  a Wi-Fi extender can share one MAC address, so some may be missing.

Resize or maximize the window to suit your screen. On narrow windows, manufacturer and MAC
appear on a second line in the same row. Click the **Dark** or **Light** button at the top
to switch modes. The app remembers your choice in `%LocalAppData%\IPFinder\appearance.txt`.

## Switch Port Locator

When it's OK to take the device offline, unplug it and plug the drop into your
laptop. Choose **Port Locator**, select your adapter and click **Find Switch**.
IP Finder listens for LLDP or CDP announcements for about two minutes. **Switch identified**
shows the switch name and connected port when the switch advertises them. **Switch Information**
shows the discovery protocol and any advertised VLAN, management IP and switch MAC address.
Use **More details** to see other information such as the advertised model, or **Copy switch info**
for your notes.

- Automatic identification requires a managed switch with LLDP or CDP turned on.
  **Switch unidentified** means no usable announcement arrived (often an unmanaged switch).
- A small switch between you and the main switch can hide announcements, or the
  result may show that small switch instead.
- IP Finder does not verify PoE delivery, cable wiring or cable integrity.

**Blink port light** can help even on an unmanaged switch. It restarts your laptop's Ethernet
adapter repeatedly for up to one minute, waiting five seconds after the link returns before each
repeat. Watch for the port whose light goes off and comes back on. Anything using that
adapter disconnects while it runs, so don't use it over a remote session on that adapter. Your IP
settings stay the same. The adapter is only ever restarted, never set to disabled, and IP Finder
checks it's back before each repeat and before closing. If it's ever missing, reopen IP Finder or
restart the laptop.

## What it does

- Listens to the device's own network chatter with Windows' built-in packet monitor
  (`pktmon`): ARP announcements, DHCP requests, ONVIF, mDNS, UPnP and LLDP.
- Sends discovery probes (ONVIF / UPnP / mDNS) and checks common factory-default
  addresses (Hikvision, Dahua, Axis, Mercury, etc.) by raw ARP. On Wi-Fi it checks the
  laptop's own network instead.
- A single ARP reply can identify a quiet device. If the same MAC answers for several addresses,
  IP Finder waits for more evidence. A camera can appear by IP alone until its MAC is confirmed.
- Shows **Gateway** when a device reports it. **Looking for** shows a recent address the
  device asked about, including an address it is checking before use. **Duplicate IP** lists
  the other MAC addresses using the same main IP, or says when your laptop is using it.
- Follows a camera to a new IP when it announces the change or after the old IP has been
  quiet for ten seconds and the camera has sent traffic from the new IP.
- Looks up models for up to eight devices at a time. Pressing Stop cancels waiting lookups.
- **Default login** panel shows the common default username/password for the detected
  maker, from an editable list (see below).

## Download

IP Finder checks GitHub when it opens. If a newer version exists, a **Version X available** button
appears at the top; click it to open the download page. Nothing is shown when you are offline.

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
| `UI.cs`       | The main window, appearance, shared buttons, scan and network actions. |
| `DeviceGrid.cs` | The results table, search, sorting, selection and right-click copying. |
| `DeviceDetails.cs` | IP addresses, discovery details and default login for the selected row. |
| `SwitchInfo.cs` | Reads a switch's LLDP / CDP announcement (name, port, VLAN, model).   |
| `SwitchView.cs` | The Port Locator tab, switch details and activity light controls. |
| `app.ico`     | Taskbar / window icon.                                                  |
| `oui.gz`      | Compressed MAC-prefix → manufacturer table, embedded in the .exe.       |

Colours and fonts are all defined in the `Theme` section at the top of `UI.cs` — change
the look there first.

## Default logins

The app writes an editable list to `C:\ProgramData\IPFinder\default-logins.txt` on first
run and reads from it. Edit that file to correct or add devices; the format is one line
per device: `match-keyword | vendor | username | password | note`. A keyword must match a whole
word or number, so `acti` doesn't match Actiontec, but `1502` does match LP1502. These are **common
defaults only** — verify them, and note that many newer devices force you to set a
password on first login.

## Status

Tested on a real Windows laptop with Axis cameras. Other makers haven't been tried on real
hardware yet. The .exe is not code-signed, so Windows SmartScreen may warn on first run
(click **More info** → **Run anyway**).

## Handy flags

- `IPFinder.exe --demo` — eight sample devices (two share an IP) and a simulated switch. Connect, Restore and port blinking are simulated. No admin rights needed.
- `IPFinder.exe --parse <capture.pcapng>` — parse a saved capture and print what it finds (dev/test).
