#!/usr/bin/env python3
"""Compile Power Planner against the installed game, then run the simulation checks."""
import argparse
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parent
API = (
    "Assembly-CSharp", "UnityEngine", "UnityEngine.CoreModule", "UnityEngine.IMGUIModule",
    "UnityEngine.AnimationModule", "UnityEngine.InputLegacyModule", "UnityEngine.TextRenderingModule", "UnityEngine.UI",
)


def build(ksp_root):
    managed = ksp_root / "KSP_x64_Data/Managed"
    if not (managed / "Assembly-CSharp.dll").is_file():
        raise SystemExit(f"KSP API not found in {managed}")

    flags = ["mcs", "-sdk:4.8", "-langversion:7.2", "-warnaserror", "-nowarn:0649", "-optimize+"]
    with tempfile.TemporaryDirectory(prefix="power-planner-") as temporary:
        scratch = Path(temporary)
        tests = scratch / "SimulationTests.exe"
        subprocess.run([*flags, f"-out:{tests}", ROOT / "src/Simulation.cs", ROOT / "src/StageGraph.cs",
                        ROOT / "tests/SimulationTests.cs"], check=True)
        subprocess.run(["mono", tests], check=True)
        dll = scratch / "PowerPlanner.dll"
        references = [f"-r:{managed / (name + '.dll')}" for name in API]
        subprocess.run([*flags, "-target:library", f"-out:{dll}", *references,
                        *sorted((ROOT / "src").glob("*.cs"))], check=True)
        output = ROOT / "dist/GameData/PowerPlanner/Plugins"
        output.mkdir(parents=True, exist_ok=True)
        shutil.copy2(dll, output / dll.name)
        print(output / dll.name)
    subprocess.run([sys.executable, ROOT / "scripts/package.py"], check=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ksp-root", type=Path, required=True)
    build(parser.parse_args().ksp_root.resolve())
