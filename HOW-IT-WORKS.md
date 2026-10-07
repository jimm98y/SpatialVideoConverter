# How it works

What the converter does to a video, command by command, and what is kept exactly and what is not. The tools
themselves are described in the [README](README.md).

## What a spatial video is

An iPhone or Apple Vision Pro records spatial video as **MV-HEVC**: HEVC with two *layers* in one video
track, one picture per eye in every access unit.

| | Layer 0 (base) | Layer 1 (dependent) |
|---|---|---|
| Eye (in iPhone recordings) | right | left |
| Coded | as ordinary HEVC, on its own | from its own earlier pictures *and* from the base picture beside it |
| Decodable alone | yes | no |

- **Eye order:** the base layer may be either eye; see [Which layer is which eye](#which-layer-is-which-eye).
  In iPhone recordings it's the right eye.
- **Dependent pictures:** most predict from the base picture of the same instant. Even the dependent
  layer's key frames are P pictures that predict *only* from it.

The catch is decoding. Windows has a single-layer HEVC decoder and no MV-HEVC decoder, so it can decode
the right eye, but it can't decode the left eye directly.

## Which layer is which eye

Apple's [HEVC Stereo Video Interoperability Profile](https://developer.apple.com/av-foundation/HEVC-Stereo-Video-Profile.pdf)
lets either eye be the base layer, and says where the file records which. Every command reads it the same
way (`EyeOrder`), trying three places in turn:

1. **The SEI.** The sample entry carries a *3D reference displays information* SEI message, whose
   `left_view_id` and `right_view_id` name each eye's view ID. The VPS extension gives each layer its view
   ID, through `layer_id_in_nuh`, `dimension_id` and `view_id_val` (Annex A of the profile). An iPhone
   recording has `left_view_id = 1` and `right_view_id = 0` over view IDs 0 and 1, so its base layer is the
   right eye. The profile recommends the opposite layout, but doesn't require it.
2. **The `stri` box.** Apple's spatial media file format specification (section 1.4.3) gives it only which
   eyes are present. For multiview coding "there is no implied ordering", so when both eyes are present it
   can't say which layer holds which. It decides only when it names one eye alone, as for a track that
   carries one eye.
3. **A fallback.** Where neither says, the base layer is taken as the right eye, as iPhone recordings have
   it. That was measured from the disparity between their decoded views: a feature sits further right in
   the left eye, and there it sits further right in the dependent view.

`split`, `sbs` and the GUI report which of the three decided. When `mvmux` or `sbs2mv` builds a new spatial
video, each eye goes in the layer the template's SEI gives it, and the SEI goes into the file with it.

## The rewrite that makes the left eye decodable

Everything that needs the left eye goes through one rewrite (`SingleLayerRewriter`). It turns the two
layers into **one ordinary single-layer HEVC stream holding both views**, which a single ordinary decoder
can decode. No picture data changes; only slice headers and parameter sets are rewritten.

- **Picture order counts:** every picture gets two slots. Frame *k*'s base picture becomes number 2*k*, and
  its dependent picture 2*k* + 1. Scaling every count by the same factor leaves motion vector scaling
  unchanged. That was checked: the base view decoded from the rewritten stream is bit-identical to the
  original.
- **The cross-view reference:** the dependent picture's prediction from the base picture becomes a
  *long-term reference*. MV-HEVC marks inter-layer references long-term too, and it lands at the same
  place in the reference list. So the coded data means exactly what it meant before.
- **Delayed left eye:** a base picture marked long-term can no longer be used as a short-term reference
  by the base pictures after it. Each dependent picture is therefore held back until the last base
  picture that still predicts from its partner has been decoded, about one group of pictures later. The
  decoded picture buffer is sized by simulating what it actually holds.
- **Key frames:** the count never restarts, so base IDR pictures after the first become CRA pictures, which
  are intra all the same. The dependent layer's key frames become ordinary pictures. They already predicted
  only from the base picture beside it, which they still do. The slice data of both is untouched.

Decoded, the rewritten stream gives both eyes: even counts are the right eye, odd ones the left. Every
frame of both eyes matches ffmpeg's MV-HEVC decoder byte for byte.

## `split`: one file per eye, without decoding

Each file is named after the eye it holds. For an iPhone recording, whose base layer is the right eye:

```
IMG_0001.MOV  ->  IMG_0001_right.mp4   the base layer, verbatim
              ->  IMG_0001_left.mp4    the rewritten stream: both views, the base view hidden
```

- **The right eye's file** is the base layer's coded pictures as they are. Only the parameter sets
  change: they now describe one layer, since some players (VLC among them) crash on a two-layer
  description in a one-layer file.
- **The left eye's file** is the rewritten stream described above. The left eye can't exist without the
  right eye's pictures, so they're in it too, each marked `pic_output_flag = 0`: decode it, but don't show
  it. Hence twice as many pictures as frames.
  - **Players that honour the flag** (VLC, ffmpeg) show the left eye alone.
  - **Windows' player** ignores the flag, so it shows both eyes in alternation.
- **Timing:** both files show each picture exactly when the original shows that eye's, taken from the
  original's sample table.
  - **The right eye's file** has Apple's timing boxes: the same durations, and the same composition offsets,
    negative ones included, in a version 0 `ctts` as Apple writes them.
  - **The left eye's file** holds two pictures per frame on a twice-as-fine clock. Each left-eye picture is
    timed at the original's moment, and the hidden right-eye picture beside it half a frame later.
  - **Edit lists:** neither file depends on one. Windows' MP4 reader ignores edit lists, and shows these
    files at the original's times too.
- **Audio** is copied into both files.
- **What the split rewrote** rides along in the left eye's file, inside *user data SEI* messages that
  every decoder skips. That covers:
  - each original layer-1 slice header;
  - the original parameter sets;
  - the camera's own SEI messages, with where each sat;
  - every byte of the original file that isn't audio or video sample data: boxes, sample tables, padding
    and other tracks.

  It adds about 0.25%.

No picture is decoded or encoded, so `split` is fast and lossless.

## `mvmux`: two eye files back into spatial video, without decoding

`mvmux` takes a left and a right MP4 and writes one MV-HEVC `.mov`. It works one of two ways, depending
on where the pair came from.

**A pair that came from `split`.** The dependent layer's file (the left eye's, of an iPhone recording)
carries what the split rewrote, so `mvmux` puts it
back. Each original slice header returns in front of its coded slice data, the original parameter sets
and SEI messages return to their places, and the file is rebuilt around the original container layout.
The result is **the original file, byte for byte**: nothing was decoded on either leg.

