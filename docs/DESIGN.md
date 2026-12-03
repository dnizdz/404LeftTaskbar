# DESIGN.md - StartMenu

Classic two-column Start menu, dark, matching Windows 11 dark mode. Opens bottom-left above the taskbar.

## Layout (440 x 580 px)

```
+--------------------------------------+-----------------+
| [ Search programs and files       ]  | <user name>     |
+--------------------------------------+-----------------+
| Pinned                               | Documents       |
|   app                                | Downloads       |
|   app                                | Pictures        |
| ------------------------------------ | Music           |
| All Programs (tree, folders expand)  | This PC         |
|   folder >                           | --------------- |
|   app                                | Control Panel   |
|   ...                                | Settings        |
|                                      | Run...          |
|                                      | --------------- |
|                                      | [Shut down] [v] |
+--------------------------------------+-----------------+
```

- Left column 280 px: search box, pinned list, separator, All Programs list.
- Right column 160 px: user name, shell folders, system links, power button with menu (Sleep, Restart, Shut down, Sign out, Lock).
- Typing anywhere moves focus to search; results replace the left list. Enter launches first result. Esc closes.
- Closes on focus loss, Esc, or Win key press.

## Colors

| Token | Value | Use |
|---|---|---|
| bg | #202020, 96% opacity | window background |
| bg-right | #2B2B2B | right column |
| surface-hover | #FFFFFF at 8% | row hover |
| surface-press | #FFFFFF at 4% | row pressed |
| accent | system accent color (read from registry), fallback #0078D4 | selection, search focus border |
| text | #FFFFFF | primary text |
| text-muted | #A0A0A0 | section labels, separators |
| border | #3A3A3A | window border 1 px, separators |

## Type

- Font: Segoe UI (system). Section labels Segoe UI Semibold.
- Sizes: body 13 px, section label 11 px, user name 14 px.

## Spacing and shape

- Row height 32 px, icon 20 px, icon-text gap 10 px, row padding 8 px horizontal.
- Window corner radius 8 px, row corner radius 4 px.
- Column padding 8 px.

## Components

- Row: icon + label, hover = surface-hover, keyboard focus = 1 px accent border.
- Folder row: chevron ">" on the right; click expands inline (indent 16 px).
- Search box: 32 px high, bg #2D2D2D, 1 px border, accent border on focus.
- Power button: label + split arrow opening a dropdown menu.

## Taskbar (left edge, 124 px wide, full height)

```
+------------+
|  [logo]    |  Start button, 44 px high, opens the menu at the top-left
|------------|
| [i] Chrome |  one row per open window: icon 16 px + title, 30 px rows
| [i] Excel  |  active window = bg #33FFFFFF, hover = surface-hover
| ...        |  click: activate, or minimize if already active
|            |  right-click: Minimize, Maximize, Close window
|------------|
| [] [] [] []|  tray: other apps' icons, 24 px cells, 16 px icons, wraps
|            |  left/right/double click go to the app; tooltip = app's tip
| W  V  B 87 |  status row: Wi-Fi bars, speaker, battery + percent
|            |  click: Quick settings (Win+A); scroll on speaker: volume +-2%
|            |  tooltips: network name + signal, volume %, battery % + charging
| Desktop    |  show desktop (Win+D)
|  15:24     |  clock, 3 lines: time 14 px, day, date 11 px muted
|  Thursday  |  click: notification center (Win+N)
| 03/12/2026 |
+------------+
```

- Background #1C1C1C solid, right border 1 px #3A3A3A.
- Status icons are vector-drawn, white #FFFFFF; inactive parts #55FFFFFF. Battery fill: white, green #6CCB5F while charging, red #E81123 under 20%. Wi-Fi: 4 bars by signal; dim bars when offline; full bars and "Wired" tooltip on Ethernet. Speaker: 0-2 waves by level, an "x" when muted. No battery icon on machines without a battery.
- Registered as an app bar, so maximized windows stop at its edge.
- Right-click on empty bar area: Task Manager, Exit (restores the Windows taskbar).

## Taskbar order

- Each window and each pin is its own button. Drag any button to reorder; pin order is saved.
- A pinned app's windows open next to its pin; the pin hides while the app has windows and comes back in the same place.
- Win+1..9 opens the n-th button as shown: a pin launches, a window comes to the front (no cycling, no minimize).

## Menus and tooltips

- Right-click menus: bg #2B2B2B, border #3A3A3A, radius 8, padding 4, min width 200. Rows 32 px, padding 12, radius 4, hover #14FFFFFF. Separator 1 px #3A3A3A.
- Tooltips: bg #2B2B2B, border #3A3A3A, radius 4, padding 8x4, 12 px.

## Text rule

Keyboard characters only in UI strings (use "...", ">", "-"; no special glyphs).
