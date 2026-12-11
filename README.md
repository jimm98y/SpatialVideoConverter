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

Built on:
1. [SharpMP4](https://github.com/jimm98y/SharpMP4) - reading and writing the MP4 and QuickTime files, and parsing the H.265 stream
1. [SharpMediaFoundationInterop](https://github.com/jimm98y/SharpMediaFoundationInterop) - the HEVC decoders and encoders, and the GUI's player

The library targets .NET Standard 2.0, .NET Framework 4.7.2, .NET 10 and .NET 11; the command line
.NET 11. `split` and `mvmux` run on Windows, macOS and Linux, as they decode nothing. `sbs` and
`sbs2mv` use the HEVC codecs the system has: Media Foundation's on Windows 10 1809 or later,
VideoToolbox's on macOS 11 or later, GStreamer's on Linux (x265 and libav, or VA-API's). Of .NET
Standard 2.0 and .NET Framework 4.7.2 they have Media Foundation's alone, as SharpMediaFoundationInterop
does there. `SpatialVideoCommands.CanTranscode` says whether the codecs are there. The GUI is WPF,
and Windows only.

[How it works](HOW-IT-WORKS.md) explains what each command does to the video, and what the GUI does to
play it.

```
SpatialVideoConverterCLI split  <spatial.mov> [outDir]
SpatialVideoConverterCLI mvmux  <left.mp4> <right.mp4> <out.mov> [template=spatial.MOV]
SpatialVideoConverterCLI sbs    <spatial.mov> [out.mp4] [bitrate] [frames] [rc=qp:22]
SpatialVideoConverterCLI sbs2mv <sbs.mp4> <out-stem> [bitrate] [frames] [rc=qp:26] [template=spatial.MOV]
```

From code, each command is a method of `SpatialVideoCommands` in the `SharpSpatialVideo` library,
and returns what it did as lines of text with an exit code:

```cs
using SharpSpatialVideo;

var result = SpatialVideoCommands.Split("IMG_9792.MOV", "eyes");
Console.WriteLine(result);

if (SpatialVideoCommands.CanTranscode)
    SpatialVideoCommands.Sbs("IMG_9792.MOV", "IMG_9792_sbs.mp4", new SbsOptions { Bitrate = 30_000_000 });
```

That is the library's whole public API, and a build fails if any of it disappears: see
[doc/public-api.md](doc/public-api.md).

The repository is three projects:

| Project | What it is |
|---|---|
| `SharpSpatialVideo` | the converter, as a library: the four commands are `SpatialVideoCommands` |
| `SpatialVideoConverterCLI` | the command line above |
| `SharpSpatialVideoGUI` | a window that plays a spatial video, both eyes side by side, and runs the four commands from its File menu |

The GUI plays each eye from a source of its own - the base layer's decoded alone, the dependent
layer's out of the stream both views are rewritten into - through SharpMediaFoundationInterop's
`GpuMediaControl` and `StereoMediaSource`: it seeks, plays fast and backwards, and the eye button
on its bar shows one eye alone. `SharpSpatialVideoGUI <spatial.mov>` opens one at start.

![The GUI playing a spatial video, both eyes side by side](https://raw.githubusercontent.com/jimm98y/SpatialVideoConverter/main/Screenshot.png)

## Tests

Each conversion is checked against what ffmpeg decodes, not against itself. Windows has no
MV-HEVC decoder, so ffmpeg is the only independent answer to what the dependent view holds. The
tests need:

- a spatial video: `IMG_9792.MOV`, an iPhone 15 Pro Max recording in the test project, or the one
  `SHARPSPATIAL_SAMPLE` names;
- an ffmpeg built with MV-HEVC support (7.1 or later): `SHARPSPATIAL_FFMPEG`, then `PATH`, then a
  build unpacked into the Downloads folder (`ffmpeg`, `<folder>/ffmpeg` or `<folder>/bin/ffmpeg`,
  newest first), on any OS. One without MV-HEVC support, such as an older system ffmpeg, is passed
  over.

Without ffmpeg they report inconclusive rather than pass, since it is not in the repository.

```
dotnet test src\SharpSpatialVideo.Tests
```

Two traps when running ffmpeg by hand: `-pix_fmt gray` silently converts limited range to full,
so every frame then differs for no reason - compare in `yuv420p`; and framemd5 interleaves the
audio track, so only stream 0 is the video.
