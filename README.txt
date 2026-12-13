Downloads Organizer 3.3.2
Windows 10 and 11 | .NET Framework 4.8

BEFORE YOU INSTALL

Downloads Organizer keeps the five latest eligible items in Downloads and
moves older items into folders by type. This includes files and folders
already in Downloads when you first run the app. Existing category folders
with the same names may be reused.

Back up important files first. Move anything that must keep its current
path out of Downloads before you start. Only the last ten moves appear
in Recent moves. There is no bulk undo.

INSTALL

1. Extract this ZIP to a folder outside Downloads.
2. Run Setup.exe and read the confirmation prompt. Setup is unsigned.
3. Confirm to start sorting. The app runs in the system tray and starts
   automatically when you sign in to Windows.

The English edition is separate from the Turkish edition. Do not run
both on the same Downloads folder. Setup checks for the Turkish app.

EVERYDAY USE

Double-click the tray icon to open Downloads Organizer. Use Latest 5 to
see which item will move next. In Recent moves, click an item to
locate it in File Explorer. Click Undo or select a move and press Ctrl+Z
to restore its original location. If the item changed or the destination
is occupied, the app may decline the move.

A restored download keeps one of the five slots for 15 minutes. Up to four
items can be protected at once. Undo cannot restore deleted files.

Right-click the tray icon to pause or resume sorting. Exit stops the app
for this Windows session. Open it from the Start menu to start it again.

Folder sizes use decimal units and are rounded to one decimal place.
Small changes may not affect the displayed size. A greater-than-or-equal
sign means that some content could not be measured. A question mark
means that the folder could not be read.

UPDATES AND REMOVAL

Run Setup.exe from a newer English release to update the app. If the
app is busy, choose Exit from its tray menu and try again.

To remove it, choose Exit. In Task Scheduler, find the DownloadsOrganizer-
task for your account. Confirm that its action points to the app in
%LOCALAPPDATA%\DownloadsOrganizer before deleting that task. If setup
used a Startup shortcut instead, remove the Downloads Organizer shortcut
from shell:startup. Remove its shortcut from shell:programs as well.

The app stores its settings and move history in
%LOCALAPPDATA%\DownloadsOrganizer. Save move-log.csv if you need the
history, then remove the application folder. Do not delete the category
folders in Downloads. They contain your files. Removing the app leaves
files where they are and stops folder size updates.

Project and updates
https://github.com/Dogup/Downloads-Organizer

MIT License

Copyright (c) 2026 Dogup

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
associated documentation files (the "Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the
following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial
portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT
LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO
EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER
IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE
USE OR OTHER DEALINGS IN THE SOFTWARE.
