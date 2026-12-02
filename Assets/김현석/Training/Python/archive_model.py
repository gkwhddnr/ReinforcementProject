"""Run on the server after the trainer stops: python archive_model.py 02_combat results/RUN_ID"""
import argparse
from pathlib import Path
import shutil
import tempfile
from zipfile import ZipFile


def archive(stage, run, root, step=None):
    run = run.resolve(strict=True)
    destination = root.resolve() / stage / run.name
    if destination.is_relative_to(run):
        raise ValueError("Archive destination must be outside the trainer run.")
    if not any(p.is_file() and p.stat().st_size and p.suffix in {".pt", ".onnx"}
               for p in run.rglob("*")):
        raise ValueError("No checkpoint or ONNX model found.")
    destination.mkdir(parents=True, exist_ok=True)
    output = destination / ("model.zip" if step is None else f"DuelPPO-{step}.zip")
    if output.exists():
        raise FileExistsError(output)
    with tempfile.TemporaryDirectory(dir=destination) as tmp:
        if step is None:
            snapshot = shutil.make_archive(str(Path(tmp) / "model"), "zip", run.parent, run.name)
        else:
            snapshot = Path(tmp) / "candidate.zip"
            files = [run / "DuelPPO" / f"DuelPPO-{step}.{ext}" for ext in ("pt", "onnx")]
            files.append(run / "configuration.yaml")
            before = [p.stat() for p in files]
            with ZipFile(snapshot, "w") as candidate:
                for path, info in zip(files, before):
                    if not info.st_size:
                        raise ValueError(f"Empty file: {path}")
                    candidate.write(path, path.relative_to(run.parent))
            for path, info in zip(files, before):
                after = path.stat()
                if (after.st_size, after.st_mtime_ns) != (info.st_size, info.st_mtime_ns):
                    raise ValueError(f"File changed during snapshot: {path}")
        with ZipFile(snapshot) as saved:
            if saved.testzip() is not None:
                raise ValueError("Model archive failed integrity check.")
        output.hardlink_to(snapshot)
    print(output)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("stage", choices=["01_baseline", "02_combat", "03_search", "04_final"])
    parser.add_argument("run", type=Path)
    parser.add_argument("--step", type=int, help="Copy a completed numbered checkpoint before evaluation.")
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[2] / "PresentationArchives")
    args = parser.parse_args()
    archive(args.stage, args.run, args.root, args.step)
