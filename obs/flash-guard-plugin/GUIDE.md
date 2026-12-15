# Flash Guard — streamer guide

Flash Guard is an OBS filter that slows down fast flashing in your stream. Flashing faster than three times
a second can trigger seizures in people with photosensitive epilepsy. Flash Guard measures flashing the way
the WCAG 2.3.1 guideline defines it. It only touches the parts of the image that flash; the rest of your
stream is left alone.

> Flash Guard **reduces** the risk. It is not a medical device, and it does not replace a photosensitivity
> test of your content.

Requires OBS Studio 31 or later, on macOS (12 or later, Intel or Apple Silicon) or Windows 10/11 (64-bit).

## 1. Install

Download the file for your system from the release page: `…-macos-universal.pkg` for a Mac,
`…-windows-x64.zip` for Windows. **Close OBS before installing.**

### macOS

The installer is not signed with a paid Apple developer certificate, so macOS blocks it the first time.
This is expected; here is how to open it anyway:

1. Double-click the `.pkg`. macOS says it cannot verify the developer. Click **Done** (or **OK**).
2. Open **System Settings → Privacy & Security**, scroll down to the message about the installer, and
   click **Open Anyway**. Confirm with your password or Touch ID.
3. Follow the installer.

On macOS 14 and older, you can instead right-click the `.pkg`, choose **Open**, then **Open** again.

### Windows

1. If Windows marked the download as coming from the internet, right-click the `.zip` → **Properties** →
   tick **Unblock** → **OK**. (If there is no Unblock box, skip this step.)
2. Extract the zip. You get a folder named `obs-flash-guard`.
3. Move that folder into `C:\ProgramData\obs-studio\plugins\`. Create the `plugins` folder if it does not
   exist. You should end up with `C:\ProgramData\obs-studio\plugins\obs-flash-guard\bin\64bit\obs-flash-guard.dll`.

Then start OBS.

## 2. Add the filter

Put Flash Guard on the scene your viewers see, so it covers everything: game, camera, alerts, videos.

1. In **Scenes**, right-click your scene → **Filters**.
2. Under **Effect Filters**, click **+** → **Flash Guard (photosensitivity)**.
3. Keep the default settings: they follow the WCAG thresholds.

If you switch between several scenes, the simplest way to cover all of them is a "master" scene: one scene
that contains your other scenes as sources, with Flash Guard on it.

## 3. The control page (optional)

Flash Guard includes a small control page: on/off and mode buttons, live meters (flashes per second, how
much of the image is being slowed down) and the settings. It runs inside OBS; there is nothing else to
install.

1. Open the Flash Guard filter settings: the first line shows the page address, normally
   `http://127.0.0.1:9002/`.
2. In OBS, open **Docks → Custom Browser Docks**, enter a name (for example *Flash Guard*) and that address,
   then **Apply**.
3. The page appears as a panel you can dock anywhere in the OBS window.

The page only accepts connections from your own computer.

## 4. Modes

| Mode | What it does |
|---|---|
| **Auto** (default) | Slows down only the areas that are flashing, and only while they flash. |
| **Always** | Slows down changes in the whole image, all the time. Safest, but fast motion looks smoother. |
| **Off** | Measures only, changes nothing. Useful to check your content. |

To see what Flash Guard is doing, tick **Tint filtered areas**: slowed-down areas get a blue tint.
**This tint is visible to your viewers**, so turn it off before going live.

## 5. Controlling it from other tools (OSC)

Musicians and power users can drive Flash Guard over OSC (Pure Data, Max, TouchOSC, Bitfocus Companion
with a Stream Deck…). Enable **Receive commands over OSC** and **Send state over OSC** in the filter
settings. The addresses are listed in the project README.

## Troubleshooting

- **The filter is not in the list:** OBS was open during installation, or the files are not in the right
  folder. Close OBS completely and check the install step again.
- **The control page does not load:** check the address shown in the filter settings. If another program
  uses port 9002, Flash Guard picks the next free one (9003, 9004…), and the settings show which.
- **OBS log:** Help → Log Files → View Current Log, then search for `obs-flash-guard`.
