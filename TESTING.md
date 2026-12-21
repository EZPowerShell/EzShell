# EzShell test checklist

EzShell has been built, reviewed and covered by some automated tests, but never run on a real PC. Work through this list on Windows 11 and tick each item (`[x]`) as it passes. Note anything that fails, with your Windows version (**Settings → System → About**), and attach `%AppData%\EzShell\ezshell.log`.

**Before you start**
- [ ] Note your Windows version and build: ______
- [ ] Create a restore point (**Start → "Create a restore point"**). EzShell only changes per-user settings and can undo them, but this is a first test.
- [ ] If anything goes badly wrong, right-click the EzShell tray icon → **Exit EzShell**. The Win key and Start button go back to Windows straight away.

## 1. Install, start and update
- [ ] The installer runs without asking for admin rights (accept the SmartScreen warning: **More info → Run anyway**).
- [ ] The settings window opens after install, and the tray icon appears and looks sharp (not blurry).
- [ ] Nothing about Windows changed just from installing: taskbar, right-click menus and Explorer look the same as before.
- [ ] After installing and after every restart of EzShell or Windows, no Windows setting has changed by itself.
- [ ] Sign out and back in: EzShell starts by itself (tray icon is there).
- [ ] Start EzShell again from the Start menu shortcut while it's already running: the settings window opens, and there's no second tray icon.
- [ ] Install a newer build over it: the old copy closes, the new one starts, and your settings are kept.
- [ ] Upgrading from an older build keeps your Start menu settings and shows no error about the old settings file.
- [ ] **In-app update** (installed copy, a newer build published): **About → Check now** finds it, and about a minute after EzShell starts a tray notification announces it once. **Install** downloads it, EzShell closes, and the new version starts by itself with your settings kept. **About** then shows the new version.
- [ ] While the repository is private: without a token, **Check now** says to add one; with a read-only token it works. **Remove** deletes it, and **Export settings** never contains it.
- [ ] Turning off **Check for updates automatically** stops the startup and daily checks; **Check now** still works.
- [ ] Update a default install and one in a custom folder (made with an older installer): each stays in its folder, with one copy running afterwards.
- [ ] Disconnect the network in the middle of an update download: it fails with a message after about a minute, and **Check now** works again.
- [ ] Start a portable copy on a PC with an installed one: the installed copy still starts at sign-in.
- [ ] Lock `%AppData%\EzShell\settings.json` (open it in a program that blocks others), then start EzShell: a notification says the settings couldn't be read, and the file stays as it was. Unlock it and restart EzShell: your settings and pins are back.
- [ ] Change `"Theme"` to `"Purple"` in settings.json: only the theme is reset, pins and other options stay.
- [ ] The portable zip doesn't install updates itself: **Download** opens the release page.

## 2. Classic Start menu
- [ ] Press the Win key: the classic menu opens above the Start button. Press it again: it closes.
- [ ] Click the taskbar Start button: same. Set the taskbar alignment in Windows Settings and try it both centred and left-aligned.
- [ ] **Shift+Win** and **Shift+click** open the normal Windows Start.
- [ ] Win key shortcuts still work: **Win+E**, **Win+R**, **Win+D**, **Win+L**, **Win+Tab**, **Win+Shift+S**, **Win+Arrow** keys.
- [ ] After **Win+L** and unlocking, typing normally doesn't trigger Win shortcuts (the Win key isn't stuck).
- [ ] With an admin window in front (Task Manager, an admin terminal), Win shortcuts still work.
- [ ] Open the menu and type straight away: search results appear, **Enter** launches the top one.
- [ ] **All Programs** lists your apps with proper names ("Windows Tools", not raw file names); folders expand and collapse.
- [ ] Right-click an app: **Open**, **Run as administrator**, **Open file location**, **Pin**/**Unpin**. Reorder pins with **Move up**/**Move down**.
- [ ] Recent programs fill up as you launch apps; **Remove from this list** works.
- [ ] Right column links open the right places (Documents, Pictures, This PC, Control Panel, Settings, Run…).
- [ ] An item set to **Menu** shows a submenu on hover; hovering another item closes it.
- [ ] Keyboard: arrow keys move through the left column; **Tab** or **Right** moves to the right column; **Esc** closes a submenu, then the menu.
- [ ] Power button: Sleep, Restart, Sign out, Lock and Shut down each work (save your work first).
- [ ] Dark mode, light mode and accent colour look right. With **Translucent background** on, the menu is see-through, not black.
- [ ] Clicking outside the menu, or switching apps, closes it.
- [ ] Two monitors (if you have them): the menu opens on the monitor you clicked, and icons are sharp on both.
- [ ] Turn on taskbar auto-hide in Windows Settings: clicking Start still opens the classic menu, including when a maximized window is open.
- [ ] Full-screen video or game: clicking the bottom-left corner doesn't open the menu.

