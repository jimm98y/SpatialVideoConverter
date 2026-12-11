# Public API

What the SharpSpatialVideo library exposes is written down, and a removal from it does not build
until it is written down too; an addition warns until it is.

The public API is small on purpose:
- **`SpatialVideoCommands`:** the four commands (`Split`, `MvMux`, `Sbs`, `Sbs2Mv`),
  `CanTranscode`, and the default output paths.
- **`SbsOptions` and `Sbs2MvOptions`:** what the commands take.
- **`CommandResult`:** what the commands return.
- **`SpatialVideo`:** a spatial video opened to be played, for a player of one's own. Its two
  `SpatialEye`s give each eye's parameter sets and pictures (`SpatialPicture`), ready for an
  ordinary HEVC decoder. `SpatialVideoFormat` and `SpatialAudioFormat` describe the video and the
  sound, and `EyeOrderSource` says how the file told which layer holds which eye.

Everything else, from the MV-HEVC reader and writer to the slice rewriter, is internal. The GUI
uses the public API alone, as any player would. Only the tests reach the internals, through
`InternalsVisibleTo`.

Two checks guard the API:

- **The API files.** `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt` in
  `src/SharpSpatialVideo` list its public types and members. Shipped is the API as released;
  Unshipped is what changed since. Nothing is released yet, so everything is in Unshipped.
  - A public symbol missing from the files is a warning, RS0016, until it is listed: an addition
    breaks no one.
  - A listed symbol that is gone fails the build, RS0017.
- **Package validation.** Packing compares the package with the last release and fails on every
  binary or source breaking change with a CP error. That includes a member added to an interface or
  an abstract class, which breaks whoever implements it.
  - Until the first release there is no baseline to compare with: `PackageValidationBaselineVersion`
    is not set yet.
  - The library does not pack on build (`GeneratePackageOnBuild` is false in its project), so this
    check runs on `dotnet pack`. The API files are checked on every build.

## Adding to the API

List what the RS0016 warnings name: accept their fix in the IDE ("Add to public API"), or from the
command line:

```
dotnet format analyzers src/SharpSpatialVideo/SharpSpatialVideo.csproj --diagnostics RS0016 --severity warn
```

The new lines land in `PublicAPI.Unshipped.txt`.

Before making something public, check whether the commands could do the job instead. A type made
public cannot be taken back without a breaking change.

## Removing or changing the API

RS0017 names what disappeared. Moving its line from Shipped to Unshipped with a `*REMOVED*` prefix
records the removal. A member whose signature changed is a removal of the old line and an addition
of the new one.

If package validation then reports a CP error, the change breaks code built against the last
release. When that is intended, record it:

```
dotnet pack src/SharpSpatialVideo/SharpSpatialVideo.csproj -c Release -p:ApiCompatGenerateSuppressionFile=true
```

That writes `CompatibilitySuppressions.xml` next to the project. Say in the pull request what broke.

## Releasing

1. Move every line of `PublicAPI.Unshipped.txt` into `PublicAPI.Shipped.txt`, dropping the
   `*REMOVED*` lines together with the shipped lines they remove.
2. Once the release is on nuget.org, set `PackageValidationBaselineVersion` in
   `SharpSpatialVideo.csproj` to it, and delete `CompatibilitySuppressions.xml` if there is one:
   what it excused is in the new baseline.
