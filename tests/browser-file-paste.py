"""Exercise Chromium paste against the native Windows clipboard on disposable CI only."""
import os
from pathlib import Path
import subprocess
import tempfile

if os.getenv("GITHUB_ACTIONS") != "true" or os.getenv("RUNNER_ENVIRONMENT") != "github-hosted":
    raise SystemExit("Requires a disposable GitHub runner")

from playwright.sync_api import sync_playwright

probe = Path(__file__).resolve().parents[1] / "dist" / "BrowserFile.exe"
with tempfile.TemporaryDirectory() as temp, sync_playwright() as pw:
    browser = pw.chromium.launch(channel="chrome", headless=False)
    try:
        page = browser.new_page()
        page.set_content("""
            <div contenteditable="true">Paste here</div>
            <script>
            window.files = [];
            document.onpaste = async e => {
                e.preventDefault();
                const files = Array.from(e.clipboardData.files);
                window.files.push(await Promise.all(files.map(async f => ({
                    name: f.name, data: Array.from(new Uint8Array(await f.arrayBuffer()))
                }))));
            };
            </script>
        """)
        page.locator("div").click()
        path = Path(temp) / "测试附件 (3).docx"
        payload = bytes((i * 31) % 256 for i in range(87822))
        path.write_bytes(payload)
        for i, mode in enumerate(("paths", "stream", "paths"), 1):
            subprocess.run([probe, mode, path], check=True, timeout=20)
            page.keyboard.press("Control+v")
            page.wait_for_function("n => window.files.length >= n", arg=i, timeout=8000)
            files = page.evaluate("() => window.files.at(-1)")
            assert len(files) == 1 and files[0]["name"] == path.name
            assert bytes(files[0]["data"]) == payload
            print(f"PASS Chrome paste {i} ({mode}): one file, name and {len(payload)} bytes match")
    finally:
        browser.close()