- [ ] Rest the pointer where a result will appear, press Win and type: the first result stays selected and **Enter** opens it. Rest it on **Shut down** and type `a b`: nothing shuts down.
- [ ] Release Win while a User Account Control prompt is in front, then cancel the prompt: Start clicks and volume scrolling work at once.
- [ ] With a centred taskbar, open or close a program and click the button next to Start right away while moving the mouse: the button you clicked reacts, and the pointer doesn't jump. Also with swapped mouse buttons and a monitor to the left of the main one.
- [ ] Remap a key with PowerToys or AutoHotkey, then use it in a Win shortcut.
- [ ] Restart Explorer and click Start as soon as it appears: the classic menu opens at the button.
- [ ] In Hyper-V, VirtualBox, Citrix Desktop Viewer or Parsec, the Win key goes to the other PC.
- [ ] Taskbar on the left, right and top of the screen, if your Windows offers it: the menu opens next to the Start button and stays on screen.
- [ ] Power menu: Sleep and Hibernate are only listed when the PC can do them. Sleep works on a Modern Standby laptop and on a desktop PC.
- [ ] Shut down with Fast Startup on, and with it off: both work.
- [ ] Open a program that is on a disconnected network drive, and a folder menu with such a drive: the menu doesn't freeze, and you get a message or "(Not available)".
- [ ] Start a program from the menu: its window comes to the front.
- [ ] Install a program that changes PATH, then start a terminal from the menu: the new PATH is there without restarting EzShell.

### Search
- [ ] `winword`, `excel` or another program's file name finds the program. `cmd`, `ping 1.1.1.1`, `C:\`, `%temp%` and `\\server\share` offer **Run** or **Open** and work.
- [ ] Typing the name of an indexed file lists it under **Files**; while the results come in, the selection stays where you moved it.
- [ ] **Page Up**, **Page Down** move by a page; **Home** and **End** jump to the ends while the search box is empty.

### Recent files, pinning and new programs
- [ ] Pinned and recent programs with recent files (for example Word, Notepad, Paint) show an arrow. Clicking it, pointing at it or pressing **Right** lists them, and a file opens in that program.
- [ ] Drag a program from All Programs to the pinned list: a line shows where it goes, and it is pinned there. Drag pins to reorder them. Press **Esc** while dragging: nothing changes.
- [ ] Drag a program to the desktop: a copy or link of the shortcut appears there, and it is still in the Start menu.
- [ ] Install a program: it, its folder and **All Programs** are highlighted until you start it. Right after installing EzShell nothing is highlighted.

### Accessibility
- [ ] With Narrator on, arrow keys in the menu read each item once, "new" for new programs, and the first search result.
- [ ] With a Windows contrast theme, the menu uses its colors and the selected item is readable.

## 3. Start menu options (each on and off)
- [ ] **Colors:** the Windows 11, Windows 7 style, classic gray and custom colors look right, with and without translucency, in every submenu and tooltip. The preview in settings roughly matches.
- [ ] Files in search, recent files of a program and highlighting new programs can each be turned off.
- [ ] Pinned items, search box, All Programs, account picture and name, power button and the **EzShell settings** link can each be hidden and shown.
- [ ] With the search box hidden, typing after Win still searches.
- [ ] Search including Settings pages can be turned off.
- [ ] Size **Compact**, **Normal** and **Large** all look right.
- [ ] Animations can be turned off.
- [ ] Large and small icons, number of recent programs, submenus on hover and accent colour all work.
- [ ] **Custom folders:** add one (right-click a folder in All Programs, or **Add folder…** in settings), show it as a menu and as a link, move it, remove it.
- [ ] Turning off **Use the classic Start menu** gives Windows its own Start back immediately.

## 4. Taskbar
- [ ] **Appearance** (experimental): transparent, acrylic, blur and opaque. Does it flicker? Does it survive Explorer restarting?
- [ ] **Volume:** scrolling over the clock/tray (or anywhere, depending on the option) changes the volume and shows the Windows volume pop-up.
- [ ] Middle-click on the clock area mutes. Middle-clicking an app button still opens a new window.
- [ ] **Click a program to open its last used window** (after the Explorer restart): with two windows open, one click opens the last one. **Reset page** turns it off again if EzShell turned it on.
- [ ] **Hide the taskbar while a window is maximized:** maximize, restore, minimize, switch with Alt+Tab and open Start. The taskbar hides and returns without flickering.
- [ ] With it hidden: turn the option off, exit EzShell, sign out and in, restart Explorer, and end EzShell in Task Manager and start it again. Each time, auto-hide in Windows Settings ends up off as before.
- [ ] With Windows' own auto-hide already on, EzShell's option changes nothing.
- [ ] **Open Windows taskbar settings** opens the Windows taskbar page.

