# Downloads Organizer

Keep your five latest downloads within reach. Downloads Organizer sorts older files and folders by type, right inside your Windows Downloads folder.

**[Download for Windows](https://github.com/Dogup/Downloads-Organizer/releases/latest/download/Downloads-Organizer-Windows.zip)** · [Release notes](https://github.com/Dogup/Downloads-Organizer/releases/latest) · [Installation guide](README.txt)

For Windows 10 and 11 with .NET Framework 4.8. Runs locally in the system tray.

## What happens when you download something?

Suppose you have five recent items in Downloads. The oldest is a PDF called `invoice.pdf`. When your next download finishes, Downloads Organizer moves the PDF to `Downloads\Documents\invoice.pdf`. The new download stays in view.

The app shows which item is next to move and where it will go. If a file with the same name already exists, automatic sorting adds a number to the new file name.

| Folder | What goes there |
| --- | --- |
| Documents | PDFs, spreadsheets, presentations and text files |
| Images | Photos, screenshots and design files |
| Audio | Music, recordings and podcasts |
| Videos | Movies and video clips |
| Archives | ZIP, RAR, 7Z and other compressed files |
| Folders | Downloaded or extracted folders, kept together |
| Other | Programs, AI models, 3D models, configuration files and miscellaneous files, in separate subfolders |

## Getting started

**Before you install, back up important files or move them out of Downloads.** On first launch, the app sorts existing items too. Moving a file can break a shortcut or a link in another app. Existing category folders with matching names may be reused.

1. Download the Windows ZIP above and extract it outside Downloads.
2. Run `Setup.exe` and review the confirmation prompt. The installer is unsigned.
3. Double-click the tray icon to see your latest downloads. Right-click it to pause sorting or exit.

Setup installs for your Windows account and starts the app at sign-in. If you already use the Turkish edition, keep using that installation. This English edition does not migrate its folders or history.

## Finding and restoring files

- **Latest 5** shows the newest eligible items. Incomplete downloads and files in use may stay in Downloads until they are ready.
- **Recent moves** lets you locate a moved item in File Explorer or undo one of the last ten moves. An item restored to Downloads stays protected for 15 minutes. Undo restores its location, not an earlier version of its contents.
- **Browse by type** filters a category by name and extension. **Pending** explains why an item is waiting.
- **Sort Other** previews files already in Other and moves only the ones you select.
- **Folder sizes** update in the app and in supported File Explorer views. Display names include the size while the actual folder paths stay the same.

## Privacy and removal

The app works locally. It keeps a move log with file paths in `%LOCALAPPDATA%\DownloadsOrganizer`. It has no account sign-in, telemetry or cloud upload. Keep the log private.

To stop sorting, choose **Exit** from the tray menu. See the [installation guide](README.txt) for startup settings and removal steps. Removing the app does not move files back.

## Build from source

On 64-bit Windows with PowerShell 7 and .NET Framework 4.8, open PowerShell in the repository root and run

```powershell
./build.ps1 -Release
```

The build produces `DownloadsOrganizer.exe` and `pack\Setup.exe`. The icons and application configuration are included in this repository. No package restore is required.

Run the tests from the same folder after building the installer. They create temporary Downloads folders under `tests`.

```powershell
foreach ($suite in 'Rules','Edges','Undo','Regression','Slots','Shutdown','Retry') {
    ./build.ps1 -Test $suite
    & "./tests/$suite.exe"
    if ($LASTEXITCODE) { throw "$suite failed" }
}
```

## License

[MIT](LICENSE) © 2026 Dogup. You can use, modify and redistribute the software. Keep the copyright and permission notice with your copies.
