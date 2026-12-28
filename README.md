# PowerGlance

Battery levels for your wireless devices, at a glance, in the Windows tray.

<img src="docs/panel.png" width="360" alt="The PowerGlance panel: a work mouse at 18% with about 3 days left, an Xbox controller, a keyboard and earbuds">

## What it does

- Shows your lowest battery in the tray icon, all the time.
- Lists every device it can read when you click the icon, lowest battery first.
- Estimates how long a battery has left once its level has dropped by 3%.
- Warns you once each at 20%, 10% and 5%. You can start the warnings at 10% or 30% instead.
- Lets you rename devices, follows the Windows light or dark theme, and can start with Windows.

## Supported devices

| Device | Level shown |
|---|---|
| Bluetooth earbuds, headsets, mice, keyboards and pens | Percentage, when Windows has one |
| Logitech receivers (Unifying, Bolt, Lightspeed) | Percentage, on models that report it |
| Razer wireless mice and keyboards | Percentage, on known models |
| Xbox wireless controllers | Empty, low, medium or full |
| Some 2.4G receivers, and USB devices that follow the HID battery standard | Percentage |

Some receivers never report a battery level. PowerGlance lists those too, so you know which ones to check yourself.

## Install

You need Windows with Windows PowerShell 5.1, which is part of Windows 10 and 11. There is nothing to build.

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

## Troubleshooting

```powershell
powershell.exe -NoProfile -File PowerGlance.ps1 -Scan   # print what every reader finds
powershell.exe -NoProfile -File PowerGlance.ps1 -Test   # run the self-checks
```

If your device is missing, open an issue with its brand and model and the `-Scan` output.

## Privacy

PowerGlance has no account and makes no network connections. Settings and battery history stay in `%LOCALAPPDATA%\PowerGlance`. It only reads from your devices and does not change their settings.

## Licence

[GPL-3.0](LICENSE). Icons are from the [Solar set by 480 Design](https://icon-sets.iconify.design/solar/), licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
