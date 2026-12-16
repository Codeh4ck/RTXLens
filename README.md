<p align="center">
  <img src="https://rtxlens.com/favicon.svg" alt="" width="72" height="72">
</p>

<h1 align="center">RTX Lens</h1>

<p align="center">
  <strong>GPU power, pin currents, and temperatures at a glance.</strong>
</p>

<p align="center">
  <a href="https://rtxlens.com/download"><img src="https://img.shields.io/badge/Download-Windows%20x64-1ad1b9?style=for-the-badge" alt="Download RTX Lens for Windows"></a>
  <a href="https://rtxlens.com/"><img src="https://img.shields.io/badge/View-Screenshots-236779?style=for-the-badge" alt="View screenshots on the RTX Lens website"></a>
  <a href="https://rtxlens.com/support"><img src="https://img.shields.io/badge/Support-RTX%20Lens-db4e79?style=for-the-badge" alt="Support RTX Lens"></a>
</p>

RTX Lens shows how your GPU, its power connector, and your PSU behave under load. The Windows service collects readings and runs your configured protection. Use the desktop app to configure hardware, compare pins, and record a session. You can also follow live readings on a Corsair Xeneon Edge or a paired Android phone or iPhone.

## Download and install

The monitoring PC requires 64-bit Windows 11 or Windows 10 build 17763 or later. Windows, Android, and AltStore downloads are available in the [latest GitHub release](https://github.com/Codeh4ck/RTXLens/releases/latest).

| What you want | Download | How to install |
| --- | --- | --- |
| Windows desktop app and service | `RTXLens-Setup-<version>-win-x64.exe` | Run setup, approve the Windows administrator prompt, and keep the desktop app selected to configure hardware or record sessions. |
| Windows installer and Xeneon Edge widget | `RTXLens-win-x64.zip` | Extract the ZIP and run setup. In iCUE, import `rtxlens.icuewidget` and assign it to a Xeneon Edge slot. |
| Android companion | `RTX-Lens.apk` | Open the APK on your phone and allow installation from that source if Android asks. |
| iPhone companion | [RTX Lens on the App Store](https://apps.apple.com/app/rtx-lens/id6836926644) | Install from the App Store, then pair with RTX Lens on your PC. |
| iPhone companion via AltStore | `RTX-Lens-unsigned.ipa` | Download the IPA from the latest GitHub release and import it into AltStore Classic. |

**Upgrading an existing installation?** Exit RTX Lens from its system tray menu and run the new installer. Setup preserves your settings. If you use the widget, import the updated `.icuewidget` file in iCUE as a separate step.

## First run

1. Open **RTX Lens** from the Windows Start menu. Under **Configuration**, check that the plugin for your hardware is enabled. Select **Apply** after making changes.
2. Open the device’s dashboard tab once it starts reporting. To capture a gaming or benchmark session, open **Performance Chart** and choose **New recording**.
3. To pair a phone, connect it to the same network as the PC. On the PC, open **Configuration → Mobile Access**, enable mobile access, select **Apply mobile access**, then **Create pairing code**. On the phone, open **Settings → Scan pairing code**. Scan the QR code and approve the device on the PC.

You can exit the desktop app and keep monitoring on the widget or phone. The Windows service continues collecting readings and running configured protection. Keep the desktop app running during a performance recording. The installed warning notifier starts at sign-in and can show themed popups and play sounds while the dashboard is closed. Under **Configuration → Warnings → Notifications**, use **Notification delivery** for the shared service policy and **Alerts on this PC** for local popups, sound, and previews. Warning sounds loop by default while a warning is active. Turn off **Loop sound while a warning is active** for one playback per notification.

## Supported hardware

RTX Lens supports per-pin current monitoring on the models below. Desktop NVIDIA GeForce RTX GPUs can also report standard readings such as clocks, core voltage, utilization, temperatures, and fan speeds.

### ASUS graphics cards

- ASUS ROG Astral GeForce RTX 5080
- ASUS ROG Astral GeForce RTX 5080 OC Edition
- ASUS ROG Astral GeForce RTX 5080 White OC Edition
- ASUS ROG Astral GeForce RTX 5080 Hatsune Miku OC Edition
- ASUS ROG Astral GeForce RTX 5090 OC Edition
- ASUS ROG Astral GeForce RTX 5090 White OC Edition
- ASUS ROG Astral LC GeForce RTX 5090
- ASUS ROG Astral LC GeForce RTX 5090 OC Edition
- ASUS ROG Astral GeForce RTX 5090 BTF OC Edition (both supported board revisions)
- ASUS ROG Astral GeForce RTX 5090D OC Edition
- ASUS ROG Matrix Platinum GeForce RTX 5090 (ASUS Graphics Cards 30th Anniversary Edition)

On BTF and Matrix cards, per-pin readings cover the external 16-pin input.

### Cooler Master graphics cards

- Cooler Master GeForce RTX 5090 OEM (ASUS-built)

### Thermal Grizzly monitors

- Thermal Grizzly WireView Pro II, Normal (N) and Reversed (R)
- Thermal Grizzly WireView Pro II Noctua Edition, Normal (N) and Reversed (R)
- Thermal Grizzly WireView II Phanteks Edition, bundled with the Phanteks EX6 Ultra (monitoring)

WireView Pro II reports per-pin current, voltage, and power, plus connector voltage, cable rating, temperatures, and device faults.

### MSI power supplies

- MSI MPG Ai1300TS PCIE5
- MSI MPG Ai1600TS PCIE5

These USB-connected power supplies report per-pin current for both GPU connectors, PSU temperature, and fan status. Pair PSU readings with a supported ASUS card or WireView Pro II to compare both ends of the cable.

## What you can do

- **Record and review sessions.** Pick metrics and hardware sources, zoom into a spike, export an interactive HTML chart, or reopen a saved recording.
- **Set warnings for each device.** Configure thresholds, reminders, and an optional shutdown if a warning persists.
- **Tune an MSI PSU fan curve.** Set up to six temperature and fan-duty points while viewing live temperature, RPM, and requested duty.
- **Configure MSI Afterburner Safeguard+.** Set independent alarms for each PSU connector, back up settings, and choose an emergency low-power profile or a shutdown action with optional email. Safeguard+ History shows script executions and sensor snapshots.
- **Monitor away from the desktop.** Customize live charts in the read-only Xeneon Edge widget, or check readings and warning history on your paired phone.

## Troubleshooting

| Symptom | First check |
| --- | --- |
| Desktop app cannot connect | Open Windows **Services** and check that **RTX Lens Service** is running. On a default installation the desktop app connects to `http://localhost:59273/`. |
| One device or reading is missing | Check the device’s plugin under **Configuration** and see whether another device is reporting. Use the hardware list above to check which device supplies the reading. |
| Xeneon Edge widget is blank | Confirm live readings appear in the desktop app on the same PC, then check that the widget is imported and assigned to a slot in iCUE. |

For a reproducible problem, include the RTX Lens version, Windows build, hardware model, and whether other devices still report. The read-only PowerShell diagnostic collector saves a report to your desktop. [Collect diagnostics](scripts/Collect-RTXLensDiagnostics.ps1) · [Report a bug](https://github.com/Codeh4ck/RTXLens/issues/new?template=bug_report.md) · [Setup and compatibility FAQ](https://rtxlens.com/faq)

## Support RTX Lens

Sponsorship helps fund development and testing on real GPUs, power supplies, and monitoring hardware. Starring the repo also helps people find RTX Lens.

**[Sponsor on GitHub](https://github.com/sponsors/Codeh4ck)** · **[Buy me a coffee](https://buymeacoffee.com/codehack)** · [Support page](https://rtxlens.com/support)

<details>
<summary>Build from source</summary>

Build on Windows with the .NET 10 SDK and PowerShell 7. From the repository root, run the desktop regression tests with this command.

```powershell
dotnet run --project tests/Desktop -c Release
```

To build the complete Windows release, install Node.js 22.18 or later, npm, and the `icuewidget` CLI. Browser verification uses Microsoft Edge by default.

```powershell
./scripts/Build-Release.ps1
```

The script reads `version.json`, runs the release checks, and writes the Windows installer, widget, and ZIP under `.dist/releases/<version>/`. For development, open `RTXLens.slnx` in Rider or Visual Studio. The Android and iOS packages are built separately through the [mobile build workflow](.github/workflows/mobile-app-build.yml).

</details>

## License

[LGPL-3.0](LICENSE.md) · [Installer notices](installer/Resources/THIRD-PARTY-NOTICES.txt) · [Widget notices](src/Widget/THIRD-PARTY-NOTICES.md)
