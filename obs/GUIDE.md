# Gentle Stream — streamer guide

*[Version française](GUIDE.fr.md)*

Gentle Stream is two free OBS filters that make your stream easier to watch and listen to for people with
sensory sensitivities:

- **Flash Guard** (video) slows down fast flashing. Flashing faster than three times a second can trigger
  seizures in people with photosensitive epilepsy.
- **Sound Guard** (audio) softens what hurts people with hyperacusis: sudden attacks, passages much louder
  than the rest, and harsh high frequencies. It is made for live music, including experimental music, and
  tries to leave the music itself alone.

One control page, docked in OBS, shows what both filters are doing and lets you change their settings
while you stream.

> Gentle Stream **reduces** discomfort and risk. It is not a medical device. It does not replace a
> photosensitivity test of your content, and it does not make a loud stream safe for everyone.

Requires OBS Studio 31 or later, on macOS (12 or later, Intel or Apple Silicon) or Windows 10/11 (64-bit).
You can install one filter, or both.

## 1. Install

- **Windows:** one installer for both filters, `gentle-stream-…-windows-x64-setup.exe`, on the
  [Gentle Stream 0.2.0](https://github.com/patwave/twitch/releases/tag/gentle-stream/0.2.0) release page.
- **macOS:** one `…-macos-universal.pkg` per filter, on the same
  [Gentle Stream 0.2.0](https://github.com/patwave/twitch/releases/tag/gentle-stream/0.2.0) release page.

Newer versions, when there are some, are listed on the [releases page](https://github.com/patwave/twitch/releases).
**Close OBS before installing.**

### Why your computer warns you

Gentle Stream is free, and its author earns no money from this software. Because of that, there is no
budget for the yearly code-signing licences (Apple Developer Program, Windows code-signing certificate).
That is the only reason macOS and Windows warn you: the files are not signed, so the system does not know
who made them. This is expected. Here is how to get past the warning.

### macOS

1. Double-click the `.pkg`. macOS says it cannot verify the developer. Click **Done** (or **OK**).
2. Open **System Settings → Privacy & Security**, scroll down to the message about the installer, and
   click **Open Anyway**. Confirm with your password or Touch ID.
3. Follow the installer.

On macOS 14 and older, you can instead right-click the `.pkg`, choose **Open**, then **Open** again.

### Windows

1. Double-click `gentle-stream-…-setup.exe`. Windows shows **Windows protected your PC**: click
   **More info**, then **Run anyway**. Windows then asks to allow changes: click **Yes**. The filters go
   into the OBS folder shared by all users, which needs this permission.
2. Pick a language, then the filters: both are ticked, untick one to install only the other.
3. Click **Install**. If OBS is open, the installer asks you to close it first.
   It also installs the Microsoft Visual C++ runtime that OBS and the filters need, if your computer does
   not have it yet (useful on a computer that is not connected to the internet).

To remove Gentle Stream: **Settings → Apps → Installed apps → Gentle Stream (OBS filters) → Uninstall**.

Without the installer, each filter release page also has a `…-windows-x64.zip`: extract it, and move
the `obs-flash-guard` or `obs-sound-guard` folder into `C:\ProgramData\obs-studio\plugins\` (create the
`plugins` folder if needed). If Windows marked the zip as coming from the internet, first right-click it →
**Properties** → tick **Unblock**.

Then start OBS.

## 2. Video: Flash Guard

Put Flash Guard on the scene your viewers see, so it covers everything: game, camera, alerts, videos.

1. In **Scenes**, right-click your scene → **Filters**.
2. Under **Effect Filters**, click **+** → **Flash Guard (photosensitivity)**.
3. Keep the default settings: they follow the WCAG thresholds.

If you switch between several scenes, the simplest way to cover all of them is a "main" scene that contains
your other scenes as sources, with Flash Guard on it.

| Mode | What it does |
|---|---|
| **Automatic** (default) | Slows down only the areas that are flashing, and only while they flash. Movement stays sharp: only the brightness of the area is slowed down. |
| **Always** | Slows down brightness changes in the whole image, all the time. Safest, but bright scenes and cuts fade in more slowly. |
| **Off** | Measures only, changes nothing. Useful to check your content. |

To see what Flash Guard is doing, tick **Tint filtered areas**: slowed-down areas get a blue tint.
**This tint is visible to your viewers**, so turn it off before going live.

By default, Flash Guard follows the WCAG size rule: a flashing spot counts only if it covers at least a
quarter of a 10° field of view, about 3 % of the screen. Small spots, such as film grain or the
flicker of an old black-and-white film, are left alone. Tick **Also slow down small flashing spots** to
slow them down too: stricter, but old films and busy footage get smeared more often.

## 3. Audio: Sound Guard

Put Sound Guard on your **music** only: the audio interface, the mixer input or the media source that
carries it. Not on your microphone, since it is not made for speech.

1. In the **Audio Mixer**, click the three dots (or the gear) next to your music source → **Filters**.
2. Under **Audio Filters**, click **+** → **Sound Guard (hyperacusis)**.
3. Choose a preset (see below).

### Keep sound and image in sync

To soften an attack *before* it reaches your viewers, Sound Guard listens 20 ms ahead, which delays your
music by 20 ms. Most people will never notice. If you play on camera and want it exact, add a
**Render Delay** filter of 20 ms on your camera (or on the scene). If you change **Look-ahead** in the
advanced settings, use the same value there.

### Hear what your viewers hear

By default OBS does not play a source back to you. To listen through Sound Guard: **Edit → Advanced Audio
Properties**, then set your music source's **Audio Monitoring** to **Monitor and Output**, and pick your
headphones in **Settings → Audio → Monitoring Device**.

### Presets

| Preset | For whom |
|---|---|
| **Gentle** (default) | Rarely touches the music. Softens sudden attacks, very loud passages and harsh highs only when they clearly stand out. |
| **Balanced** | In between. |
| **Protect** | For viewers who are sensitive. Acts earlier and more strongly. |
| **Custom** | Your own settings, kept: moving any setting switches to Custom, and choosing Custom again brings your settings back. |

What Sound Guard does, in plain words:

- **Sudden attacks.** A sound that jumps from quiet to loud in a few milliseconds makes people jump. Sound
  Guard stretches such a jump over about 0.1 s (Gentle) to 0.3 s (Protect). Repeated hits at the same
  level are left alone: only the first one is softened.
- **Loud passages.** It learns the usual level of your music over the last few minutes. A passage much
  louder than that is turned down, gently: it stays louder than the rest, just less overwhelming.
- **Harsh highs.** It watches six high bands, from 2.5 kHz to 14 kHz. When one of them is much stronger
  than in natural sound, or much louder than your usual level, that band only is turned down.

It needs about ten seconds of music to learn your usual level. Until then, only sudden attacks are softened.

The main settings are on top of the filter properties; everything else is under **Advanced settings**, with
a tooltip for each.

## 4. The control page

![The Gentle Stream control page, with sample data](docs/control-page.png)

The control page shows both filters in one panel, live: what each one is doing right now, a curve of the
last 30 seconds, the preset and mode buttons, and the main settings. It runs inside OBS; there is nothing
else to install. It never flashes and never makes a sound.

### Add it as a dock

1. Open the properties of either filter. The first line shows the page address: `http://127.0.0.1:9002/`
   for Flash Guard, `http://127.0.0.1:9020/` for Sound Guard. Either address shows both filters.
2. In OBS, open **Docks → Custom Browser Docks**, enter a name (for example *Gentle Stream*) and that
   address, then **Apply**.
3. The page appears as a panel. Drag it wherever you like in the OBS window; it fits a narrow column.

Only add it once. The page finds both filters by itself and shows only the ones that are running. If OBS
is closed, it waits and reconnects. It only accepts connections from your own computer.

### Read the curve

Each filter has a curve of the last 30 seconds; the right edge is now.

- The **thin line at the top** means nothing is being changed.
- The **golden area hanging below it** shows how much was softened, moment by moment. The deeper it hangs,
  the more the filter is working.
- For **Sound Guard**, the depth is the reduction in decibels, broadband or in the strongest high band. The
  number at the top right is the reduction right now.
- For **Flash Guard**, the depth is the number of flashes per second; the grey line marks 3 per second,
  the danger threshold.

Above the curve, a short sentence says what the filter did over the last few seconds: "Listening. Nothing
to soften.", "Softening sudden attacks and taming harsh highs around 5 kHz."… When a filter is working, its
sentence turns golden. A new action shows up at once; otherwise the sentence stays put for a few seconds,
so you have time to read it.

Below it, a quieter line keeps what happened in the last three minutes, so actions that followed each other
quickly are not lost: "Earlier: sudden attacks a moment ago; harsh highs around 10 kHz 2 minutes ago."

If your system asks apps to reduce motion, the curve is redrawn only when new data arrives.

## 5. Hotkeys and Stream Deck

### Sound Guard presets on a key

Each Sound Guard filter has one hotkey per preset: **Settings → Hotkeys**, then look for the filter name
("Sound Guard: Protect preset", and so on). With the Elgato Stream Deck app, use its **Hotkey** action and
press the same key combination.

### Bitfocus Companion

The Elgato app does not speak OSC, but **Bitfocus Companion** does. Companion is free, and it drives Stream
Deck devices in place of the Elgato app. Only one of them can drive the device at a time.

**Flash Guard: ready-made page.**

1. Install Companion (version 5.1 or later) from bitfocus.io and start it. Quit the Elgato app.
2. Download
   [`flash-guard.companionconfig`](https://github.com/patwave/twitch/raw/main/obs/flash-guard-plugin/companion/flash-guard.companionconfig).
3. In Companion's web interface, open **Import / Export** → **Import**, and choose the file. Let it create
   the **flash_guard** connection, and accept if it asks to install the **Generic: OSC** module.
4. In OBS, in the Flash Guard filter settings, tick **Receive commands over OSC** (port `9001`) and
   **Send state over OSC** (host `127.0.0.1`, port `9000`).
5. Press **FILTERING** once: Flash Guard sends its state back and the mode button lights up.

The page has four buttons: **AUTO**, **ALWAYS**, **OFF** light up with the current mode, and **FILTERING**
lights up while part of the image is being slowed down.

**Sound Guard: by hand.**

1. In OBS, in the Sound Guard filter settings, tick **Receive commands over OSC** (port `9004`) and
   **Send state over OSC** (host `127.0.0.1`, port `9000`).
2. In Companion, open **Connections**, add **Generic: OSC**: target `127.0.0.1`, port `9004`, UDP. Sound
   Guard listens on its own port, so it needs its own connection even if you use the Flash Guard page.
3. Make one button per preset. Action: **Send string**, path `/obs/sound/preset`, value `gentle`,
   `balanced`, `protect` or `custom`.
4. To light a button with the current preset, add the feedback **Listen for OSC messages**, path
   `/obs/sound/preset`, and tick **Listen for Feedback** on a connection whose source port is `9000`
   (the Flash Guard connection already does). Send `/obs/sound/query` once to get the current state.

Only one program can listen on port 9000. If you already use it for something else, pick another port and
use the same number in OBS and in Companion.

Companion has an **emulator**, a virtual Stream Deck in your browser: you can build and test buttons before
buying a device.

## 6. OSC reference

For musicians and power users (Pure Data, Max, TouchOSC…). Each filter has an address prefix in its
settings; with several filters of the same kind, give each its own prefix (for example `/obs/sound2`).

**Flash Guard** listens on `9001` and sends to `9000`, prefix `/obs/flash`.

| Address | Direction | Value |
|---|---|---|
| `/obs/flash/mode` | in and out | `0`, `1`, `2` or `auto`, `always`, `off` |
| `/obs/flash/max_rate` | in and out | flashes per second allowed, 0.5 to 3 |
| `/obs/flash/trigger` | in and out | detection threshold, 1 to 3 |
| `/obs/flash/hold` | in and out | seconds, 0.5 to 5 |
| `/obs/flash/debug` | in and out | `0` or `1`: tint filtered areas |
| `/obs/flash/small_spots` | in and out | `0` or `1`: also slow down small flashing spots |
| `/obs/flash/query` | in | no argument: sends settings and state back |
| `/obs/flash/rate` | out | flashes per second, most affected area |
| `/obs/flash/danger` | out | share of the image (0–1) above 3 flashes per second |
| `/obs/flash/area` | out | share of the image (0–1) being slowed down |
| `/obs/flash/active` | out | `1` while slowing down |

**Sound Guard** listens on `9004` and sends to `9000`, prefix `/obs/sound`.

| Address | Direction | Value |
|---|---|---|
| `/obs/sound/preset` | in and out | `gentle`, `balanced`, `protect`, `custom` (or `0` to `3`) |
| `/obs/sound/<setting>` | in and out | any setting by its key, for example `/obs/sound/ceiling_lu 6`; moving one switches to Custom |
| `/obs/sound/query` | in | no argument: sends the preset and main settings back |
| `/obs/sound/gain` | out | broadband reduction in dB (0 or less), every 100 ms |
| `/obs/sound/rise`, `/ceiling` | out | part due to sudden attacks, to loud passages |
| `/obs/sound/highs` | out | deepest high-band cut in dB |
| `/obs/sound/momentary`, `/reference` | out | current loudness and usual level, in LUFS |
| `/obs/sound/active` | out | `1` while reducing by more than 1 dB |

The setting keys are listed, with their limits, in the Sound Guard README.

## Troubleshooting

- **A filter is not in the list:** OBS was open during installation, or the files are not in the right
  folder. Close OBS completely and check the install step again.
- **The control page does not load:** check the address in the filter properties. If another program uses
  the port, the filter picks the next free one (9003, 9021…), and the properties show which.
- **The music sounds delayed against the video:** add the Render Delay filter described in section 3.
- **Sound Guard seems to do nothing at first:** it learns your usual level during the first ten seconds of
  music.
- **OBS log:** Help → Log Files → View Current Log, then search for `obs-flash-guard` or `obs-sound-guard`.

## Where the choices come from

Each threshold comes from published research or standards where one exists. The full tables, with every
setting, are in the [Flash Guard README](flash-guard-plugin/README.md) and the
[Sound Guard README](sound-guard-plugin/README.md).

- Flashing: WCAG 2.3.1, *Three Flashes or Below Threshold*,
  https://www.w3.org/WAI/WCAG22/Understanding/three-flashes-or-below-threshold
- Hyperacusis and sound tolerance: Tyler R. S. et al. (2014), *A review of hyperacusis and future
  directions*, American Journal of Audiology, doi:10.1044/2014_AJA-14-0010
- The unpleasant region, about 2.5 to 5.5 kHz: Kumar S. et al. (2008), *Mapping unpleasantness of sounds to
  their auditory representation*, JASA 124(6), https://pubmed.ncbi.nlm.nih.gov/19206807/
- Startle depends on rise time: https://pmc.ncbi.nlm.nih.gov/articles/PMC4393208
- Loudness measurement: ITU-R BS.1770 and EBU Tech 3341.

The high bands above 8 kHz do not come from a study: they were added after listening tests on very bright
experimental music.
