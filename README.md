# EkosLive plugin for NINA

A [NINA](https://nighttime-imaging.eu/) plugin that connects NINA to
[EkosLive](https://ekoslive.com). With it, ekoslive.com and the StellarMate App
can watch and control a NINA PC from anywhere, the same way they control Ekos.
No open ports or port forwarding are needed: the plugin opens the connection
from the PC.

Maintainer: Jasem Mutlaq. License: [MPL-2.0](LICENSE.txt), the same as NINA.

## What works

- Sign in from NINA's plugin options. The password is encrypted for your
  Windows user.
- Mount: goto by RA and Dec, sync, park, unpark, tracking on and off and
  tracking mode, abort, and the live position.
- Camera: preview and loop with exposure, gain, offset, binning, frame type and
  filter; stop; cooling and cooler on and off.
- Filter wheel: change filter.
- Every image NINA shows appears on the website, including frames from your own
  NINA sequences.
- Devices chosen in NINA but not connected can be connected from the website.

## Not yet

- Goto by object name, and moving the mount with the direction pad.
- Starting NINA sequences from the website.
- Focus, guiding, plate solving, polar alignment, live stacking, cloud storage.
- The website still says "Ekos" in places and shows pages NINA can't fill.

## Requirements

- NINA 3.2 or newer on Windows.
- A free EkosLive account that owns one observatory. On the first connection
  EkosLive links this PC to it. If you own more than one, enter the name of the
  one to use in the plugin options.

## Install and use

Until the plugin is listed in NINA's plugin manager:

1. Download `EkosLive.<version>.zip` from the
   [latest release](https://github.com/ikarustechnologies/nina-plugin-ekoslive/releases),
   or a nightly zip from the latest run of the "Build" workflow.
2. Close NINA. Unzip into `%LOCALAPPDATA%\NINA\Plugins\3.0.0\EkosLive`.
3. Start NINA. Open Options > Plugins > EkosLive, enter your EkosLive username
   and password, and click Connect. The status line shows when you are connected.
4. Open ekoslive.com and sign in with the same account.

Settings are kept in `%LOCALAPPDATA%\NINA\EkosLive\settings.json`, outside the
plugin folder, so updates keep them. The plugin writes to NINA's own log, with
lines starting with "EkosLive:".

The machine ID is the same one the EkosLive NINA bridge uses, so a PC that used
the bridge keeps its observatory.

## How it works

EkosLive's website builds its equipment screens from INDI device properties and
an optical train, as KStars sends them. So the plugin describes NINA's mount,
camera and filter wheel as INDI devices plus one optical train named "NINA",
and reports KStars version 3.8.0 so the website turns on the matching features.
EkosLive itself needs no change.

| Folder | Job |
|---|---|
| `src/EkosLive.Core` | The EkosLive protocol: sign-in, the `/message/ekos` and `/media/ekos` sockets, INDI properties, preview frames and the command handling. No NINA or Windows code, so its tests run anywhere. |
| `src/EkosLive.Plugin` | The NINA plugin: the options page, settings, and `NinaEquipment`, which uses NINA's mount, camera, filter wheel and imaging services. It compiles the core sources in, so the plugin is one DLL. |
| `tests/EkosLive.Core.Tests` | Tests against a fake EkosLive server and a fake NINA. |

## Development

The core and its tests build on any system with the .NET 8 SDK:

```sh
dotnet test tests/EkosLive.Core.Tests
```

The plugin also builds on Linux (`EnableWindowsTargeting`), but only runs on
Windows inside NINA:

```sh
dotnet build src/EkosLive.Plugin -c Release
```

To try a local build, copy `EkosLive.dll` and `EkosLive.pdb` into
`%LOCALAPPDATA%\NINA\Plugins\3.0.0\EkosLive` while NINA is closed.

## Branches and releases

| What | Build |
|---|---|
| Push to `master` | Nightly: `EkosLive.<version>-nightly.<run>.zip`, kept as a workflow artifact. |
| Tag `X.Y.Z.W` | Release: `EkosLive.X.Y.Z.W.zip` and its NINA manifest, attached to a GitHub release. |

The version in `src/EkosLive.Plugin/Properties/AssemblyInfo.cs` is replaced by
the tag when releasing. Never move a published tag: NINA checks the zip's
checksum.

### Listing in NINA's plugin manager

1. Fork [isbeorn/nina.plugin.manifests](https://github.com/isbeorn/nina.plugin.manifests).
2. Add the release's manifest as `manifests/e/EkosLive/3.0.0/<version>/manifest.json`.
   For the first releases, add `"Channel": "Beta"` so only users who opt in to
   NINA's beta plugin channel see it.
3. Check it with `npm install` then `node gather.js` in the fork.
4. Open a pull request and answer the NINA team's review.

## AI assistance

Large parts of this plugin were written with the help of Claude, an AI
assistant by Anthropic. The maintainer reviews and tests the code before each
release. This is disclosed as NINA's plugin rules ask.
