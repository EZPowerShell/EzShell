# EzShell test checklist

EzShell has been built and reviewed, but never run on a real PC. Work through this list on Windows 11 and tick each item (`[x]`) as it passes. Note anything that fails, with your Windows version (**Settings → System → About**), and attach `%AppData%\EzShell\ezshell.log`.

**Before you start**
- [ ] Note your Windows version and build: ______
- [ ] Create a restore point (**Start → "Create a restore point"**). EzShell only changes per-user settings and can undo them, but this is a first test.
- [ ] If anything goes badly wrong, right-click the EzShell tray icon → **Exit EzShell**. The Win key and Start button go back to Windows straight away.

## 1. Install, start and update
- [ ] The installer runs without asking for admin rights (accept the SmartScreen warning: **More info → Run anyway**).
- [ ] The settings window opens after install, and the tray icon appears and looks sharp (not blurry).
- [ ] Nothing about Windows changed just from installing: taskbar, right-click menus and Explorer look the same as before.
- [ ] Sign out and back in: EzShell starts by itself (tray icon is there).
- [ ] Start EzShell again from the Start menu shortcut while it's already running: the settings window opens, and there's no second tray icon.
- [ ] Install a newer build over it: the old copy closes, the new one starts, and your settings are kept.

## 2. Classic Start menu
- [ ] Press the Win key: the classic menu opens above the Start button. Press it again: it closes.
- [ ] Click the taskbar Start button: same. Try it with the taskbar centred and with it left-aligned.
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
- [ ] Auto-hidden taskbar: clicking Start still opens the classic menu, including when a maximized window is open.
- [ ] Full-screen video or game: clicking the bottom-left corner doesn't open the menu.

## 3. Start menu options (each on and off)
- [ ] Pinned items, search box, All Programs, account picture and name, power button and the **EzShell settings** link can each be hidden and shown.
- [ ] With the search box hidden, typing after Win still searches.
- [ ] Search including Settings pages can be turned off.
- [ ] Size **Compact**, **Normal** and **Large** all look right.
- [ ] Animations can be turned off.
- [ ] Large and small icons, number of recent programs, submenus on hover and accent colour all work.
- [ ] **Custom folders:** add one (right-click a folder in All Programs, or **Add folder…** in settings), show it as a menu and as a link, move it, remove it.
- [ ] Turning off **Enable classic Start menu** gives Windows its own Start back immediately.

## 4. Taskbar
- [ ] **Alignment:** left and centre.
- [ ] Task View, Widgets, Copilot and Search buttons each show and hide. Widgets may say Windows blocked it; that's expected on 24H2.
- [ ] **Combine buttons:** Always, When full and Never (after **Restart Explorer**).
- [ ] Auto-hide on and off.
- [ ] Seconds in the clock.
- [ ] **End task** in a taskbar button's right-click menu.
- [ ] Show-desktop corner and notification badges.
- [ ] **Appearance** (experimental): transparent, acrylic, blur and opaque. Does it flicker? Does it survive Explorer restarting?
- [ ] **Volume:** scrolling over the clock/tray (or anywhere, depending on the option) changes the volume and shows the Windows volume pop-up.
- [ ] Middle-click on the clock area mutes. Middle-clicking an app button still opens a new window.
- [ ] Turning off **Let EzShell manage taskbar settings** stops all of the above being changed.

## 5. Explorer and right-click menus
- [ ] **Classic context menus:** right-clicking a file shows the full old menu right away (after the Explorer restart).
- [ ] File extensions, hidden files, open to This PC, compact view, full path in the title bar.
- [ ] Hide Home and hide Gallery in the left pane.
- [ ] Recent files and frequent folders in Quick Access, and the Start layout option.
- [ ] Dark/light mode for apps and for Windows.
- [ ] **Classic Alt+Tab** shows the icon grid after an Explorer restart. Note your Windows version if it doesn't.
- [ ] No web results in Windows search, when that option is on.

## 6. Windows extras
- [ ] Each switch (Start suggestions, tips, lock screen tips, Settings suggestions, welcome screens, Explorer ads, account nags) turns on and off. Some may do nothing on the newest builds; note which.
- [ ] **Block all** and **Allow all** buttons.
- [ ] **Stop OneDrive prompts at login:** after signing out and in, OneDrive doesn't start or nag. Opening OneDrive yourself still syncs. Turning it off brings OneDrive's startup back.
- [ ] If you had already disabled OneDrive in Task Manager before installing, it stays disabled after EzShell's first run.

## 7. Settings window
- [ ] Opens from the tray icon, from the **EzShell Settings** shortcut, and from the **EzShell settings** link at the bottom of the classic Start menu.
- [ ] Every page opens without errors; light and dark themes both look right.
- [ ] Every option has an on/off control or a choice.
- [ ] Changes apply by themselves about half a second after you change something (no Apply button), and the window never freezes.
- [ ] **Undo** (and **Ctrl+Z**) steps back through your changes; **Revert all** goes back to how things were when you opened the window.
- [ ] Switching off a page's master switch (for example **Let EzShell manage taskbar settings**) greys out the rest of that page, and EzShell stops changing those settings.
- [ ] Settings that need it show an **Explorer restart** badge, and the **Restart Explorer now** button works (the taskbar comes back).
- [ ] **Reset page** on Taskbar, Explorer and Windows extras puts only that page's Windows settings back; on Start menu it resets the menu options but keeps your pins and folders.
- [ ] The search box (**Ctrl+F**) finds options on other pages and jumps to them.
- [ ] The Start menu preview on the Start menu page follows your show/hide, size and theme choices.
- [ ] The **Windows 7 style**, **Windows 10 style** and **Proper Windows 11** presets each apply cleanly.
- [ ] Export settings, change something, import: it comes back. Importing a random `.json` is refused politely.
- [ ] **Restore all Windows defaults** puts everything back the way it was before EzShell.
- [ ] Close and reopen: the window remembers its size, position and last page. Unplug a second monitor: it still opens on screen.
- [ ] Keyboard: **Tab** and the arrow keys move through the page list, **Ctrl+1** to **Ctrl+7** switch pages, **Esc** closes.
- [ ] **About**: version and Windows build are shown; **Copy diagnostic info** copies text you can paste into a bug report.

## 8. Lightweight
- [ ] In Task Manager (**Details** tab, EzShell.exe): note memory after start ______ MB, after opening the menu a few times ______ MB, and after ~5 idle minutes ______ MB.
- [ ] CPU shows 0% when you're not using the menu (watch for a minute), including with a taskbar appearance option on.
- [ ] With **Trim memory when idle** on (Advanced), memory drops a couple of minutes after you close the menu; turning it off keeps it steady.
- [ ] After the menu has been closed for a few minutes, the next open is still quick and shows all icons.
- [ ] With a centred taskbar, open and close a few apps, then click Start straight away: the classic menu still opens (the Start button moved).
- [ ] Opening the menu feels instant, including the first time after it's been idle.
- [ ] Battery/laptop: no noticeable extra battery drain over a day.

## 9. Uninstall
- [ ] **Settings → Apps → Installed apps → EzShell → Uninstall**: every Windows setting goes back to how it was, Explorer restarts, and the Win key and Start button are back to normal.
- [ ] The uninstaller asks whether to delete settings and logs; both answers work.
- [ ] Nothing EzShell-related starts at the next sign-in.
