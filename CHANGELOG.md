# Changelog

What changed in each version of IP Finder. Newest first.
Download the latest version: https://github.com/mathewburkley/IPFinder/releases/latest

## 2.22 (2026-12-24)

### Fixed
- If a router answers ARP for a camera, IP Finder can separate the camera's IP and model from the router as more replies arrive.
- Camera tracking uses the laptop's current Ethernet subnet after DHCP or Connect changes its address.
- Connect stops if Windows can't check whether a temporary Ethernet address is in use.
- If Connect fails after setting a temporary IP, IP Finder tries to put Ethernet back as it was just before that attempt. If it can't confirm the settings, it keeps the backup and asks you to press Restore.
- Connect rechecks the selected device even when its MAC address is still unknown.
- Wi-Fi model lookup and Connect check the latest camera mask. During a scan, skipped lookups retry when an overlapping network disconnects.
- Dragging the device list's scrollbar moves evenly in both directions and shows the whole last row.

## 2.21 (2026-12-24)

### Fixed
- If the selected adapter disappears, IP Finder asks you to reconnect it or choose another one.
- Changing Wi-Fi networks clears the old device list, even when both sites use the same IP range.
- Wi-Fi Connect and model lookup check the device's subnet mask and stop if another adapter also covers its IP.
- IP Finder checks which adapter Windows will use before opening a device's web page.
- Wi-Fi shared through Hyper-V can be identified even on a network without a gateway.
- A camera that changes IP can stay on one row when its discovery replies match, even if packet capture misses the change.
- Wi-Fi Connect in demo mode leaves the simulated Ethernet settings alone.
- Scrolling over the device list's scrollbar moves the same number of rows up and down.

### Changed
- On busy networks IP Finder looks up eight device models at a time. Stop clears the waiting list.

## 2.20 (2026-12-24)

### Changed
- Scrollbars now use IP Finder's own colours in Dark and Light mode, instead of the greys Windows picks.

### Fixed
- The lines between devices are the right colour. They were nearly black in Light mode and invisible in Dark mode.

## 2.19 (2026-12-24)

### Fixed
- Scrollbars now match Dark and Light mode in the device list, device details, switch details and About window. They used to stay white in Dark mode.
- The Port Locator icon is sharp instead of slightly blurry.
- The About window mentions Wi-Fi as well as cable.

## 2.18 (2026-12-24)

### Fixed
- Wi-Fi now appears in the adapter list on laptops where Hyper-V has taken over the Wi-Fi card. It shows as "Wi-Fi (Hyper-V)" once the laptop has joined a network.

## 2.17 (2026-12-24)

### Added
- Device Discovery can search a Wi-Fi network. Join the network in Windows, choose Wi-Fi from the adapter list and press Discover Devices. IP Finder checks every address on that network, up to 1,022 around your laptop on very large ones.
- Ethernet is still chosen for you. IP Finder only uses Wi-Fi when you pick it.
- On Wi-Fi, Connect opens devices on the same range as your laptop and never changes your Wi-Fi settings. For a device on another range, it asks you to plug in with a cable.
- Port Locator still needs a cable, and tells you so if Wi-Fi is selected.

## 2.16 (2026-12-21)

### Changed
- The Select All box stays empty until you tick every device shown. Export still tells you how many devices you've ticked.
- Click Dark or Light once to switch modes. IP Finder remembers your choice the next time you open it.
- The Port Locator tab now shows Lucide's Network icon with three connected nodes.
- The search box and the message for no matches now list IP, manufacturer, model and MAC in the same order as the table.

## 2.15 (2026-12-21)

### Changed
- The tabs are now Device Discovery and Port Locator. Look for the magnifying glass to find devices or the connected nodes to locate a switch port.
- The Port Locator page is titled Switch Port Locator. The instructions on both tabs now use the exact button names, Discover Devices and Find Switch.
- Export and the Light or Dark menu open as before, with the down arrows removed.

## 2.14 (2026-12-21)

### Fixed
- A camera with both a normal IP and a 169.254 address shows the normal IP as its main address again, even if it answers discovery from the 169.254 one.

## 2.13 (2026-12-21)

### Changed
- Discover devices puts the IP address next to the checkbox and Export beside the search box. Tick devices to export a selection, or leave them clear to export the whole list.
- Device details explains how to connect to the web interface and undo a temporary IP change.
- Both tabs show the selected adapter's Ethernet connection and local IP. When IP Finder changes your settings, the status turns amber and Restore appears beside it.
- Trace switch port highlights the switch name and connected port separately. Missing names and ports say "Not advertised". The switch MAC address appears only when the switch shares it.
- The switch instructions explain when automatic identification works and how to use Blink port light even on an unmanaged switch. Each repeat waits five seconds after the link returns.

## 2.12 (2026-12-21)

