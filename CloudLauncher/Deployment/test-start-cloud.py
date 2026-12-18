"""Exercise the cloud supervisor's process exit status with local stand-ins."""

import os
import pathlib
import shutil
import subprocess
import tempfile
import unittest


SCRIPT = pathlib.Path(__file__).with_name("start-cloud.sh")


class CloudStartTests(unittest.TestCase):
    def test_term_after_start_is_a_successful_stop(self):
        bash = shutil.which("bash")
        if bash is None and os.name == "nt":
            bash = r"C:\Program Files\Git\bin\bash.exe"
        self.assertTrue(bash and pathlib.Path(bash).is_file())
        with tempfile.TemporaryDirectory() as temporary:
            root = pathlib.Path(temporary)
            shutil.copyfile(SCRIPT, root / "start-cloud.sh")
            (root / "cloud.env").write_text(
                "S9A1_MYSQL_RUNTIME_CONNECTION=test\nS9A1_CLOUD_TUNNEL_KEY=test\n"
            )
            for folder, name in (("game", "Serve100.Host"), ("gateway", "HF100.CloudGateway")):
                target = root / folder / name
                target.parent.mkdir()
                target.write_text("#!/usr/bin/env bash\nexec sleep 60\n")
            result = subprocess.run(
                [bash, "-c", "./start-cloud.sh > startup.out 2>&1 & pid=$!; sleep 1; kill -TERM \"$pid\"; wait \"$pid\"; echo exit=$?"],
                cwd=root,
                capture_output=True,
                text=True,
                timeout=20,
                check=True,
            )
            self.assertIn("exit=0", result.stdout, result.stdout + result.stderr)


if __name__ == "__main__":
    unittest.main()
