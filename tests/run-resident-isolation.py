"""Offline SnapDeck resident tests, Windows + .NET Framework. Never launch the app."""
from pathlib import Path
import argparse
import os
import re
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
WIN = Path(os.environ['WINDIR'])
NET = WIN / 'Microsoft.NET/Framework64/v4.0.30319'


def body(src, sig, code):
    # Match the signature and its closing brace at the same indent.
    pat = r'(?ms)^( +)(' + re.escape(sig) + r'[^\n{]*\n\1\{).*?^\1\}'
    out, n = re.subn(pat, lambda m: m[1] + m[2] + '\n' + m[1] + '    ' + code + '\n' + m[1] + '}', src)
    if n != 1:
        raise ValueError('check test boundary: ' + sig)
    return out


def isolate(name, s):
    # Only edit test copies. Replace platform boundaries, leave decision logic in place.
    if name == 'Program':
        if 'private static void KillOtherInstances(' in s:
            s = body(s, 'private static void KillOtherInstances(', 'ResidentFakes.KillAttempts++;')
        s = s.replace('@"Local\\TableClipImg_SingleInstance_v1"', 'ResidentFakes.MutexName')
        s = s.replace('UpdateManager.CleanupPostUpdateArtifacts(', 'ResidentFakes.Cleanup(')
        s = s.replace('MessageBox.Show(', 'ResidentFakes.Message(')
        s = s.replace('Application.EnableVisualStyles();', '').replace('Application.SetCompatibleTextRenderingDefault(false);', '')
        if 'SingleInstance_v1' in s or '.Kill(' in s or 'ResidentFakes.MutexName' not in s:
            raise ValueError('unmocked startup')
    if name == 'AppSettings':
        s = s.replace('Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)', 'ResidentFakes.Root')
        s = body(s, 'public static bool IsAutoStartEnabled(', 'return false;')
        s = body(s, 'public static void SetAutoStart(', 'throw new InvalidOperationException("autostart disabled");')
        if 'Registry.' in s or 'LocalApplicationData' in s:
            raise ValueError('unmocked settings')
    if name == 'AppleTheme':
        s = body(s, 'public static bool IsSystemDarkMode(', 'return false;')
        s = body(s, 'public static Icon CreateSnapDeckIcon(', 'return null;')
        s = body(s, 'public static float GetDpiScale(', 'return ResidentFakes.Dpi;')
    if name == 'ModifierKeyGuard':
        s = body(s, 'private static int ReadSystemKeyboardDelayMs(', 'return 500;')
        s = s.replace('Win32Native.GetAsyncKeyState(', 'ResidentFakes.KeyState(')
        s = s.replace('Win32Native.SendInput(', 'ResidentFakes.Input(')
        s = s.replace('Win32Native.RegisterRawInputDevices(', 'ResidentFakes.RegisterRaw(')
    if name in ('PinWindowForm', 'OcrOverlayForm'):
        s = re.sub(r'\bScreen\b', 'ResidentMonitor', s)
        s = s.replace('Cursor.Position', 'Point.Empty')
        s = s.replace('CaptureOverlayForm.EditBitmapDialog(', 'ResidentFakes.Edit(')
        s = s.replace('NativeClipboard.WritePlainTextClipboard(Handle,', 'ResidentFakes.Write(IntPtr.Zero,')
        s = s.replace('NativeClipboard.WriteStandaloneImageClipboard(Handle,', 'ResidentFakes.CopyImage(IntPtr.Zero,')
    if name == 'PinManager':
        s = s.replace('pin.Show();', 'ResidentFakes.ShowPin(pin);')
        if 'ResidentFakes.ShowPin(pin);' not in s:
            raise ValueError('unmocked pin')
    if name == 'OcrPackManager':
        s = body(s, 'private static OcrPackInstallResult DownloadVerifyAndInstallCore(', 'return ResidentFakes.Download(cancelToken);')
        if any(word in s for word in ('GetResponse(', 'WebRequest.Create(', 'WebClient(')):
            raise ValueError('unmocked download')
    if name == 'NativeOcrEngine':
        s = body(s, 'private static OcrEngine CreateBestOcrEngine(', 'langTag = ""; return null;')
        s = s.replace('new Bitmap(ww, wh, PixelFormat.Format32bppPArgb)', 'ResidentFakes.Work(ww, wh)')
        if 'ResidentFakes.Work(' not in s:
            raise ValueError('unmocked OCR pixel stage')
    if name == 'MappedFileTransfer':
        # Keep the real request/response implementation, but never enumerate VDI volumes.
        s = body(s, 'internal static string FindHost(', 'return ResidentFakes.LinkEndpoint;')
        s = body(s, 'static string Endpoint(', 'return ResidentFakes.LinkEndpoint;')
        s = body(s, 'internal static void Configure(', 'enabled=active; guest=cloud; hostRoot=ResidentFakes.LinkEndpoint; Interlocked.Increment(ref generation);')
    if name == 'NativeClipboard':
        s = s.replace('return GetProcessNameFromWindow(Win32Native.GetClipboardOwner());', 'return ResidentTableTests.Owner;')
        s = s.replace('return GetProcessNameFromWindow(Win32Native.GetForegroundWindow());', 'return ResidentFakes.Foreground;')
    if name == 'TrayAppContext':
        s = body(s, 'Task<bool> OnWireUi(', 'return work();')
        s = s.replace('Win32Native.OpenClipboardRetry(_listener.Handle,1,0)', 'Win32Native.OpenClipboardRetry(IntPtr.Zero,1,0)')
        s = s.replace('_trayIcon.ShowBalloonTip(', 'ResidentTableTests.Balloon(')
        s = s.replace('Task.Delay(TsvGraceMs)', 'ResidentTableTests.Delay(TsvGraceMs)')
        s = s.replace('FastGdiTableRenderer.RenderTableHtml(htmlCopy,', 'ResidentTableTests.Render(htmlCopy,')
        s = s.replace('AppLogger.Log(string.Format("OK [{0}/{1}/FULL+IMG]', 'ResidentTableTests.Log(string.Format("OK [{0}/{1}/FULL+IMG]')
        s = s.replace('_listener.Handle, forceManual, seqNow', 'ResidentTableTests.Handle, forceManual, seqNow')
        s = s.replace('_listener.Handle, snap, dibBytes', 'ResidentTableTests.Handle, snap, dibBytes')
        s = body(s, 'private void CancelAllPendingClipboardWork(', 'ResidentFakes.CancelCalls++;')
        s = body(s, 'private void UpdateUiState(', 'ResidentFakes.LastStatus = statusText;')
        s = body(s, 'private void ShowSettingsWarning(', 'ResidentFakes.Notice = message;')
        s = s.replace('NativeOcrEngine.Recognize(imageOwned)', 'ResidentFakes.Recognize(imageOwned)')
        s = s.replace('NativeClipboard.GetClipboardSequenceNumber()', 'ResidentFakes.Sequence')
        s = s.replace('Win32Native.GetClipboardOwner()', 'ResidentFakes.FileOwner')
        s = s.replace('PptClipboardBridge.HasIncomingRemoteVirtualFile()', 'ResidentFakes.VirtualFile')
        s = s.replace('NativeClipboard.GetCurrentForegroundWindowInfo()', 'ResidentFakes.WindowInfo()')
        s = s.replace('RemoteFilePasteBridge.IsCloudPcGuestEnvironment()', 'ResidentFakes.Guest')
        s = s.replace('RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(', 'ResidentFakes.DispatchVirtualFile(')
        s = s.replace('RemoteFilePasteBridge.RecordLocalOutgoingClipboardFiles(_listener.Handle,', 'RemoteFilePasteBridge.RecordLocalOutgoingClipboardFiles(IntPtr.Zero,')
        s = s.replace('RemoteFilePasteBridge.WriteDropFilesToClipboardWithStatus(_listener.Handle,', 'ResidentFakes.WriteDropFiles(IntPtr.Zero,')
        s = s.replace('PptClipboardBridge.CompleteUnpackOnCallerThread(_listener.Handle,', 'ResidentFakes.CompletePptUnpack(IntPtr.Zero,')
        s = s.replace('NativeClipboard.GetOwnedSequence(_listener.Handle)', 'ResidentFakes.OwnedSequence()')
        s = s.replace('NativeClipboard.WritePlainTextClipboard(_listener.Handle,', 'ResidentFakes.Write(IntPtr.Zero,')
        s = s.replace('NativeClipboard.WriteStandaloneImageClipboard(_listener.Handle,', 'ResidentFakes.CopyImage(IntPtr.Zero,')
        s = s.replace('OcrPackManager.IsPackReady()', 'ResidentFakes.PackReady')
        s = s.replace('form.Show();', 'ResidentFakes.Window = form;').replace('form.Activate();', '')
        if 'ResidentFakes.Window = form;' not in s or 'pin.Show();' in s:
            raise ValueError('unmocked form')
        s = s.replace('NativeClipboard.GetCurrentForegroundProcessName()', 'ResidentFakes.Foreground')
        # Never create the actual tray or its listeners.
        s = body(s, 'public TrayAppContext(', 'throw new InvalidOperationException("no tray");')
    if name == 'RemotePasteInput':
        # Keep gesture validation and callbacks, without registering OS hooks.
        s = body(s, 'private void ArmGesture(', 'BeginGesture(seq, target, popup);')
        s = s.replace('messageTime ?? GetMessageTime()', 'messageTime ?? 15')
    if name == 'HotkeyManager':
        s = s.replace('NativeClipboard.GetCurrentForegroundProcessName()', 'ResidentFakes.Foreground')
    if name in ('TrayAppContext', 'OcrOverlayForm', 'PinWindowForm', 'PinManager', 'SettingsForm'):
        s = s.replace('AppleHudToast.ShowNear(', 'ResidentFakes.Toast(').replace('Cursor.Position','System.Drawing.Point.Empty')
    if name == 'Win32Native':
        # Use the same HGLOBAL clipboard double as ClipIsolation, retaining real capture and write logic.
        double = (HERE / 'ClipIsolation/ClipboardDouble.cs').read_text(encoding='utf-8-sig')
        s = s.replace('static class Win32Native', 'static partial class Win32Native')
        for method in re.findall(r'public static \w+ (\w+)\(', double):
            if method in ('GlobalAlloc', 'GlobalFree'):
                s = s.replace('SetLastError = true)] public static extern IntPtr ' + method + '(',
                              f'EntryPoint = "{method}", SetLastError = true)] public static extern IntPtr Native{method}(')
            else:
                s = re.sub(r'(?m)^.*\[DllImport.*extern \w+ ' + method + r'\(.*$', '', s)
    # Disable input and clipboard P/Invoke in all copied application sources.
    return re.sub(r'(?i)(DllImport\(")(user32|ole32)(\.dll)?(")', r'\1ResidentTests_disabled\4', s)


