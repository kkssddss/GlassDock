# GlassDock

A macOS-style desktop shell for Windows 11, rendered in a liquid glass material:
a Dock that takes the taskbar's place, a small status block at the top right with
Control Center, a Launchpad, a Mission Control-style task view, and the desktop's
files tidied into folders.

![The Dock in its ice style](docs/images/dock-ice.gif)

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
6. **Language**: English by default. Builds with a language pack add Settings > System > Language.

## Screenshots

Rendered offscreen with built-in Windows apps and plain names (no personal data).

![The desktop with the Dock](docs/images/desktop.webp)

| Launchpad | Control Center |
|---|---|
| ![Launchpad](docs/images/launchpad.webp) | ![Control Center](docs/images/control-center.webp) |

| Settings | The aquarium style |
|---|---|
| ![Settings](docs/images/settings.webp) | ![The aquarium style](docs/images/aquarium.webp) |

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
- **Tray**: the notification-area programs come out of a chevron onto a glass sheet.
  - Click or right-click one, as on the taskbar.
  - Drag them to reorder them, or drag one onto the Dock to keep it there.
- **Desktop folders**: the desktop's files, sorted by type into a few folders. They live
  in the Dock, or on the desktop like Fences. Rest the pointer on a folder and it opens
  as a tree, closing again once the pointer leaves; click it to keep it open.
  - Drag a file or folder out of the tree onto the desktop, a folder or an app, as from Explorer.
  - Drag the folders along the Dock to reorder them.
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
  - **Aquarium**: a fish tank behind the Dock, with adjustable height.

### Top right

- **Status**: CPU / GPU, the time, the battery on a laptop, microphone / camera dots,
  and the Control Center switch. Rest the pointer on the time for the date, the weather
  and another city's time.
- **Clock panel**: weather and air quality ([Open-Meteo](https://open-meteo.com)), and a world clock.
- **Control Center**:
  - Speaker and microphone volume, mute and device.
  - Monitor brightness over DDC/CI.
  - Screen color: a warm white like True Tone, and Night Shift.
  - Color controls on NVIDIA GPUs.
  - A power button: lock, sleep, sign out, restart, shut down.
- **System panel**: CPU per core, GPU usage / temperature / VRAM, memory, network, disk.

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

The animals on the ice and the fish tank are drawn by code. Pictures put in
`src/GlassDock/Sprites` or `src/GlassDock/Textures` are ignored by git and only
built into your own copy.

Render the shell offscreen, with nothing personal in it (the animation above was made this way):

```powershell
GlassDock.exe --render-shell out.png dock-ice-slab:all:mix:frames80:x2:demo backdrop.jpg
```

## License

[MIT](LICENSE)
