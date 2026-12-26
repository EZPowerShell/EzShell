# EzShell test checklist

EzShell has been used and tested on a real Windows 11 PC, but this whole list hasn't been worked through since the large changes of December 2026. Every pull request also runs [`tests/windows.ps1`](tests/windows.ps1) on a Windows Server desktop, which covers installing, updating, uninstalling and opening the menu. It can't cover sleep, sound, several monitors, screen readers or how things look. Work through this list on Windows 11 and tick each item (`[x]`) as it passes. Note anything that fails, with your Windows version (**Settings → System → About**), and attach `%AppData%\EzShell\ezshell.log`.

**Before you start**
- [ ] Note your Windows version and build: ______
- [ ] Create a restore point (**Start → "Create a restore point"**). EzShell only changes per-user settings and can undo them, but bugs happen.
- [ ] If anything goes badly wrong, right-click the EzShell tray icon → **Exit EzShell**. The Win key and Start button go back to Windows straight away.

## 1. Install, start and update
- [ ] The installer runs without asking for admin rights (accept the SmartScreen warning: **More info → Run anyway**).
- [ ] The settings window opens after install, and the tray icon appears and looks sharp (not blurry).
- [ ] Nothing about Windows changed just from installing: taskbar, right-click menus and Explorer look the same as before.
- [ ] After installing and after every restart of EzShell or Windows, no Windows setting has changed by itself.
- [ ] Sign out and back in: EzShell starts by itself (tray icon is there). Press Win at once and type: it reaches the search box. If not, attach the log.
- [ ] Start EzShell again from the Start menu shortcut while it's already running: the settings window opens, and there's no second tray icon.
- [ ] Run EzShell as administrator: it restarts with normal rights, and programs opened from the menu don't run as administrator. Start it twice quickly that way: one copy with normal rights remains.
- [ ] Install a newer build over it: the old copy closes, the new one starts, and your settings are kept.
- [ ] Upgrading from an older build keeps your Start menu settings and shows no error about the old settings file.
- [ ] **In-app update** (installed copy, a newer build published): **About → Check now** finds it, and about a minute after EzShell starts a tray notification announces it once. **Install** downloads it, EzShell closes, and the new version starts by itself with your settings kept. **About** then shows the new version.
- [ ] Install an older version in a folder of your own that has other files in it, then update from inside EzShell: it stays in that folder and your files are still there. Uninstall: only EzShell's files go.
- [ ] Update from inside EzShell while another program keeps a file in its folder open, for example `createdump.exe`: the old version starts again, still works and says the update didn't work.
- [ ] Choose the folder of another .NET program in Setup: it asks for another folder.
- [ ] On a build of `main`, choose **Releases only** once a release exists: an older version is offered only with a text that says it's older.
- [ ] Start EzShell without internet, then connect: it checks again after about 15 minutes.
- [ ] Disconnect the network in the middle of an update download: after about a minute it fails with a message, and **Check now** works again.
- [ ] Run the installer while a portable copy runs: the installed copy takes over, and it is the one that starts at the next sign-in.
- [ ] Start a portable copy on a PC with an installed one: the installed copy still starts at the next sign-in.
- [ ] Turning off **Check for updates automatically** stops the startup and daily checks; **Check now** still works.
- [ ] The portable zip doesn't install updates itself: **Download** opens the release page.

