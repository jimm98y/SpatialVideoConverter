# SpatialVideoConverter

Converts Apple spatial video (MV-HEVC, as an iPhone or Vision Pro records it) to and from the two
shapes ordinary tools can handle:

| Command | From | To | Decodes? |
|---|---|---|---|
| `split` | spatial video | one MP4 per eye | no |
| `mvmux` | two one-eye MP4s | spatial video | no |
| `sbs` | spatial video | one side by side MP4 | yes, re-encoded |
| `sbs2mv` | side by side MP4 | spatial video | yes, re-encoded |

`split` and `mvmux` touch no picture: what comes back out of `mvmux` is what went into `split`,
byte for byte. The side by side pair cannot be exact, because the two eyes share one picture
there, so both directions decode and encode, with the system's HEVC codecs.

[How it works](HOW-IT-WORKS.md) explains what each command does to the video, and what the GUI does to
play it.

```
SpatialVideoConverterCLI split  <spatial.mov> [outDir]
SpatialVideoConverterCLI mvmux  <left.mp4> <right.mp4> <out.mov> [template=spatial.MOV]
SpatialVideoConverterCLI sbs    <spatial.mov> [out.mp4] [bitrate] [frames] [rc=qp:22]
SpatialVideoConverterCLI sbs2mv <sbs.mp4> <out-stem> [bitrate] [frames] [rc=qp:26] [template=spatial.MOV]
```

The repository is three projects:

| Project | What it is |
|---|---|
| `SharpSpatialVideo` | the converter, as a library: the four commands are `SpatialVideoCommands` |
| `SpatialVideoConverterCLI` | the command line above |
| `SharpSpatialVideoGUI` | a window that plays a spatial video, both eyes side by side, and runs the four commands from its File menu |

The GUI plays each eye from a source of its own - the base layer's decoded alone, the dependent
layer's out of the stream both views are rewritten into - through SharpMediaFoundationInterop's
`VideoControlD3D` and `StereoVideoSource`: it seeks, plays fast and backwards, and the eye button
on its bar shows one eye alone. `SharpSpatialVideoGUI <spatial.mov>` opens one at start.

## Building

.NET 10. The library and the command line are plain `net10.0`: `split` and `mvmux` run on Windows,
macOS and Linux, as they decode nothing. `sbs` and `sbs2mv` decode and encode HEVC with the codecs
SharpMediaFoundationInterop finds: Media Foundation's on Windows 10 1809 or later, VideoToolbox's on
macOS 11 or later, GStreamer's on Linux (x265 and libav, or VA-API's), and elsewhere say there is
no codec. The GUI is WPF, and Windows only.

The converter builds against working trees of two libraries checked out
next to this repository, because neither published package has what it needs yet:

```
C:\Git\SpatialVideoConverter
C:\Git\SharpMediaFoundationInterop   ICodecAPI support, past the 0.3.1 package; the GUI's player
C:\Git\SharpMP4                      the SharpH265 fixes MV-HEVC parsing needs, past 0.3.0
```

```
dotnet build src\SpatialVideoConverter.sln
dotnet run --project src\SpatialVideoConverterCLI -- split C:\Temp\IMG_7881.MOV
dotnet run --project src\SharpSpatialVideoGUI -- C:\Temp\IMG_7881.MOV
```

## Tests

Each conversion is checked against what ffmpeg decodes, not against itself. Windows has no
MV-HEVC decoder, so ffmpeg is the only independent answer to what the dependent view holds. The
tests need:

- a spatial video: `SHARPSPATIAL_SAMPLE`, or an iPhone recording at `C:\Temp\IMG_7881.MOV`;
- an ffmpeg built with MV-HEVC support (7.1 or later): `SHARPSPATIAL_FFMPEG`, then `PATH`, then a
  build unpacked into the Downloads folder (`ffmpeg`, `<folder>/ffmpeg` or `<folder>/bin/ffmpeg`,
  newest first), on any OS. One without MV-HEVC support, such as an older system ffmpeg, is passed
  over.

Without either they report inconclusive rather than pass, since neither can be checked in.

```
dotnet test src\SharpSpatialVideo.Tests
```

Two traps when running ffmpeg by hand: `-pix_fmt gray` silently converts limited range to full,
so every frame then differs for no reason - compare in `yuv420p`; and framemd5 interleaves the
audio track, so only stream 0 is the video.
