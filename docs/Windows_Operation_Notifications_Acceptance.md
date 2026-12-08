# Windows operation notifications — native acceptance

The shipped Windows configuration is unpackaged (WindowsPackageType=None). This change does not add packaged COM manifest activation support. Keep the existing SMTC AppUserModelId and file associations.

- Build or publish Windows; confirm lavpulse-notification.png exists beside the executable and matches the application's existing brand mark.
- Start a background library scan, minimize the player, and check Windows Settings / Notifications and Action Center: sender LavPulse, branded icon, progress updates do not duplicate cards.
- Click a running or completed card; the existing window should restore and activate without importing files, altering the current track or starting another player.
- Restart with a previous registration and repeat. Move the executable with its published files, start it, and verify the current LavPulse Start Menu shortcut points to the new path. Do not remove other applications' entries.
- Check SMTC, Explorer audio associations, foreground dismissal, disabled notifications, and clean exit.
- Android and Apple use platform application identity and retain their existing code; verify the rendered name/icon on devices. No native acceptance has been performed by this change.

Portable checks cover the empty activation request and shortcut ownership policy, not Windows COM registration or Shell rendering.
