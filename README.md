<img src="assets/powerglance.png" width="96" alt="">

# PowerGlance

Battery levels for your wireless devices, at a glance, in the tray of Windows and Ubuntu.

<img src="docs/panel.png" width="360" alt="The PowerGlance panel: a work mouse at 18% with about 3 days left, an Xbox controller, a keyboard and earbuds">

## What it does

- Shows your lowest battery in the tray icon, all the time.
- Lists every device it can read when you click the icon, lowest battery first.
- Estimates how long a battery has left once its level has dropped by 3%.
- Warns you once each at 20%, 10% and 5%. You can start the warnings at 10% or 30% instead.
- Lets you rename devices, follows the light or dark theme, and can start with your computer.

## Supported devices

On Windows:

| Device | Level shown |
|---|---|
| Bluetooth earbuds, headsets, mice, keyboards and pens | Percentage, when Windows has one |
| Logitech receivers (Unifying, Bolt, Lightspeed) | Percentage, on models that report it |
| Razer wireless mice and keyboards | Percentage, on known models |
| Xbox wireless controllers | Empty, low, medium or full |
| Some 2.4G receivers, and USB devices that follow the HID battery standard | Percentage |

On Ubuntu, PowerGlance shows every wireless device that UPower and BlueZ know, which covers Bluetooth and Logitech devices and many controllers. It reads Razer, A4Tech and Inphic receivers itself, the same models as on Windows.

Some receivers never report a battery level. PowerGlance lists those too, so you know which ones to check yourself.

## Install

### Windows 10 and 11

Download `PowerGlance-Setup-<version>.exe` from [Releases](https://github.com/mnasirayub/PowerGlance/releases) and run it. It installs for your user account only, so it needs no administrator rights. Remove it again in **Settings > Apps**.

The installer is not code-signed yet. SmartScreen may warn about it: choose **More info > Run anyway**. If Smart App Control is on, Windows blocks unsigned programs without that choice, and you can [run from source](#run-from-source-on-windows) instead.

### Ubuntu 22.04 and later

Download `powerglance_<version>_all.deb` from [Releases](https://github.com/mnasirayub/PowerGlance/releases), then install it from that folder:

```bash
sudo apt install ./powerglance_*_all.deb
```

Start **PowerGlance** from the app list. Ubuntu opens a menu when you click a tray icon, so the levels are in that menu too. For automatic start, choose **Start at login** there. To remove it, run `sudo apt remove powerglance`.

### Run from source on Windows

This needs only Windows PowerShell 5.1, which is part of Windows.

1. Get the code:

   ```powershell
   git clone https://github.com/mnasirayub/PowerGlance.git
   cd PowerGlance
   ```

   Or choose **Code > Download ZIP**, extract it, open PowerShell in that folder and run `Get-ChildItem -Recurse | Unblock-File`.

2. If Windows says that running scripts is disabled, allow local scripts for your user account:

   ```powershell
   Set-ExecutionPolicy -Scope CurrentUser RemoteSigned
   ```

3. Start PowerGlance:

   ```powershell
   Start-Process powershell.exe -WindowStyle Hidden -ArgumentList '-NoProfile -File PowerGlance.ps1'
   ```

To start it with Windows, right-click the tray icon and choose **Start with Windows**. Keep the folder where it is after that.

## Build the installers

```powershell
winget install JRSoftware.InnoSetup   # once
powershell.exe -ExecutionPolicy Bypass -File packaging\windows\build.ps1
```

```bash
sh packaging/linux/build-deb.sh
```

Both write to `dist`. GitHub builds and tests them on every push. To publish a release, set the number in `VERSION` and push the matching tag, such as `v1.0.0`.

## Troubleshooting

Print what every reader finds:

```powershell
& "$env:LOCALAPPDATA\Programs\PowerGlance\PowerGlance.exe" -Scan | Out-Host   # Windows, installed
powershell.exe -NoProfile -File PowerGlance.ps1 -Scan                         # Windows, from source
```

```bash
powerglance --scan   # Ubuntu
```

`-Test` in place of `-Scan` runs the self-checks on Windows.

If your device is missing, open an issue with its brand and model and the scan output.

## Privacy

PowerGlance has no account and makes no network connections. Settings and battery history stay in `%LOCALAPPDATA%\PowerGlance` on Windows and `~/.local/share/powerglance` on Ubuntu, also after you remove the app. It only reads from your devices and does not change their settings.

## Licence

[GPL-3.0](LICENSE). Icons are from the [Solar set by 480 Design](https://icon-sets.iconify.design/solar/), licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