**Any other pair**, say two eyes exported from an editor. Both must be ordinary HEVC. The coded pictures are moved into the two layers and remuxed, still without decoding:
- each eye goes in the layer the template's SEI gives it: with the built-in template, the right eye in
  the base layer, as an iPhone writes it;
- the base layer's slices go in as they are;
- the other eye's slices are re-stamped into layer 1. Only the slice header is rewritten, because its
  syntax depends on the layer; the coded data after it is untouched;
- the two-layer parameter sets come from a **template**: built from an iPhone recording, or taken from
  another spatial video with `template=`. They declare the layers, their sizes and buffers, and, in an
  SEI message, which layer is which eye. Without that SEI, a Mac plays the file as one eye at half the
  frame rate;
- the layers are declared **independent**: the left eye doesn't predict from the right, because nothing
  here can encode one view against another. The file is therefore about as big as the two inputs
  together, larger than Apple's own;
- the decoded picture buffer is declared as large as Apple's. With the size an ordinary encoder writes, a
  Mac plays the file but doesn't list it as spatial video.

Quality is whatever the two inputs had: no pixel is touched.

## `sbs`: spatial video to one side-by-side MP4

```
IMG_0001.MOV  ->  IMG_0001_sbs.mp4    3840x1080: left eye | right eye
```

1. The spatial video is rewritten into the single-layer stream above and decoded by the system's HEVC decoder.
   Out come the right eye's frames and the left eye's, alternately.
