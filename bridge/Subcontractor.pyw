"""Double-click this file on Windows: starts the bridge without a console window."""
import os, runpy, sys
here = os.path.dirname(os.path.abspath(__file__))
sys.argv = [os.path.join(here, "citymcp_bridge.py"), "--app"]
runpy.run_path(sys.argv[0], run_name="__main__")
