import sys
from pathlib import Path

PYTHON_VERSION_DIR = Path(__file__).resolve().parents[1] / "python-version"
if str(PYTHON_VERSION_DIR) not in sys.path:
    sys.path.insert(0, str(PYTHON_VERSION_DIR))