## 5. Explorer and right-click menus
- [ ] **Classic context menus:** right-clicking a file shows the full old menu right away (after the Explorer restart). Try it on a PC with the November 2026 update (KB5132061) and note your build: this fix is untested.
- [ ] With classic menus turned on by an older EzShell, that PC shows **Classic context menus stopped working?** and **Add it** fixes them. Turning the switch off brings the new menu back.
- [ ] Hide Home and hide Gallery in the left pane.
- [ ] **Classic Alt+Tab** shows the icon grid after an Explorer restart (before 24H2). On 24H2 and newer it can't be turned on.
- [ ] Change the menu theme or pin a program: no Explorer switch or registry value changes.
- [ ] Tray icon → **Restart Explorer** asks first, and the Start menu and hotkeys keep working while it restarts.
- [ ] No web results in Windows search, when that option is on.
- [ ] Change one of these switches in EzShell, then change the same thing back outside EzShell (for example delete the registry value, or use **Restore**). Restart EzShell: it must not apply the switch again, and the settings window must show the current Windows state.
- [ ] **Open File Explorer options** opens the Windows folder options.

## 6. Settings window
- [ ] Opens from the tray icon, from the **EzShell Settings** shortcut, and from the **EzShell settings** link at the bottom of the classic Start menu.
- [ ] Every page opens without errors; light and dark themes both look right.
- [ ] Every option has an on/off control or a choice.
- [ ] The Explorer switches and the last used window switch show what Windows has now each time you open the window.
- [ ] Changes apply by themselves about half a second after you change something (no Apply button), and the window never freezes.
- [ ] **Undo** (and **Ctrl+Z**) steps back through your changes; **Revert all** goes back to how things were when you opened the window.
- [ ] Settings that need it show an **Explorer restart** badge, and the **Restart Explorer now** button works (the taskbar comes back).
- [ ] **Reset page** on Explorer puts only that page's Windows settings back; on Start menu it resets the menu options but keeps your pins and folders.
- [ ] The search box (**Ctrl+F**) finds options on other pages and jumps to them.
- [ ] The Start menu preview on the Start menu page follows your show/hide, size and theme choices.
- [ ] The **Classic** and **Plain Windows 11** presets each apply cleanly, and change only EzShell's own features, not other Windows settings.
- [ ] Each **Open Windows ... settings** link (Start menu, Taskbar, Advanced) opens the matching Windows page.
- [ ] Export settings, change something, import: it comes back. Importing a random `.json` is refused politely.
- [ ] Pin some programs, import a file with other pins, then **Undo**: your pins are back. A pin added from the menu survives undoing something else.
- [ ] Type `#12` as a color and change another setting: the other change is saved, and the color goes back to the last valid one when you leave the box.
- [ ] **Language:** choose each language and restart EzShell. Settings, menu and tray menu are translated, and nothing is cut off. **Same as Windows** follows Windows.
- [ ] **Restore all Windows defaults** puts everything back the way it was before EzShell.
- [ ] **Restore all Windows defaults** also undoes changes made by an older build of EzShell.
- [ ] Close and reopen: the window remembers its size, position and last page. Unplug a second monitor: it still opens on screen.
- [ ] Keyboard: **Tab** and the arrow keys move through the page list, **Ctrl+1** to **Ctrl+6** switch pages, **Esc** closes.
- [ ] **About**: version and Windows build are shown; **Copy diagnostic info** copies text you can paste into a bug report.

## 7. Lightweight
- [ ] In Task Manager (**Details** tab, EzShell.exe): note memory after start ______ MB, after opening the menu a few times ______ MB, and after ~5 idle minutes ______ MB.
- [ ] CPU shows 0% when you're not using the menu (watch for a minute), including with a taskbar appearance option on.
- [ ] With **Trim memory when idle** on (Advanced), memory drops a couple of minutes after you close the menu; turning it off keeps it steady.
- [ ] After the menu has been closed for a few minutes, the next open is still quick and shows all icons.
- [ ] With a centred taskbar, open and close a few apps, then click Start straight away: the classic menu still opens (the Start button moved).
- [ ] Opening the menu feels instant, including the first time after it's been idle.
- [ ] Battery/laptop: no noticeable extra battery drain over a day.

## 8. Uninstall
- [ ] **Settings → Apps → Installed apps → EzShell → Uninstall**: every Windows setting goes back to how it was, Explorer restarts, and the Win key and Start button are back to normal.
- [ ] The uninstaller asks whether to delete settings and logs; both answers work.
- [ ] Put a file of your own in the install folder before uninstalling: it is still there afterwards.
- [ ] Nothing EzShell-related starts at the next sign-in.