def compile_suite(root, tmp):
    tmp.mkdir()
    for f in (root / 'src').glob('*.cs'):
        (tmp / f.name).write_text(isolate(f.stem, f.read_text(encoding='utf-8-sig')), encoding='utf-8-sig')
    # Feed real STA dispatch through the same in-memory IDataObject as ClipIsolation.
    fixture = (HERE / 'SnapDeckTests.cs').read_text(encoding='utf-8-sig')
    fixture = fixture[fixture.index('private sealed class MockVirtualFileSpec'):fixture.index('private static string ComputeSha256Hex')]
    for op in ('GlobalAlloc', 'GlobalLock', 'GlobalUnlock'):
        fixture = fixture.replace(op + '(', 'Win32Native.' + op + '(')
    (tmp / 'VirtualFileFixture.cs').write_text(
        'using System; using System.IO; namespace TableClipImg { internal static partial class ResidentFileEchoTests {'
        'static int SHCreateStdEnumFmtEtc(int n, System.Runtime.InteropServices.ComTypes.FORMATETC[] f, '
        'out System.Runtime.InteropServices.ComTypes.IEnumFORMATETC e) { throw new NotSupportedException(); }'
        + fixture + '}}', encoding='utf-8-sig')
    exe = tmp / (tmp.name + '.exe')
    refs = ['System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Web.Extensions.dll', 'System.Security.dll',
            'System.IO.Compression.dll', 'System.IO.Compression.FileSystem.dll']
    refs += [NET / ('System.' + n + '.dll') for n in ('Runtime', 'Runtime.WindowsRuntime', 'Runtime.InteropServices.WindowsRuntime')]
    refs += [NET / 'WPF' / (n + '.dll') for n in ('WindowsBase', 'UIAutomationClient', 'UIAutomationTypes')]
    refs += [WIN / 'System32/WinMetadata' / ('Windows.' + n + '.winmd') for n in ('Foundation', 'Globalization', 'Graphics', 'Media', 'Storage', 'Security')]
    refs += [root / 'vendor' / ('Microsoft.Web.WebView2.' + n + '.dll') for n in ('Core', 'WinForms')]
    icon = root / 'assets' / 'icon' / '256.png'
    artwork = [f'/resource:{icon},SnapDeck.png'] if icon.is_file() else []
    subprocess.run([NET / 'csc.exe', '/nologo', '/target:exe', '/platform:x64', '/optimize+', '/utf8output',
                    '/nowarn:0649,0414,0162', '/define:SNAPDECK_RESIDENT_ISOLATION', '/main:TableClipImg.ResidentIsolationTests',
                    '/out:' + str(exe), *artwork, *('/r:' + str(p) for p in refs), *sorted(tmp.glob('*.cs')),
                    HERE / 'ClipIsolation/ClipboardDouble.cs', HERE / 'ResidentIsolationTests.cs',
                    HERE / 'ResidentTableTests.cs', HERE / 'ResidentFileEchoTests.cs'], cwd=tmp, check=True)
    return exe


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--root', type=Path, default=HERE.parent)
    p.add_argument('--baseline', type=Path)
    p.add_argument('--bench', action='store_true')
    args = p.parse_args()
    with tempfile.TemporaryDirectory(prefix='ResidentIsolation-') as td:
        tmp = Path(td)
        os.environ['TEMP'] = os.environ['TMP'] = str(tmp)
        if args.baseline:
            old = compile_suite(args.baseline.resolve(), tmp / 'before')
            rc = subprocess.run([old], cwd=old.parent, timeout=75).returncode
            print('Baseline exit', rc, flush=True)
            if rc not in (0, 1):
                raise RuntimeError('baseline crashed')
        new = compile_suite(args.root.resolve(), tmp / 'after')
        cmd = [new]
        if args.bench and args.baseline:
            cmd.append(old)
        return subprocess.run(cmd, cwd=new.parent, timeout=180).returncode


if __name__ == '__main__':
    raise SystemExit(main())
