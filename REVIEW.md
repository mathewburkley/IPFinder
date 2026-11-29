# Review notes

This file is context for anyone (human or AI) reviewing or changing IP Finder. Please read
it before making changes.

## What this is

A Windows field tool for a low-voltage security integrator's technicians. It discovers the
IP address of a device (IP camera, Mercury/HID access panel, controller) plugged into the
tech's laptop, so the tech doesn't need Wireshark or command-prompt skills. See `README.md`
for the feature list and build steps.

## Architecture in one paragraph

`Core.cs` is pure logic with no UI: it runs `pktmon` in short capture cycles, converts the
capture to pcapng, and parses Ethernet/ARP/IPv4/UDP frames (`Analyzer`) to learn each
device's MAC, IP(s), DHCP state, names and the gateway it seeks. A `DeviceTable` holds the
results keyed by MAC. `Scanner` drives capture + discovery probes + a one-time ARP sweep of
factory-default ranges. `NetConfig` saves/sets/restores the laptop's IP via `netsh` for the
Connect feature. `Creds` holds the default-login list. `UI.cs` is all hand-drawn WinForms
controls (GDI+) and the main window, which polls `DeviceTable` on a timer.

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
2. **Router traffic filtering** — the parser must ignore IPs a router forwards from other
   subnets (only trust broadcast/multicast or traffic addressed to us). Regressions here
   produce dozens of phantom devices.
3. **`NetConfig`** — the save/restore logic, and that Connect never sets a gateway (so the
   tech's Wi-Fi internet keeps working). This is the riskiest part for the user's laptop.
4. **ARP sweep** — must not touch another active adapter's subnet or the Wi-Fi gateway, and
   must remove its temporary routes afterward.
5. **Credential handling** — `Creds` only *shows/copies* defaults; it must never auto-type
   credentials into a device. Keep it that way.

## Known limitations (not bugs)

- Not yet tested on real hardware or a real Windows laptop.
- A static-IP device that never sends traffic and isn't on a factory-default address stays
  invisible until power-cycled.
- Connect assumes a /24 on the laptop side and opens `http://`.
- IPv6 is not shown.
- The .exe is not code-signed.

## How to verify a change

- `IPFinder.exe --parse <capture.pcapng>` prints the parsed device list — use saved
  captures as regression tests.
- `IPFinder.exe --demo` runs the full UI with fake devices and needs no admin rights.
- A real check still needs a camera and an access panel on a bench.
