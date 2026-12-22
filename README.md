# IP Finder

A free, single-file Windows tool for low-voltage and security technicians. Find the IP address of a
camera, access panel or controller connected to your laptop, or trace the switch port at the other
end of a cable. Discovery leaves the laptop's IP address alone.

## Discover devices

1. Plug into a device or switch. A directly connected PoE device needs power from an injector.
2. Choose your wired adapter and press **Find device**. The first result is selected automatically.
   Press **Stop** to finish early. **Scan again** starts a fresh list.
3. Pick a row to see its IP addresses, manufacturer, model, discovery methods and available default
   login. Click a column heading to sort, drag its edge to resize, or right-click a row to copy a value.
   Tick the box beside each device you want to export (**Space** ticks the highlighted row; the box
   in the heading ticks every row shown). **Export** below the table copies the ticked devices to the
   clipboard, or saves them as a CSV file for Excel or a lined-up text file for Notepad. With nothing
   ticked, it exports every device. The list has IP, MAC, maker, model, subnet mask, gateway, other
   IPs and status. A tick only chooses what to export. Connect and the details use the highlighted row.
   If you ticked a row before its MAC appeared and another device later claims that IP, **Review ticks**
   appears. Check the MAC addresses and tick the devices you want before exporting.
4. Press **Ctrl+F** to search by IP, MAC, model or manufacturer. **Esc** in the search box clears it.
   If the search hides your selection, pick a visible row before connecting.
5. **Copy IP** puts the address on the clipboard. **Connect & open web page** may temporarily
   put your laptop on the device's subnet. **Restore** is available on both tabs while settings
   need restoring. Closing IP Finder with the **X** also restores the saved settings.

Resize or maximize the window to suit your screen. On narrow windows, manufacturer and MAC
appear on a second line in the same row. The **Dark** or **Light** menu at the top changes
the appearance. The app remembers your choice in `%LocalAppData%\IPFinder\appearance.txt`.

## Trace switch port

When it's OK to take the device offline, unplug it and plug the drop into your
laptop. Choose **Trace switch port** and **Find switch**. It listens for up to two minutes
for an LLDP or CDP announcement, then shows the switch name and port, plus the
model, VLAN and management IP when the switch shares them. Check **More details**
for the full information, or **Copy switch info** for your notes.

- It only works with managed switches that have LLDP or CDP turned on.
  **Switch unidentified** means no usable announcement arrived (often an unmanaged switch).
- A small switch between you and the main switch can hide announcements, or the
  result may show that small switch instead.
- It is not a cable tester: it doesn't test PoE, cable length or wiring faults.

**Blink port light** restarts your laptop's Ethernet adapter about every ten seconds for up to a
minute. Look for the one port whose light goes fully off, then comes back. Anything using that
adapter disconnects while it runs, so don't use it over a remote session on that adapter. Your IP
settings stay the same. The adapter is only ever restarted, never set to disabled, and IP Finder
checks it's back before each repeat and before closing. If it's ever missing, reopen IP Finder or
restart the laptop.

## What it does

- Listens to the device's own network chatter with Windows' built-in packet monitor
  (`pktmon`): ARP announcements, DHCP requests, ONVIF, mDNS, UPnP and LLDP.
- Sends discovery probes (ONVIF / UPnP / mDNS) and checks common factory-default
  addresses (Hikvision, Dahua, Axis, Mercury, etc.) by raw ARP.
- A single ARP reply can identify a quiet device. If the same MAC answers for several addresses,
  IP Finder waits for the device's own traffic to confirm which address it uses.
- Shows **Gateway** when a device reports it. **Looking for** shows a recent address the
  device asked about, including an address it is checking before use. **Duplicate IP** lists
  the other MAC addresses using the same main IP, or says when your laptop is using it.
- Follows a camera to a new IP when it announces the change or after the old IP has been
  quiet for ten seconds and the camera has sent traffic from the new IP.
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
| `SwitchView.cs` | The Trace switch port tab, switch details and activity light controls. |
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
