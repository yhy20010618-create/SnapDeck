"""Exercise Chromium paste against the native Windows clipboard on disposable CI only."""
import os
from pathlib import Path
import subprocess
import tempfile
import zipfile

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
        changed = payload[:-1] + bytes([payload[-1] ^ 1])
        other = Path(temp) / "second" / path.name
        other.parent.mkdir()
        other.write_bytes(b"second document")
        empty = Path(temp) / "空白.txt"
        empty.write_bytes(b"")
        sequence = [("paths", payload), ("stream", payload), ("paths", payload),
                    ("paths", changed), ("stream", payload), ("multi", changed),
                    ("locked", payload), ("locked", changed)]
        for i, (mode, content) in enumerate(sequence, 1):
            if mode == "locked":
                path = Path(temp) / "打开中的汇报 (2).pptx"
            path.write_bytes(content)
            paths = [path]
            names = [path.name]
            if mode == "multi":
                paths.extend([other, empty])
                names.extend([f"{other.stem}_2{other.suffix}", empty.name])
            subprocess.run([probe, mode, *paths], check=True, timeout=20)
            page.keyboard.press("Control+v")
            page.wait_for_function("n => window.files.length >= n", arg=i, timeout=8000)
            files = page.evaluate("() => window.files.at(-1)")
            assert [f["name"] for f in files] == names, [f["name"] for f in files]
            assert [bytes(f["data"]) for f in files] == [p.read_bytes() for p in paths]
            print(f"PASS Chrome paste {i} ({mode}): {len(paths)} file(s), names and bytes match")
        first, second = Path(temp) / "资料甲.pptx", Path(temp) / "资料乙.docx"
        with zipfile.ZipFile(first, "w", compression=zipfile.ZIP_DEFLATED) as z:
            z.writestr("[Content_Types].xml", b"<Types/>")
            z.writestr("ppt/presentation.xml", b"<presentation/>")
            z.writestr("ppt/media/image1.png", payload)
        second.write_bytes(changed)
        for previous, latest in ((first, second), (second, first)):
            subprocess.run([probe, "receive", previous, latest], check=True, timeout=25)
            page.keyboard.press("Control+v")
            i += 1
            page.wait_for_function("n => window.files.length >= n", arg=i, timeout=8000)
            files = page.evaluate("() => window.files.at(-1)")
            assert len(files) == 1 and files[0]["name"] == latest.name
            assert bytes(files[0]["data"]) == latest.read_bytes()
            print(f"PASS Chrome paste {i} (guest): only the latest file, name and bytes match")
        subprocess.run([probe, "verify", first], check=True, timeout=25)
        page.keyboard.press("Control+v")
        page.wait_for_function("n => window.files.length >= n", arg=i + 1, timeout=8000)
        files = page.evaluate("() => window.files.at(-1)")
        assert len(files) == 1 and files[0]["name"] == first.name
        assert bytes(files[0]["data"]) == first.read_bytes()
        print(f"PASS Chrome paste {i+1} (verified PPTX): name and bytes match")
        subprocess.run([probe, "link", first], check=True, timeout=25)
        page.keyboard.press("Control+v")
        page.wait_for_function("n => window.files.length >= n", arg=i + 2, timeout=8000)
        files = page.evaluate("() => window.files.at(-1)")
        assert len(files) == 1 and files[0]["name"] == first.name
        assert bytes(files[0]["data"]) == first.read_bytes()
        print(f"PASS Chrome paste {i+2} (link): locked file, broken native stream, correct bytes")
        subprocess.run([probe, "wire", first], check=True, timeout=25)
        page.keyboard.press("Control+v")
        page.wait_for_function("n => window.files.length >= n", arg=i + 3, timeout=8000)
        files = page.evaluate("() => window.files.at(-1)")
        assert len(files) == 1 and files[0]["name"] == first.name
        assert bytes(files[0]["data"]) == first.read_bytes()
        print(f"PASS Chrome paste {i+3} (wire): locked PPTX over encrypted relay without virtual files or drive")
    finally:
        browser.close()
