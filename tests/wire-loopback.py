"""Ephemeral relay. No production credentials, registration or external traffic."""
import contextlib
import hashlib
import os
from pathlib import Path
import secrets
import subprocess
import sys
import tempfile


@contextlib.contextmanager
def relay():
    script = Path(__file__).resolve().parents[1] / 'relay' / 'relay.py'
    owner = secrets.token_hex(32)
    env = dict(os.environ, SNAPDECK_OWNER_HASH=hashlib.sha256(owner.encode('ascii')).hexdigest())
    proc = subprocess.Popen([sys.executable, '-B', str(script), '0'], stdout=subprocess.PIPE,
                            env=env, text=True, creationflags=subprocess.CREATE_NO_WINDOW)
    try:
        prefix, port = proc.stdout.readline().strip().split()
        assert prefix == 'ready'
        yield dict(os.environ, WIRE_TEST_OWNER=owner, WIRE_TEST_ENDPOINT=f'ws://127.0.0.1:{int(port)}/v1')
    finally:
        proc.terminate()
        proc.wait(timeout=5)


if __name__ == '__main__':
    with relay() as settings:
        if sys.argv[1] == 'test':
            with tempfile.TemporaryDirectory() as tmp:
                settings['WIRE_TEST_ROOT'] = tmp
                subprocess.run(['powershell.exe', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
                                str(Path(__file__).with_name('wire-loopback.ps1'))],
                               env=settings, check=True, timeout=120)
        elif sys.argv[1] == 'browser':
            subprocess.run([sys.executable, '-B', str(Path(__file__).with_name('browser-file-paste.py'))],
                           env=settings, check=True, timeout=180)
        else:
            raise ValueError('unexpected test mode')
