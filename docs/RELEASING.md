# Releasing

`ws release` (the workspace tool, `bin/ws_release.py`) owns the version, the `CHANGELOG.md` and the tags of this
repository. It reads the conventional commits on `main` since the last `v*` tag; git-cliff writes the changelog.
A signed tag push starts [`release.yml`](../.github/workflows/release.yml), which publishes the images, the NuGet
packages, the MCP Registry entry and the GitHub Release.

## Cut a release

1. `ws release chargehand` prints the plan: last tag, commits since, proposed version.
2. `ws release chargehand --yes` opens the release pull request (branch `release/vX.Y.Z`): the new `<Version>` in
   `Directory.Build.props` and the new section in `CHANGELOG.md`, in one commit. Run `scripts/sync-version.sh` on that
   branch first, so the plugin manifest, `plugins/chargehand/.mcp.json` and the compose image tags carry the same
   version (`PluginManifestTests` fails otherwise). Label the pull request `needs-approval` to make the publish wait for
   the owner's approval (environment `release`); without the label it runs in `release-auto`.
3. After it merges, `ws release chargehand --tag vX.Y.Z` cuts the signed tag on the squashed commit and pushes it.
   The tag push is the only trigger of `release.yml`; it fails first when the tag disagrees with `Directory.Build.props`
   or the changelog has no section for it.

The image registry writes (`docker push`, `docker buildx imagetools create`) go through `scripts/registry-retry.sh`,
because Docker stops on ghcr.io's `unknown blob` answer without retrying and a repeated push sends the same digests.
If `session-arm64` still fails after the release job succeeded, dispatch `release-recover` from `main` with the tag
(for example `v0.22.0`): it checks out that tag without moving it, rebuilds the arm64 images, and creates the indexes.
The amd64 images, NuGet packages and GitHub Release stay as they are.

## Which version a change gets

- `feat:` raises the minor version; `fix:` and `perf:` raise the patch.
- A breaking change (`!` or a `BREAKING CHANGE:` footer) raises the major version, the minor while the version is below 1.0.
- Any other type (`docs`, `chore`, `ci`, `build`, `test`, `style`, `refactor`, `revert`) or a subject that is not
  conventional makes no release. The pull request title becomes the commit on `main`, so
  [`pr-title.yml`](../.github/workflows/pr-title.yml) checks it.
- To choose the version yourself: `ws release chargehand --yes --version X.Y.Z`.

A minor version marks a milestone closing, not a count of features shipped since the last one. A milestone is a named
goal, tracked as a milestone of the repository's GitHub issues or in [`ROADMAP.md`](../ROADMAP.md).

## Publish the merge rate

Each release, replay 20 merged pull requests and publish the merge rate on the website's live status
([benchmark guide](guide/benchmark.md#the-merge-rate-published-each-release)): `chargehand bench replay import` and
`baseline`, `chargehand bench run` on the valid tasks, then `chargehand bench publish <results.json> --out merge-rate.json`.
It runs on the maintainer's machine (it calls a model), not in the release workflow.
