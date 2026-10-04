# SpatialVideoConverter

Converts Apple spatial video (MV-HEVC, as an iPhone or Vision Pro records it) to and from the two
shapes ordinary tools can handle, on Windows:

| Command | From | To | Decodes? |
|---|---|---|---|
| `split` | spatial video | one MP4 per eye | no |
| `mvmux` | two one-eye MP4s | spatial video | no |
| `sbs` | spatial video | one side by side MP4 | yes, re-encoded |
| `sbs2mv` | side by side MP4 | spatial video | yes, re-encoded |

`split` and `mvmux` touch no picture: what comes back out of `mvmux` is what went into `split`,
byte for byte. The side by side pair cannot be exact, because the two eyes share one picture
there, so both directions decode and encode, through Media Foundation.

```
SharpSpatialVideo split  <spatial.mov> [outDir]
SharpSpatialVideo mvmux  <left.mp4> <right.mp4> <out.mov> [template=spatial.MOV]
SharpSpatialVideo sbs    <spatial.mov> [out.mp4] [bitrate] [frames] [rc=qp:22]
SharpSpatialVideo sbs2mv <sbs.mp4> <out-stem> [bitrate] [frames] [rc=qp:26] [template=spatial.MOV]
```

## Building

Windows only, .NET 10. The converter builds against working trees of two libraries checked out
next to this repository, because neither published package has what it needs yet:

```
C:\Git\SpatialVideoConverter
C:\Git\SharpMediaFoundationInterop   ICodecAPI support, past the 0.3.1 package
C:\Git\SharpMP4                      the SharpH265 fixes MV-HEVC parsing needs, past 0.3.0
```

```
dotnet build src\SpatialVideoConverter.sln
dotnet run --project src\SharpSpatialVideo -- split C:\Temp\IMG_7881.MOV
```

## Tests

Each conversion is checked against what ffmpeg decodes, not against itself. Windows has no
MV-HEVC decoder, so ffmpeg is the only independent answer to what the dependent view holds. The
tests need:

- a spatial video: `SHARPSPATIAL_SAMPLE`, or an iPhone recording at `C:\Temp\IMG_7881.MOV`;
- an ffmpeg built with MV-HEVC support: `SHARPSPATIAL_FFMPEG`, then `PATH`, then
  `%USERPROFILE%\Downloads\ffmpeg-master-latest-winarm64-gpl\bin`.

Without either they report inconclusive rather than pass, since neither can be checked in.

```
dotnet test src\SharpSpatialVideo.Tests
```

Two traps when running ffmpeg by hand: `-pix_fmt gray` silently converts limited range to full,
so every frame then differs for no reason - compare in `yuv420p`; and framemd5 interleaves the
audio track, so only stream 0 is the video.
