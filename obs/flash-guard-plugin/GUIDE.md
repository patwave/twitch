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

Flash Guard is free, and its author earns no money from his software, so he does not pay for the yearly
code-signing licences (Apple Developer Program, Windows code-signing certificate). That is the only reason
macOS and Windows warn you about it: the installer is not signed, so macOS blocks it the first time.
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

## 6. Stream Deck (with Bitfocus Companion)

The Elgato Stream Deck app does not speak OSC, but **Bitfocus Companion** does. Companion is free, and it
drives Stream Deck devices in place of the Elgato app.

### Quick setup: import the ready-made page

1. Install Companion (version 5.1 or later) from bitfocus.io and start it. **Quit the Elgato Stream Deck
   app**: only one program can drive the device at a time.
2. Download
   [`flash-guard.companionconfig`](https://github.com/patwave/twitch/raw/main/obs/flash-guard-plugin/companion/flash-guard.companionconfig).
3. In Companion's web interface, open **Import / Export**, click **Import**, and choose the file. Companion
   offers to import the page: pick the page it goes to (an empty one, or it gets replaced) and let it
   create the **flash_guard** connection. If Companion asks to install the **Generic: OSC** module, accept.
4. In OBS, open the Flash Guard filter settings:
   - tick **Receive commands over OSC**, port `9001`;
   - tick **Send state over OSC**, host `127.0.0.1`, port `9000`.
5. Press **FILTERING** once: Flash Guard sends its state back and the mode button lights up.

The page holds the four buttons described below, already wired to `127.0.0.1`, port `9001` out and `9000`
in. To change a port, edit the **flash_guard** connection in Companion's **Connections** tab.

### Connect Companion to Flash Guard by hand

1. Install Companion and quit the Elgato app, as above.
2. In Companion's web interface, open **Connections**, add **Generic: OSC**, and set:
   - Target Hostname or IP: `127.0.0.1`
   - Target Port: `9001`
   - Protocol: `UDP`
   - **Listen for Feedback**: ticked, Source Port: `9000`
3. In OBS, open the Flash Guard filter settings:
   - tick **Receive commands over OSC**, port `9001`;
   - tick **Send state over OSC**, host `127.0.0.1`, port `9000`.

Only one program can listen on port 9000. If you already use it for something else, pick another port and
use the same number in both places.

### Buttons

The imported page already holds these buttons. To make them by hand: for each one, add the **action** in the
*Press* section, then the **feedback** and the style it applies.

| Button | Action | Feedback (style when true) |
|---|---|---|
| **AUTO** | Send integer — path `/obs/flash/mode`, value `0` | Listen for OSC messages (Integer) — path `/obs/flash/mode`, value `0`, `=` → blue background |
| **ALWAYS** | Send integer — path `/obs/flash/mode`, value `1` | same, value `1` → blue background |
| **OFF** | Send integer — path `/obs/flash/mode`, value `2` | same, value `2` → grey background |
| **FILTERING** | Send message without arguments — path `/obs/flash/query` | Listen for OSC messages (Integer) — path `/obs/flash/active`, value `1`, `=` → green background |

- The mode buttons light up from what Flash Guard reports back, so they stay right even if you change the
  mode in OBS or on the control page.
- The **FILTERING** button lights up while Flash Guard is slowing down part of the image. Pressing it asks
  Flash Guard to send its whole state again, which is useful right after starting Companion.
- With several Flash Guard filters, give each one its own address prefix in its settings (for example
  `/obs/flash2`) and use that prefix in the paths.

### No Stream Deck at hand?

Companion has an **emulator**, a virtual Stream Deck in your browser, reachable from its web interface. It
behaves like the device, so you can build and test the buttons before buying one.

## Troubleshooting

- **The filter is not in the list:** OBS was open during installation, or the files are not in the right
  folder. Close OBS completely and check the install step again.
- **The control page does not load:** check the address shown in the filter settings. If another program
  uses port 9002, Flash Guard picks the next free one (9003, 9004…), and the settings show which.
- **OBS log:** Help → Log Files → View Current Log, then search for `obs-flash-guard`.