## 2. Classic Start menu
- [ ] Press the Win key: the classic menu opens above the Start button. Press it again: it closes.
- [ ] Click the taskbar Start button: same. Set the taskbar alignment in Windows Settings and try it both centred and left-aligned.
- [ ] **Shift+Win** and **Shift+click** open the normal Windows Start.
- [ ] Win key shortcuts still work: **Win+E**, **Win+R**, **Win+D**, **Win+L**, **Win+Tab**, **Win+Shift+S**, **Win+Arrow** keys.
- [ ] After **Win+L** and unlocking, typing normally doesn't trigger Win shortcuts (the Win key isn't stuck).
- [ ] With an admin window in front (Task Manager, an admin terminal), Win shortcuts still work.
- [ ] Press Win and type a program's name at once, without waiting for the menu: every letter reaches the search box, on the first open after EzShell starts and on later ones. **Enter** launches the top result.
- [ ] Close the menu with Win, press Win again at once and type: it opens again. Press Win twice quickly: it ends up closed.
- [ ] Press Win, type "no", **Enter** and Win very quickly on the first open: nothing lands in the program in front.
- [ ] With a letter and Caps Lock → Ctrl remapped in PowerToys, press Win and type at once, including the remapped **Ctrl+V**: it all reaches the search box in order.
- [ ] Filter Keys on, **Win+E** pressed slowly: File Explorer opens. Hold **Win+L**: after unlocking, no "l" was typed.
- [ ] Remap a letter in PowerToys, then press **Win** and that key: the shortcut of the new letter runs. Try it with PowerToys started before and after EzShell.
- [ ] With an AutoHotkey hotkey such as `#e::Send text`, press **Win+E**: "text" is typed, and no Windows shortcut runs.
- [ ] Leave EzShell idle for 10 minutes or more, then press Win: the classic menu opens.
- [ ] Search `cmd`, `winword`, `7zip`, `vscode` (whatever you have installed): the right program appears. `uninstall` lists up to 12 uninstallers; the ones with the same name show their folder.
- [ ] Search for the name of a file in Documents, then for a word inside it: it appears under **Files**, and opens. While files come in, the highlight stays where it is.
- [ ] Type `ping 1.1.1.1`, `C:\`, `%temp%`, `\\server\share` and `ms-settings:display` and press **Enter**: each runs or opens. Typing `help` highlights **Get Help**, not **Run help**.
- [ ] With a mapped drive whose server is switched off, type its letter and a path: the menu doesn't freeze.
- [ ] Type a search, move the pointer over **Shut down** and press **Enter**: the first result opens.
- [ ] Open a file of an unknown type from the search: Windows asks which program to use.
- [ ] Open a program from the menu while another window is maximized: it comes to the front.
- [ ] **All Programs** lists your apps with proper names ("Windows Tools", not raw file names); folders expand and collapse. The mouse wheel scrolls as far as you turn it, also with **One screen at a time** chosen in Windows.
- [ ] Right-click an app: **Open**, **Run as administrator**, **Open file location**, **Pin**/**Unpin**. Reorder pins with **Move up**/**Move down**.
- [ ] Recent programs fill up as you launch apps; **Remove from this list** works.
- [ ] A pinned or recent program you open files with (Notepad, Word, Paint) shows an arrow. Pointing at it, clicking the arrow or pressing **Right** lists the files, and one opens in that program. Clicking the program itself while the list is open starts it.
- [ ] Drag a program from All Programs or a search result to the top of the menu: a line shows where it goes, and it's pinned there. Drag pins to reorder them. **Esc** while dragging changes nothing. A click with a shaky hand still starts the program.
- [ ] Drag a program to the desktop: a copy of its shortcut appears there, and it's still in the Start menu.
- [ ] Install a program: it, its folder and **All Programs** are highlighted until you start it. Right after installing EzShell nothing is highlighted.
- [ ] Right column links open the right places (Documents, Pictures, This PC, Control Panel, Settings, Run…).
- [ ] An item set to **Menu** shows a submenu on hover; hovering another item closes it.
- [ ] Keyboard: arrow keys move through the left column; **Tab** or **Right** moves to the right column; **Esc** closes a submenu, then the menu. In a list of recent files or a folder's submenu, **Left** goes back to the item it belongs to, and **Home** and **End** go to the first and last entry. **Home**, **End**, **Page Up** and **Page Down** work in the menu, and **Up** from the first item on the right reaches the account picture.
- [ ] Power button: Sleep, Restart, Sign out, Lock and Shut down each work (save your work first). Try Sleep on a laptop with Modern Standby and on an older PC. With hibernation turned off, **Hibernate** isn't listed. With Windows' fast startup on, Shut down keeps it (Task Manager → Performance → CPU: the up time goes on counting after the next start).
- [ ] Open a shortcut whose program is gone: a message appears and the menu still works.
- [ ] Add a folder to your PATH, then open a terminal from the menu: it knows the folder.
- [ ] Dark mode, light mode and accent colour look right. With **Translucent background** on, the menu is see-through, not black.
- [ ] Clicking outside the menu, or switching apps, closes it.
- [ ] Taskbar on the left, right and top of the screen, if your Windows offers it: the menu opens next to the Start button and stays on screen.
- [ ] Two monitors (if you have them): the menu opens on the monitor you clicked, and icons are sharp on both.
- [ ] Turn on taskbar auto-hide in Windows Settings: clicking Start still opens the classic menu, including over a maximized window, with and without a normal title bar. With the menu size **Large**, the Start button stays uncovered. Opened with Win, the menu leaves a gap at the bottom, and moving the pointer to the edge brings the taskbar into that gap without covering the menu.
- [ ] Open Windows Search (**Win+S**), with and without text in it, then click Start or press Win: Search closes, and you can type in the classic menu at once. The same with Windows' own Start (**Shift+Win**).
- [ ] Swap the mouse buttons in Windows Settings: clicking Search and the first app next to Start still works, also when you move away quickly.
- [ ] Restart the graphics driver (**Win+Ctrl+Shift+B**) and reconnect over Remote Desktop: the menu still draws.
- [ ] Tray icon → **Restart Explorer** asks first. After **Yes**, the menu and tray icon keep working. Do it again and choose **Exit EzShell** at once: Win opens Windows' own Start straight away.
- [ ] Release Win while a User Account Control prompt is in front, then cancel the prompt: Start clicks and volume scrolling work at once.
- [ ] In a Hyper-V, VirtualBox, Citrix desktop or Parsec window, the Win key goes to the other PC.
- [ ] Full-screen video or game: clicking the bottom-left corner doesn't open the menu.

## 3. Start menu options (each on and off)
- [ ] Pinned items, search box, All Programs, account picture and name, power button and the **EzShell settings** link can each be hidden and shown.
- [ ] With the search box hidden, typing after Win still searches.
- [ ] Settings pages, files and commands can each be left out of the search. Recent files and the highlight for new programs can be turned off.
- [ ] **Colors:** each choice looks right, with and without **Translucent background**, in the right column, submenus and tooltips, and the preview in settings matches. Type half a color in a color box and leave it: the last complete one comes back.
- [ ] Size **Compact**, **Normal** and **Large** all look right.
- [ ] Animations can be turned off. With **Animation effects** off in Windows Settings, the menu opens without fading too.
- [ ] Large and small icons, number of recent programs, submenus on hover and accent colour all work.
- [ ] **Custom folders:** add one (right-click a folder in All Programs, or **Add folder…** in settings), show it as a menu and as a link, move it, remove it.
- [ ] Add a custom folder on a server and switch the server off: the menu opens at once. The submenu shows "Loading...", then "(Not available)", and works again once the server is back.
- [ ] Turn off **Recent programs** and open something: `%AppData%\EzShell\recent.json` doesn't change.
- [ ] Turning off **Use the classic Start menu** gives Windows its own Start back immediately.

## 4. Taskbar
- [ ] **Appearance** (experimental): transparent, acrylic, blur and opaque. Does it flicker? Does it survive Explorer restarting?
- [ ] **Volume:** scrolling over the clock/tray (or anywhere, depending on the option) changes the volume and shows the Windows volume pop-up.
- [ ] Middle-click on the clock area mutes. Middle-clicking an app button still opens a new window.
- [ ] **Hide the taskbar while a window is maximized:** maximize, restore, minimize, switch with Alt+Tab and open Start. The taskbar hides and comes back without flickering. Also with two monitors.
- [ ] With it hidden: turn the option off, exit EzShell, sign out and in, restart Explorer, and end EzShell in Task Manager and start it again. Each time, auto-hide in Windows Settings ends up off as before.
- [ ] With Windows' own auto-hide already on, that option changes nothing.
- [ ] With the option on, open Windows' taskbar settings and maximize that window: the taskbar stays, and Windows' auto-hide switch shows what you chose. Turn it on there: it stays on.
- [ ] **Open Windows taskbar settings** opens the Windows taskbar page.

## 5. Explorer and right-click menus
- [ ] **Classic context menus:** right-clicking a file shows the full old menu right away (after the Explorer restart). Try it on a PC with Windows update KB5132061 and one without, and note the build and whether it works.
- [ ] Hide Home and hide Gallery in the left pane.
- [ ] **Classic Alt+Tab** shows the icon grid after an Explorer restart (before Windows 11 24H2). From 24H2 on, the switch can't be turned on and a note says why.
- [ ] **Taskbar button opens the last used window**: with two Notepad windows, clicking the button after an Explorer restart goes to the one used last. Off: clicking shows the previews again.
- [ ] No web results in Windows search, when that option is on.
- [ ] Change one of these values with another tool (for example set `LastActiveClick` to 3), then change an unrelated EzShell setting: the value is still 3.
- [ ] Change one of these five switches in EzShell, then change the same thing back outside EzShell (for example delete the registry value, or use **Restore**). Restart EzShell: it must not apply the switch again, and the settings window must show the current Windows state.
- [ ] **Open File Explorer options** opens the Windows folder options.

## 6. Settings window
- [ ] Opens from the tray icon, from the **EzShell Settings** shortcut, and from the **EzShell settings** link at the bottom of the classic Start menu.
- [ ] Every page opens without errors; light and dark themes both look right, including the scroll bars. Maximized, switches stay near their labels.
- [ ] Every option has an on/off control or a choice.
- [ ] The six Explorer switches show what Windows has now each time you open the window.
- [ ] Changes apply by themselves about half a second after you change something (no Apply button), and the window never freezes.
- [ ] **Undo** (and **Ctrl+Z**) steps back through your changes; **Revert all** goes back to how things were when you opened the window.
- [ ] Settings that need it show an **Explorer restart** badge, and the **Restart Explorer now** button works (the taskbar comes back).
- [ ] **Reset page** on Explorer puts only that page's Windows settings back; on Start menu it resets the menu options but keeps your pins and folders.
- [ ] The search box (**Ctrl+F**) finds options on other pages and jumps to them.
- [ ] The Start menu preview on the Start menu page follows your show/hide, size and theme choices.
- [ ] The **Classic** and **Plain Windows 11** presets each apply cleanly, and change only EzShell's own features, not other Windows settings.
- [ ] Each **Open Windows ... settings** link (Start menu, Taskbar, Advanced) opens the matching Windows page.
- [ ] Export settings, change something, import: it comes back. Importing a random `.json` is refused politely. **Undo** also brings back the pins you had. Items on network paths are left out, and a message says how many. While another program has `settings.json` open, a message says nothing was imported, and your pins are still there after the next change.
- [ ] **Restore all Windows defaults** puts everything back the way it was before EzShell.
- [ ] Lock `settings.json` (open it in a program that blocks others), then start EzShell: a notification says the settings couldn't be read. Unlock it and start EzShell again: your settings and pins are back.
- [ ] Put one wrong value in `settings.json` and start EzShell: only that setting resets.
- [ ] Type `#12` as the tint, change another option and close: the option is saved and the tint is unchanged.
- [ ] Delete `settings-window.json` and open Settings at 150 to 200% scaling: the whole window is on screen.
- [ ] **Advanced → Language:** pick each one and click **Restart EzShell**, which only shows while the choice differs from the language in use. Settings opens again with one tray icon. The settings, the Start menu, the tray menu and messages are in that language, and no text is cut off. With **Same as Windows**, EzShell follows the Windows display language.
- [ ] **Restore all Windows defaults** also undoes changes made by an older build of EzShell.
- [ ] Close and reopen: the window remembers its size, position and last page. Unplug a second monitor: it still opens on screen.
- [ ] Keyboard: **Tab** and the arrow keys move through the page list, **Ctrl+1** to **Ctrl+6** switch pages, **Esc** closes.
- [ ] **About**: version and Windows build are shown; **Copy diagnostic info** copies text you can paste into a bug report. `ezshell.log` shows your user folder as `%UserProfile%`.

## 7. Accessibility
- [ ] Narrator (**Ctrl+Win+Enter**): press Win, then the arrow keys. Each row is read with its position, and folders say collapsed or expanded. Typing reads the top result.
- [ ] Narrator in Settings: Undo and the **Restart Explorer now** bar are read out.
- [ ] Turn a contrast theme on and off (**Left Alt+Left Shift+Print Screen**) with the menu open, then with Settings open: both change at once and everything is readable.
- [ ] Settings in dark mode, using **Tab**: the focused control always has a clear outline. Move one of your own folders up twice using only the keyboard.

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
- [ ] Uninstalling right after EzShell started works too: no copy keeps running.
- [ ] The uninstaller asks whether to delete settings and logs; both answers work.
- [ ] Nothing EzShell-related starts at the next sign-in.
