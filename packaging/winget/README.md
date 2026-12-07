# winget package

Manifests for [winget](https://learn.microsoft.com/windows/package-manager/), so people can run `winget install AERIX.AERIX`.
They live in Microsoft's [winget-pkgs](https://github.com/microsoft/winget-pkgs) repository once a pull request with this
folder's `manifests/a/AERIX/AERIX/<version>` is merged.

For a new release: copy the version folder, change `PackageVersion`, `ReleaseDate`, `InstallerUrl`, `InstallerSha256`,
`ReleaseNotes` and `ReleaseNotesUrl`, then check it with `winget validate --manifest <folder>`.
