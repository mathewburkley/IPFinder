# Review notes

This file is context for anyone (human or AI) reviewing or changing IP Finder. Please read
it before making changes.

## What this is

A Windows field tool for low-voltage and security technicians. It discovers the
IP address of a device (IP camera, Mercury/HID access panel, controller) plugged into the
tech's laptop, so the tech doesn't need Wireshark or command-prompt skills. See `README.md`
for the feature list and build steps.

## Architecture in one paragraph

`Core.cs` is pure logic with no UI: it runs `pktmon` in short capture cycles, converts the
capture to pcapng, and parses Ethernet/ARP/IPv4/UDP frames (`Analyzer`) to learn each
device's MAC, IP(s), DHCP state, names and the gateway it seeks. A `DeviceTable` holds the
results keyed by MAC. `Scanner` drives capture + discovery probes (ONVIF, UPnP, mDNS, and
Hikvision SADP / Dahua DHDiscover, whose replies carry the device's own mask and gateway) + a
one-time ARP sweep of factory-default ranges (on Wi-Fi, the laptop's own subnet instead). `Identify` asks a device the laptop can reach
directly (same range, e.g. after Connect) for its model: ONVIF, UPnP description, Axis's open
device-info page, SNMP sysDescr, web page title. All read-only, no passwords. `NetConfig` saves/sets/restores the laptop's IP via `netsh` for the
Connect feature. `Creds` holds the default-login list. The main window in `UI.cs` polls
`DeviceTable` on a timer. `DeviceGrid.cs` filters and sorts a snapshot, keeping the selection
by device key. `DeviceDetails.cs` shows the selected device. `SwitchView.cs` handles switch
tracing and port blinking. Both tabs share one adapter selector and Restore button.

## Constraints for changes

- **Language/stack:** C# on .NET Framework 4.8, WinForms, no third-party NuGet packages.
  Keep it dependency-free so the single .exe keeps running with nothing installed.
- **No admin-only assumptions in the UI thread** beyond what's already there; keep the
  packet work on background threads (it already is).
- **Always restore the laptop's network settings.** `NetConfig.Restore()` must run on exit
  and on crash. Don't add a code path that changes the NIC without saving the originals first.
- Keep colours/fonts in the `Theme` section of `UI.cs`.

## Good things to review / where bugs would hurt most

1. **Packet parsing** (`Analyzer` in `Core.cs`) — offsets and bounds checks. A malformed
   frame must never throw past the per-frame try/catch. Test with `--parse` against real
   captures.
2. **Router traffic filtering** — forwarded unicast and multicast can carry a remote IP and
   the router's MAC. Keep ARP, broadcasts, link-local multicast and device discovery replies
   working across different subnets.
3. **`NetConfig`** — the save/restore logic, and that Connect never sets a gateway (so the
   tech's Wi-Fi internet keeps working). This is the riskiest part for the user's laptop.
4. **ARP sweep** — keep Ethernet checks off other active adapters and their gateways.
   Remove all temporary Ethernet routes afterward. An explicitly selected Wi-Fi scan includes
   the local gateway like any other host on that subnet and adds no routes.
5. **Credential handling** — `Creds` only *shows/copies* defaults; it must never auto-type
   credentials into a device. Keep it that way.

## Known limitations (not bugs)

- The redesigned window still needs a bench test on real hardware.
- A static-IP device that never sends traffic and isn't on a factory-default address stays
  invisible until power-cycled.
- Connect uses 255.255.255.0 on the laptop unless the device reported its own mask (Hikvision/Dahua
  discovery). It opens `http://` unless port 80 is closed and 443 is open.
- IPv6 is not shown.
- The .exe is not code-signed.

## How to verify a change

- `IPFinder.exe --parse <capture.pcapng>` prints the parsed device list — use saved
  captures as regression tests.
- `IPFinder.exe --demo` runs the full UI with fake devices and needs no admin rights.
- A real check still needs a camera and an access panel on a bench.

## Offline address check

After a Release build, run the offline tests in Windows PowerShell. They replay the sample
capture and check the ten-second timer, network settings, duplicate IPs and export selection.
They use made-up devices and never apply network settings or send packets.

    powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\tests\Regression.ps1

The execution policy applies only to this PowerShell process.

To see the original capture results separately, replay the frames with the sample laptop's MAC.

    .\bin\Release\net48\IPFinder.exe --parse .\tests\address-selection.pcap 02:00:00:00:00:02 | Out-String

Expect 18 frames and four devices. The capture uses made-up addresses.

| Device | Main IP | Other IPs | What to check |
| --- | --- | --- | --- |
| Router | 192.0.2.1 | None | Forwarded replies before and after ARP are ignored. |
| Camera | 198.51.100.64 | 198.51.100.65 | Reversing the ONVIF address list keeps the same main IP. |
| mDNS responder | 198.51.100.20 | None | An address record for a different host is ignored. |
| Device changing IP | 198.51.100.81 | 198.51.100.80 | An ARP announcement wins over later traffic from the old IP. |

The file reader has no live adapter mask, so it skips ordinary unicast as address evidence.
On a bench, also check a same-subnet reply and a camera on a different subnet.

The main IP follows an announcement immediately. When the laptop sees traffic from a new
address, the table checks again after ten seconds of silence from the old address. An advertised
alias alone doesn't qualify. On a bench, change a camera's IP while scanning. Check that the old
IP moves to Other IPs and its mask and gateway disappear until the camera reports fresh settings.

## Redesign checks

- In demo mode, open **Device Discovery** and press **Discover Devices**. The first device should
  stay selected as seven more arrive. The two Dahua cameras at 192.168.1.108 should both show
  **Duplicate IP** in red.
  Pick the device waiting for DHCP. **Copy IP address** and **Connect & open web interface** should be disabled.
- Sort by IP, resize columns and filter by a partial MAC. Check that Connect always targets the
  highlighted device. Clear the search and check that the previous selection returns.
- Click **Dark** or **Light**. The theme, button label and icon should change immediately with no menu.
  Restart to check the saved choice, then click again on the other tab to switch back.
- Open **More → About IP Finder** in each theme. Check the version and release notes, then
  close with **OK** or **Esc**. Compare the window and taskbar icons with the file in Explorer.
- Try a maximized window and a small window. Check login notes, copy buttons, long model names
  and the status bar.
- Simulate Connect, stop scanning and switch tabs. Both tabs should show the temporary local IP,
  **Network settings modified** in amber and **Restore**. Click **Restore** and check that the original
  local IP returns. Also close during Connect and verify the app finishes restoring before it exits.
- In **Port Locator**, click **Find Switch** and cancel the search, then find the simulated switch.
  Check the switch name and port, expand its details and copy the result. Start the blink timer.
  The app should ask you to stop blinking before switching tabs.
- On a bench, check a direct connection and a switch with several devices. Compare the adapter's
  original addresses, DHCP mode and gateways before and after Restore and a normal exit.
  Check unplugging and reconnecting the adapter and tracing a real managed switch.

## 2.6 checks

- In demo mode, the two Dahua cameras at 192.168.1.108 show **Duplicate IP** in red. Select one: the
  details name the other MAC and the Connect hint warns about it. Switch Light/Dark: the red follows.
- Run a copy built with an older `Version` while online: **Version X available** appears at the top
  and opens the releases page. Offline, nothing appears and nothing slows down.
- On a bench, Connect to a camera with HTTP turned off: the browser opens `https://`. A camera that
  serves both should still open `http://`.
- On a bench, set a Hikvision or Dahua camera to a /26 (255.255.255.192) and Connect: the laptop
  gets an address inside that range with the same mask. Check Restore afterwards as usual.

## 2.7 checks (export)

- In demo mode, tick two of the eight rows. **Export** reads "Export 2 devices" and the heading box stays empty.
  Sort by IP: the ticks stay on the same devices. Press **Space** on a row to tick or untick it.
- Click the heading box. It and every row shown should be ticked. Click again to clear them and check that **Export** returns beside Search.
- Tick one device and filter down to just that row. The heading should be ticked. Clear the filter and the heading should be empty again.
- Search so a ticked device is hidden, then export: the hidden ticked device is still in the list.
- **Export → Copy to clipboard**, paste into Excel: one row per ticked device, in IP order.
- **Save as CSV file** and open it in Excel. **Save as text file** and open it in Notepad: the columns
  line up and empty values show "-".
- **Scan again** clears every tick.

## 2.10 checks (bench)

The offline tests can't change a real adapter, so check these by hand before relying on Connect.

- Put a device on 192.168.1.x. Scan, then Connect within the first ten seconds. The page should still
  load a minute later. The log should show "sweep paused" before the address change, then "sweep done".
- Connect, then set the adapter back to DHCP in Windows. Restore should succeed and its button disappear.
- Connect, then shut down Windows with IP Finder open. After the restart, the adapter should have its
  original settings before IP Finder is opened again.
- Give a device the same IP as the laptop's Wi-Fi. It should show **Duplicate IP** with Connect
  disabled. Turn Wi-Fi off: the warning clears within a few seconds.

## 2.22 checks (camera tracking and failed connections)

- Start an Ethernet scan on a link-local address, then let DHCP or Connect change it.
  Change the camera's IP within the new subnet. Check that one row follows the camera.
- On a test switch with proxy ARP, check that a camera replying before the router announces
  itself keeps its own name and IP. Repeat with two cameras of the same model.
- On an isolated bench, compare the Ethernet settings before and after a Connect that fails
  because Windows prefers another adapter. Repeat after a successful Connect to a different
  camera. The failed attempt should leave the first connection usable. Restore should still
  return the laptop to its original settings. Check both DHCP and static configurations.
- With Wi-Fi selected, remove an overlapping test network while scanning. Model lookup
  should resume without a new scan. Repeat with a virtual adapter.
- Slowly drag the device scrollbar down and back to the starting point, then to the bottom.
  Check that the starting row stays the same and the last row is fully visible.

## 2.21 checks (adapter and Wi-Fi safety)

- Unplug the selected USB adapter before pressing Discover Devices. Check that discovery waits
  for you to reconnect it or choose another port.
- On two isolated networks with the same IP range, switch Wi-Fi networks during a scan and again
  after Stop. The old results and ticks should clear. Scan again and check that only the new site appears.
- Connect Ethernet and Wi-Fi to separate test networks using the same range. With Wi-Fi selected,
  check that Connect is disabled and no model lookup runs for the overlapping addresses.
- On a laptop with a Hyper-V external switch for each of Wi-Fi and Ethernet, confirm that only the
  wireless switch appears as Wi-Fi. Repeat with a Wi-Fi address and mask but no default gateway.
- Change the IP of a camera that answers ONVIF. Look for one row after ten quiet seconds, with the
  old address under Other IPs. Also check two cameras of the same model and a router using proxy ARP.
- Compare the laptop's IP configuration before and after a Wi-Fi scan, Connect and exit.

## 2.20 checks (scrollbars)

`ScrollStrip` in `UI.cs` draws our scrollbar on top of the Windows one, which still does the measuring.

- In the device list, device details, switch details and About window: drag the bar, click above and below
  it, and use the mouse wheel over the bar and over the content. The last row should be reachable.
- Resize the window and switch **Dark** / **Light** while a bar is showing. No Windows bar should show beside it.

## 2.19 checks (scrollbars and icon)

- In demo mode, make the window short enough that the device list and details both scroll. Click **Dark** or
  **Light**: every scrollbar should change with the window. Check **About IP Finder** in both modes too.
- Check that the **Port Locator** icon is sharp at 100%, 125% and 150% Windows scaling.

## 2.18 checks (Wi-Fi shared by Hyper-V)

- On a laptop with a Hyper-V external switch on its Wi-Fi card, join a network. **Wi-Fi (Hyper-V)** should be
  in the adapter list once, with no other vEthernet adapters. Scan, then Connect: `ipconfig /all` shouldn't change.
- On a laptop where Hyper-V hasn't taken the Wi-Fi card, the normal **Wi-Fi** entry should be listed.
- Not handled yet: an Ethernet port taken over by Hyper-V is still left out of the list.

## 2.17 checks (Wi-Fi)

- In demo mode, Ethernet is selected at start. Choose **Wi-Fi** and scan: the status bar says **Wi-Fi connected**.
  Connect works for the 192.168.1.x cameras and is disabled for 10.20.30.45 with a hint to use a cable.
  **Port Locator** disables both buttons and asks for a cable.
- On a real Wi-Fi network with a known camera, scan and compare the list with the router's. Check the log for
  "sweep done" and whether the capture cycles contain frames. We haven't confirmed that `pktmon` gives
  usable frames on Wi-Fi, so the scan relies on ARP and discovery replies.
- Compare `ipconfig /all` before and after Connect on Wi-Fi. Nothing should change.
- Start IP Finder with Wi-Fi on and no Ethernet adapter, then plug in a USB one. It should be selected.

## 2.11 checks (bench, not over a remote session)

Blink port light restarts the real adapter, so only a bench test can prove it. Write down the adapter's
settings (`ipconfig /all`) first and compare them after each check.

- On a UniFi and a Cisco switch, check that the right port's light goes off and on. Allow for
  adapter restart time and a five-second wait after the link returns before each repeat. On
  Cisco, `show interfaces status err-disabled` stays empty afterwards.
- Press **Stop blinking**, then try closing the window with **X** during a blink. The adapter is on both times.
- Click **X** twice while the light is off. The window should finish stopping before it closes.
  Reopen IP Finder and check that the adapter is available and no backup still needs restoring.
- End IP Finder in Task Manager while the light is off. The adapter should come back by itself. Reopen
  IP Finder: it should say the network settings were restored.
- Save any open work, then hold the power button to cut the laptop off while the light is off. The adapter
  should be on after it starts again. Reopen IP Finder and check the settings.
- Shut down normally during a blink. After Windows starts, check the adapter and the saved IP settings.
- Repeat with a static IP, a second IP and a USB Ethernet adapter.

For a quick fallback, close the test build with its **X** and allow restoration to finish before
running the [2.0 release](https://github.com/mathewburkley/IPFinder/releases/tag/v2.0).