### Fixed
- Restore keeps a manually entered 169.254 address even when the laptop has other static addresses on the same adapter.
- If Connect times out or Windows changes only some settings, IP Finder keeps the backup for Restore. It waits for the temporary IP to appear before opening the browser.
- Closing during Blink port light waits for the adapter restart and Restore to finish, even if Windows takes more than 40 seconds.
- A router answering ARP for a camera no longer replaces its known address with the camera's IP or triggers a false Duplicate IP warning.
- A camera that announces a 169.254 address stays there when a late packet arrives from its old IP.
- If you tick a device before its MAC appears, Export asks you to review the tick if another device turns up on that IP later.
- Connect stays off if your laptop starts using a device's IP while IP Finder is still waiting for its MAC.

## 2.11 (2026-12-21)

### Changed
- Blink port light now restarts your laptop's Ethernet adapter about every ten seconds for up to a minute, so the light on your switch port should go fully off and back on. The old version only sent a little traffic, which looked like normal activity. It warns you first, because anything using that adapter disconnects while it runs.

### Fixed
- Restore puts back a 169.254 address that you typed in yourself, instead of switching the adapter to DHCP.

## 2.10 (2026-12-21)

### Fixed
- IP Finder only accepts plain IP addresses from devices. Before, a rogue device could add extra text to its IP, and Connect would pass that text to Windows.
- A router that answers for other devices' addresses no longer collects fake IPs during a scan.
- A device using the same IP as your laptop (often its Wi-Fi) now appears as Duplicate IP instead of being hidden. Connect stays off until you clear the conflict.
- A device's main IP no longer changes by itself after the scan stops.
- Default logins match whole words, so an Actiontec router no longer shows the ACTi login and Shenzhen Mercury no longer shows the Mercury Security login. If you added your own keywords, check that they are whole words or numbers.
- Connect and Restore wait up to a few seconds for the default address check to pause, so its cleanup can't cut the laptop off from the device.
- Restore no longer gets stuck on Restore needed when the adapter is already back on DHCP.
- Closing IP Finder or shutting down Windows restores your network settings before anything else.
- Trace switch port reports a capture problem when it can't hear your adapter, instead of saying Switch unidentified.
- Discovery probes stay on the local network, so cameras behind a router don't show up on the router's row.

## 2.9 (2026-12-20)

### Fixed
- Connect no longer changes your laptop's IP when connecting to a link-local (169.254.x.x) device if your Ethernet port already has a link-local address.
- Connect now warns when the temporary address overlaps another active adapter (such as Wi-Fi), avoids that adapter's gateway, and cleans up its backup if Windows rejects the address change.
- Stopping a scan or closing IP Finder now stops packet capture and ARP sweeps cleanly so temporary routes are always removed before exit.
- Fallback packet capture filters strictly to the selected Ethernet adapter so Wi-Fi traffic doesn't mix into Discover devices and multi-layer adapters don't break Trace switch port.
- IP Finder now follows a device that announces a fallback to a link-local address, ignores late ARP packets from a device's previous IP after a change, and ignores forwarded Hikvision/Dahua multicast replies so they can't overwrite a router.
- Model lookup now tries HTTPS for HTTPS-only cameras and only queries the device's current main IP.
- Edits to default-logins.txt take effect right away without restarting, custom entries placed after Bosch now match non-camera Bosch panels, and having Demo mode open no longer blocks launching the real IP Finder.
- Scan timers and the ten-second IP change timer no longer stall if Windows adjusts the system clock.

## 2.8 (2026-12-20)

### Fixed
- IP Finder can follow a camera after just one packet from its new IP once the old IP has been quiet for ten seconds.
- Forwarded multicast traffic no longer replaces the router's address with a remote IP.
- A device checking whether an address is free now shows it under Looking for without triggering a false Duplicate IP warning.
- When a device changes IP, Connect and Export stop using its old subnet mask and gateway.
- Connect can find a free laptop address beyond the nearest few addresses on small subnets. It avoids gateways reported by other devices too.
- If a ticked IP turns out to belong to multiple devices, Export shows Review ticks so you can choose the right one.
- Tabs and line breaks in device names stay within one field in clipboard, CSV and text exports.

### Changed
- Checking for duplicate IPs is faster on switches with many devices.

## 2.7 (2026-12-20)

### Added
- Each device in the table has a tick box. Tick the ones you need, or use the box in the heading to tick them all. Space ticks the highlighted row.
- The new Export button below the table copies the ticked devices to the clipboard, or saves them as a CSV file (Excel) or a lined-up text file (Notepad). With nothing ticked it exports every device.
- Exports now include each device's subnet mask and gateway when the device reports them.

### Changed
- Copy device list and Save device list as CSV moved from the ••• menu to the Export button.

## 2.6 (2026-12-20)

### Added
- Two devices using the same IP now show Duplicate IP in red, and the details panel names the other device's MAC.
- ••• → Copy device list puts every device (IP, MAC, maker, model) on the clipboard, ready to paste into Excel or a service ticket. Save device list as CSV… saves it as a file.
- When a newer version is on GitHub, a Version X available button appears at the top. Click it to download.

### Changed
- Connect opens the device's page with https:// when the device only serves HTTPS.
- When a Hikvision or Dahua camera reports its own subnet mask, Connect puts your laptop on exactly that range instead of always using 255.255.255.0.

## 2.5 (2026-12-20)

### Fixed
- When you change a device's IP during a scan, IP Finder now shows the new IP within about 10 seconds, even if the device doesn't announce the change.

