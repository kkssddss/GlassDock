# GlassDock

A macOS-style desktop shell for Windows 11, rendered in a liquid glass material:
a Dock that takes the taskbar's place, a Control Center, a Launchpad, a Mission
Control-style task view, and the desktop's files on cards at the screen's edge.

![The desktop with the Dock](docs/images/desktop.webp)

> Status: preview. Everything below works, but it is young; expect rough edges.

## Download and run

You need Windows 11 (64-bit). There is nothing to install.

1. Download **GlassDock.zip** from the [latest release](https://github.com/kkssddss/GlassDock/releases/latest).
2. Unzip it into a folder you will keep, for example `D:\GlassDock`. Don't move or delete it later.
3. Double-click **GlassDock.exe**.
   - If Windows shows a blue "Windows protected your PC" box, click **More info**, then **Run anyway**.
     The program isn't code-signed, which is why Windows asks.
4. **Quit**: right-click an empty part of the Dock, then **Quit GlassDock**.
   - The taskbar and desktop icons come back at once.
   - They also come back if GlassDock closes unexpectedly.
5. **Start with Windows** (optional): turn it on in Settings (right-click the Dock).
6. **Language**: English. Builds with a language pack ask at the first start, and add Settings > General > Language.

## Screenshots

Rendered offscreen with built-in Windows apps and plain names (no personal data). The backdrop is
[The 6th Station](https://dribbble.com/shots/17045694-The-6th-Station-Spirited-Away) by Louis Coyle; it isn't part
of GlassDock or covered by its license.

The desktop's files on cards at the screen's edge, folders opening level by level:

![Cards at the edge of the screen](docs/images/cards.webp)

| A file's menu | Control Center |
|---|---|
| ![A file's menu](docs/images/file-menu.webp) | ![Control Center](docs/images/control-center.webp) |

![Launchpad](docs/images/launchpad.webp)

![Settings](docs/images/settings.webp)

The ice style, with its animals:

![The Dock in its ice style](docs/images/dock-ice.webp)

The soft style (Neumorphism): the apps in one long bar, and the panels and Settings soft too.

![The Dock in its soft style](docs/images/soft.webp)

| Control Center, soft | Settings, soft |
|---|---|
| ![Control Center in the soft style](docs/images/soft-cc.webp) | ![Settings in the soft style](docs/images/soft-settings.webp) |

## Features

### The Dock

- **Takes the taskbar's place.** The Windows taskbar is hidden while GlassDock runs
  and always comes back, even if GlassDock is killed (a tiny guard process restores it).
- **Mirrors the taskbar**: pinned apps in taskbar order, then running ones, plus your own icons.
- **Behaves like the taskbar**:
  - Click to open, switch to, or minimize an app. Hover over an icon for live window previews.
  - Middle-click or Shift+click opens a new window. Ctrl+Shift+click runs it as administrator.
    Ctrl+click cycles through its windows.
  - Drop files on an app to open them with it.
  - An app that asks for attention (a new message) bounces and glows until you look.
  - Right-click Start for lock, sleep, sign out, restart and shut down.
  - Right-click shows the app's jump list: its tasks (Chrome's *New window*, for example)
    and its recent files and folders. These are read from Windows' own lists only when
    the menu opens.
  - A dot marks what is running, a program with only a tray icon too.
- **Switches to apps running as administrator** (many games), and minimizes and closes them, without being
  an administrator itself. If Windows still refuses, Settings > General > Run as administrator does it.
- **Hides itself** (optional): its icons drop off the bottom of the screen once the pointer leaves, and come back
  when it touches the edge. An app with news pokes its icon out.
- **Tray**: the notification-area programs come out of a chevron onto a glass sheet, the same ones as in Windows' own.
  - Click, double-click or right-click one, as on the taskbar.
  - Drag them to reorder them, or drag one onto the Dock to keep it there.
- **Placement**: drag the Dock anywhere and set its width and height.
- **Dock controls icon**: a small panel with the style, icon size, magnification and height,
  and a link to the rest of the Dock's settings.
- **Icon and text colors follow what's behind the Dock.** Or pick the text's color: see-through,
  a few fixed colors or your own, and how opaque it is.
- **Styles**:
  - **Plain**: just the icons.
  - **Glass**: a clear liquid glass slab.
  - **Line**: no slab, just a thin line under the icons.
  - **Ice**: snow under the icons. Penguins and yetis can walk, slide and roll across it.
  - **Soft**: Neumorphism. A pale blue-white slab (or light grey, or dark) with the apps in one
    long bar raised softly out of it (or each on a button of its own); the panels and the Settings
    window turn soft too. Its tone, whiteness, see-through, depth and roundness can be set.

### The desktop's files

- **Cards at a screen edge** (left, right, top or bottom), one for each kind of file: apps, folders, documents,
  pictures, media, archives, other. Touch a card and it slides out; nothing on disk is moved.
- **Folders open level by level** beside it, three at most by default.
- **The usual file menu**: open with, cut, copy, paste, delete (to the Recycle Bin), rename, create shortcut, properties,
  and Windows' own full menu under *Show more options*. Right-click a card's empty part for a new folder or file.
- **Cards of your own**: the + makes one; drop files on it. Right-click its tab to rename, recolor or remove it.
- **A new file shows itself**: its card peeks out for a few seconds with a red dot.
- Drag files out onto the desktop, a folder or an app, as from Explorer.

### Status and Control Center

In the Dock by default, or a block of their own anywhere on the screen.

- **Status**: CPU / GPU, the time, the battery on a laptop, microphone / camera dots, and the Control Center switch.
- **Clock panel**: the date and the month, weather and air quality ([Open-Meteo](https://open-meteo.com)), and a world clock.
- **Control Center**: hover over anything in it to see what it does.
  - Speaker and microphone volume, mute and device.
  - Monitor brightness over DDC/CI.
  - Screen color: a warm white like True Tone, and Night Shift.
  - More: the monitor's own settings, HDR, and the GPU's colors (NVIDIA; AMD too, not yet tried on a real one).
  - A power button: lock, sleep, sign out, restart, shut down.
- **System panel**: CPU per core, GPU usage / temperature / VRAM, memory, network, disk, the programs using the most,
  and a Task Manager button. A small card warns when a program uses far too much.

### More

- **Launchpad**: every app on a full-screen frosted page; just type to search.
- **Task view**: every window flies into a grid of live thumbnails, like Mission Control.
- **Settings window**: four pages (Dock, Desktop, Time & weather, General); every change
  applies immediately and is saved to `%APPDATA%\GlassDock\config.json`.
- **Screenshots**:
  - GlassDock's windows are left out of screen capture, so the glass never refracts itself.
  - They still appear in screenshots: the usual screenshot keys are watched and let them
    back in for the shot.

## Liquid glass

![Liquid glass render](docs/images/liquid-glass-render.png)

Each piece of glass is a rounded rectangle drawn by one pixel shader
([`Glass.hlsl`](src/GlassDock/Graphics/Shaders/Glass.hlsl)):

- **Refraction**: near the rim the backdrop is bent inward, strongest at the
  edge and flat in the middle, like the edge of a convex lens.
- **Dispersion**: red, green and blue are bent by slightly different amounts.
- **Frost**: the backdrop can be mixed with a lightly or heavily blurred copy
  ([`Blur.hlsl`](src/GlassDock/Graphics/Shaders/Blur.hlsl)).
- **Reflections**: a thin specular rim and a wider glow on the side facing the
  light, a weaker rim on the opposite side, and a faint surface sheen.
- **Shadow**: a soft drop shadow outside the edge.

## Build

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) and Windows 11.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1            # debug build
powershell -ExecutionPolicy Bypass -File build.ps1 -Release   # release build -> artifacts\GlassDock
```

Builds run at idle CPU priority so they don't disturb a game in the foreground.

The animals on the ice are drawn by code. Pictures put in `src/GlassDock/Sprites`
are ignored by git and only built into your own copy.

Render the shell offscreen, with nothing personal in it (the animation above was made this way):

```powershell
GlassDock.exe --render-shell out.png dock-ice-slab:all:mix:frames80:x2:demo backdrop.jpg
```

## License

[MIT](LICENSE)
