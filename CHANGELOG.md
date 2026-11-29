# Changelog

What changed in each version of IP Finder. Newest first.
Download the latest version: https://github.com/mathewburkley/IPFinder/releases/latest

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