## 2.4 (2026-12-20)

### Fixed
- Internet replies no longer fill a router's IP list with remote addresses.
- A camera's main IP stays steady when it lists its addresses in a different order. IP Finder still follows a new address the device announces.

## 2.3 (2026-12-19)

### Changed
- The file, taskbar and app window share a new teal target icon.
- About IP Finder now follows your Dark or Light setting.

## 2.2 (2026-12-19)

### Fixed
- Choosing Light or Dark now applies the theme without crashing IP Finder. The same fix covers the adapter menu, More options and right-click copying.

## 2.1 (2026-12-19)

### Added
- Search by IP, MAC, model or manufacturer. Sort and resize columns or right-click a result to copy a value.
- Choose dark or light mode. IP Finder remembers your choice.

### Changed
- Resize or maximize the window. Discover devices keeps the list beside the selected device, its IP and any default login.
- Trace switch port puts the port number first and shows the switch announcement alongside it.
- The bottom bar shows link speed, laptop IP and a Restore button whenever network settings need restoring.
- Demo mode now shows seven sample devices.

## 2.0 (2026-12-13)

IP Finder now does two jobs: find a device's IP address (Device tab) and find which switch port a drop lands on (Switch tab).

### Changed
- The Switch tab now shows numbered steps before you start, like the Device tab, plus a short note on what it can and can't do (managed switches only; no PoE or cable testing).

## 1.9 (2026-12-13)

### Fixed
- Find switch no longer stops straight away with "Couldn't listen on this adapter" on some laptops.
- Find switch is less likely to miss a Cisco switch: it now listens for the full two minutes with fewer breaks.

## 1.8 (2026-12-13)

### Added
- Use the Switch tab to find the switch name and full port number when the switch shares them. Open More details or copy the result for your notes.
- See link speed and tell a disconnected cable from a switch that hasn't shared its identity.
- Try blinking the activity light for up to five minutes, even on an unidentified switch. Some switches won't show the pattern and other ports may flash too.

### Changed
- Device and Switch tabs replace the progress strip. IP Finder still opens on Device.

## 1.7 (2026-11-30)

### Changed
- Updated the download links.

## 1.6 (2026-11-30)

### Fixed
- Bosch alarm panels (e.g. B-series) no longer show the Bosch camera login. The camera login only appears
  once the device answers as a camera (ONVIF). Bosch panels show "Bosch" with no default login.

## 1.5 (2026-11-30)

### Fixed
- Mercury boards no longer show a name like "MAC000FE50E07E2 [08:00:3e:26:0a:5b]". Factory hostnames made of
  a word plus the MAC (e.g. "axis-b8a44f6708cb") are now always hidden, because the card already shows the MAC.

### Changed
- Mercury default login now shows admin / password, with a note that it only works while DIP switch 1 is ON
  (log in within about 5 minutes). Laptops that already have the logins file get the new Mercury line too,
  unless you edited that line yourself.

## 1.4 (2026-11-29)

### Fixed
- Model lookup only reads description pages on the device's own IP and skips redirected pages.
- Gateway shows the gateway reported by the device. Looking for shows its latest ARP target when no gateway was reported.
- A failed model lookup can try again after Connect or when the device announces a new description URL.

## 1.3 (2026-11-29)

### Fixed
- Axis model names no longer include the MAC and stream label (e.g. "AXIS P3265-LVE - B8A44F6708CB H.264 1"
  now shows as "AXIS P3265-LVE").

### Changed
- "Looking for" is back to "Gateway": the address the device keeps asking for is shown as its gateway,
  unless the device reports its gateway itself (Hikvision/Dahua).

## 1.2 (2026-11-29)

### Added
- Model names asked straight from the device once the laptop can reach it (after Connect, or
  when it's already on the same range): ONVIF, UPnP, Axis's device-info page, SNMP, and the web page title.
- Subnet mask (e.g. 255.255.255.0) and gateway for Hikvision and Dahua devices, as set on the
  device itself. Works even when the laptop is on a different range.

### Changed
- Hostnames like "axis-b8a44f6708cb" (maker + MAC) are hidden when a real model name is known.
- The guessed "Gateway" tag is now "Looking for": it shows an address the device asked for,
  which isn't always its gateway. "Gateway" only appears when the device reports it.

## 1.1 (2026-11-29)

### Added
- Help → About shows the version number and what's new in it.
- Each version is published on GitHub's Releases page, with the newest marked "Latest".

### Fixed
- Device names no longer include the camera's UPnP software text (e.g. "Linux/5.15… Portable SDK").
- Each model name is shown once, without a serial number tacked on the end.
- The laptop's own temporary address from Connect is no longer shown as "Looking for".
- A tall device card no longer covers the Restore banner: the window grows to fit.
- Network settings are backed up per adapter, so an unplugged USB adapter can't block Connect.
- Restoring network settings works when retried after a partial failure, including extra addresses and gateways.
- Closing the app during Connect waits for it to finish, restores settings, and doesn't open the browser.
- Connect never picks an address that's already in use, and checks up to 20 addresses before giving up.

## 1.0 (2026-11-29)

- First version.
