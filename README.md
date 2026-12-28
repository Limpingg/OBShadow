<div align="center">

# OBShadow

**Open-source instant replay for Windows, powered by OBS Studio.**

A free alternative to NVIDIA ShadowPlay / Instant Replay that sets itself up in one click.

[![Latest release](https://img.shields.io/github/v/release/Limpingg/OBShadow?label=release&color=6d5ef5)](https://github.com/Limpingg/OBShadow/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-6d5ef5)](LICENSE)
![Windows 10 and 11](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D6)

[Download](https://github.com/Limpingg/OBShadow/releases/latest) &nbsp;&bull;&nbsp; [Install](#install) &nbsp;&bull;&nbsp; [Features](#features) &nbsp;&bull;&nbsp; [Hotkeys](#hotkeys)

</div>

## About

OBShadow configures OBS Studio to keep a rolling replay buffer in the background, so you can save the last few minutes of gameplay with a single hotkey. An overlay lets you record, take screenshots, browse your clips and share them without ever opening OBS.

## Features

- **Instant Replay** keeps the last 30 seconds to 10 minutes in memory. Press a hotkey to save it as a clip.
- **Recording** starts and stops full-length recordings from the overlay or a hotkey.
- **Screenshots** are saved next to your clips with one key.
- **Overlay** opens a sidebar with Instant Replay, recording, screenshot and microphone controls.
- **Clip library** sorts clips and recordings into a folder per game, with thumbnails, sorting by date or size, and a built-in player.
- **Clip editor** trims a clip with handles on the timeline (or I and O keys), saves it as a new clip or replaces the original, and deletes clips to the Recycle Bin. Trimming runs on your graphics card and keeps the clip's quality.
- **Sharing** lets you copy the video file, or upload it to kappa.lol and get a link you can paste anywhere.
- **Microphone control** with device selection, an on/off toggle that works without restarting OBS, and optional RNNoise or Speex noise suppression.
- **GoXLR support** records every GoXLR channel and your mic, not just the default output, with optional separate tracks for editing. See [GoXLR](#goxlr).
- **Audio levels** turn each channel up or down in your clips, with live meters, without restarting OBS or stopping a recording. See [Audio levels](#audio-levels).
- **Levels for each app** (optional, without a GoXLR) records only the apps you pick, like your game, Discord and Spotify, each with its own slider and meter. See [Audio levels](#audio-levels).
- **Best for my PC** reads your graphics card, processor, memory and monitor, and picks the encoder, resolution, frame rate, quality and replay length that keep games smooth with good-looking clips. It runs on first setup and is one click in Settings > Video.
- **Instant save sound** you can change: several built-in sounds or your own WAV, with volume. It plays the moment you press the key.
- **Quiet updates** in the background, with patch notes under Settings > General > What's new.
- **Light in game**: recording runs on your graphics card's video chip, capture is capped to the recording frame rate even when your game runs at 300+ fps, and OBShadow never changes which CPU cores or priority OBS uses, so tools like Process Lasso stay in charge.
- **Game or desktop capture**, with desktop capture available for games with strict anti-cheat.
- **Hardware encoding** on NVIDIA, AMD and Intel, using H.264, HEVC or AV1 when your GPU supports it.
- **One-click setup and removal**, using its own OBS profile so your existing profiles are left alone.

## Install

1. Download `OBShadow-Setup.exe` from the [latest release](https://github.com/Limpingg/OBShadow/releases/latest).
2. Run it and click through the wizard. At the end it sets up OBS for you, which asks for admin approval once.

OBShadow shows up in **Settings > Apps** like any other app, and uninstalling it there puts OBS and Windows back the way they were. Your clips are kept.

Prefer no installer? Download `OBShadow.exe` instead, run it and click **Set up**. Or run this in PowerShell:

```powershell
irm https://raw.githubusercontent.com/Limpingg/OBShadow/main/install.ps1 | iex
```

> [!NOTE]
> The exe isn't code signed yet, so Windows SmartScreen may show a warning. Click **More info**, then **Run anyway**.

**Requirements:** Windows 10 or 11. OBS Studio 31 or newer is installed for you if it's missing or out of date.

## Updates

Open the overlay, click the gear, then **General**. **Check now** asks GitHub for the newest release, and **Update to x.y.z** downloads it, checks it against its published SHA-256 checksum and runs setup again. Recording pauses for about a minute while OBS restarts.

With **Check for updates** on (the default), the tray icon also checks once a day and lets you know when a new version is out. It never installs anything until you click **Update**, either in Settings or in the tray menu. The check is a single request to the GitHub API for this repo's latest release, and it sends nothing about you or your clips. Turn it off in the same place.

## Hotkeys

| Action | Default |
| --- | --- |
| Save the last few minutes | <kbd>Alt</kbd> + <kbd>F10</kbd> |
| Open the overlay | <kbd>Alt</kbd> + <kbd>X</kbd> |
| Start or stop recording | <kbd>Alt</kbd> + <kbd>F9</kbd> |
| Save a screenshot | <kbd>Alt</kbd> + <kbd>F1</kbd> |
| Turn Instant Replay on or off | <kbd>Alt</kbd> + <kbd>Shift</kbd> + <kbd>F10</kbd> |
| Turn the microphone on or off | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>M</kbd> |

All hotkeys can be changed in **Settings > Hotkeys**. While OBShadow is running these combinations belong to it, so a game that uses one of them won't receive it. Press <kbd>Delete</kbd> in a hotkey box to turn that hotkey off.

## Where your files go

| Type | Location |
| --- | --- |
| Clips | `Videos\Clips\<game>` |
| Recordings | `Videos\Recordings\<game>` |
| Screenshots | Next to your clips, in the game's folder |

Both folders can be changed in **Settings > Clips**, along with clip length and sorting by game.

## GoXLR

A GoXLR shows up in Windows as a separate output for each channel (Game, Chat, Music, System and Sample). Recorders that only listen to the default output, like ShadowPlay or OBS's Desktop Audio, miss whatever isn't sent to that one channel. When OBShadow finds a GoXLR during setup, it records every channel plus your mic, all mixed into one audio track that every player can play.

If you edit your clips, turn on **Settings > Audio > Separate audio tracks** to also get a track per channel:

| Track | Audio |
| --- | --- |
| 1 | Mix of all the tracks below, plus the sampler |
| 2 | Game |
| 3 | Chat |
| 4 | Music |
| 5 | System |
| 6 | Mic (Chat Mic) |

- Editors like DaVinci Resolve, Premiere or Audacity can use each track on its own. Windows' own players and the built-in preview may play only one track, often the mic, so leave separate tracks off unless you edit.
- Audio is recorded from what Windows sends to each GoXLR channel, before the GoXLR mixes it. Moving a fader or pressing a mute button on the GoXLR may not change the recording, so use [Audio levels](#audio-levels) to balance the channels in your clips.
- The sampler has no track of its own because OBS records at most six. It's still in the mix.
- With the microphone set to **Windows default**, OBShadow uses Chat Mic, not Broadcast Stream Mix, so your game and music aren't recorded twice. The overlay's microphone toggle mutes it everywhere.
- Turn this on or off in **Settings > Audio > GoXLR tracks**. If no GoXLR is plugged in when you set up or apply settings, OBShadow uses normal desktop audio instead.

## Audio levels

**Settings > Levels** has a slider for each channel OBShadow records: Game, Chat, Music, System, Sample and your mic with a GoXLR, or Desktop audio and your mic without one. Each slider goes from -30 dB to +20 dB. The change applies as soon as you let go, even in the middle of a recording, and OBS doesn't restart.

- The bar above each slider shows how loud that channel is right now, after your change. Green is comfortable, yellow is loud, and red is close to clipping.
- If your voice is hard to hear in clips, turn the mic up until its bar reaches about the same height as the game's while you talk.
- Double-click a slider, or drag it back to the mark, to return to 0 dB. You can also scroll over a slider to move it 1 dB at a time.
- Levels only change your clips and recordings. What you hear through your headphones stays the same.
- The mic's level is applied after noise suppression, so turning it up doesn't make the background noise harder to remove.
- Without a GoXLR, turn on **Settings > Audio > Levels for each app** and add apps to give each one its own slider. Only the apps you add are recorded, in place of all desktop audio, so anything you leave out stays out of your clips. It needs Windows 10 2004 or later, and an app needs a window open (minimized is fine).

## Stretched resolutions

If you play at a 4:3 resolution like 1280x960 stretched across a 16:9 monitor, turn on **Settings > Video > Stretch 4:3 games** so clips fill the frame the way the game looks to you. With it off, clips keep the 4:3 shape and get black bars on the sides. Either way the game is scaled with a sharp Lanczos filter.

Set up or apply settings with the game closed. OBShadow sizes the recording to your monitor's current resolution, and a fullscreen 4:3 game can change it while it runs.

## Sharing clips

**Upload to kappa.lol** sends the clip to [kappa.lol](https://kappa.lol), a free third-party file host, and gives you a public link. Uploads only happen when you click the button.

- Files can be up to 100 MB.
- Anyone with the link can watch the clip.
- kappa.lol stores your IP address and doesn't state how long it keeps files, so use **Delete** when you're done.

## What it changes on your PC

- Installs OBS Studio if you don't have it.
- Adds its own OBS profile and scene collection. Your other profiles stay as they are.
- Starts OBS in the tray at login. This can be turned off in settings.
- Runs OBS as a normal user by default. You can turn on **Run OBS as admin** in **Settings > Startup** to capture games that run as admin, but that lets any program running as you reach admin through OBS's script and config files, so only turn it on if you need it.
- Turns off Xbox Game Bar capture and the OBS exit warning.

**Remove** in the app puts all of that back. Your clips and OBS itself are kept.

## Privacy

OBShadow has no telemetry, analytics or accounts. It only goes online to:

- download the OBS installer from OBS's official GitHub releases (setup only, and only if OBS is missing or outdated; the installer must be signed by OBS Project, LLC or it isn't run),
- check this repo's latest release on GitHub once a day, if **Check for updates** is on, and download it only when you click **Update**, and
- upload a clip to kappa.lol, only when you click **Upload**.

## Good to know

- **Hitch when saving:** saving writes the whole clip at once. If your game hitches at that moment, save clips to a different drive than your games, ideally an SSD. With Process Lasso, keep obs64.exe and obs-ffmpeg-mux.exe off your game's cores.
- **Anti-cheat:** game capture uses OBS's own capture hook, which the big anti-cheats (VAC in CS2, FACEIT, Easy Anti-Cheat in Apex, Vanguard) allow, and it can't get you banned. If a game blocks it or your clips come out black, switch to desktop capture in Settings > Video, which doesn't touch the game. The overlay is a normal window and never injects into games.
- **Desktop capture** records the whole monitor, so notifications and the overlay can end up in clips.
- **Microphone:** your mic is recorded by default. Turn it off from the overlay if you don't want that.
- **DRM:** OBShadow doesn't get around DRM. Protected video should show up black in clips.
- **Crash recovery:** if OBS crashes, OBShadow skips the safe mode question so recording comes back on its own. This also means you won't be offered safe mode if a plugin keeps crashing OBS.
- **Old OBS plugins:** an outdated plugin can make OBS show a plugin load error when it starts. Just click OK.
- **GPU support:** only tested on NVIDIA so far. AMD and Intel should work, but haven't been tested yet.

## Building from source

Requires the [.NET SDK](https://dotnet.microsoft.com/download). The app targets .NET Framework 4.8, which is built into Windows.

```powershell
dotnet build OBShadow.csproj -c Release
```

The exe is written to `bin\Release\net48\OBShadow.exe`.

## Credits

OBShadow is based on [ShadBuffer](https://github.com/seandotnet/ShadBuffer) by sean, used under the MIT License.

## License

[MIT](LICENSE). OBShadow is not affiliated with or endorsed by the OBS Project or NVIDIA.