2. Each pair is placed side by side in one frame, left eye on the left.
3. That frame is **re-encoded** with the system's HEVC encoder: by default a constant quantiser of 22 under a
   30 Mbit/s ceiling.
4. Audio is copied.

Putting two pictures into one is new picture data, so this direction is lossy: measured at 38.6 to 40 dB
PSNR against the original views at the default settings. There's no hardware HEVC encoder on the machines this was
measured on, so it runs well below real time.

The optional frame limit counts frames written, i.e. side-by-side pairs.

## `sbs2mv`: a side-by-side MP4 to spatial video

```
movie_sbs.mp4  ->  <stem>_simulcast.mov
```

1. The side-by-side file is decoded. It must be HEVC.
2. Each frame is split into its two halves.
3. Each eye is **encoded separately**, by an encoder of its own, with no prediction between the eyes
   ("simulcast"). Both use a key frame every 30 frames and a constant quantiser of 26 by default, and
   share the bitrate.
4. The two encodes are put into the two layers as `mvmux` does, around the same template, eye mapping and
   buffer sizes.

This is lossy too, since both directions decode and encode.

Prediction between the eyes was tried and dropped. With Windows' encoder it forced every base picture to be
coded intra, and the file came out nearly twice the size for the same quality. A Mac accepts either.

## What is exact and what is not

| Command | Decodes | Encodes | Result |
|---|---|---|---|
| `split` | no | no | exact: each eye's coded pictures as they were |
| `mvmux` of a split pair | no | no | exact: the original file, byte for byte |
| `mvmux` of any other pair | no | no | each eye's coded data as it was, in a new spatial video |
| `sbs` | yes | yes | re-encoded side-by-side picture |
| `sbs2mv` | yes | yes | re-encoded eyes, in a new spatial video |

## Playing in the GUI

`SharpSpatialVideoGUI` plays a spatial video with both eyes side by side, without converting it. Each eye
is a source of its own, decoded on its own thread, joined by SharpMediaFoundationInterop's
`StereoVideoSource` and drawn by `VideoControlD3D`.

- **The right eye** decodes the base layer's pictures directly, as `split`'s right eye file holds them.
- **The left eye** decodes the rewritten stream. Its decoder gets each picture with its view encoded in
  the timestamp (2*t* for the right eye, 2*t* + 1 for the left), so it hands out the left eye's frames
  and drops the right eye's, which it decoded only to predict from.
- **Seeking** goes to the base layer's key frames. The rewrite delays the left eye's pictures, so the
  pictures that come out of order around a key frame predict from pictures never decoded; those are
  skipped.
- **Sound** comes from the left eye's source.

Every frame of both eyes matches ffmpeg's decode, whether played, sought, played fast or played
backwards.

The left eye's source decodes both views, so it's the heavier of the two: about real time for 1080p on
the machine it was measured on.

## Caveats

- **Decoding and encoding where the system has HEVC codecs.** `sbs` and `sbs2mv` use the HEVC codecs
  SharpMediaFoundationInterop finds: Media Foundation's on Windows, from the HEVC Video Extensions,
  VideoToolbox's on macOS 11 or later, and GStreamer's on Linux - x265enc to encode, without a GPU's,
  and libav's or libde265's decoder. Without a GPU's encoder Linux is slow: an iPhone clip of 760
  frames takes minutes, where VideoToolbox takes seconds. The GUI is WPF, Windows only. `split` and
  `mvmux` decode nothing, and run anywhere.
- **Apple's footage only.** Only Apple's MV-HEVC files have been tested: two layers, one slice per
  picture, and a dependent layer that predicts from the base.
- **Eye order without an SEI.** A spatial video without the eye mapping SEI is taken to have the right eye
  in its base layer, as iPhone recordings do. The profile requires the SEI, so this should be rare.
- **Negative composition offsets.** The eye files `split` writes keep them as Apple writes them, in a version 0
  `ctts`, which the MP4 standard defines as unsigned. Apple's players, ffmpeg and Windows all read them as
  signed; a reader that follows the standard to the letter would not.
