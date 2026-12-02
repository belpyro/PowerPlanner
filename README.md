# Power Planner for KSP 1.12.5 / RP-1

Open the green battery button in the VAB or SPH. **Summary** shows the power
balance and charge graph, **Consumers** shows the power and schedule of individual
modules, and **Comparison** displays selected configurations on the same orbit.
When selecting a branch after separation, consumption and batteries are taken
from the parts belonging to that branch.

- The summary provides quick setup for RP-1 avionics, RealAntennas transmission
  and a Kerbalism experiment. All installed modules are available on the
  Consumers tab and through manual input. An empty power field uses the part's
  own value.
- The battery recommendation gives the target procedural avionics capacity in
  kJ, accounting for other available batteries. For multiple avionics units,
  this is their combined capacity. The window shows the minimum for eclipse
  starting at full charge and the minimum for repeated orbits. If generation
  is insufficient, the latter assumes the indicated additional sunlight power.
- In the quick scenario, eclipse passes through apoapsis. In **Orientation and
  date** mode, the orbit starts at periapsis on the selected date. For a planning
  horizon longer than one orbit, the first orbit's schedule and geometry repeat.
- ROSolar power comes from the selected panel configuration. The calculation
  uses the central body's geometric shadow, a Sun-distance correction and the
  entered panel illumination percentage. Panels are assumed to be deployed.
  Mutual part shading and degradation can be represented through that percentage.
- The transmission schedule assumes an available radio link. Experiment
  conditions are displayed beside the experiment name. Schedules are entered
  manually. Process resources, fuel-cell operating duration and crew thermal
  control consumption are also specified manually.
- Separation calculations support stock decouplers, staged docking ports and
  launch clamps. Action-group separation and geometric connections outside the
  part tree require a separate scenario.
- Calculation settings are stored for the current editor session.

Build with Mono and the game API:

```sh
python3 build.py --ksp-root /path/to/KSP
```

The script checks power, charge, schedules and stage separation, then builds the
DLL into `dist/GameData/PowerPlanner/Plugins`.

## Release packages and CKAN metadata

`release.json` defines version 1.1.0, KSP 1.12.5 compatibility, dependencies
and the exact list of packaged files. A successful build automatically runs
`scripts/package.py`. Its outputs are:

- `dist/PowerPlanner-1.1.0.zip`
- `dist/PowerPlanner-1.1.0.zip.sha256`
- `dist/PowerPlanner-1.1.0.ckan`
- `dist/PowerPlanner.version`

CKAN installs only `GameData/PowerPlanner` from the ZIP. It contains this mod's DLLs,
resources, version file, README and MIT license. Game and third-party mod
libraries, working settings, saves and backups are excluded.
`NetKAN/PowerPlanner.netkan` is prepared for GitHub Releases; its presence alone
does not add the mod to the public CKAN catalog. Metadata URLs use the
`v1.1.0` release tag and are available once that release is published.

After changing `release.json`, synchronize source metadata before building:

```sh
python3 scripts/package.py --sync-metadata
```

## CI/CD

`.github/workflows/ci.yml` runs on pushes, pull requests and manual workflow
runs. It uses GitHub-hosted Ubuntu 24.04, Python 3.12 and Mono/.NET Framework
4.8 references. Official Actions are pinned to verified commit SHAs. Public KSP
API archives, mod dependencies and CKAN schemas are pinned by SHA-256 in `ci.json`.
No private game DLLs or personal access token are required for the build.

To run the same pipeline locally, install Mono (`mcs`, `mono`, `monodis`) and run:

```sh
python3 -m pip install -r requirements-ci.txt
python3 scripts/ci.py check
```

The pipeline recreates `dist/`, runs checks that do not require a live game,
validates metadata and ZIP contents, and writes `dist/ci-report.json`. The report
separately lists integration checks that require real KSP/Unity. The Actions
artifact contains the ZIP, SHA-256 file, `.ckan`, `.version` and report.

To release, update `release.json` and assembly versions, synchronize metadata
with `python3 scripts/package.py --sync-metadata`, commit the changes and push
a matching `vX.Y.Z` tag. The tag must exactly match the manifest version.
Publication requires a successful build triggered by a tag push to this mod's
`belpyro` repository; PRs, forks and manual checks do not publish releases.
A draft is created first, all uploaded file hashes are checked, and only then
is the release made public. Retries may repair a draft but never replace files
in an existing public release.
