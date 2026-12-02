"""Compatibility entry point for existing server commands."""
from Assets.김현석.Training.Python.archive_model import archive

if __name__ == "__main__":
    import runpy
    from pathlib import Path

    runpy.run_path(str(Path(__file__).parent / "Assets/김현석/Training/Python/archive_model.py"), run_name="__main__")
