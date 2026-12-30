using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TableClipImg
{
    public class ClipboardListenerWindow : NativeWindow, IDisposable
    {
        public event Action ClipboardChanged;
        public event Action<int> HotkeyReceived;
        internal IntPtr HotkeyData { get; private set; }
        public event Action<IntPtr> RawInputReceived;
        public event Action InputDeviceChanged;

        public ClipboardListenerWindow()
        {
            CreateHandle(new CreateParams { Caption = "SnapDeck_MessageWindow" });
            NativeClipboard.AddClipboardFormatListener(Handle);
        }

        public void ReattachListener()
        {
            if (Handle == IntPtr.Zero) return;
            try { NativeClipboard.RemoveClipboardFormatListener(Handle); } catch { }
            try { NativeClipboard.AddClipboardFormatListener(Handle); } catch { }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeClipboard.WM_CLIPBOARDUPDATE) { var h = ClipboardChanged; if (h != null) h(); }
            else if (m.Msg == NativeClipboard.WM_HOTKEY) { HotkeyData = m.LParam; var h = HotkeyReceived; if (h != null) h(m.WParam.ToInt32()); }
            else if (m.Msg == ModifierKeyGuard.WM_INPUT) { var h = RawInputReceived; if (h != null) h(m.LParam); }
            else if (m.Msg == ModifierKeyGuard.WM_INPUT_DEVICE_CHANGE) { var h = InputDeviceChanged; if (h != null) h(); }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                try { NativeClipboard.RemoveClipboardFormatListener(Handle); } catch { }
                DestroyHandle();
            }
        }
    }

    public enum LazyTableKind { LocalSheet = 1, RemoteTable = 2 }

    public sealed class PendingLazyTable
    {
        public uint Sequence;
        public LazyTableKind Kind;
        public string OwnerProc;
    }

    public class ActiveTableCache
    {
        public ClipboardSnapshot OriginalSnapshot;
        public byte[] DibBytes;
        public byte[] PngBytes;
        public uint OwnedSequence;
        public bool IsCurrentlyPureImage;
        public bool IsAdoptedRemote;
        public bool IsLocalSheet;
        public int Rows;
        public int Cols;
    }

    /// <summary>
    /// Zero-echo, paste-intent-gated table clipboard projection coordinator (SnapDeck v3.3.12).
    /// Encapsulates lazy registration, read-only memory prewarm, remote paste-intent latching (with TTL &amp; HWND guard),
    /// and atomic PURE_IMAGE &lt;-&gt; FULL_LOSSLESS projection so production TrayAppContext and automated regression tests
    /// execute the exact same state machine against real Win32 clipboards.
    /// </summary>
    internal sealed class TableProjectionCoordinator
    {
        public const long RemotePasteIntentTtlTicks = 1500L * TimeSpan.TicksPerMillisecond;

        private readonly Func<IntPtr> _getClipboardHwnd;
        private readonly Func<AppSettings> _getSettings;
        private readonly Func<bool> _isBusyProcessing;
        private readonly Func<bool> _isDisposed;
        private readonly Func<ForegroundWindowInfo> _getCurrentForeground;
        private readonly Action<Action> _invokeOnUi;
        private readonly Action<bool> _setWritingOwnClipboard;
        private readonly Action<uint> _onOwnSequenceWritten;
        private readonly Action<Action> _onScheduleBusyRetry;
        private readonly Action _onStopRetryAndTabTimers;
        private readonly Action<ForegroundWindowInfo> _onSyncTabTitleWatch;
        private readonly Action<bool> _onSetMenuPopupWatch;
        private readonly Func<long> _getUtcNowTicks;

        private ActiveTableCache _activeCache;
        private PendingLazyTable _pendingLazy;
        private Task<ActiveTableCache> _prewarmTask;
        private uint _prewarmSeq;
        private long _prewarmGen;
        private uint _remotePasteIntentSeq;
        private ForegroundWindowInfo _remotePasteTarget;
        private long _remotePasteIntentUtcTicks;

        public ActiveTableCache ActiveCache { get { return _activeCache; } }
        public PendingLazyTable PendingLazy { get { return _pendingLazy; } }
        public Task<ActiveTableCache> PrewarmTask { get { return _prewarmTask; } }
        public bool HasProjectableTable { get { return _activeCache != null || _pendingLazy != null; } }
        public bool IsRemoteTable { get { return (_activeCache != null && _activeCache.IsAdoptedRemote) || (_activeCache == null && _pendingLazy != null && _pendingLazy.Kind == LazyTableKind.RemoteTable); } }
        public uint LatchedRemotePasteIntentSeq { get { return _remotePasteIntentSeq; } }

        public TableProjectionCoordinator(
            Func<IntPtr> getClipboardHwnd,
            Func<AppSettings> getSettings,
            Func<bool> isBusyProcessing,
            Func<bool> isDisposed,
            Func<ForegroundWindowInfo> getCurrentForeground,
            Action<Action> invokeOnUi,
            Action<bool> setWritingOwnClipboard,
            Action<uint> onOwnSequenceWritten,
            Action<Action> onScheduleBusyRetry,
            Action onStopRetryAndTabTimers,
            Action<ForegroundWindowInfo> onSyncTabTitleWatch,
            Action<bool> onSetMenuPopupWatch,
            Func<long> getUtcNowTicks = null)
        {
            _getClipboardHwnd = getClipboardHwnd;
            _getSettings = getSettings;
            _isBusyProcessing = isBusyProcessing;
            _isDisposed = isDisposed;
            _getCurrentForeground = getCurrentForeground;
            _invokeOnUi = invokeOnUi;
            _setWritingOwnClipboard = setWritingOwnClipboard;
            _onOwnSequenceWritten = onOwnSequenceWritten;
            _onScheduleBusyRetry = onScheduleBusyRetry;
            _onStopRetryAndTabTimers = onStopRetryAndTabTimers;
            _onSyncTabTitleWatch = onSyncTabTitleWatch;
            _onSetMenuPopupWatch = onSetMenuPopupWatch;
            _getUtcNowTicks = getUtcNowTicks ?? delegate { return DateTime.UtcNow.Ticks; };
        }

        public void Clear()
        {
            _activeCache = null;
            _pendingLazy = null;
            _prewarmTask = null;
            _prewarmSeq = 0;
            Interlocked.Increment(ref _prewarmGen);
            ClearRemotePasteIntent();
            if (_onStopRetryAndTabTimers != null) _onStopRetryAndTabTimers();
            if (_onSetMenuPopupWatch != null) _onSetMenuPopupWatch(false);
        }

        public void ClearRemotePasteIntent()
        {
            _remotePasteIntentSeq = 0;
            _remotePasteTarget = default(ForegroundWindowInfo);
            _remotePasteIntentUtcTicks = 0;
        }

        internal static bool SameTarget(ForegroundWindowInfo original, ForegroundWindowInfo current)
        {
            return original.Hwnd != IntPtr.Zero && original.Hwnd == current.Hwnd && original.ProcessId == current.ProcessId &&
                   string.Equals(original.ProcessName, current.ProcessName, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(original.WindowTitle, current.WindowTitle, StringComparison.Ordinal);
        }

        private void LatchRemotePasteIntent(uint seq, ForegroundWindowInfo fg)
        {
            ClearRemotePasteIntent();
            if (seq == 0 || fg.Hwnd == IntPtr.Zero || NativeClipboard.IsTransientOverlayOrSelfProcess(fg.ProcessName)) return;
            if (!NativeClipboard.ShouldProjectPureImageForTarget(fg.ProcessName, fg.WindowTitle)) return;
            _remotePasteIntentSeq = seq;
            _remotePasteTarget = fg;
            _remotePasteIntentUtcTicks = _getUtcNowTicks();
        }

        private bool HasMatchingRemotePasteIntent(uint seq, ForegroundWindowInfo curFg)
        {
            if (_remotePasteIntentSeq == 0) return false;
            long age = _getUtcNowTicks() - _remotePasteIntentUtcTicks;
            if (age >= 0 && age <= RemotePasteIntentTtlTicks && seq == _remotePasteIntentSeq &&
                SameTarget(_remotePasteTarget, curFg)) return true;
            ClearRemotePasteIntent();
            return false;
        }

        private void ScheduleRetry(uint seq, ForegroundWindowInfo target, bool paste)
        {
            if (_onScheduleBusyRetry == null) return;
            _onScheduleBusyRetry(delegate
            {
                ForegroundWindowInfo current = _getCurrentForeground();
                if (seq == 0 || NativeClipboard.GetClipboardSequenceNumber() != seq || !SameTarget(target, current))
                {
                    if (paste && seq == _remotePasteIntentSeq) ClearRemotePasteIntent();
                    return;
                }
                EnsureProjectedForTargetInfo(current, paste ? ProjectionTrigger.BusyRetryPasteIntent : ProjectionTrigger.BusyRetryPassive);
            });
        }

        public void RegisterLazyTable(uint seq, LazyTableKind kind, string ownerProc)
        {
            _activeCache = null;
            _pendingLazy = new PendingLazyTable { Sequence = seq, Kind = kind, OwnerProc = ownerProc ?? "" };
            _prewarmTask = null;
            _prewarmSeq = 0;
            if (kind != LazyTableKind.RemoteTable || _remotePasteIntentSeq != seq) ClearRemotePasteIntent();
            if (_getSettings().ChatPureImageLock && _onSetMenuPopupWatch != null) _onSetMenuPopupWatch(true);
        }

        public void SetMaterializedLocalTable(ActiveTableCache cache)
        {
            _activeCache = cache;
            _pendingLazy = null;
            _prewarmTask = null;
            _prewarmSeq = 0;
            ClearRemotePasteIntent();
            if (_getSettings().ChatPureImageLock && _onSetMenuPopupWatch != null) _onSetMenuPopupWatch(true);
        }

        public void HandleLocalSheetCopied(uint seq, string ownerProc, string fgNow)
        {
            RegisterLazyTable(seq, LazyTableKind.LocalSheet, ownerProc);
            if (!NativeClipboard.IsHardFullLosslessProcess(fgNow))
            {
                ForegroundWindowInfo curFg = _getCurrentForeground();
                if (_onSyncTabTitleWatch != null) _onSyncTabTitleWatch(curFg);
                if (NativeClipboard.IsTitleSensitiveTargetProcess(curFg.ProcessName) ||
                    NativeClipboard.ShouldProjectPureImageForTarget(curFg.ProcessName, curFg.WindowTitle))
                {
                    StartLocalSheetReadOnlyPrewarm(seq);
                }
            }
        }

        public void HandleRemoteArrival(uint seq, string ownerProc)
        {
            if (seq == 0 || seq != NativeClipboard.GetClipboardSequenceNumber()) return;
            ForegroundWindowInfo curFg = _getCurrentForeground();
            bool hadPasteIntent = HasMatchingRemotePasteIntent(seq, curFg);
            RegisterLazyTable(seq, LazyTableKind.RemoteTable, ownerProc);
            if (_onSyncTabTitleWatch != null) _onSyncTabTitleWatch(curFg);
            EnsureProjectedForTargetInfo(curFg, hadPasteIntent ? ProjectionTrigger.RemotePasteIntentReady : ProjectionTrigger.RemoteArrival);
        }

        public void HandleRemotePrefetchTabularReady(uint triggerSeq, uint seqAfter, string ownerProc, uint lockedSeq = 0)
        {
            if (triggerSeq == 0 || seqAfter == 0 || seqAfter != NativeClipboard.GetClipboardSequenceNumber() ||
                (triggerSeq != seqAfter && lockedSeq != seqAfter)) return;
            ForegroundWindowInfo curFg = _getCurrentForeground();
            // Only follow a delayed-render sequence transition observed under the same clipboard lock.
            // Never move the original deadline forward on a callback or retry.
            if (triggerSeq != seqAfter && _remotePasteIntentSeq == triggerSeq)
                _remotePasteIntentSeq = seqAfter;
            bool hadPasteIntent = HasMatchingRemotePasteIntent(seqAfter, curFg);
            RegisterLazyTable(seqAfter, LazyTableKind.RemoteTable, ownerProc);
            if (_onSyncTabTitleWatch != null) _onSyncTabTitleWatch(curFg);
            EnsureProjectedForTargetInfo(curFg, hadPasteIntent ? ProjectionTrigger.RemotePasteIntentReady : ProjectionTrigger.RemoteTabularReady);
        }

        public void HandlePasteIntent(PasteIntentKind kind, uint prefetchSeq = 0)
        {
            AppSettings settings = _getSettings();
            if (!settings.Enabled || !settings.ChatPureImageLock || _isBusyProcessing()) return;
            if (!HasProjectableTable && prefetchSeq == 0) return;

            if (kind == PasteIntentKind.CtrlTabSwitch || kind == PasteIntentKind.ContextMenuKey) ClearRemotePasteIntent();
            bool chord = kind == PasteIntentKind.PasteChord;
            if (!HasProjectableTable)
            {
                if (chord && prefetchSeq == NativeClipboard.GetClipboardSequenceNumber())
                    LatchRemotePasteIntent(prefetchSeq, _getCurrentForeground());
                return;
            }
            if (kind == PasteIntentKind.CtrlTabSwitch) return; // classify the settled tab on the existing timer
            EnsureProjectedForCurrentTarget(chord ? ProjectionTrigger.PasteKeyIntent : ProjectionTrigger.ForegroundSwitch);
        }

        public void HandleContextMenuPopup()
        {
            ClearRemotePasteIntent();
            if (HasProjectableTable) EnsureProjectedForCurrentTarget(ProjectionTrigger.ContextMenuPopup);
        }

        internal void HandleRemoteCommand(uint seq, ForegroundWindowInfo target, ProjectionTrigger command)
        {
            if (!NativeClipboard.IsExplicitPasteIntentTrigger(command) || !IsRemoteTable ||
                seq == 0 || seq != NativeClipboard.GetClipboardSequenceNumber() ||
                !SameTarget(target, _getCurrentForeground())) return;
            EnsureProjectedForTargetInfo(target, command, true);
        }

        public void HandleForegroundTargetChanged(ForegroundWindowInfo info)
        {
            string fgProc = info.ProcessName ?? "";
            if (_remotePasteIntentSeq != 0 && !SameTarget(_remotePasteTarget, info))
                ClearRemotePasteIntent();

            AppSettings settings = _getSettings();
            if (!HasProjectableTable || !settings.Enabled || !settings.ChatPureImageLock || _isBusyProcessing())
            {
                if (_onSyncTabTitleWatch != null) _onSyncTabTitleWatch(default(ForegroundWindowInfo));
                return;
            }
            if (NativeClipboard.IsTransientOverlayOrSelfProcess(fgProc)) return;

            if (_onSyncTabTitleWatch != null) _onSyncTabTitleWatch(info);

            // LocalSheet read-only background pre-warm when user first leaves WPS/Excel for a browser or AI/IM app
            PendingLazyTable lazy = _pendingLazy;
            if (lazy != null && lazy.Kind == LazyTableKind.LocalSheet && _prewarmTask == null)
            {
                if (!NativeClipboard.IsHardFullLosslessProcess(fgProc) &&
                    (NativeClipboard.IsTitleSensitiveTargetProcess(fgProc) || NativeClipboard.ShouldProjectPureImageForTarget(fgProc, info.WindowTitle)))
                {
                    StartLocalSheetReadOnlyPrewarm(lazy.Sequence);
                }
                return;
            }

            EnsureProjectedForTargetInfo(info, ProjectionTrigger.ForegroundSwitch);
        }

        public void ForceRestoreFullLossless(string trigger)
        {
            ActiveTableCache cache = _activeCache;
            if (cache == null || !cache.IsCurrentlyPureImage) return;
            uint newSeq;
            if (_setWritingOwnClipboard != null) _setWritingOwnClipboard(true);
            try
            {
                ClipboardWriteStatus st = NativeClipboard.TryWriteProjectedClipboard(
                    _getClipboardHwnd(), cache.OriginalSnapshot, cache.DibBytes, cache.PngBytes, true, true, cache.OwnedSequence, out newSeq);
                if (st == ClipboardWriteStatus.Success)
                {
                    cache.OwnedSequence = newSeq; cache.IsCurrentlyPureImage = false;
                    if (_onOwnSequenceWritten != null) _onOwnSequenceWritten(newSeq);
                    AppLogger.Log("Project clipboard -> FULL_LOSSLESS (" + trigger + ")");
                }
                else if (st == ClipboardWriteStatus.SequenceMismatch ||
                         (st == ClipboardWriteStatus.Failed && !CanRetryRestore(cache))) Clear();
            }
            finally { if (_setWritingOwnClipboard != null) _setWritingOwnClipboard(false); }
        }

        private bool CanRetryRestore(ActiveTableCache cache)
        {
            // Failed preparation leaves our pure image in place. Keep the editable original
            // available for the next office switch, but never rebind it to a different copy.
            return cache.IsCurrentlyPureImage && cache.OwnedSequence != 0 &&
                   NativeClipboard.GetOwnedSequence(_getClipboardHwnd()) == cache.OwnedSequence;
        }

        public void StartRemoteTableAdoptPrewarm(uint targetSeq)
        {
            long gen = Interlocked.Increment(ref _prewarmGen);
            _prewarmSeq = targetSeq;
            AppSettings snapSettings = _getSettings();

            var tcs = new TaskCompletionSource<ActiveTableCache>();
            Thread sta = new Thread((ThreadStart)delegate
            {
                ActiveTableCache built = null;
                string skip = "";
                try
                {
                    if (Interlocked.Read(ref _prewarmGen) == gen && NativeClipboard.GetClipboardSequenceNumber() == targetSeq)
                    {
                        ClipboardSnapshot snap; byte[] dib, png;
                        if (NativeClipboard.TryAdoptOrRenderRemoteTableClipboard(IntPtr.Zero, targetSeq, snapSettings, out snap, out dib, out png, out skip))
                        {
                            built = new ActiveTableCache
                            {
                                OriginalSnapshot = snap, DibBytes = dib, PngBytes = png,
                                OwnedSequence = snap.SequenceNumber, IsCurrentlyPureImage = false,
                                IsAdoptedRemote = true
                            };
                        }
                    }
                }
                catch (Exception ex) { built = null; skip = "ex:" + ex.Message; AppLogger.Log("RemoteTable adopt prewarm ex: " + ex.Message); }
                finally
                {
                    tcs.TrySetResult(built);
                    try
                    {
                        if (!_isDisposed() && _invokeOnUi != null)
                        {
                            _invokeOnUi(delegate
                            {
                                if (_isDisposed() || Interlocked.Read(ref _prewarmGen) != gen) return;
                                if (built != null && NativeClipboard.GetClipboardSequenceNumber() == built.OwnedSequence)
                                {
                                    if (_pendingLazy != null && _pendingLazy.Sequence == built.OwnedSequence)
                                    {
                                        _activeCache = built;
                                        _pendingLazy = null;
                                        AppLogger.Log(string.Format("PREWARM [REMOTE-TABLE] fmts={0} dib={1}KB png={2}KB seq={3} (read-only)",
                                            built.OriginalSnapshot.Entries.Count,
                                            Math.Max(1, built.DibBytes.Length / 1024),
                                            built.PngBytes != null ? Math.Max(1, built.PngBytes.Length / 1024) : 0,
                                            built.OwnedSequence));
                                        ForegroundWindowInfo curFg = _getCurrentForeground();
                                        if (_onSyncTabTitleWatch != null) _onSyncTabTitleWatch(curFg);
                                        // ZERO-ECHO INVARIANT (v3.3.12): Never rewrite clipboard passively when prewarm finishes;
                                        // ONLY project PURE_IMAGE if a genuine paste intent was already latched for this seq+window!
                                        if (HasMatchingRemotePasteIntent(built.OwnedSequence, curFg))
                                            EnsureProjectedForTargetInfo(curFg, ProjectionTrigger.RemotePasteIntentReady);
                                    }
                                }
                                else if (built == null && _pendingLazy != null && _pendingLazy.Sequence == targetSeq && _activeCache == null)
                                {
                                    if (skip == "clipboard-busy")
                                    {
                                        _prewarmTask = null;
                                        _prewarmSeq = 0;
                                        ForegroundWindowInfo curFg = _getCurrentForeground();
                                        ScheduleRetry(targetSeq, curFg, HasMatchingRemotePasteIntent(targetSeq, curFg));
                                    }
                                    else Clear();
                                }
                            });
                        }
                    }
                    catch { }
                }
            }) { IsBackground = true };
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            _prewarmTask = tcs.Task;
        }

        public void StartLocalSheetReadOnlyPrewarm(uint targetSeq)
        {
            long gen = Interlocked.Increment(ref _prewarmGen);
            _prewarmSeq = targetSeq;
            AppSettings snapSettings = _getSettings();

            var tcs = new TaskCompletionSource<ActiveTableCache>();
            Thread sta = new Thread((ThreadStart)delegate
            {
                ActiveTableCache built = null;
                try
                {
                    if (Interlocked.Read(ref _prewarmGen) == gen && NativeClipboard.GetClipboardSequenceNumber() == targetSeq)
                    {
                        ClipboardSnapshot snap; byte[] dib, png; int r, c; string skip;
                        if (NativeClipboard.TryCaptureLocalSheetWhitelist(IntPtr.Zero, targetSeq, snapSettings, out snap, out dib, out png, out r, out c, out skip))
                        {
                            built = new ActiveTableCache
                            {
                                OriginalSnapshot = snap, DibBytes = dib, PngBytes = png,
                                OwnedSequence = snap.SequenceNumber, IsCurrentlyPureImage = false,
                                IsLocalSheet = true, Rows = r, Cols = c
                            };
                        }
                        else if (!string.IsNullOrEmpty(skip))
                        {
                            AppLogger.Log("LocalSheet prewarm skipped (" + skip + ") seq=" + targetSeq);
                        }
                    }
                }
                catch (Exception ex) { built = null; AppLogger.Log("LocalSheet prewarm ex: " + ex.Message); }
                finally
                {
                    tcs.TrySetResult(built);
                    try
                    {
                        if (!_isDisposed() && _invokeOnUi != null)
                        {
                            _invokeOnUi(delegate
                            {
                                if (_isDisposed() || Interlocked.Read(ref _prewarmGen) != gen) return;
                                if (built != null && NativeClipboard.GetClipboardSequenceNumber() == built.OwnedSequence)
                                {
                                    if (_pendingLazy != null && _pendingLazy.Sequence == built.OwnedSequence)
                                    {
                                        _activeCache = built;
                                        _pendingLazy = null;
                                        AppLogger.Log(string.Format("PREWARM [LOCAL-SHEET] {0}x{1} fmts={2} dib={3}KB seq={4} (read-only)",
                                            built.Rows, built.Cols, built.OriginalSnapshot.Entries.Count, Math.Max(1, built.DibBytes.Length / 1024), built.OwnedSequence));
                                        ForegroundWindowInfo curFg = _getCurrentForeground();
                                        if (_onSyncTabTitleWatch != null) _onSyncTabTitleWatch(curFg);
                                        if (NativeClipboard.ShouldProjectPureImageForTarget(curFg.ProcessName, curFg.WindowTitle))
                                            EnsureProjectedForTargetInfo(curFg, ProjectionTrigger.LocalPrewarmReady);
                                    }
                                }
                                else if (built == null && _pendingLazy != null && _pendingLazy.Sequence == targetSeq && _activeCache == null)
                                {
                                    Clear();
                                }
                            });
                        }
                    }
                    catch { }
                }
            }) { IsBackground = true };
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            _prewarmTask = tcs.Task;
        }

        public void EnsureProjectedForCurrentTarget(ProjectionTrigger trigger)
        {
            EnsureProjectedForTargetInfo(_getCurrentForeground(), trigger);
        }

        public void EnsureProjectedForTargetInfo(ForegroundWindowInfo info, ProjectionTrigger trigger, bool beforeInputDelivery = false)
        {
            AppSettings settings = _getSettings();
            if (!settings.Enabled || !settings.ChatPureImageLock || _isBusyProcessing() || _isDisposed()) return;
            if (_remotePasteIntentSeq != 0 && !SameTarget(_remotePasteTarget, info)) ClearRemotePasteIntent();
            if (NativeClipboard.IsTransientOverlayOrSelfProcess(info.ProcessName)) return;

            bool wantPureImage = NativeClipboard.ShouldProjectPureImageForTarget(info.ProcessName, info.WindowTitle);
            bool targetIsRemoteViewer = NativeClipboard.IsRemoteViewerProcess(info.ProcessName);
            uint curSeq = NativeClipboard.GetClipboardSequenceNumber();

            if (curSeq == 0 || (_activeCache == null && _pendingLazy != null && curSeq != _pendingLazy.Sequence) ||
                (_activeCache != null && curSeq != _activeCache.OwnedSequence))
            {
                // A different copy may have exactly the same DIB/PNG allocation sizes.
                Clear();
                return;
            }

            bool isRemoteTable = IsRemoteTable;
            bool isPasteIntent = NativeClipboard.IsExplicitPasteIntentTrigger(trigger);

            if (isRemoteTable)
            {
                if (trigger == ProjectionTrigger.BusyRetryPasteIntent || trigger == ProjectionTrigger.RemotePasteIntentReady)
                {
                    if (!wantPureImage || !HasMatchingRemotePasteIntent(curSeq, info)) return;
                    isPasteIntent = true;
                }
                else if (wantPureImage && isPasteIntent && (_activeCache == null || !_activeCache.IsCurrentlyPureImage))
                {
                    LatchRemotePasteIntent(curSeq, info);
                    if (_remotePasteIntentSeq == 0) return;
                }
                else if (!wantPureImage || isPasteIntent) ClearRemotePasteIntent();
            }

            ProjectionAction action = NativeClipboard.EvaluateProjectionAction(
                isRemoteTable,
                _activeCache != null,
                _activeCache != null && _activeCache.IsCurrentlyPureImage,
                wantPureImage,
                targetIsRemoteViewer,
                isPasteIntent ? ProjectionTrigger.PasteKeyIntent : trigger);

            if (action == ProjectionAction.None) return;

            if (action == ProjectionAction.MemoryPrewarmOnly)
            {
                if (_activeCache == null && _pendingLazy != null && _pendingLazy.Kind == LazyTableKind.RemoteTable && _prewarmTask == null)
                    StartRemoteTableAdoptPrewarm(curSeq);
                return;
            }

            // Materialize PendingLazyTable if needed (only reached for ProjectPureImage!)
            if (_activeCache == null && _pendingLazy != null)
            {
                ActiveTableCache built = null;
                // A low-level input callback must never perform delayed remote reads or rendering itself.
                if (isRemoteTable && _prewarmTask == null) StartRemoteTableAdoptPrewarm(curSeq);
                Task<ActiveTableCache> pre = _prewarmTask;
                if (pre != null && _prewarmSeq == curSeq)
                {
                    int waitMs = beforeInputDelivery ? 40 : (isRemoteTable ? 220 : 80);
                    try { if (pre.Wait(waitMs) && !pre.IsFaulted) built = pre.Result; } catch { }
                    if (built == null && (isRemoteTable || !pre.IsCompleted)) return; // STA completion also handles busy retries
                }

                if (built == null)
                {
                    if (isRemoteTable) return;
                    ClipboardSnapshot snap; byte[] dib, png; int r, c; string skip;
                    if (NativeClipboard.TryCaptureLocalSheetWhitelist(_getClipboardHwnd(), curSeq, settings, out snap, out dib, out png, out r, out c, out skip))
                    {
                        built = new ActiveTableCache { OriginalSnapshot = snap, DibBytes = dib, PngBytes = png, OwnedSequence = snap.SequenceNumber, IsLocalSheet = true, Rows = r, Cols = c };
                    }
                    else if (skip != "clipboard-busy") { Clear(); return; }
                    else { ScheduleRetry(curSeq, info, isPasteIntent); return; }
                }

                _activeCache = built;
                _pendingLazy = null;
            }

            ActiveTableCache cache = _activeCache;
            if (cache == null) return;

            if (curSeq != cache.OwnedSequence) { Clear(); return; }

            bool targetPure = (action == ProjectionAction.ProjectPureImage);
            if (targetPure == cache.IsCurrentlyPureImage) return;

            Func<bool> stillValid = delegate
            {
                AppSettings current = _getSettings();
                ForegroundWindowInfo fg = _getCurrentForeground();
                return current.Enabled && current.ChatPureImageLock && !_isDisposed() && !_isBusyProcessing() &&
                       cache == _activeCache && SameTarget(info, fg) &&
                       (!isRemoteTable || !targetPure || HasMatchingRemotePasteIntent(curSeq, fg));
            };
            Stopwatch sw = Stopwatch.StartNew();
            uint newSeq;
            ClipboardWriteStatus status;
            if (_setWritingOwnClipboard != null) _setWritingOwnClipboard(true);
            try
            {
                status = NativeClipboard.TryWriteProjectedClipboard(
                    _getClipboardHwnd(), cache.OriginalSnapshot, cache.DibBytes, cache.PngBytes,
                    !targetPure, true, cache.OwnedSequence, out newSeq, stillValid);

                if (status == ClipboardWriteStatus.Success)
                {
                    cache.OwnedSequence = newSeq;
                    cache.IsCurrentlyPureImage = targetPure;
                    ClearRemotePasteIntent();
                    if (_onOwnSequenceWritten != null) _onOwnSequenceWritten(newSeq);
                    string shortTitle = info.WindowTitle ?? "";
                    if (shortTitle.Length > 48) shortTitle = shortTitle.Substring(0, 48) + "…";
                    AppLogger.Log(string.Format("Project clipboard -> {0} ({1} {2:F2}ms fg={3} title=\"{4}\"{5})",
                        targetPure ? "PURE_IMAGE" : "FULL_LOSSLESS", FormatTrigger(trigger), sw.Elapsed.TotalMilliseconds, info.ProcessName, shortTitle,
                        cache.IsLocalSheet ? " local-sheet" : (cache.IsAdoptedRemote ? " remote" : "")));
                }
                else if (status == ClipboardWriteStatus.ClipboardBusy)
                {
                    ScheduleRetry(curSeq, info, isPasteIntent && targetPure);
                }
                else if (status == ClipboardWriteStatus.TargetChanged ||
                         (status == ClipboardWriteStatus.Failed && CanRetryRestore(cache))) ClearRemotePasteIntent();
                else Clear();
            }
            finally { if (_setWritingOwnClipboard != null) _setWritingOwnClipboard(false); }
        }

        private static string FormatTrigger(ProjectionTrigger trigger)
        {
            switch (trigger)
            {
                case ProjectionTrigger.RemoteArrival: return "remote-arrival";
                case ProjectionTrigger.RemoteTabularReady: return "remote-tabular-ready";
                case ProjectionTrigger.RemotePrewarmReady: return "remote-prewarm-ready";
                case ProjectionTrigger.ForegroundSwitch: return "fg-switch";
                case ProjectionTrigger.TabSwitch: return "tab-switch";
                case ProjectionTrigger.LocalPrewarmReady: return "prewarm-ready";
                case ProjectionTrigger.PostRender: return "post-render-pure";
                case ProjectionTrigger.PasteKeyIntent: return "key-intent";
                case ProjectionTrigger.CtrlTabSettled: return "ctrl-tab";
                case ProjectionTrigger.ContextMenuPopup: return "menu-popup";
                case ProjectionTrigger.MenuPasteCommand: return "menu-paste";
                case ProjectionTrigger.RemotePasteIntentReady: return "remote-paste-intent-ready";
                case ProjectionTrigger.BusyRetryPasteIntent: return "busy-retry-intent";
                case ProjectionTrigger.BusyRetryPassive: return "busy-retry";
                default: return trigger.ToString();
            }
        }
    }

    /// <summary>
    /// Dwell-gated, zero-contention Local Host remote virtual-file coordinator (SnapDeck v3.3.13).
    /// Prevents transient Z-order flashes (minimizing ElinkClient / Alt+Tab across Chrome/Weixin/Doubao/Orca)
    /// from hijacking ElinkClient's non-reentrant virtual file channel, immediately cancels any in-flight local
    /// materialization when focus returns to Explorer/Desktop/remote viewers, enforces a live pre-EmptyClipboard
    /// foreground check, preserves the pending sequence across cancellations for later real IM/browser dwell,
    /// and recovers recent (&lt;=8s) local outgoing bounces directly from original local paths with zero network pull.
    /// Zero global hooks, zero background polling, zero GDI handles.
    /// </summary>
    internal sealed class LocalHostRemoteFileCoordinator
    {
        public const int DefaultDwellMs = 200;
        public const int MaxWriteBusyRetries = 4;
        private static readonly int[] WriteRetryDelaysMs = { 40, 80, 120, 160 };

        private readonly int _dwellMs;
        private readonly Func<bool> _isEnabled;
        private readonly Func<bool> _isBridgeEnabled;
        private readonly Func<bool> _isCloudGuest;
        private readonly Func<uint> _getClipboardSeq;
        private readonly Func<bool> _hasIncomingRemoteVirtualFile;
        private readonly Func<string> _getCurrentForegroundProcess;
        private readonly Action<int> _startDwellTimer;
        private readonly Action _stopDwellTimer;
        private readonly Action _cancelInFlightDispatch;
        private readonly Func<uint, string, long> _startMaterialize;
        private readonly Func<uint, List<string>, string, bool> _tryLocalBounceRecover;
        private readonly Action<string> _log;
        private readonly Action<int> _startRetryTimer;
        private readonly Action _stopRetryTimer;
        private readonly Action<string, string> _onSkippedNotice;

        private uint _pendingSeq;
        private bool _isDwelling;
        private bool _isMaterializing;
        private long _dwellGen;
        private long _activeMaterializeGen;
        private string _dwellTargetProc = "";
        private List<RemoteFilePasteBridge.LocalOutgoingPathExpectation> _bounceRecovery;

        private bool _isWriteRetryPending;
        private int _writeRetryAttempts;
        private uint _writeRetrySeq;
        private long _writeRetryGen;
        private Func<ClipboardWriteStatus> _writeRetryAction;
        private Action _writeRetryOnSuccess;
        private Action _writeRetryOnAbort;

        private uint _deferredNoticeSeq;
        private string _deferredNoticeReason = "";
        private string _deferredNoticeText = "";
        private bool _deferredNoticeShown;

        public uint PendingSeq { get { return _pendingSeq; } }
        public bool IsDwelling { get { return _isDwelling; } }
        public bool IsMaterializing { get { return _isMaterializing; } }
        public string DwellTargetProcess { get { return _dwellTargetProc; } }
        public bool HasLocalBounceRecovery { get { return _bounceRecovery != null && _bounceRecovery.Count > 0; } }
        public List<RemoteFilePasteBridge.LocalOutgoingPathExpectation> CurrentBounceRecovery { get { return _bounceRecovery; } }
        public bool IsWriteRetryPending { get { return _isWriteRetryPending; } }
        public int WriteRetryAttemptCount { get { return _writeRetryAttempts; } }
        public uint DeferredNoticeSeq { get { return _deferredNoticeSeq; } }

        public LocalHostRemoteFileCoordinator(
            Func<bool> isEnabled,
            Func<bool> isBridgeEnabled,
            Func<bool> isCloudGuest,
            Func<uint> getClipboardSeq,
            Func<bool> hasIncomingRemoteVirtualFile,
            Func<string> getCurrentForegroundProcess,
            Action<int> startDwellTimer,
            Action stopDwellTimer,
            Action cancelInFlightDispatch,
            Func<uint, string, long> startMaterialize,
            Func<uint, List<string>, string, bool> tryLocalBounceRecover = null,
            Action<string> log = null,
            int dwellMs = DefaultDwellMs,
            Action<int> startRetryTimer = null,
            Action stopRetryTimer = null,
            Action<string, string> onSkippedNotice = null)
        {
            _isEnabled = isEnabled;
            _isBridgeEnabled = isBridgeEnabled;
            _isCloudGuest = isCloudGuest;
            _getClipboardSeq = getClipboardSeq;
            _hasIncomingRemoteVirtualFile = hasIncomingRemoteVirtualFile;
            _getCurrentForegroundProcess = getCurrentForegroundProcess;
            _startDwellTimer = startDwellTimer;
            _stopDwellTimer = stopDwellTimer;
            _cancelInFlightDispatch = cancelInFlightDispatch;
            _startMaterialize = startMaterialize;
            _tryLocalBounceRecover = tryLocalBounceRecover;
            _log = log;
            _dwellMs = dwellMs > 0 ? dwellMs : DefaultDwellMs;
            _startRetryTimer = startRetryTimer;
            _stopRetryTimer = stopRetryTimer;
            _onSkippedNotice = onSkippedNotice;
        }

        public void Reset()
        {
            StopDwellInternal();
            AbortPendingWriteRetry();
            _pendingSeq = 0;
            _isMaterializing = false;
            _activeMaterializeGen = 0;
            _bounceRecovery = null;
            ClearDeferredNotice();
        }

        public void RegisterPending(uint seq, List<RemoteFilePasteBridge.LocalOutgoingPathExpectation> bounceRecovery, string currentFgProc)
        {
            StopDwellInternal();
            AbortPendingWriteRetry();
            ClearDeferredNotice();
            _isMaterializing = false;
            _activeMaterializeGen = 0;
            _pendingSeq = 0;
            _bounceRecovery = null;

            if (seq == 0 || !_isEnabled() || !_isBridgeEnabled() || _isCloudGuest()) return;
            if (_getClipboardSeq() != seq || !_hasIncomingRemoteVirtualFile()) return;

            _pendingSeq = seq;
            _bounceRecovery = (bounceRecovery != null && bounceRecovery.Count > 0) ? bounceRecovery : null;

            if (!NativeClipboard.IsTransientOverlayOrSelfProcess(currentFgProc) &&
                RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(currentFgProc))
            {
                ArmDwell(seq, currentFgProc);
            }
        }

        public void RegisterSkippedNotice(uint seq, string skipReason, string noticeText, string currentFgProc)
        {
            Reset();
            if (seq == 0 || string.IsNullOrEmpty(noticeText) || !_isEnabled() || !_isBridgeEnabled() || _isCloudGuest()) return;
            if (_getClipboardSeq() != seq || !_hasIncomingRemoteVirtualFile()) return;
            _deferredNoticeSeq = seq;
            _deferredNoticeReason = skipReason ?? "";
            _deferredNoticeText = noticeText;
            _deferredNoticeShown = false;
            // A window switch is not a paste. Report the reason on the next chord.
        }

        public void OnForegroundChanged(string fgProc)
        {
            if (_pendingSeq == 0 && !_isDwelling && !_isMaterializing && !_isWriteRetryPending && _deferredNoticeSeq == 0) return;

            if (!_isEnabled() || !_isBridgeEnabled() || _isCloudGuest())
            {
                bool wasMat = _isMaterializing;
                Reset();
                if (wasMat && _cancelInFlightDispatch != null) _cancelInFlightDispatch();
                return;
            }

            if (NativeClipboard.IsTransientOverlayOrSelfProcess(fgProc)) return;

            uint curSeq = _getClipboardSeq();
            uint activeSeq = _pendingSeq != 0 ? _pendingSeq : _deferredNoticeSeq;
            if (activeSeq == 0 || curSeq != activeSeq || !_hasIncomingRemoteVirtualFile())
            {
                bool wasMat = _isMaterializing;
                Reset();
                if (wasMat && _cancelInFlightDispatch != null) _cancelInFlightDispatch();
                return;
            }

            if (RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(fgProc))
            {
                if (_isMaterializing || _isWriteRetryPending) return;
                if (_deferredNoticeSeq != 0) return;
                ArmDwell(activeSeq, fgProc);
                return;
            }

            // Switched to Explorer / Desktop / File Manager / Remote Viewer / Office:
            // immediately stop dwell, abort any busy-write retry (cleaning temp), & cancel any in-flight download,
            // while preserving _pendingSeq so a subsequent real dwell in WeChat/Doubao/Browser still materializes cleanly!
            StopDwellInternal();
            if (_isWriteRetryPending)
            {
                AbortPendingWriteRetry();
                _isMaterializing = false;
                _activeMaterializeGen = 0;
                if (_log != null)
                    _log(string.Format("FILE-BRIDGE busy-write retry cancelled on local host (non-target fg={0} seq={1}, pending preserved)",
                        string.IsNullOrEmpty(fgProc) ? "none" : fgProc, _pendingSeq));
            }
            if (_isMaterializing)
            {
                _isMaterializing = false;
                _activeMaterializeGen = 0;
                if (_cancelInFlightDispatch != null) _cancelInFlightDispatch();
                if (_log != null)
                    _log(string.Format("FILE-BRIDGE cancelled on local host (non-target fg={0} seq={1}, pending preserved)",
                        string.IsNullOrEmpty(fgProc) ? "none" : fgProc, _pendingSeq));
            }
        }

        public void OnDwellTimerElapsed()
        {
            if (!_isDwelling) return;
            long expectedGen = _dwellGen;
            StopDwellInternal();
            if (expectedGen == 0) return;

            if (_deferredNoticeSeq != 0) return;
            TriggerMaterializeInTarget();
        }

        /// <summary>
        /// Explicit user Ctrl+V / Shift+Insert paste intent in a local target window:
        /// - Advances a pending busy retry or dwell without waiting for the network;
        /// - Re-triggers materialization if a previous attempt aborted transiently while staying in the same target;
        /// - Never triggers when foreground is Explorer / Remote Viewer / Office (zero contention).
        /// </summary>
        public void OnPasteIntentInTarget()
        {
            if (!_isEnabled() || !_isBridgeEnabled() || _isCloudGuest()) return;
            if (_isWriteRetryPending)
            {
                OnBusyWriteRetryTick();
                return;
            }
            if (_deferredNoticeSeq != 0)
            {
                StopDwellInternal();
                TryEmitDeferredNoticeIfInTarget();
                return;
            }
            if (_pendingSeq == 0 || _isMaterializing) return;
            string liveFg = _getCurrentForegroundProcess != null ? (_getCurrentForegroundProcess() ?? "") : "";
            if (!RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(liveFg)) return;
            StopDwellInternal();
            TriggerMaterializeInTarget();
        }

        /// <summary>
        /// Immediately starts single-pass materialization on a verified Local Host target (e.g. plain Ctrl keydown
        /// or early Ctrl+V before passive descriptor probe completes), bypassing passive probe + 200ms dwell while
        /// preserving all cancellation, Explorer/remote-viewer passthrough, and pre-write guards.
        /// </summary>
        public bool TryStartDirectMaterialize(uint seq, string fgProc)
        {
            if (seq == 0 || !_isEnabled() || !_isBridgeEnabled() || _isCloudGuest()) return false;
            if (_isMaterializing && _pendingSeq == seq) return true;
            if (_isWriteRetryPending && _writeRetrySeq == seq) { OnBusyWriteRetryTick(); return true; }
            if (_getClipboardSeq() != seq || !_hasIncomingRemoteVirtualFile()) return false;
            if (NativeClipboard.IsTransientOverlayOrSelfProcess(fgProc) ||
                !RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(fgProc)) return false;

            StopDwellInternal();
            AbortPendingWriteRetry();
            ClearDeferredNotice();
            _pendingSeq = seq;
            _bounceRecovery = null;
            if (_startMaterialize == null) return false;
            _isMaterializing = true;
            _activeMaterializeGen = _startMaterialize(seq, fgProc);
            if (_activeMaterializeGen == 0) { _isMaterializing = false; return false; }
            return true;
        }

        /// <summary>
        /// Adopts an already-running or already-staged speculative prefetch on a verified Local Host target
        /// when explicit PasteChord or passive dwell authorizes visible publication, without spawning a duplicate STA.
        /// </summary>
        public bool AdoptInFlightMaterialize(uint seq, string fgProc, long activeGen)
        {
            if (seq == 0 || activeGen == 0 || !_isEnabled() || !_isBridgeEnabled() || _isCloudGuest()) return false;
            if (_getClipboardSeq() != seq || !_hasIncomingRemoteVirtualFile()) return false;
            if (NativeClipboard.IsTransientOverlayOrSelfProcess(fgProc) ||
                !RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(fgProc)) return false;

            StopDwellInternal();
            AbortPendingWriteRetry();
            ClearDeferredNotice();
            _pendingSeq = seq;
            _bounceRecovery = null;
            _isMaterializing = true;
            _activeMaterializeGen = activeGen;
            return true;
        }

        private void TryEmitDeferredNoticeIfInTarget()
        {
            uint seq = _deferredNoticeSeq;
            if (seq == 0 || _deferredNoticeShown) return;
            if (!_isEnabled() || !_isBridgeEnabled() || _isCloudGuest() || _getClipboardSeq() != seq || !_hasIncomingRemoteVirtualFile())
            {
                ClearDeferredNotice();
                return;
            }
            string liveFg = _getCurrentForegroundProcess != null ? (_getCurrentForegroundProcess() ?? "") : "";
            if (!RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(liveFg)) return;
            _deferredNoticeShown = true;
            if (_onSkippedNotice != null) _onSkippedNotice(_deferredNoticeReason, _deferredNoticeText);
        }

        private void TriggerMaterializeInTarget()
        {
            uint seq = _pendingSeq;
            if (seq == 0 || _isMaterializing || _isWriteRetryPending) return;
            if (!_isEnabled() || !_isBridgeEnabled() || _isCloudGuest()) { Reset(); return; }
            if (_getClipboardSeq() != seq || !_hasIncomingRemoteVirtualFile()) { Reset(); return; }

            string liveFg = _getCurrentForegroundProcess != null ? (_getCurrentForegroundProcess() ?? "") : "";
            if (!RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(liveFg))
            {
                // Foreground moved away before trigger -> keep _pendingSeq, 0 FileContents!
                return;
            }

            // Optional direct local bounce recovery callback (used by isolated unit tests; production TrayAppContext
            // routes bounce candidates through content-verified STA dispatch so same-name same-size B never gets A!)
            if (_bounceRecovery != null && _bounceRecovery.Count > 0 && _tryLocalBounceRecover != null)
            {
                List<string> verifiedPaths = RemoteFilePasteBridge.TryVerifyLocalBounceRecoveryPaths(_bounceRecovery);
                if (verifiedPaths != null && verifiedPaths.Count > 0)
                {
                    if (_tryLocalBounceRecover(seq, verifiedPaths, liveFg))
                    {
                        _pendingSeq = 0;
                        _bounceRecovery = null;
                        return;
                    }
                    // Pre-write foreground guard aborted or clipboard busy: keep _pendingSeq if seq still valid
                    if (_getClipboardSeq() != seq || !_hasIncomingRemoteVirtualFile()) Reset();
                    return;
                }
                _bounceRecovery = null;
            }

            if (_startMaterialize == null) return;
            _isMaterializing = true;
            _activeMaterializeGen = _startMaterialize(seq, liveFg);
            if (_activeMaterializeGen == 0) _isMaterializing = false;
        }

        public bool ScheduleBusyWriteRetry(uint seq, long gen, Func<ClipboardWriteStatus> tryWrite, Action onSuccess, Action onAbort)
        {
            AbortPendingWriteRetry();
            if (seq == 0 || tryWrite == null || !_isEnabled() || !_isBridgeEnabled() || _isCloudGuest() ||
                _getClipboardSeq() != seq || !ValidatePreWriteTarget(seq))
            {
                if (onAbort != null) onAbort();
                return false;
            }
            _pendingSeq = seq;
            _isMaterializing = false;
            _activeMaterializeGen = 0;
            _isWriteRetryPending = true;
            _writeRetryAttempts = 0;
            _writeRetrySeq = seq;
            _writeRetryGen = gen;
            _writeRetryAction = tryWrite;
            _writeRetryOnSuccess = onSuccess;
            _writeRetryOnAbort = onAbort;
            if (_startRetryTimer != null) _startRetryTimer(WriteRetryDelaysMs[0]);
            return true;
        }

        public void OnBusyWriteRetryTick()
        {
            if (_stopRetryTimer != null) _stopRetryTimer();
            if (!_isWriteRetryPending) return;

            uint seq = _writeRetrySeq;
            long gen = _writeRetryGen;
            if (!_isEnabled() || !_isBridgeEnabled() || _isCloudGuest() || _getClipboardSeq() != seq)
            {
                AbortPendingWriteRetry();
                Reset();
                return;
            }

            string liveFg = _getCurrentForegroundProcess != null ? (_getCurrentForegroundProcess() ?? "") : "";
            if (!RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(liveFg))
            {
                AbortPendingWriteRetry();
                if (_log != null)
                    _log(string.Format("FILE-BRIDGE busy-write retry stopped (left target fg={0} seq={1}, pending preserved)",
                        string.IsNullOrEmpty(liveFg) ? "none" : liveFg, seq));
                return;
            }

            _writeRetryAttempts++;
            Func<ClipboardWriteStatus> action = _writeRetryAction;
            ClipboardWriteStatus st = action != null ? action() : ClipboardWriteStatus.Failed;

            if (st == ClipboardWriteStatus.Success)
            {
                Action onSuccess = _writeRetryOnSuccess;
                ClearWriteRetryState();
                _pendingSeq = 0;
                _bounceRecovery = null;
                _isMaterializing = false;
                _activeMaterializeGen = 0;
                if (onSuccess != null) onSuccess();
                return;
            }

            if (st == ClipboardWriteStatus.ClipboardBusy && _writeRetryAttempts < MaxWriteBusyRetries)
            {
                int delay = WriteRetryDelaysMs[Math.Min(_writeRetryAttempts, WriteRetryDelaysMs.Length - 1)];
                if (_startRetryTimer != null) _startRetryTimer(delay);
                return;
            }

            AbortPendingWriteRetry();
            if (st == ClipboardWriteStatus.SequenceMismatch)
            {
                Reset();
                return;
            }
            OnMaterializeCompleted(seq, gen, false);
        }

        public void AbortPendingWriteRetry()
        {
            if (_stopRetryTimer != null) _stopRetryTimer();
            if (!_isWriteRetryPending) return;
            Action onAbort = _writeRetryOnAbort;
            ClearWriteRetryState();
            if (onAbort != null) { try { onAbort(); } catch { } }
        }

        private void ClearWriteRetryState()
        {
            _isWriteRetryPending = false;
            _writeRetrySeq = 0;
            _writeRetryGen = 0;
            _writeRetryAction = null;
            _writeRetryOnSuccess = null;
            _writeRetryOnAbort = null;
        }

        private void ClearDeferredNotice()
        {
            _deferredNoticeSeq = 0;
            _deferredNoticeReason = "";
            _deferredNoticeText = "";
            _deferredNoticeShown = false;
        }

        public void UpdatePendingSequenceOnDelayedRender(uint oldSeq, uint newSeq)
        {
            if (oldSeq != 0 && newSeq != 0 && _pendingSeq == oldSeq) _pendingSeq = newSeq;
        }

        public void OnMaterializeCompleted(uint seq, long gen, bool written)
        {
            if (gen != 0 && _activeMaterializeGen != 0 && gen != _activeMaterializeGen) return;
            _isMaterializing = false;
            _activeMaterializeGen = 0;
            if (written)
            {
                _pendingSeq = 0;
                _bounceRecovery = null;
                return;
            }
            if (seq != 0 && _isEnabled() && _isBridgeEnabled() && !_isCloudGuest() &&
                _getClipboardSeq() == seq && _hasIncomingRemoteVirtualFile())
            {
                _pendingSeq = seq;
            }
            else if (_pendingSeq == seq)
            {
                Reset();
            }
        }

        public bool ValidatePreWriteTarget(uint expectedSeq)
        {
            if (expectedSeq == 0 || !_isEnabled() || !_isBridgeEnabled() || _isCloudGuest()) return false;
            if (_getClipboardSeq() != expectedSeq) return false;
            string liveFg = _getCurrentForegroundProcess != null ? (_getCurrentForegroundProcess() ?? "") : "";
            return RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(liveFg);
        }

        private void ArmDwell(uint seq, string fgProc)
        {
            _dwellTargetProc = fgProc ?? "";
            _isDwelling = true;
            Interlocked.Increment(ref _dwellGen);
            if (_startDwellTimer != null) _startDwellTimer(_dwellMs);
        }

        private void StopDwellInternal()
        {
            _isDwelling = false;
            _dwellTargetProc = "";
            Interlocked.Increment(ref _dwellGen);
            if (_stopDwellTimer != null) _stopDwellTimer();
        }
    }

    public class TrayAppContext : ApplicationContext
    {
        private const int PptRetryDebounceMs = 5;
        private const int FastDebounceMs = 45;
        private const int WebViewDebounceMs = 100;
        private const int TsvGraceMs = 250;
        private const int RemoteVirtualFileDebounceMs = 120;
        private const int RemoteImagePrefetchDebounceMs = 50;
        private const int CtrlTabSettleMs = 25;
        private const int TabTitleWatchMs = 100;
        private const int ProjectionRetryDelayMs = 30;
        private const int MaxProjectionRetries = 2;
        private const int PptGhostImageHealWindowMs = 600;
        private const int SpeculativeStageTtlMs = 30000;

        private readonly AppSettings _settings;
        private TableRenderer _webViewRenderer;
        private readonly ClipboardListenerWindow _listener;
        private readonly ForegroundWindowWatcher _fgWatcher;
        private readonly ModifierKeyGuard _keyGuard;
        private readonly HotkeyManager _hotkeys;
        private readonly PinManager _pinManager;
        private readonly HashSet<OcrOverlayForm> _ocrWindows = new HashSet<OcrOverlayForm>();
        private int _silentOcrRequest;
        private bool _exiting;
        private readonly NotifyIcon _trayIcon;
        private readonly Icon _activeIcon, _pausedIcon;
        private readonly System.Windows.Forms.Timer _debounceTimer, _remoteVirtualFileDebounceTimer, _hostFileDwellTimer, _fileWriteRetryTimer, _remoteImagePrefetchDebounceTimer, _projectionRetryTimer, _ctrlTabCheckTimer, _tabTitleWatchTimer, _updateTimer;
        private readonly Control _uiMarshal;
        private UpdatePromptForm _activeUpdateDialog;
        private SettingsForm _activeSettingsForm;

        private ToolStripMenuItem _miStatus, _miCapture, _miPin, _miOcr, _miSilentOcr, _miTogglePins, _miPause;
        private ToolStripMenuItem _miChatPureLock, _miAutoUpdate, _miEngineNative, _miEngineWebView, _miBrowserOnly, _miSingleCell, _miNotify;
        private ToolStripMenuItem _miScale125, _miScale150, _miScale200;

        private uint _lastOwnSequence, _lastProcessedSequence;
        private long _tableGeneration;
        private bool _isProcessing, _isWritingOwnClipboard, _pendingRetry, _isCaptureActive, _trayMenuDarkTheme, _timersDisposed;
        private int _successCount, _pptBridgeCount, _remoteFileBridgeCount;
        private long _remoteVirtualFileGen, _lockedShadowGen, _remoteImagePrefetchGen;
        private uint _pendingRemoteVirtualFileSeq, _pendingRemoteImagePrefetchSeq, _lastPrefetchedRemoteDibSeq, _lastPrefetchedRemoteDibSeqAfter;
        private long _pendingRemoteVirtualFileGen, _pendingRemoteImagePrefetchGen;
        private int _remoteImagePrefetchInFlight;
        private bool _remoteImagePrefetchReschedulePending;
        private uint _readingFileSeq, _earlyFilePasteSeq, _guestWriteRetrySeq;
        private uint _weChatCopySeq;
        private IntPtr _weChatOwner;
        private uint _localDropSeq, _shadowFolderSeq;
        private IntPtr _localDropOwner;
        private string _shadowFolder;
        private uint _remotePptxSeq;
        private RemoteVirtualFileDescriptor _remotePptx;
        private ForegroundWindowInfo _earlyFilePasteTarget;
        private IntPtr _virtualFileOwner, _earlyFilePasteOwner;
        private uint _lastScheduledFileSeq;
        private uint _fileWarningSeq;
        private IntPtr _fileWarningOwner;
        private string _fileWarning;
        private Action _guestWriteRetryTick;
        private Action _guestWriteRetryAbort;
        private PptDecodedPacket _lastUnpackedPptPacket;
        private DateTime _lastUnpackedPptUtc = DateTime.MinValue;
        private long _speculativeFileGen, _speculativePromotedGen, _speculativeHostProbeGen, _stagedPendingDwellGen, _guestEarlyDirectGen, _guestEarlyDirectRevokedGen, _guestEarlyDirectPromotedGen, _stagedFileUtcTicks, _stagedFileTtlGen;
        private uint _speculativeFileSeq, _stagedFileSeq, _guestEarlyDirectSeq, _guestEarlyDirectRevokedSeq;
        private IntPtr _speculativeFileOwner, _stagedFileOwner, _guestEarlyDirectOwner, _guestEarlyDirectRevokedOwner;
        private bool _speculativeFileInFlight, _speculativeIsHost, _stagedFileIsHost, _speculativePromotedIsEarly, _guestEarlyDirectPromotedIsEarly, _guestWriteRetryIsEarly;
        private Action _guestWriteRetryEarlyRevoke;
        private RemoteVirtualFileDispatchResult _stagedFileDispatch;
        private DateTime _stagedFileArrivalUtc;
        private Stopwatch _stagedFileSw;
        private System.Threading.Timer _stagedFileTtlTimer;
        private int _stagedFileTtlMs = SpeculativeStageTtlMs;

        // Zero-storm, zero-echo paste-intent JIT table projection coordinator (SnapDeck v3.3.12)
        private readonly TableProjectionCoordinator _projection;
        private readonly LocalHostRemoteFileCoordinator _hostFileCoordinator;
        private readonly RemotePasteInput _remotePasteInput;
        private int _projectionRetryCount;
        private Action _projectionRetry;
        private IntPtr _watchedTabHwnd;
        private string _watchedTabTitle = "";
        private string _capturedFgProc = "", _capturedOwnerProc = "";
        private uint _capturedSourceSequence;
        private bool _hasCapturedSource;

        private bool HasProjectableTable { get { return _projection.HasProjectableTable; } }

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        public TrayAppContext(bool justUpdated = false)
        {
            Stopwatch startSw = Stopwatch.StartNew();
            _uiMarshal = new Control();
            IntPtr marshalHandle = _uiMarshal.Handle;
            _settings = AppSettings.Load();
            AppleTheme.ApplyAppearance(_settings.Appearance);
            _listener = new ClipboardListenerWindow();
            _fgWatcher = new ForegroundWindowWatcher();
            _projection = new TableProjectionCoordinator(
                delegate { return _listener.Handle; },
                delegate { return _settings; },
                delegate { return _isProcessing; },
                delegate { return _timersDisposed; },
                NativeClipboard.GetCurrentForegroundWindowInfo,
                delegate(Action a)
                {
                    if (!_timersDisposed && !_uiMarshal.IsDisposed && _uiMarshal.IsHandleCreated)
                        _uiMarshal.BeginInvoke((MethodInvoker)delegate { a(); });
                },
                delegate(bool w) { _isWritingOwnClipboard = w; },
                delegate(uint seq)
                {
                    _lastOwnSequence = _lastProcessedSequence = seq;
                    _projectionRetryCount = 0;
                    _projectionRetry = null;
                    if (!_timersDisposed) _projectionRetryTimer.Stop();
                },
                ScheduleProjectionBusyRetry,
                StopProjectionTimers,
                SyncTabTitleWatch,
                delegate(bool enabled) { _fgWatcher.SetMenuPopupWatchEnabled(enabled || WaitingForFilePaste); });
            _keyGuard = new ModifierKeyGuard(_listener.Handle) { Enabled = _settings.Enabled && _settings.ModifierKeyGuard };
            _remotePasteInput = new RemotePasteInput(_keyGuard, _projection);
            bool rawInputOk = _keyGuard.RegisterRawInputKeyboard(_listener.Handle);

            _hotkeys = new HotkeyManager(_listener.Handle);
            _hotkeys.HotkeyPressed += OnHotkeyPressed;

            _pinManager = new PinManager(delegate(Bitmap bmp)
            {
                if (!WriteStandaloneImageNoConflict(bmp)) throw new InvalidOperationException("Clipboard write failed");
            }, delegate(Bitmap bmp, Rectangle anchor) { LaunchOcrOverlayAsync(bmp, anchor); });

            FastGdiTableRenderer.PreWarm();
            PptClipboardBridge.PreWarm();
            PptClipboardBridge.CleanupStaleBridgeFiles();
            RemoteFilePasteBridge.CleanupStaleDropCacheBackground();

            _debounceTimer = MakeTimer(_settings.UseWebView2Engine ? WebViewDebounceMs : FastDebounceMs, OnDebounceTick);
            _remoteVirtualFileDebounceTimer = MakeTimer(RemoteVirtualFileDebounceMs, OnRemoteVirtualFileDebounceTick);
            _hostFileDwellTimer = MakeTimer(LocalHostRemoteFileCoordinator.DefaultDwellMs, OnHostFileDwellTick);
            _fileWriteRetryTimer = MakeTimer(40, OnFileWriteRetryTick);
            _remoteImagePrefetchDebounceTimer = MakeTimer(RemoteImagePrefetchDebounceMs, OnRemoteImagePrefetchDebounceTick);
            _projectionRetryTimer = MakeTimer(ProjectionRetryDelayMs, OnProjectionRetryTick);
            _ctrlTabCheckTimer = MakeTimer(CtrlTabSettleMs, OnCtrlTabSettleTick);
            _tabTitleWatchTimer = MakeTimer(TabTitleWatchMs, OnTabTitleWatchTick);
            _updateTimer = MakeTimer(2 * 60 * 60 * 1000, async delegate { if (_settings.AutoCheckUpdates) await CheckForUpdatesAsync(false); });
            if (_settings.AutoCheckUpdates) _updateTimer.Start();

            _hostFileCoordinator = new LocalHostRemoteFileCoordinator(
                delegate { return _settings.Enabled; },
                delegate { return _settings.PptBridgeEnabled; },
                RemoteFilePasteBridge.IsCloudPcGuestEnvironment,
                NativeClipboard.GetClipboardSequenceNumber,
                PptClipboardBridge.HasIncomingRemoteVirtualFile,
                NativeClipboard.GetCurrentForegroundProcessName,
                delegate(int ms) { if (!_timersDisposed) { _hostFileDwellTimer.Stop(); _hostFileDwellTimer.Interval = ms; _hostFileDwellTimer.Start(); } },
                delegate { if (!_timersDisposed) _hostFileDwellTimer.Stop(); },
                delegate { Interlocked.Increment(ref _remoteVirtualFileGen); },
                StartLocalHostOnDemandMaterialize,
                null,
                AppLogger.Log,
                LocalHostRemoteFileCoordinator.DefaultDwellMs,
                delegate(int ms) { if (!_timersDisposed) { _fileWriteRetryTimer.Stop(); _fileWriteRetryTimer.Interval = ms; _fileWriteRetryTimer.Start(); } },
                delegate { if (!_timersDisposed) _fileWriteRetryTimer.Stop(); },
                delegate(string skipReason, string noticeText)
                {
                    if (!string.IsNullOrEmpty(noticeText))
                    {
                        UpdateUiState(skipReason == "exceeds-100mb-limit" ? "跨机文件超100MB上限" : "跨机文件夹需贴到桌面");
                        AppleHudToast.ShowNear(noticeText, Cursor.Position);
                    }
                });

            _activeIcon = CreateTrayIcon(true);
            _pausedIcon = CreateTrayIcon(false);
            _trayIcon = new NotifyIcon { Icon = _settings.Enabled ? _activeIcon : _pausedIcon, ContextMenuStrip = BuildContextMenu(), Visible = true };
            _trayIcon.DoubleClick += delegate { ShowSettingsDialog(); };
            SubscribeToSettingsWarnings();

            _listener.ClipboardChanged += OnClipboardChanged;
            ConfigureFileLink();
            _listener.HotkeyReceived += delegate(int id) { _hotkeys.HandleHotkeyMessage(id, _listener.HotkeyData); };
            _listener.RawInputReceived += _keyGuard.ProcessRawInputMessage;
            _listener.InputDeviceChanged += _keyGuard.OnInputDeviceChanged;
            _fgWatcher.ForegroundTargetChanged += OnForegroundTargetChanged;
            _fgWatcher.MenuPopupStarted += OnMenuPopupStarted;
            _fgWatcher.MenuPopupEnded += _remotePasteInput.EndMenu;
            _keyGuard.ModifiersHealed += OnModifiersHealed;
            _keyGuard.PasteIntentDetected += OnPasteIntentDetected;

            _hotkeys.RefreshCurrentForeground();
            _hotkeys.ApplySettings(_settings);
            RefreshMenuShortcutTexts();

            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;

            UpdateUiState(_settings.Enabled ? "就绪" : "已暂停");
            AppLogger.Log(string.Format("SnapDeck {0} ready in {1}ms (capture={2}, table={3}, pptAndFileBridge={4}, cloudGuest={5}, cloudSession={6}, keyGuard={7}, rawInput={8}, remoteBypass={9}, ppocr={10}, nameChangeHook=False).",
                UpdateManager.FormatShortVersion(UpdateManager.GetCurrentVersion()), startSw.ElapsedMilliseconds,
                _settings.CaptureEnabled, _settings.TableAutoImageEnabled, _settings.PptBridgeEnabled,
                RemoteFilePasteBridge.IsCloudPcGuestEnvironment(), RemoteFilePasteBridge.IsCloudPcTransferSessionActive(),
                _settings.ModifierKeyGuard, rawInputOk, _settings.AutoBypassHotkeysInRemote, OcrPackManager.IsPackReady()));

            if (_settings.Enabled && _settings.ModifierKeyGuard) _keyGuard.AuditAndHealNow("startup");
            StartupClipboardSweepAsync();

            if (justUpdated)
            {
                string curVer = UpdateManager.FormatShortVersion(UpdateManager.GetCurrentVersion());
                UpdateUiState("已自动更新至 " + curVer);
                _trayIcon.ShowBalloonTip(2500, "SnapDeck 更新完成", "已无缝热更新至最新版本 " + curVer + "。", ToolTipIcon.Info);
            }
            else if (_settings.AutoCheckUpdates) StartupUpdateCheckAsync();
            // NOTE: WebView2 is strictly lazy on-demand (never started at boot -> 0 msedgewebview2.exe idle subprocesses!)
        }

        private static System.Windows.Forms.Timer MakeTimer(int intervalMs, EventHandler onTick)
        {
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer { Interval = intervalMs };
            t.Tick += onTick;
            return t;
        }

        private void OnHotkeyPressed(HotkeyAction action)
        {
            switch (action)
            {
                case HotkeyAction.Capture: StartCapture(CaptureLaunchMode.Standard); break;
                case HotkeyAction.Pin: _pinManager.PinFromClipboard(_listener.Handle); break;
                case HotkeyAction.TogglePins: _pinManager.ToggleAllVisibility(); break;
                case HotkeyAction.Ocr: StartCapture(CaptureLaunchMode.OcrSelect); break;
                case HotkeyAction.SilentOcr: StartCapture(CaptureLaunchMode.SilentOcr); break;
                case HotkeyAction.ManualTable: OnManualHotkey(); break;
            }
        }

        public void StartCapture(CaptureLaunchMode mode)
        {
            if (_isCaptureActive) return;
            _isCaptureActive = true;
            Rectangle pendingScrollRect = Rectangle.Empty;
            try
            {
                using (ScreenSnapshot snap = ScreenCaptureHelper.CaptureVirtualScreen())
                using (WindowDetector detector = new WindowDetector(snap.VirtualBounds))
                using (CaptureOverlayForm overlay = new CaptureOverlayForm(snap, detector, mode))
                {
                    overlay.ShowDialog();
                    CaptureResult res = overlay.Result;
                    if (res == null || res.Outcome == CaptureOutcomeKind.Cancelled) return;
                    using (res)
                    {
                        switch (res.Outcome)
                        {
                            case CaptureOutcomeKind.CopyToClipboard:
                                if (res.Image != null && CopyCaptureWithFeedback(res.Image))
                                    UpdateUiState(string.Format("已截图 {0}×{1}", res.Image.Width, res.Image.Height));
                                break;
                            case CaptureOutcomeKind.SavedToFile:
                                if (res.Image == null || CopyCaptureWithFeedback(res.Image, "截图已保存，复制失败"))
                                    UpdateUiState("截图已保存");
                                break;
                            case CaptureOutcomeKind.Pin:
                                if (res.Image != null) { CopyCaptureWithFeedback(res.Image); _pinManager.PinBitmap(res.Image, res.ScreenSelectionRect.Location); }
                                break;
                            case CaptureOutcomeKind.Ocr:
                                if (res.Image != null) LaunchOcrOverlayAsync((Bitmap)res.Image.Clone(), res.ScreenSelectionRect);
                                break;
                            case CaptureOutcomeKind.SilentOcr:
                                if (res.Image != null) RunSilentOcrAsync((Bitmap)res.Image.Clone(), Cursor.Position);
                                break;
                            case CaptureOutcomeKind.ScrollCapture:
                                pendingScrollRect = res.ScreenSelectionRect;
                                break;
                        }
                    }
                }
                if (!pendingScrollRect.IsEmpty) StartScrollCapture(pendingScrollRect);
            }
            catch (Exception ex)
            {
                AppLogger.Log("StartCapture error: " + ex);
                AppleHudToast.ShowNear("截图失败，请重试", Cursor.Position);
            }
            finally { _isCaptureActive = false; GC.Collect(0, GCCollectionMode.Optimized); }
        }

        private void StartScrollCapture(Rectangle screenRect)
        {
            if (screenRect.Width < 30 || screenRect.Height < 30) return;
            try
            {
                using (ScrollCaptureOverlay sc = new ScrollCaptureOverlay(screenRect))
                {
                    sc.TryCommitOutput = delegate(ScrollFinishAction action, Bitmap image)
                    {
                        if (action == ScrollFinishAction.CopyToClipboard)
                            return CopyCaptureWithFeedback(image, "复制失败，长图已保留，可重试或保存");
                        using (SaveFileDialog dialog = new SaveFileDialog
                        {
                            Title = "保存长截图 - SnapDeck", Filter = "PNG 图片 (*.png)|*.png",
                            FileName = string.Format("SnapDeck_Long_{0:yyyyMMdd_HHmmss}.png", DateTime.Now)
                        })
                        {
                            if (dialog.ShowDialog(sc) != DialogResult.OK) return false;
                            CaptureOverlayForm.SaveImageAtomically(dialog.FileName, delegate(Stream stream) { image.Save(stream, ImageFormat.Png); });
                            return true;
                        }
                    };
                    sc.ShowDialog();
                    ScrollCaptureOutcome outcome = sc.Outcome;
                    if (outcome == null || outcome.Action == ScrollFinishAction.Cancelled || outcome.Image == null)
                    {
                        if (outcome != null) outcome.Dispose();
                        return;
                    }
                    using (outcome)
                    {
                        if (outcome.Action == ScrollFinishAction.CopyToClipboard)
                        {
                            AppleHudToast.ShowNear(string.Format("已复制长图 {0}×{1}", outcome.Image.Width, outcome.Image.Height), Cursor.Position);
                            UpdateUiState(string.Format("长截图 {0}×{1}", outcome.Image.Width, outcome.Image.Height));
                        }
                        else if (outcome.Action == ScrollFinishAction.Pin)
                        {
                            CopyCaptureWithFeedback(outcome.Image);
                            _pinManager.PinBitmap(outcome.Image, null);
                        }
                        else if (outcome.Action == ScrollFinishAction.SavePng)
                        {
                            if (CopyCaptureWithFeedback(outcome.Image, "长图已保存，复制失败"))
                                AppleHudToast.ShowNear("长图已保存并复制", Cursor.Position);
                        }
                        else if (outcome.Action == ScrollFinishAction.Annotate)
                        {
                            bool pinReq;
                            using (Bitmap edited = CaptureOverlayForm.EditBitmapDialog(outcome.Image, true, out pinReq))
                            {
                                if (edited != null) { CopyCaptureWithFeedback(edited); if (pinReq) _pinManager.PinBitmap(edited, null); }
                            }
                        }
                        else if (outcome.Action == ScrollFinishAction.Ocr)
                        {
                            LaunchOcrOverlayAsync((Bitmap)outcome.Image.Clone(), screenRect);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("StartScrollCapture error: " + ex);
                AppleHudToast.ShowNear("长截图失败，请重试", Cursor.Position);
            }
        }

        private bool CopyCaptureWithFeedback(Bitmap image, string failure = "复制截图失败，请重试")
        {
            try { if (WriteStandaloneImageNoConflict(image, _settings.Enabled && _settings.PptBridgeEnabled &&
                RemoteFilePasteBridge.IsCloudPcGuestEnvironment())) return true; }
            catch (Exception ex) { AppLogger.Log("Copy capture failed: " + ex.Message); }
            if (!_timersDisposed)
            {
                AppleHudToast.ShowNear(failure, Cursor.Position);
                UpdateUiState(failure);
            }
            return false;
        }

        private async void LaunchOcrOverlayAsync(Bitmap imageOwned, Rectangle? anchorRect)
        {
            if (imageOwned == null) return;
            if (_timersDisposed) { imageOwned.Dispose(); return; }
            OcrOverlayForm form = null;
            CancellationTokenSource downloadCts = new CancellationTokenSource();
            try
            {
                form = new OcrOverlayForm(imageOwned, null, anchorRect, delegate(string text)
                {
                    if (!WritePlainTextNoConflict(text)) throw new InvalidOperationException("Clipboard write failed");
                });
                _ocrWindows.Add(form);
                OcrOverlayForm capturedForm = form;
                form.Disposed += delegate
                {
                    _ocrWindows.Remove(capturedForm);
                    if (downloadCts != null) downloadCts.Cancel();
                };
                form.Show();
                if (form.IsDisposed) return;
                form.Activate();

                if (!OcrPackManager.IsPackReady())
                {
                    await OcrPackManager.EnsurePackReadyAsync(delegate(OcrPackProgress progress)
                    {
                        if (capturedForm.IsDisposed || !capturedForm.IsHandleCreated) return;
                        try { capturedForm.BeginInvoke(new Action(delegate { if (!capturedForm.IsDisposed) capturedForm.ApplyDownloadProgress(progress); })); } catch { }
                    }, downloadCts.Token);
                }
                if (_timersDisposed || form.IsDisposed || downloadCts.IsCancellationRequested) return;

                OcrRecognitionResult ocr = await Task.Run(delegate { return NativeOcrEngine.Recognize(imageOwned); });
                if (!_timersDisposed && !form.IsDisposed)
                {
                    form.ApplyOcrResult(ocr);
                    if (ocr != null && ocr.Success && !string.IsNullOrWhiteSpace(ocr.FullText))
                        UpdateUiState(string.Format("识别文字 {0} 字", OcrOverlayForm.CountVisibleChars(ocr.FullText)));
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("LaunchOcrOverlayAsync error: " + ex.Message);
                if (_timersDisposed || (form != null && form.IsDisposed)) return;
                if (form == null || !form.Visible)
                {
                    if (form != null) form.Dispose();
                    AppleHudToast.ShowNear("无法打开识别窗口，请重试", Cursor.Position);
                }
                else form.ApplyOcrResult(new OcrRecognitionResult { ErrorMessage = "文字识别异常：" + ex.Message });
            }
            finally { downloadCts.Dispose(); downloadCts = null; imageOwned.Dispose(); }
        }

        private async void RunSilentOcrAsync(Bitmap imageOwned, Point hudPos)
        {
            if (imageOwned == null) return;
            int request = ++_silentOcrRequest;
            try
            {
                if (_timersDisposed) return;
                // A manual tray command is still allowed while paused. A later pause invalidates it.
                bool startedEnabled = _settings.Enabled;
                uint before = NativeClipboard.GetClipboardSequenceNumber();
                if (!OcrPackManager.IsPackReady()) { var _ = OcrPackManager.EnsurePackReadyAsync(null, CancellationToken.None); }
                OcrRecognitionResult ocr = await Task.Run(delegate { return NativeOcrEngine.Recognize(imageOwned); });
                if (_timersDisposed || request != _silentOcrRequest || _settings.Enabled != startedEnabled) return;
                if (ocr != null && ocr.MissingLanguagePack) { AppleHudToast.ShowNear("未安装 Windows OCR 语言包", hudPos); return; }
                if (ocr == null || !ocr.Success) { AppleHudToast.ShowNear("文字识别失败，请重试", hudPos); return; }
                if (string.IsNullOrWhiteSpace(ocr.FullText)) { AppleHudToast.ShowNear("未识别到文字", hudPos); return; }

                if (before == 0 || before != NativeClipboard.GetClipboardSequenceNumber())
                {
                    AppleHudToast.ShowNear("剪贴板已变化，未覆盖新内容", hudPos);
                    return;
                }
                if (!WritePlainTextNoConflict(ocr.FullText, before))
                {
                    AppleHudToast.ShowNear(before != NativeClipboard.GetClipboardSequenceNumber()
                        ? "剪贴板已变化，未覆盖新内容" : "复制失败，请重试", hudPos);
                    return;
                }
                int count = OcrOverlayForm.CountVisibleChars(ocr.FullText);
                AppleHudToast.ShowNear(ocr.UsedFallbackEngine ? string.Format("已复制 {0} 字（基础引擎）", count) : string.Format("已复制 {0} 字", count), hudPos);
                UpdateUiState(string.Format("静默识字 {0} 字", count));
            }
            catch (Exception ex)
            {
                AppLogger.Log("RunSilentOcrAsync error: " + ex.Message);
                if (!_timersDisposed && request == _silentOcrRequest) AppleHudToast.ShowNear("文字识别失败", hudPos);
            }
            finally { imageOwned.Dispose(); }
        }

        private bool WriteStandaloneImageNoConflict(Bitmap bmp, bool transfer = false)
        {
            if (bmp == null || _timersDisposed) return false;
            _isWritingOwnClipboard = true;
            try
            {
                uint seq;
                if (!NativeClipboard.WriteStandaloneImageClipboard(_listener.Handle, bmp, out seq, transfer)) return false;
                _lastOwnSequence = _lastProcessedSequence = seq;
                CancelAllPendingClipboardWork();
                return true;
            }
            finally { _isWritingOwnClipboard = false; }
        }

        private bool WritePlainTextNoConflict(string text, uint expectedSequence = 0)
        {
            if (_timersDisposed) return false;
            _isWritingOwnClipboard = true;
            try
            {
                uint seq;
                if (!NativeClipboard.WritePlainTextClipboard(_listener.Handle, text, out seq, expectedSequence)) return false;
                _lastOwnSequence = _lastProcessedSequence = seq;
                CancelAllPendingClipboardWork();
                return true;
            }
            finally { _isWritingOwnClipboard = false; }
        }

        private void CancelAllPendingClipboardWork()
        {
            _fileWarning = null;
            CancelPendingRemoteVirtualFileDispatch();
            CancelPendingLockedFileShadow();
            CancelPendingRemoteImagePrefetch();
            ClearActiveTableCache();
        }

        private void SubscribeToSettingsWarnings()
        {
            _settings.SaveFailed += OnSettingsSaveFailed;
            _settings.ReadRecovered += OnSettingsReadRecovered;
            if (_settings.MigrationSaveFailed) ShowSettingsWarning("旧版设置已载入，但升级结果未能保存。请检查设置文件权限或占用情况。");
            else if (_settings.LoadFailed) ShowSettingsWarning("无法读取设置，已临时使用默认值。保存前将重试读取并保留原设置。");
        }

        private void OnSettingsReadRecovered()
        {
            if (_timersDisposed || _exiting || _trayIcon == null) return;
            AppleTheme.ApplyAppearance(_settings.Appearance);
            _miChatPureLock.Checked = _settings.ChatPureImageLock;
            _miBrowserOnly.Checked = _settings.BrowserOnly;
            _miSingleCell.Checked = _settings.IncludeSingleCell;
            _miNotify.Checked = _settings.ShowNotification;
            _miAutoUpdate.Checked = _settings.AutoCheckUpdates;
            _updateTimer.Enabled = _settings.AutoCheckUpdates;
            _debounceTimer.Interval = _settings.UseWebView2Engine ? WebViewDebounceMs : FastDebounceMs;
            RefreshEngineChecks();
            RefreshScaleChecks();
            ApplyRuntimeSettings();
            ShowSettingsWarning("已恢复原设置并保存本次更改。如工作台已打开，请重新打开查看。");
        }

        private void OnSettingsSaveFailed() { ShowSettingsWarning("设置未保存，本次更改仅在本次运行中生效"); }

        private void ShowSettingsWarning(string message)
        {
            if (_timersDisposed) return;
            try { _trayIcon.ShowBalloonTip(3000, "SnapDeck 设置", message, ToolTipIcon.Warning); }
            catch (Exception ex) { AppLogger.Log("Settings notification failed: " + ex.Message); }
        }

        public void ShowSettingsDialog()
        {
            if (_activeSettingsForm != null && !_activeSettingsForm.IsDisposed) { _activeSettingsForm.BringToFront(); _activeSettingsForm.Activate(); return; }
            _activeSettingsForm = new SettingsForm(_settings, _hotkeys, ApplyRuntimeSettings,
                async delegate { await CheckForUpdatesAsync(true); }, null, ManageWire, GetWorkbenchWireLabel);
            _activeSettingsForm.FormClosed += delegate { _activeSettingsForm = null; };
            _activeSettingsForm.Show();
            _activeSettingsForm.BringToFront();
            _activeSettingsForm.Activate();
        }

        private string GetWorkbenchWireLabel()
        {
            if (_wire != null) return _wire.Online ? "已连接" : "等待连接";
            return _paired ? "管理配对" : "配对电脑";
        }

        internal static bool StopTableDebounceOnPause(bool enabled, System.Windows.Forms.Timer debounceTimer, bool timersDisposed, ref bool hasCapturedSource, ref bool pendingRetry)
        {
            if (enabled) return false;
            if (!timersDisposed && debounceTimer != null) debounceTimer.Stop();
            hasCapturedSource = false;
            pendingRetry = false;
            return true;
        }

        private void ApplyTableSettings()
        {
            StopTableDebounceOnPause(_settings.Enabled, _debounceTimer, _timersDisposed, ref _hasCapturedSource, ref _pendingRetry);
            if (!_settings.Enabled || !_settings.TableAutoImageEnabled || !_settings.AutoMode)
            {
                ++_tableGeneration; // Pause then resume must not revive a pending fallback.
                ClearActiveTableCache();
            }
        }

        WirePeer _wire;
        bool _paired, _provisioned, _wireEarlyPasteNotified;
        uint _wirePrevious, _wireExpected, _wireOffered;

        private static bool IsRemoteTransportFileClipboard(string ownerProc, bool hasVirtualFile)
        {
            if (Win32Native.CountClipboardFormats() == 0 &&
                (string.IsNullOrEmpty(ownerProc) || NativeClipboard.IsRemoteClipboardOwner(ownerProc)))
                return true;
            return NativeClipboard.IsRemoteDesktopClipboardOwner(ownerProc) &&
                (hasVirtualFile || NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_HDROP));
        }

        private void ConfigureFileLink()
        {
            bool active=!_timersDisposed && _settings.Enabled && _settings.PptBridgeEnabled;
            _provisioned=File.Exists(Path.Combine(AppSettings.DataDir,WireIdentity.OwnerName));
            _paired=File.Exists(Path.Combine(AppSettings.DataDir,WireIdentity.PairName));
            if (!active || !_paired) StopWire();
            // No redirected volume discovery, markers or VDI file reads in paired mode.
            MappedFileTransfer.Configure(active && !_paired && !_provisioned,
                RemoteFilePasteBridge.IsCloudPcGuestEnvironment(), AppSettings.DataDir);
            if (!active || !_paired || _wire!=null) return;
            try
            {
                var peer=new WirePeer(WireIdentity.Restore(),null,BeginWireDelivery,PublishWireDelivery);
                // Clipboard contents from before pairing, resume or startup are
                // not a new request to transmit a file.
                _wireOffered=NativeClipboard.GetClipboardSequenceNumber();
                _wire=peer;
                RemoteFilePasteBridge.IndependentFiles=true;
                Task.Run(new Func<Task>(peer.Run));
            }
            catch (Exception ex) { AppLogger.Log("WIRE credentials unavailable "+ex.GetType().Name); }
        }

        void StopWire()
        {
            var peer=_wire;
            _wire=null;
            _wireEarlyPasteNotified=false;
            RemoteFilePasteBridge.IndependentFiles=false;
            _wireExpected=_wirePrevious=_wireOffered=0;
            if (peer!=null) peer.Dispose();
        }

        void ManageWire()
        {
            if (_paired)
            {
                string detail = _wire == null ? "已暂停或配对信息不可用" :
                    (!string.IsNullOrEmpty(_wire.LastTransferMetric) ? (_wire.Status + "（最近传输：" + _wire.LastTransferMetric + "）") : _wire.Status);
                if (MessageBox.Show("当前状态　"+detail+"\n\n解除后，这台电脑将停止独立文件传输。重新连接需要新邀请。\n\n现在解除配对吗？",
                    "SnapDeck · 独立文件传输",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
                try { File.Delete(Path.Combine(AppSettings.DataDir,WireIdentity.PairName)); }
                catch { MessageBox.Show("无法移除配对信息，请检查配置目录权限。","SnapDeck");return; }
            }
            else
            {
                if (!_settings.Enabled || !_settings.PptBridgeEnabled)
                {
                    MessageBox.Show("请先恢复运行，并在工作台开启跨机直通。","SnapDeck");return;
                }
                using (var form=new WirePairForm(_provisioned))
                    if (form.ShowDialog()!=DialogResult.OK) return;
            }
            CancelPendingRemoteVirtualFileDispatch();
            CancelPendingLockedFileShadow();
            ConfigureFileLink();
            if (_activeSettingsForm != null && !_activeSettingsForm.IsDisposed) _activeSettingsForm.RefreshStatus();
            UpdateUiState(_paired?"独立文件传输已配对":"已解除配对");
        }

        Task<bool> OnWireUi(Func<Task<bool>> work)
        {
            var result=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                _uiMarshal.BeginInvoke((MethodInvoker)async delegate {
                    try { result.TrySetResult(!_timersDisposed && _wire!=null && await work()); }
                    catch (Exception ex) { AppLogger.Log("WIRE clipboard "+ex.GetType().Name);result.TrySetResult(false); }
                });
            }
            catch (InvalidOperationException) { result.TrySetResult(false); }
            return result.Task;
        }

        Task BeginWireDelivery()
        {
            return OnWireUi(delegate {
                _wireEarlyPasteNotified = false;
                // Retire only our own previous delivery. Never empty an unrelated copy.
                if (_wirePrevious!=0 && NativeClipboard.GetOwnedSequence(_listener.Handle)==_wirePrevious &&
                    Win32Native.OpenClipboardRetry(_listener.Handle,4,8))
                {
                    _isWritingOwnClipboard=true;
                    try
                    {
                        if (NativeClipboard.GetOwnedSequence(_listener.Handle)==_wirePrevious && Win32Native.EmptyClipboard())
                            _lastProcessedSequence=_lastOwnSequence=NativeClipboard.GetOwnedSequence(_listener.Handle);
                    }
                    finally { Win32Native.CloseClipboard();_isWritingOwnClipboard=false; }
                }
                _wireExpected=NativeClipboard.GetClipboardSequenceNumber();
                UpdateUiState("正在接收文件");
                return Task.FromResult(true);
            });
        }

        Task<bool> PublishWireDelivery(RemoteFileMaterializeResult files,Func<bool> stale)
        {
            return OnWireUi(async delegate {
                uint expected=NativeClipboard.GetClipboardSequenceNumber();
                string liveOwner = NativeClipboard.GetClipboardOwnerProcessName();
                if (stale() || expected==0 || (expected!=_wireExpected &&
                    !(NativeClipboard.IsRemoteDesktopClipboardOwner(liveOwner) &&
                    (PptClipboardBridge.HasIncomingRemoteVirtualFile() ||
                     NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_HDROP))))) return false;
                CancelPendingRemoteVirtualFileDispatch();
                CancelPendingRemoteImagePrefetch();
                Func<bool> current=()=>!stale() && !_timersDisposed && _wire!=null && _settings.Enabled &&
                    _settings.PptBridgeEnabled && NativeClipboard.GetClipboardSequenceNumber()==expected;
                if (!await PublishLocalFilesAsync(files.LocalFilePaths,expected,current)) return false;
                _wirePrevious=_shadowFolderSeq=_lastOwnSequence;
                _shadowFolder=files.BatchDir;
                _remoteFileBridgeCount++;
                RemoteFilePasteBridge.RecordMaterializedRemoteFiles(files.Descriptors,files.ActualFileSizes,files.ActualFileSha256s);
                UpdateUiState(RemoteFilePasteBridge.FormatTrayStatusText(files.LocalFilePaths,files.TotalBytes,files.ElapsedMs));
                if (_wireEarlyPasteNotified)
                {
                    _wireEarlyPasteNotified = false;
                    AppleHudToast.ShowNear(RemoteFilePasteBridge.FormatReadyToastText(files.LocalFilePaths, files.TotalBytes) + "，请再按 Ctrl+V", Cursor.Position);
                }
                RemoteFilePasteBridge.CleanupStaleDropCacheBackground();
                return true;
            });
        }

        private void ApplyRuntimeSettings()
        {
            ConfigureFileLink();
            if (!_settings.Enabled) ++_silentOcrRequest;
            _keyGuard.Enabled = _settings.Enabled && _settings.ModifierKeyGuard;
            _hotkeys.ApplySettings(_settings);
            _hotkeys.RefreshCurrentForeground();
            _trayIcon.Icon = _settings.Enabled ? _activeIcon : _pausedIcon;
            _miPause.Checked = !_settings.Enabled;
            if (_activeSettingsForm != null && !_activeSettingsForm.IsDisposed) _activeSettingsForm.RefreshStatus();
            RefreshMenuShortcutTexts();
            ApplyTableSettings();
            if (!_settings.Enabled || !_settings.PptBridgeEnabled)
            {
                CancelPendingRemoteVirtualFileDispatch();
                CancelPendingLockedFileShadow();
                CancelPendingRemoteImagePrefetch();
            }
            UpdateUiState(_settings.Enabled ? "就绪" : "已暂停");
        }

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs args)
        {
            // The system broadcast may arrive on the SystemEvents thread. Resolve
            // the preference after dispatch so a queued event cannot override a user choice.
            try
            {
                _uiMarshal.BeginInvoke((Action)delegate
                {
                    if (!_exiting && !_timersDisposed && _settings.Appearance == AppearanceMode.SystemDefault)
                        AppleTheme.RefreshSystemAppearance(AppleTheme.IsSystemDarkMode());
                });
            }
            catch (InvalidOperationException) { } // Handle already destroyed on exit.
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionUnlock || e.Reason == SessionSwitchReason.RemoteConnect)
                HealAfterSystemResume("session:" + e.Reason);
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume) HealAfterSystemResume("power-resume");
        }

        private void OnNetworkAddressChanged(object sender, EventArgs e)
        {
            var peer = _wire;
            if (!_exiting && !_timersDisposed && peer != null) peer.ReconnectNow();
        }

        private void HealAfterSystemResume(string reason)
        {
            if (_timersDisposed || _exiting) return;
            if (_uiMarshal.InvokeRequired)
            {
                try { _uiMarshal.BeginInvoke((Action)delegate { HealAfterSystemResume(reason); }); }
                catch (InvalidOperationException) { }
                return;
            }
            ++_silentOcrRequest;
            _listener.ReattachListener();
            _fgWatcher.EnsureHookAlive();
            _keyGuard.OnSessionOrPowerEvent(reason);
            _hotkeys.RefreshCurrentForeground();
            _hotkeys.ReattachAll();
            if (_wire != null) _wire.ReconnectNow();
            AppLogger.Log("Self-healed listeners, hotkeys & key guard after " + reason);
        }

        private async void StartupUpdateCheckAsync()
        {
            try { await Task.Delay(8000); if (!_timersDisposed && _settings.AutoCheckUpdates) await CheckForUpdatesAsync(false); }
            catch (Exception ex) { AppLogger.Log("Startup update check warning: " + ex.Message); }
        }

        private async Task CheckForUpdatesAsync(bool manualTrigger)
        {
            if (_activeUpdateDialog != null && !_activeUpdateDialog.IsDisposed)
            {
                if (manualTrigger) { _activeUpdateDialog.BringToFront(); _activeUpdateDialog.Activate(); }
                return;
            }
            if (manualTrigger) UpdateUiState("正在检查新版本…");

            UpdateCheckResult res = await UpdateManager.CheckForUpdateAsync();
            if (_timersDisposed) return;
            if (!res.Success)
            {
                AppLogger.Log("Update check failed: " + res.Error);
                if (manualTrigger)
                {
                    UpdateUiState("检查更新失败");
                    _trayIcon.ShowBalloonTip(2500, "SnapDeck 检查更新失败", "暂无法连接更新服务器：" + res.Error, ToolTipIcon.Warning);
                }
                return;
            }
            if (!res.HasUpdate)
            {
                string curStr = UpdateManager.FormatShortVersion(res.CurrentVersion);
                if (manualTrigger)
                {
                    UpdateUiState("已是最新版本 " + curStr);
                    _trayIcon.ShowBalloonTip(2000, "SnapDeck 已是最新", "当前运行版本 " + curStr + " 已是最新版本。", ToolTipIcon.Info);
                }
                return;
            }
            if (!manualTrigger && !string.IsNullOrEmpty(_settings.SkippedUpdateVersion) &&
                string.Equals(_settings.SkippedUpdateVersion, res.Manifest.version, StringComparison.OrdinalIgnoreCase))
                return;

            AppLogger.Log(string.Format("New signed update found: {0} -> {1}", res.CurrentVersion, res.RemoteVersion));
            ShowUpdatePromptDialog(res);
        }

        private void ShowUpdatePromptDialog(UpdateCheckResult res)
        {
            if (_activeUpdateDialog != null && !_activeUpdateDialog.IsDisposed) { _activeUpdateDialog.BringToFront(); _activeUpdateDialog.Activate(); return; }
            Icon dlgIcon = null;
            try { dlgIcon = (Icon)_activeIcon.Clone(); } catch { }
            _activeUpdateDialog = new UpdatePromptForm(res.Manifest, res.CurrentVersion, res.RemoteVersion, dlgIcon,
                delegate(string skippedVer) { _settings.SkippedUpdateVersion = skippedVer ?? ""; _settings.Save(); }, ExitApp);
            _activeUpdateDialog.FormClosed += delegate { if (dlgIcon != null) { try { dlgIcon.Dispose(); } catch { } } _activeUpdateDialog = null; };
            _activeUpdateDialog.Show();
            _activeUpdateDialog.BringToFront();
            _activeUpdateDialog.Activate();
        }

        private async void StartupClipboardSweepAsync()
        {
            try
            {
                await Task.Delay(25);
                try { SHChangeNotify(0x08000000, 0x0000, IntPtr.Zero, IntPtr.Zero); } catch { }
                if (_settings.Enabled && (_settings.TableAutoImageEnabled || _settings.PptBridgeEnabled))
                    await ProcessClipboardAsync(false, true);
            }
            catch (Exception ex) { AppLogger.Log("Startup sweep warning: " + ex.Message); }
        }

        private async Task<TableRenderer> EnsureWebView2ReadyOnDemandAsync()
        {
            try
            {
                Program.EnsureNativeWebView2Loader();
                if (_webViewRenderer == null) _webViewRenderer = new TableRenderer();
                await _webViewRenderer.EnsureInitializedAsync();
                return _webViewRenderer.IsReady ? _webViewRenderer : null;
            }
            catch (Exception ex)
            {
                AppLogger.Log("WebView2 lazy init unavailable (staying on instant native engine): " + ex.Message);
                return null;
            }
        }

        private ContextMenuStrip BuildContextMenu()
        {
            _trayMenuDarkTheme = AppleTheme.IsDarkMode();
            ContextMenuStrip menu = new ContextMenuStrip { Renderer = new AppleMenuRenderer(ApplePalette.Create(_trayMenuDarkTheme)), Font = AppleTheme.CreateFont(10f, FontStyle.Regular), ShowImageMargin = true };
            menu.Opening += delegate
            {
                bool nowDark = AppleTheme.IsDarkMode();
                if (nowDark != _trayMenuDarkTheme) { _trayMenuDarkTheme = nowDark; menu.Renderer = new AppleMenuRenderer(ApplePalette.Create(nowDark)); }
            };

            _miStatus = new ToolStripMenuItem("SnapDeck " + UpdateManager.FormatShortVersion(UpdateManager.GetCurrentVersion()) + " · 就绪") { Enabled = false };
            _miCapture = new ToolStripMenuItem("区域截图", null, delegate { StartCapture(CaptureLaunchMode.Standard); });
            _miPin = new ToolStripMenuItem("悬浮贴图", null, delegate { _pinManager.PinFromClipboard(_listener.Handle); });
            _miOcr = new ToolStripMenuItem("识别文字 OCR", null, delegate { StartCapture(CaptureLaunchMode.OcrSelect); });
            _miSilentOcr = new ToolStripMenuItem("静默快识 OCR", null, delegate { StartCapture(CaptureLaunchMode.SilentOcr); });
            _miTogglePins = new ToolStripMenuItem("显隐全部贴图", null, delegate { _pinManager.ToggleAllVisibility(); });
            _miCapture.Tag = VectorIcon.Rect;
            _miPin.Tag = VectorIcon.Pin;
            _miOcr.Tag = VectorIcon.Ocr;
            _miChatPureLock = MakeCheckItem("聊天与 AI 对话窗口纯图锁定", _settings.ChatPureImageLock, delegate(bool c)
            {
                _settings.ChatPureImageLock = c; _settings.Save();
                if (!c)
                {
                    if (!WaitingForFilePaste) _remotePasteInput.Cancel();
                    _projection.ClearRemotePasteIntent();
                    _fgWatcher.SetMenuPopupWatchEnabled(WaitingForFilePaste);
                    ForceRestoreFullLossless("toggle-off");
                }
                else if (HasProjectableTable) { _fgWatcher.SetMenuPopupWatchEnabled(true); }
            });
            _miEngineNative = new ToolStripMenuItem("极速原生引擎（推荐）", null, delegate { SetEngine(false); });
            _miEngineWebView = new ToolStripMenuItem("浏览器内核（WebView2）", null, delegate { SetEngine(true); });
            _miScale125 = new ToolStripMenuItem("标准 (1.25x)", null, delegate { SetScale(1.25); });
            _miScale150 = new ToolStripMenuItem("高清 (1.5x 推荐)", null, delegate { SetScale(1.5); });
            _miScale200 = new ToolStripMenuItem("超清 (2.0x)", null, delegate { SetScale(2.0); });
            _miBrowserOnly = MakeCheckItem("仅限常见浏览器白名单", _settings.BrowserOnly, delegate(bool c) { _settings.BrowserOnly = c; _settings.Save(); });
            _miSingleCell = MakeCheckItem("复制单个单元格也转图", _settings.IncludeSingleCell, delegate(bool c) { _settings.IncludeSingleCell = c; _settings.Save(); });
            _miNotify = MakeCheckItem("补图完成气泡提醒", _settings.ShowNotification, delegate(bool c) { _settings.ShowNotification = c; _settings.Save(); });
            _miAutoUpdate = MakeCheckItem("自动检查更新", _settings.AutoCheckUpdates, delegate(bool c)
            {
                _settings.AutoCheckUpdates = c; _settings.Save();
                if (c) _updateTimer.Start(); else _updateTimer.Stop();
            });
            _miPause = new ToolStripMenuItem("暂停运行", null, delegate { _settings.Enabled = !_settings.Enabled; _settings.Save(); ApplyRuntimeSettings(); }) { Checked = !_settings.Enabled };

            ToolStripMenuItem miEngine = new ToolStripMenuItem("表格渲染引擎");
            miEngine.DropDownItems.AddRange(new ToolStripItem[] { _miEngineNative, _miEngineWebView });
            ToolStripMenuItem miScale = new ToolStripMenuItem("表格清晰度倍率");
            miScale.DropDownItems.AddRange(new ToolStripItem[] { _miScale125, _miScale150, _miScale200 });
            ToolStripMenuItem miManual = new ToolStripMenuItem("手动补图当前剪贴板表格", null, delegate { OnManualHotkey(); }) { ShortcutKeyDisplayString = "Ctrl+Alt+C" };

            ToolStripMenuItem miMore = new ToolStripMenuItem("更多");
            miMore.DropDownItems.AddRange(new ToolStripItem[]
            {
                _miSilentOcr, _miTogglePins, new ToolStripSeparator(),
                miManual, _miChatPureLock, miEngine, miScale, _miBrowserOnly, _miSingleCell, _miNotify,
                new ToolStripSeparator(),
                new ToolStripMenuItem("立即复位全部修饰键（解除卡键）", null, delegate
                {
                    string[] healed = _keyGuard.AuditAndHealNow("manual-menu", null, true);
                    UpdateUiState(healed != null && healed.Length > 0 ? ("已解除卡键：" + string.Join("+", healed)) : "修饰键正常");
                }),
                _miAutoUpdate,
                new ToolStripMenuItem("打开日志与配置目录", null, delegate { try { Process.Start("explorer.exe", AppSettings.DataDir); } catch { } })
            });

            var revealCopy = new ToolStripMenuItem("打开本次文件副本所在文件夹", null, delegate {
                string folder = CurrentShadowFolder();
                if (folder == null) return;
                try { Process.Start("explorer.exe", "\"" + folder + "\""); }
                catch { UpdateUiState("无法打开副本文件夹"); }
            });
            var receivePptx = new ToolStripMenuItem("校验接收 PPTX", null, delegate { ReceiveVerifiedPptxAsync(); });
            var independent=new ToolStripMenuItem("独立文件传输",null,delegate { ManageWire(); });
            menu.Opening += delegate {
                string wireText;
                if (_wire != null)
                {
                    wireText = !string.IsNullOrEmpty(_wire.LastTransferMetric) &&
                        (_wire.Status == "已连接" || _wire.Status == "对方已接收" || _wire.Status.StartsWith("已接收 "))
                        ? (_wire.Status + "（" + _wire.LastTransferMetric + "）")
                        : _wire.Status;
                }
                else wireText = _paired ? "管理配对" : "配对电脑…";
                independent.Text = "独立文件传输  ·  " + wireText;
                revealCopy.Visible = CurrentShadowFolder() != null;
                receivePptx.Visible = CanReceivePptx();
            };
            menu.Items.AddRange(new ToolStripItem[]
            {
                _miStatus, new ToolStripSeparator(),
                independent, revealCopy, receivePptx,
                _miCapture, _miPin, _miOcr, new ToolStripSeparator(),
                new ToolStripMenuItem("打开工作台…", null, delegate { ShowSettingsDialog(); }) { Tag = VectorIcon.Settings }, miMore,
                new ToolStripSeparator(), _miPause,
                new ToolStripMenuItem("检查更新", null, async delegate { await CheckForUpdatesAsync(true); }) { Tag = VectorIcon.Refresh },
                new ToolStripMenuItem("退出", null, delegate { ExitApp(); })
            });

            AppleMenuRenderer.SpaceItems(menu.Items, AppleTheme.GetDpiScale(menu));
            RefreshEngineChecks();
            RefreshScaleChecks();
            return menu;
        }

        private static ToolStripMenuItem MakeCheckItem(string text, bool initial, Action<bool> onChanged)
        {
            ToolStripMenuItem mi = new ToolStripMenuItem(text) { Checked = initial };
            mi.Click += delegate { mi.Checked = !mi.Checked; onChanged(mi.Checked); };
            return mi;
        }

        private void RefreshMenuShortcutTexts()
        {
            if (_miCapture != null) _miCapture.ShortcutKeyDisplayString = _settings.HotkeyCapture ?? "";
            if (_miPin != null) _miPin.ShortcutKeyDisplayString = _settings.HotkeyPin ?? "";
            if (_miOcr != null) _miOcr.ShortcutKeyDisplayString = _settings.HotkeyOcr ?? "";
            if (_miSilentOcr != null) _miSilentOcr.ShortcutKeyDisplayString = _settings.HotkeySilentOcr ?? "";
            if (_miTogglePins != null) _miTogglePins.ShortcutKeyDisplayString = _settings.HotkeyTogglePins ?? "";
        }

        private void SetEngine(bool useWebView2)
        {
            _settings.UseWebView2Engine = useWebView2; _settings.Save();
            _debounceTimer.Interval = useWebView2 ? WebViewDebounceMs : FastDebounceMs;
            RefreshEngineChecks();
            if (!useWebView2 && _webViewRenderer != null) _webViewRenderer.UnloadIdleNow();
        }

        private void RefreshEngineChecks() { _miEngineNative.Checked = !_settings.UseWebView2Engine; _miEngineWebView.Checked = _settings.UseWebView2Engine; }
        private void SetScale(double scale) { _settings.RenderScale = scale; _settings.Save(); RefreshScaleChecks(); }
        private void RefreshScaleChecks()
        {
            _miScale125.Checked = Math.Abs(_settings.RenderScale - 1.25) < 0.05;
            _miScale150.Checked = Math.Abs(_settings.RenderScale - 1.5) < 0.05;
            _miScale200.Checked = Math.Abs(_settings.RenderScale - 2.0) < 0.05;
        }

        private void UpdateUiState(string statusText)
        {
            _miStatus.Text = string.Format("SnapDeck {0} · {1}", UpdateManager.FormatShortVersion(UpdateManager.GetCurrentVersion()), statusText);
            string tip = "SnapDeck - " + statusText;
            _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        private void OnModifiersHealed(ModifierHealEvent ev)
        {
            if (ev == null || ev.HealedKeys == null || ev.HealedKeys.Length == 0) return;
            string keysStr = string.Join("+", ev.HealedKeys);
            AppLogger.Log(string.Format("HEALED [MODIFIER-UNSTICK] keys=[{0}] trigger={1} {2}us total={3}", keysStr, ev.Trigger, ev.ElapsedMicroseconds, _keyGuard.TotalHealCount));
            UpdateUiState(string.Format("已自动解卡 {0}（累计{1}次）", keysStr, _keyGuard.TotalHealCount));
        }

        // =========================================================================================
        // ZERO-STORM, ZERO-ECHO PASTE-INTENT JIT PROJECTION ENGINE (SnapDeck v3.3.12)
        // =========================================================================================

        private void ClearActiveTableCache()
        {
            _projection.Clear();
        }

        private void StopProjectionTimers()
        {
            _remotePasteInput.Cancel();
            _projectionRetryCount = 0;
            _projectionRetry = null;
            if (!_timersDisposed)
            {
                _projectionRetryTimer.Stop();
                _ctrlTabCheckTimer.Stop();
                _tabTitleWatchTimer.Stop();
            }
            _watchedTabHwnd = IntPtr.Zero;
            _watchedTabTitle = "";
        }

        private void SyncTabTitleWatch(ForegroundWindowInfo info)
        {
            if (_timersDisposed) return;
            if (!HasProjectableTable || !_settings.Enabled || !_settings.ChatPureImageLock ||
                info.Hwnd == IntPtr.Zero || !NativeClipboard.IsTitleSensitiveTargetProcess(info.ProcessName))
            {
                _tabTitleWatchTimer.Stop();
                _watchedTabHwnd = IntPtr.Zero;
                return;
            }
            _watchedTabHwnd = info.Hwnd;
            _watchedTabTitle = info.WindowTitle ?? "";
            if (!_tabTitleWatchTimer.Enabled) _tabTitleWatchTimer.Start();
        }

        private void OnTabTitleWatchTick(object sender, EventArgs e)
        {
            if (!HasProjectableTable || !_settings.Enabled || !_settings.ChatPureImageLock || _isProcessing || _watchedTabHwnd == IntPtr.Zero)
            {
                if (!_timersDisposed) _tabTitleWatchTimer.Stop();
                return;
            }
            IntPtr fg = Win32Native.GetForegroundWindow();
            if (fg != _watchedTabHwnd)
            {
                if (!_timersDisposed) _tabTitleWatchTimer.Stop();
                return;
            }
            string curTitle = NativeClipboard.GetWindowTitleSafe(fg);
            if (string.Equals(curTitle, _watchedTabTitle, StringComparison.Ordinal)) return;
            _remotePasteInput.Cancel();
            _watchedTabTitle = curTitle;
            _projection.EnsureProjectedForTargetInfo(NativeClipboard.GetForegroundWindowInfo(fg, true), ProjectionTrigger.TabSwitch);
        }

        private void ForceRestoreFullLossless(string trigger)
        {
            _projection.ForceRestoreFullLossless(trigger);
        }

        private void ScheduleProjectionBusyRetry(Action retry)
        {
            if (!_timersDisposed && _projectionRetryCount < MaxProjectionRetries)
            {
                _projectionRetryCount++;
                _projectionRetry = retry;
                _projectionRetryTimer.Stop();
                _projectionRetryTimer.Interval = ProjectionRetryDelayMs;
                _projectionRetryTimer.Start();
            }
            else
            {
                _projectionRetryCount = 0;
                _projectionRetry = null;
                _projection.ClearRemotePasteIntent();
            }
        }

        private void OnProjectionRetryTick(object sender, EventArgs e)
        {
            if (!_timersDisposed) _projectionRetryTimer.Stop();
            Action retry = _projectionRetry;
            _projectionRetry = null;
            var previousPrewarm = _projection.PrewarmTask;
            if (!_timersDisposed && retry != null && HasProjectableTable && _settings.Enabled && _settings.ChatPureImageLock && !_isProcessing)
                retry();
            // A read-only retry can still schedule its next attempt from the STA completion callback.
            if (_projectionRetry == null && _projection.PrewarmTask == previousPrewarm) _projectionRetryCount = 0;
        }

        private void OnCtrlTabSettleTick(object sender, EventArgs e)
        {
            if (!_timersDisposed) _ctrlTabCheckTimer.Stop();
            if (!HasProjectableTable || !_settings.Enabled || !_settings.ChatPureImageLock || _isProcessing) return;
            if (_keyGuard.IsCtrlDown) _projection.EnsureProjectedForCurrentTarget(ProjectionTrigger.CtrlTabSettled);
        }

        private void OnPasteIntentDetected(PasteIntentKind kind)
        {
            // WM_INPUT may describe the same key already handled before delivery.
            if (kind == PasteIntentKind.PasteChord && _remotePasteInput != null && _remotePasteInput.ConsumeObservedChord()) return;
            if (kind == PasteIntentKind.PrefetchCancelled)
            {
                // Revoke early-publish eligibility without discarding cached copy for the same valid source.
                RevokeSpeculativeEarlyPublish(false);
                return;
            }
            if (kind == PasteIntentKind.CtrlTabSwitch || kind == PasteIntentKind.ContextMenuKey)
                RevokeSpeculativeEarlyPublish(false);

            // Strictly separate speculative prefetch from visible CF_HDROP publication:
            // - Plain Ctrl keydown only starts silent background prefetch (0 EmptyClipboard, 0 CF_HDROP, 0 toast);
            // - Only explicit PasteChord (or original passive timers) may publish CF_HDROP.
            if (_settings.Enabled && _settings.PptBridgeEnabled)
            {
                if (kind == PasteIntentKind.ModifierDown && _keyGuard != null && _keyGuard.IsPlainCtrlDown)
                {
                    TryStartSpeculativePrefetch();
                }
                else if (kind == PasteIntentKind.PasteChord)
                {
                    if (_wire != null && _wire.IsReceiving)
                    {
                        _wireEarlyPasteNotified = true;
                        int pct = _wire.ReceivePercent;
                        AppleHudToast.ShowNear(pct > 0
                            ? ("跨机文件正在加密接收（" + pct + "%），就绪后将提示再按 Ctrl+V")
                            : "跨机文件正在加密接收，就绪后将提示再按 Ctrl+V", Cursor.Position);
                        return;
                    }
                    if (ShowPendingFileWarning()) return;
                    TryCommitOrAcceleratePasteChord();
                    NotifyPendingFilePaste();
                }
                if (kind == PasteIntentKind.ModifierDown && WaitingForFilePaste)
                    ArmRepeatedFilePaste(IntPtr.Zero);
            }

            // Ignore unrelated keystrokes while there is no table or pending prefetch.
            if (!_settings.Enabled || !_settings.ChatPureImageLock || _isProcessing) return;
            if (!HasProjectableTable && _pendingRemoteImagePrefetchSeq == 0) return;

            if (kind == PasteIntentKind.CtrlTabSwitch)
            {
                _remotePasteInput.Cancel();
                _projection.ClearRemotePasteIntent();
                if (HasProjectableTable && !_timersDisposed)
                {
                    _ctrlTabCheckTimer.Stop();
                    _ctrlTabCheckTimer.Interval = CtrlTabSettleMs;
                    _ctrlTabCheckTimer.Start();
                }
                return;
            }

            _projection.HandlePasteIntent(kind, _pendingRemoteImagePrefetchSeq);
            if (kind == PasteIntentKind.ModifierDown && _projection.IsRemoteTable)
                _remotePasteInput.Arm(IntPtr.Zero);
        }

        private bool WaitingForFilePaste
        {
            get { return _stagedFileDispatch != null && _stagedFileDispatch.FileResult != null &&
                _stagedFileDispatch.FileResult.AwaitPaste; }
        }

        private void ArmRepeatedFilePaste(IntPtr popup)
        {
            if (_remotePasteInput == null || !IsStagedCacheValidFor(NativeClipboard.GetClipboardSequenceNumber(), Win32Native.GetClipboardOwner())) return;
            ForegroundWindowInfo target = NativeClipboard.GetCurrentForegroundWindowInfo();
            if (target.Hwnd == IntPtr.Zero || NativeClipboard.IsTransientOverlayOrSelfProcess(target.ProcessName) ||
                (_stagedFileIsHost && !RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(target.ProcessName))) return;
            uint seq = _stagedFileSeq;
            _remotePasteInput.ArmFile(seq, target, popup, delegate {
                var live = NativeClipboard.GetCurrentForegroundWindowInfo();
                if (WaitingForFilePaste && live.Hwnd == target.Hwnd && live.ProcessId == target.ProcessId &&
                    seq == _stagedFileSeq && NativeClipboard.GetClipboardSequenceNumber() == seq)
                    TryCommitOrAcceleratePasteChord();
            });
        }

        private void OnMenuPopupStarted(IntPtr popup)
        {
            if (WaitingForFilePaste && popup != IntPtr.Zero) { ArmRepeatedFilePaste(popup); return; }
            if (!_settings.Enabled || !_settings.ChatPureImageLock || _isProcessing) return;
            _projection.HandleContextMenuPopup();
            if (popup != IntPtr.Zero && _projection.IsRemoteTable) _remotePasteInput.Arm(popup);
        }

        private void OnForegroundTargetChanged(ForegroundWindowInfo info)
        {
            _remotePasteInput.Cancel();
            string fgProc = info.ProcessName ?? "";
            if (!string.IsNullOrEmpty(fgProc))
            {
                _hotkeys.OnForegroundProcessChanged(fgProc);
                _keyGuard.OnForegroundProcessChanged(fgProc);
            }

            // Local host dwell-gated on-demand remote file materialization (v3.3.13):
            // Zero-touch passthrough in ElinkClient/RustDesk/CloudDeck/Explorer; revokes early publish on
            // switch back to Explorer/remote viewer while preserving valid staged cache and pending seq;
            // arms a 200ms dwell timer before materializing in WeChat/Weixin/QQ/Feishu/Doubao/browsers!
            if (!NativeClipboard.IsTransientOverlayOrSelfProcess(fgProc))
            {
                bool isGuest = RemoteFilePasteBridge.IsCloudPcGuestEnvironment();
                if (!isGuest && !RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(fgProc))
                {
                    // Demote any promoted speculative prefetch before coordinator bumps _remoteVirtualFileGen
                    // so a one-shot stream finishes silently into staged cache instead of being discarded.
                    RevokeSpeculativeEarlyPublish(true);
                    if (_earlyFilePasteSeq != 0) _earlyFilePasteSeq = 0;
                }
                else if (isGuest && RemoteFilePasteBridge.IsLocalHostFileManagerProcess(fgProc))
                {
                    RevokeGuestEarlyAuthorizationOnNonTarget();
                }
            }
            _hostFileCoordinator.OnForegroundChanged(fgProc);

            _projection.HandleForegroundTargetChanged(info);
        }

        private uint _readingScreenshotSeq;

        private async void RestoreRemoteScreenshotAsync(uint seq)
        {
            if (seq == 0 || seq == _readingScreenshotSeq) return;
            IntPtr owner = Win32Native.GetClipboardOwner();
            _readingScreenshotSeq = seq;
            try
            {
                var entries = await Task.Run(delegate { return NativeClipboard.ReadRemoteScreenshot(seq, owner); });
                if (entries == null || _exiting || _timersDisposed || !_settings.Enabled || !_settings.PptBridgeEnabled ||
                    _readingScreenshotSeq != seq || NativeClipboard.GetClipboardSequenceNumber() != seq ||
                    !NativeClipboard.IsRemoteDesktopClipboardOwner(NativeClipboard.GetClipboardOwnerProcessName())) return;
                _isWritingOwnClipboard = true;
                try
                {
                    uint restored;
                    if (NativeClipboard.RestoreRemoteScreenshot(_listener.Handle, seq, owner, entries, out restored))
                        _lastOwnSequence = _lastProcessedSequence = restored;
                }
                finally { _isWritingOwnClipboard = false; }
            }
            catch (Exception ex) { AppLogger.Log("Screenshot transfer skipped: " + ex.GetType().Name); }
            finally { if (_readingScreenshotSeq == seq) _readingScreenshotSeq = 0; }
        }

        private void OnClipboardChanged()
        {
            if (_isWritingOwnClipboard) return;
            uint seq = NativeClipboard.GetClipboardSequenceNumber();
            if (seq == _lastOwnSequence) return;
            if (seq!=0 && _wire!=null && seq==_wireOffered) return;
            if (seq != 0 && seq == _weChatCopySeq && Win32Native.GetClipboardOwner() == _weChatOwner) return;
            if (seq != 0 && seq == _localDropSeq && Win32Native.GetClipboardOwner() == _localDropOwner) return;
            // Multiple queued updates can observe one clipboard version. Keep the probe,
            // foreground dwell, STA read or pending write and its original completion.
            if (seq != 0 && _settings.Enabled && _settings.PptBridgeEnabled &&
                (seq == _pendingRemoteVirtualFileSeq || seq == _readingFileSeq ||
                 (_guestWriteRetryTick != null && seq == _guestWriteRetrySeq) ||
                 seq == _hostFileCoordinator.PendingSeq || seq == _hostFileCoordinator.DeferredNoticeSeq ||
                 (_speculativeFileInFlight && seq == _speculativeFileSeq && Win32Native.GetClipboardOwner() == _speculativeFileOwner) ||
                 (_guestEarlyDirectRevokedGen != 0 && seq == _guestEarlyDirectRevokedSeq && Win32Native.GetClipboardOwner() == _guestEarlyDirectRevokedOwner) ||
                 (_stagedFileDispatch != null && seq == _stagedFileSeq && Win32Native.GetClipboardOwner() == _stagedFileOwner)) &&
                Win32Native.GetClipboardOwner() == _virtualFileOwner && PptClipboardBridge.HasIncomingRemoteVirtualFile())
                return;

            ClearActiveTableCache();
            CancelPendingLockedFileShadow();
            AbortGuestFileWriteRetry();
            _hostFileCoordinator.Reset();

            if (!_settings.Enabled)
            {
                StopTableDebounceOnPause(_settings.Enabled, _debounceTimer, _timersDisposed, ref _hasCapturedSource, ref _pendingRetry);
                CancelPendingRemoteVirtualFileDispatch();
                CancelPendingRemoteImagePrefetch();
                return;
            }

            string ownerNow = NativeClipboard.GetClipboardOwnerProcessName();

            // A transport may clear the clipboard and advertise the descriptor and stream
            // separately. Only a populated, unrelated copy ends the file echo window.
            bool incomingFile = PptClipboardBridge.HasIncomingRemoteVirtualFile();
            if (_wire!=null && !IsRemoteTransportFileClipboard(ownerNow, incomingFile)) _wire.LocalChange();
            if (!incomingFile && !NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_HDROP) &&
                !NativeClipboard.IsClipboardFormatAvailable(PptClipboardBridge.CF_FILEDESCRIPTORW) &&
                !NativeClipboard.IsClipboardFormatAvailable(PptClipboardBridge.CF_FILECONTENTS) &&
                Win32Native.CountClipboardFormats() > 0)
                RemoteFilePasteBridge.ClearActiveOutgoingBatch();

            // EXPRESS LANES 0–4: Cross-machine PPT, Original File, Locked-File Shadow & Remote Image Prefetch
            if (_settings.PptBridgeEnabled)
            {
                if (_lastUnpackedPptPacket != null)
                {
                    double ageMs = (DateTime.UtcNow - _lastUnpackedPptUtc).TotalMilliseconds;
                    if (ageMs <= PptGhostImageHealWindowMs && (string.IsNullOrEmpty(ownerNow) || NativeClipboard.IsRemoteClipboardOwner(ownerNow)) && PptClipboardBridge.IsFlatImageOnlyGhostClipboard())
                    {
                        CancelPendingRemoteVirtualFileDispatch();
                        CancelPendingRemoteImagePrefetch();
                        uint healedSeq; bool healed;
                        _isWritingOwnClipboard = true;
                        try
                        {
                            healed = PptClipboardBridge.WriteDecodedPacketToClipboard(_listener.Handle, _lastUnpackedPptPacket, out healedSeq, seq);
                            if (healed) _lastOwnSequence = _lastProcessedSequence = healedSeq;
                        }
                        finally { _isWritingOwnClipboard = false; }
                        if (healed) { AppLogger.Log(string.Format("HEALED [PPT-GHOST-IMAGE-BLOCKED] owner={0} ageMs={1:F0}", ownerNow, ageMs)); return; }
                    }
                    else if (ageMs > PptGhostImageHealWindowMs || !PptClipboardBridge.IsFlatImageOnlyGhostClipboard()) _lastUnpackedPptPacket = null;
                }

                if (RemoteFilePasteBridge.IsWeChatFileOwner(ownerNow) && (incomingFile ||
                    (NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_HDROP) &&
                     !NativeClipboard.IsClipboardFormatAvailable(PptClipboardBridge.CF_TCI_PPT_PACKED))))
                {
                    // A local chat copy can expose both real paths and unrelated private
                    // formats. Prefer its files and prepare them before switching to the viewer.
                    CancelPendingRemoteImagePrefetch();
                    CancelPendingRemoteVirtualFileDispatch();
                    _debounceTimer.Stop(); _hasCapturedSource = false;
                    StartWeChatFileCopyAsync(seq, incomingFile);
                    return;
                }
                if (incomingFile)
                {
                    CancelPendingRemoteImagePrefetch();
                    ScheduleRemoteVirtualFileDispatch(seq);
                    return;
                }
                CancelPendingRemoteVirtualFileDispatch();

                if (NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_HDROP) &&
                    !NativeClipboard.IsClipboardFormatAvailable(PptClipboardBridge.CF_TCI_PPT_PACKED))
                {
                    CancelPendingRemoteImagePrefetch();
                    _lastProcessedSequence = seq;
                    StartLocalFileCopyAsync(seq);
                    return;
                }

                if (PptClipboardBridge.HasRawLocalPptToPack())
                {
                    CancelPendingRemoteImagePrefetch();
                    _debounceTimer.Stop(); _hasCapturedSource = false;
                    if (NativeClipboard.IsRemoteClipboardOwner(ownerNow)) { _lastProcessedSequence = seq; return; }
                    if (TryExecuteLocalPptPackNow(seq, ownerNow)) return;
                    _debounceTimer.Interval = PptRetryDebounceMs; _debounceTimer.Start();
                    return;
                }

                if (!RemoteFilePasteBridge.IsCloudPcGuestEnvironment() &&
                    NativeClipboard.IsRemoteDesktopClipboardOwner(ownerNow) && NativeClipboard.CanReadRemoteScreenshot())
                {
                    RestoreRemoteScreenshotAsync(seq);
                }

                if (RemoteFilePasteBridge.IsCloudPcGuestEnvironment() &&
                    RemoteFilePasteBridge.IsRemoteImagePrefetchOwner(ownerNow) &&
                    NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_DIB) &&
                    !NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_HDROP) &&
                    !PptClipboardBridge.HasIncomingRemoteVirtualFile())
                {
                    _debounceTimer.Stop(); _hasCapturedSource = false;
                    if (seq != _lastOwnSequence && seq != _lastPrefetchedRemoteDibSeq && seq != _lastPrefetchedRemoteDibSeqAfter)
                        ScheduleRemoteImagePrefetch(seq);
                    _lastProcessedSequence = seq;
                    return;
                }
            }

            CancelPendingRemoteImagePrefetch();
            if (!_settings.TableAutoImageEnabled || !_settings.AutoMode) return;

            string fgNow = NativeClipboard.GetCurrentForegroundProcessName();

            // EXPRESS LANE 5 (v3.3.7): Zero-overhead lazy registration for local desktop spreadsheets (WPS ET / Excel / Calc / WPS All-in-One)
            // Zero OpenClipboard, zero EmptyClipboard -> marching ants & formulas 100% intact, 0ms copy overhead!
            if (_settings.ChatPureImageLock && NativeClipboard.IsLocalSpreadsheetCopy(ownerNow, fgNow))
            {
                _debounceTimer.Stop(); _hasCapturedSource = false;
                _lastProcessedSequence = seq;
                _projection.HandleLocalSheetCopied(seq, ownerNow, fgNow);
                return;
            }

            // EXPRESS LANE 6 (v3.3.10-v3.3.12): Bidirectional remote table takeover (dual-format CF_DIB + text/RTF/HTML
            // OR no-DIB HTML/RTF + multi-cell TSV from ElinkClient / ElinkVdagent / RustDesk / CloudDeck / RDP).
            // Strictly memory-only prewarm on passive arrival; NEVER mutates clipboard until genuine paste intent!
            if (_settings.ChatPureImageLock &&
                NativeClipboard.IsRemoteClipboardSource(ownerNow, fgNow) &&
                (NativeClipboard.HasRemoteTabularDualFormatCandidate() || NativeClipboard.HasRemoteTextTableCandidate()))
            {
                _debounceTimer.Stop(); _hasCapturedSource = false;
                _lastProcessedSequence = seq;
                _projection.HandleRemoteArrival(seq, ownerNow);
                return;
            }

            // Fast zero-lock pre-filter: skip obvious non-table clipboard updates before arming timer
            string quickSkip;
            if (NativeClipboard.ShouldSkipBeforeOpen(false, out quickSkip))
            {
                _lastProcessedSequence = seq;
                return;
            }

            _capturedSourceSequence = seq;
            _capturedOwnerProc = ownerNow;
            _capturedFgProc = fgNow;
            _hasCapturedSource = true;

            if (_isProcessing) { _pendingRetry = true; return; }
            _debounceTimer.Stop();
            _debounceTimer.Interval = _settings.UseWebView2Engine ? WebViewDebounceMs : FastDebounceMs;
            _debounceTimer.Start();
        }

        private bool TryExecuteLocalPptPackNow(uint seqNow, string ownerProc)
        {
            PptPackResult packRes;
            _isWritingOwnClipboard = true;
            try
            {
                packRes = PptClipboardBridge.TryPackLocalPptClipboard(_listener.Handle, true, seqNow);
                if (packRes != null && packRes.Handled) _lastOwnSequence = _lastProcessedSequence = packRes.NewSequence;
            }
            finally { _isWritingOwnClipboard = false; }

            if (packRes != null && packRes.Handled)
            {
                _pptBridgeCount++;
                UpdateUiState(string.Format("跨机{0}直通 · {1}KB ({2}ms)", packRes.SummaryKind, Math.Max(1, packRes.WireBytes / 1024), packRes.ElapsedMs));
                AppLogger.Log(string.Format("OK [PPT-PACK-v2] kind={0} fmts={1} wire={2}B {3}ms owner={4}", packRes.SummaryKind, packRes.FormatCount, packRes.WireBytes, packRes.ElapsedMs, ownerProc));
                return true;
            }
            if (packRes != null && packRes.TransientBusy) return false;
            _lastProcessedSequence = seqNow;
            return true;
        }

        private void CancelPendingLockedFileShadow()
        {
            Interlocked.Increment(ref _lockedShadowGen);
            _localDropSeq = _shadowFolderSeq = 0;
            _shadowFolder = null;
        }

        private string CurrentShadowFolder()
        {
            // Show only the complete, current batch. Never fall back to an earlier copy.
            return _shadowFolderSeq != 0 && _settings.Enabled && _settings.PptBridgeEnabled &&
                   NativeClipboard.GetOwnedSequence(_listener.Handle) == _shadowFolderSeq &&
                   Directory.Exists(_shadowFolder) ? _shadowFolder : null;
        }

        private async void StartWeChatFileCopyAsync(uint seq, bool virtualOnly)
        {
            long gen = Interlocked.Increment(ref _lockedShadowGen);
            IntPtr owner = Win32Native.GetClipboardOwner();
            if (seq == 0 || owner == IntPtr.Zero || NativeClipboard.GetClipboardSequenceNumber() != seq) return;
            _weChatCopySeq = _readingFileSeq = seq;
            _weChatOwner = owner;
            _virtualFileOwner = owner;
            uint expected = seq;
            string batch = null;
            bool delivered = false;
            Func<bool> stale = delegate {
                return gen != Interlocked.Read(ref _lockedShadowGen) ||
                    NativeClipboard.GetClipboardSequenceNumber() != expected || Win32Native.GetClipboardOwner() != owner;
            };
            Func<bool> current = delegate {
                return !stale() && !_timersDisposed && _settings.Enabled && _settings.PptBridgeEnabled;
            };
            try
            {
                List<string> paths = null;
                List<string> placeholders = null;
                List<FileFingerprintItem> outgoing = null;
                string warning = null;
                long bytes = 0;
                for (int attempt = 0; attempt < 4 && current(); attempt++)
                {
                    if (attempt != 0) await Task.Delay(45 * attempt);
                    if (!current()) return;
                    List<string> source;
                    if (!RemoteFilePasteBridge.TryReadWeChatCopy(seq, owner, virtualOnly, out source)) continue;
                    if (virtualOnly)
                    {
                        var dispatch = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                            false, delegate { return gen != Interlocked.Read(ref _lockedShadowGen) ||
                                Win32Native.GetClipboardOwner() != owner; }, null,
                            RemoteFilePasteBridge.DefaultBatchTotalTimeoutMs, RemoteFilePasteBridge.DefaultChunkStallTimeoutMs,
                            null, true, true, false, false, null, seq);
                        var files = dispatch.FileResult;
                        if (dispatch.Kind != RemoteVirtualFileKind.MaterializedFiles || files == null || !files.Handled)
                        {
                            if (files != null) files.Discard();
                            string notice = FormatFileLengthRejectNotice(dispatch.Error);
                            if (current()) RememberFileWarning(expected, notice);
                            AppLogger.Log("WECHAT-FILE unavailable: " + dispatch.Kind);
                            return;
                        }
                        batch = files.BatchDir;
                        if (files.UsedDeclaredLength) warning = FormatFileReadyNotice(files, false);
                        if (dispatch.DelayedRenderSeqFollowed) expected = dispatch.ObservedSequenceAfterRead;
                        paths = files.LocalFilePaths;
                        if (placeholders != null && !await Task.Run(delegate {
                            return RemoteFilePasteBridge.MatchesWeChatSelection(placeholders, files, stale);
                        })) return;
                        bytes = files.TotalBytes;
                        outgoing = new List<FileFingerprintItem>();
                        for (int i = 0; i < paths.Count; i++)
                            outgoing.Add(new FileFingerprintItem { FileName = Path.GetFileName(paths[i]), HasSize = true,
                                Size = files.ActualFileSizes[i], ContentSha256 = files.ActualFileSha256s[i] });
                    }
                    else
                    {
                        if ((NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_DIB) ||
                             NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_PNG)) &&
                            source.TrueForAll(RemoteFilePasteBridge.IsImageFile)) return;
                        var copy = await Task.Run(delegate {
                            return RemoteFilePasteBridge.CreateShadowCopiesForLockedFiles(source,
                                RemoteFilePasteBridge.DROPEFFECT_COPY, stale, null, true);
                        });
                        if (!copy.Created)
                        {
                            if (attempt == 2 && (copy.SkipReason == "empty-document" || copy.SkipReason == "file-missing") &&
                                NativeClipboard.IsClipboardFormatAvailable(PptClipboardBridge.CF_FILEDESCRIPTORW) &&
                                NativeClipboard.IsClipboardFormatAvailable(PptClipboardBridge.CF_FILECONTENTS))
                            {
                                // Some senders advertise an empty path placeholder alongside a real stream.
                                placeholders = source;
                                virtualOnly = true;
                                continue;
                            }
                            if (copy.SkipReason == "empty-document" && attempt == 3 && current())
                                RememberFileWarning(expected, FormatFileLengthRejectNotice(copy.SkipReason));
                            if (copy.SkipReason == "empty-document" || copy.SkipReason == "file-missing" ||
                                copy.SkipReason == "source-changing" || copy.Error != null) continue;
                            return;
                        }
                        batch = copy.BatchDir;
                        paths = copy.FinalPaths;
                        bytes = copy.CopiedBytes;
                        outgoing = copy.OutgoingFingerprints;
                    }
                    break;
                }
                if (paths == null || paths.Count == 0)
                {
                    if (current()) AppLogger.Log("WECHAT-FILE unavailable: source or drop effect");
                    return;
                }
                delivered = await PublishLocalFilesAsync(paths, expected, current);
                if (delivered)
                {
                    RemoteFilePasteBridge.RecordWeChatOutgoingFiles(outgoing);
                    OfferPreparedFilesAsync(paths, _lastOwnSequence, gen);
                    if (warning != null && NativeClipboard.GetOwnedSequence(_listener.Handle) == _lastOwnSequence)
                        RememberFileWarning(_lastOwnSequence, warning);
                    AppLogger.Log(string.Format("OK [WECHAT-FILE] virtual={0} files={1} bytes={2}", virtualOnly, paths.Count, bytes));
                    RemoteFilePasteBridge.CleanupStaleDropCacheBackground();
                }
                else if (current()) AppLogger.Log("WECHAT-FILE unavailable: clipboard write");
            }
            catch (Exception ex) { AppLogger.Log("WECHAT-FILE interrupted: " + ex.GetType().Name); }
            finally
            {
                if (!delivered && batch != null) RemoteFilePasteBridge.SafeDeleteDirectory(batch);
                if (_weChatCopySeq == seq)
                {
                    _weChatCopySeq = 0;
                    if (_readingFileSeq == seq) _readingFileSeq = 0;
                }
            }
        }

        private async void OfferPreparedFilesAsync(IList<string> paths, uint seq, long gen)
        {
            try
            {
                IntPtr owner = Win32Native.GetClipboardOwner();
                if (seq == 0 || NativeClipboard.GetOwnedSequence(_listener.Handle) != seq) return;
                Func<bool> stale=delegate {
                    return gen != Interlocked.Read(ref _lockedShadowGen) ||
                        NativeClipboard.GetClipboardSequenceNumber()!=seq || Win32Native.GetClipboardOwner()!=owner;
                };
                if (_wire!=null) { _wire.Copy(paths,stale);return; }
                await MappedFileTransfer.OfferAsync(paths,stale,true);
            }
            catch (Exception ex) { AppLogger.Log("FILE-LINK offer interrupted: "+ex.GetType().Name); }
        }

        private async Task<bool> PublishLocalFilesAsync(IList<string> paths, uint expected, Func<bool> current,
            Func<bool> validateFiles = null)
        {
            for (int attempt = 0; attempt < 5 && current(); attempt++)
            {
                if (attempt != 0) await Task.Delay(attempt * 40);
                if (!current()) break;
                if (validateFiles != null && (!await Task.Run(validateFiles) || !current())) break;
                _isWritingOwnClipboard = true;
                try
                {
                    uint written;
                    var status = RemoteFilePasteBridge.WriteDropFilesToClipboardWithStatus(_listener.Handle, paths, expected, out written, current);
                    if (status == ClipboardWriteStatus.Success)
                    {
                        _lastOwnSequence = _lastProcessedSequence = written;
                        return true;
                    }
                    if (status != ClipboardWriteStatus.ClipboardBusy) break;
                }
                finally { _isWritingOwnClipboard = false; }
            }
            return false;
        }

        // Explorer advertises the locked original first. Keep our single update outside
        // the initial notification burst. Do not hold the clipboard during the wait.
        private const int LockedShadowSettleMs = 300;

        private async void StartLocalFileCopyAsync(uint triggerSeq)
        {
            if (triggerSeq == 0) return;
            long gen = Interlocked.Increment(ref _lockedShadowGen);
            IntPtr owner = _localDropOwner = Win32Native.GetClipboardOwner();
            _localDropSeq = triggerSeq;
            var elapsed = Stopwatch.StartNew();
            LockedShadowResult shadow = null;
            bool delivered = false;
            try
            {
                Func<bool> stale = delegate {
                    return Interlocked.Read(ref _lockedShadowGen) != gen ||
                        NativeClipboard.GetClipboardSequenceNumber() != triggerSeq || Win32Native.GetClipboardOwner() != owner;
                };
                Func<bool> current = delegate {
                    return !stale() && !_timersDisposed && _settings.Enabled && _settings.PptBridgeEnabled;
                };
                List<string> paths; uint effect;
                for (int read = 0; ; read++)
                {
                    if (read > 0) await Task.Delay(read * 40);
                    if (!current()) return;
                    bool busy;
                    int count = RemoteFilePasteBridge.RecordLocalOutgoingClipboardFiles(_listener.Handle, out paths, out effect, out busy, ref triggerSeq, owner);
                    if (!current()) return;
                    _localDropSeq = _lastProcessedSequence = triggerSeq;
                    if (busy && read < 4) continue;
                    if (busy) AppLogger.Log("LOCKED-SHADOW unavailable: clipboard read busy");
                    if (count == 0 || (_wire==null && !RemoteFilePasteBridge.IsCloudPcTransferSessionActive())) return;
                    break;
                }
                if (_wire!=null)
                {
                    if (!NativeClipboard.IsRemoteDesktopClipboardOwner(NativeClipboard.GetClipboardOwnerProcessName()))
                    {
                        _wireOffered=triggerSeq;
                        _wire.Copy(paths,stale);
                    }
                    return;
                }
                if (!NativeClipboard.IsRemoteDesktopClipboardOwner(NativeClipboard.GetClipboardOwnerProcessName()) &&
                    await MappedFileTransfer.OfferAsync(paths, stale)) return;
                for (int attempt = 0; attempt < 3 && current(); attempt++)
                {
                    if (attempt > 0) await Task.Delay(attempt * 100);
                    if (!current()) return;
                    shadow = await Task.Run(delegate {
                        return RemoteFilePasteBridge.CreateShadowCopiesForLockedFiles(paths, effect, stale);
                    });
                    if (!current()) return;
                    if (!shadow.Created)
                    {
                        if (shadow.Retryable && attempt < 2) continue;
                        if (shadow.Error != null || shadow.Retryable)
                            AppLogger.Log("LOCKED-SHADOW unavailable: " + (shadow.Error ?? shadow.SkipReason));
                        return;
                    }
                    long delay = LockedShadowSettleMs - elapsed.ElapsedMilliseconds;
                    if (delay > 0) await Task.Delay((int)delay);
                    bool verified = false;
                    delivered = await PublishLocalFilesAsync(shadow.FinalPaths, triggerSeq, current, delegate {
                        return verified = RemoteFilePasteBridge.CanTransferShadow(paths, shadow, stale);
                    });
                    if (delivered)
                    {
                        RemoteFilePasteBridge.RecordLocalOutgoingFiles(shadow.OutgoingFingerprints);
                        OfferPreparedFilesAsync(shadow.FinalPaths, _lastOwnSequence, gen);
                        if (shadow.LockedCount == shadow.TotalCount)
                        {
                            _shadowFolder = shadow.BatchDir;
                            _shadowFolderSeq = _lastOwnSequence;
                        }
                        AppLogger.Log(string.Format("OK [LOCKED-SHADOW] locked={0}/{1} bytes={2} copy={3}ms publish={4}ms attempt={5}",
                            shadow.LockedCount, shadow.TotalCount, shadow.CopiedBytes, shadow.ElapsedMs, elapsed.ElapsedMilliseconds, attempt + 1));
                        RemoteFilePasteBridge.CleanupStaleDropCacheBackground();
                        return;
                    }
                    if (!current()) return;
                    if (verified || attempt == 2)
                    {
                        AppLogger.Log(verified ? "LOCKED-SHADOW unavailable: clipboard write" : "LOCKED-SHADOW unavailable: file changed or busy");
                        return;
                    }
                    RemoteFilePasteBridge.SafeDeleteDirectory(shadow.BatchDir);
                    shadow = null;
                }
            }
            catch (Exception ex) { AppLogger.Log("LOCKED-SHADOW interrupted: " + ex.GetType().Name); }
            finally
            {
                if (Interlocked.Read(ref _lockedShadowGen) == gen) _localDropSeq = 0;
                if (!delivered && shadow != null && shadow.Created) RemoteFilePasteBridge.SafeDeleteDirectory(shadow.BatchDir);
            }
        }

        private void ScheduleRemoteVirtualFileDispatch(uint seqNow)
        {
            _debounceTimer.Stop(); _hasCapturedSource = false;
            _pendingRemoteVirtualFileGen = Interlocked.Increment(ref _remoteVirtualFileGen);
            _readingFileSeq = 0;
            _guestEarlyDirectGen = 0;
            _guestEarlyDirectSeq = 0;
            _guestEarlyDirectOwner = IntPtr.Zero;
            _guestEarlyDirectRevokedGen = 0;
            _guestEarlyDirectRevokedSeq = 0;
            _guestEarlyDirectRevokedOwner = IntPtr.Zero;
            Interlocked.Exchange(ref _guestEarlyDirectPromotedGen, 0);
            _guestEarlyDirectPromotedIsEarly = false;
            _speculativeHostProbeGen = 0;
            _stagedPendingDwellGen = 0;
            _lastScheduledFileSeq = seqNow;
            _virtualFileOwner = Win32Native.GetClipboardOwner();
            if ((_speculativeFileInFlight && (_speculativeFileSeq != seqNow || _speculativeFileOwner != _virtualFileOwner)) ||
                (_stagedFileDispatch != null && (_stagedFileSeq != seqNow || _stagedFileOwner != _virtualFileOwner)))
                DiscardSpeculativeCache();
            bool early = _earlyFilePasteOwner == _virtualFileOwner && IsOriginalFilePasteTarget(seqNow);
            if (!early) _earlyFilePasteSeq = 0;
            _pendingRemoteVirtualFileSeq = seqNow;
            if (!_timersDisposed)
            {
                _remoteVirtualFileDebounceTimer.Stop();
                _remoteVirtualFileDebounceTimer.Interval = early ? 1 : RemoteVirtualFileDebounceMs;
                _remoteVirtualFileDebounceTimer.Start();
            }
        }

        // Raw Input reports a chord, not the result of the target's paste. Do not
        // wait on OLE, synthesize input or assume the application consumed nothing.
        private static bool CanHandleRemotePaste()
        {
            // Local WeChat items, including skipped cuts and partial downloads,
            // must never fall through to the incoming-file path on Ctrl/V.
            return PptClipboardBridge.HasIncomingRemoteVirtualFile() &&
                !RemoteFilePasteBridge.IsWeChatFileOwner(NativeClipboard.GetClipboardOwnerProcessName());
        }

        private void NotifyPendingFilePaste()
        {
            if (_timersDisposed || _isWritingOwnClipboard) return;
            // The keyboard observation may precede WM_CLIPBOARDUPDATE. Remember only the
            // visible virtual copy; its notification still owns all probing and transfer.
            uint seq = NativeClipboard.GetClipboardSequenceNumber();
            if (seq == 0 || seq == _lastOwnSequence) return;
            bool active = seq == _pendingRemoteVirtualFileSeq || seq == _readingFileSeq ||
                (_guestWriteRetryTick != null && seq == _guestWriteRetrySeq) ||
                (_hostFileCoordinator != null &&
                 (_hostFileCoordinator.IsMaterializing || _hostFileCoordinator.IsWriteRetryPending) &&
                 seq == _hostFileCoordinator.PendingSeq);
            if (!active && (seq == _lastScheduledFileSeq || seq == _lastProcessedSequence)) return;
            if (!CanHandleRemotePaste()) return;
            IntPtr owner = Win32Native.GetClipboardOwner();
            if (owner == _earlyFilePasteOwner && IsOriginalFilePasteTarget(seq)) return;
            ForegroundWindowInfo target = NativeClipboard.GetCurrentForegroundWindowInfo();
            bool isGuest = RemoteFilePasteBridge.IsCloudPcGuestEnvironment();
            bool directPaste = seq == _readingFileSeq && MappedFileTransfer.Receiving &&
                RemoteFilePasteBridge.IsLocalHostFileManagerProcess(target.ProcessName);
            if (target.Hwnd == IntPtr.Zero || NativeClipboard.IsTransientOverlayOrSelfProcess(target.ProcessName) ||
                (!directPaste && (isGuest ? RemoteFilePasteBridge.IsLocalHostFileManagerProcess(target.ProcessName)
                         : !RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(target.ProcessName))) ||
                NativeClipboard.GetClipboardSequenceNumber() != seq) return;
            _earlyFilePasteSeq = seq;
            _earlyFilePasteOwner = owner;
            _earlyFilePasteTarget = target;
            if (_pendingRemoteVirtualFileSeq == seq && _remoteVirtualFileDebounceTimer.Enabled)
                _remoteVirtualFileDebounceTimer.Interval = 1;
            AppleHudToast.ShowNear("跨机内容准备中，若未贴出，请等就绪后再按 Ctrl+V", Cursor.Position);
        }

        private bool IsOriginalFilePasteTarget(uint seq)
        {
            if (seq == 0 || seq != _earlyFilePasteSeq || _earlyFilePasteTarget.Hwnd == IntPtr.Zero) return false;
            var current = NativeClipboard.GetCurrentForegroundWindowInfo();
            return current.Hwnd == _earlyFilePasteTarget.Hwnd && current.ProcessId == _earlyFilePasteTarget.ProcessId &&
                string.Equals(current.ProcessName, _earlyFilePasteTarget.ProcessName, StringComparison.OrdinalIgnoreCase);
        }

        private void RegisterHostFilePending(uint seq, List<RemoteFilePasteBridge.LocalOutgoingPathExpectation> candidates, string target)
        {
            _hostFileCoordinator.RegisterPending(seq, candidates, target);
            // A chord can arrive before the descriptor. Keep a separate UI turn and all
            // foreground checks, but do not impose the passive 200 ms dwell a second time.
            if (_hostFileCoordinator.IsDwelling && IsOriginalFilePasteTarget(seq) &&
                string.Equals(target, _earlyFilePasteTarget.ProcessName, StringComparison.OrdinalIgnoreCase))
                _hostFileDwellTimer.Interval = 1;
        }

        // Background receipt, focus changes and remote echoes must not create cursor
        // notifications. Bind any warning to this copy and consume it on paste only.
        private void RememberFileWarning(uint seq, string message)
        {
            if (seq == 0 || string.IsNullOrEmpty(message) || _timersDisposed ||
                !_settings.Enabled || !_settings.PptBridgeEnabled) return;
            IntPtr owner = Win32Native.GetClipboardOwner();
            if (NativeClipboard.GetClipboardSequenceNumber() != seq) return;
            _fileWarningSeq = seq;
            _fileWarningOwner = owner;
            _fileWarning = message;
        }

        private bool ShowPendingFileWarning()
        {
            string warning = _fileWarning;
            if (warning == null) return false;
            _fileWarning = null;
            if (_timersDisposed || _fileWarningSeq != NativeClipboard.GetClipboardSequenceNumber() ||
                _fileWarningOwner != Win32Native.GetClipboardOwner()) return false;
            AppleHudToast.ShowNear(warning, Cursor.Position);
            return true;
        }

        private void NotifyFilePasteFailure(uint seq, long gen)
        {
            FinishPendingFilePaste(seq, gen, seq, "跨机内容未就绪，请在来源端重新复制");
        }

        private void FinishPendingFilePaste(uint seq, long gen, uint current, string message)
        {
            if (_earlyFilePasteSeq != seq || seq == 0 || current == 0 || _timersDisposed || !_settings.Enabled || !_settings.PptBridgeEnabled ||
                gen != Interlocked.Read(ref _remoteVirtualFileGen) || NativeClipboard.GetClipboardSequenceNumber() != current) return;
            _earlyFilePasteSeq = 0;
            AppleHudToast.ShowNear(message, Cursor.Position);
        }

        private void CancelPendingRemoteVirtualFileDispatch()
        {
            _remotePptxSeq = 0;
            _remotePptx = null;
            if (!_timersDisposed && _remoteVirtualFileDebounceTimer != null) _remoteVirtualFileDebounceTimer.Stop();
            Interlocked.Increment(ref _remoteVirtualFileGen);
            _readingFileSeq = _earlyFilePasteSeq = 0;
            _guestEarlyDirectGen = 0;
            _guestEarlyDirectSeq = 0;
            _guestEarlyDirectOwner = IntPtr.Zero;
            _guestEarlyDirectRevokedGen = 0;
            _guestEarlyDirectRevokedSeq = 0;
            _guestEarlyDirectRevokedOwner = IntPtr.Zero;
            Interlocked.Exchange(ref _guestEarlyDirectPromotedGen, 0);
            _guestEarlyDirectPromotedIsEarly = false;
            _speculativeHostProbeGen = 0;
            _pendingRemoteVirtualFileSeq = 0; _pendingRemoteVirtualFileGen = 0;
            DiscardSpeculativeCache();
            AbortGuestFileWriteRetry();
            if (_hostFileCoordinator != null) _hostFileCoordinator.Reset();
        }

        private bool CanReceivePptx()
        {
            return _remotePptxSeq != 0 && _remotePptx != null && !_timersDisposed &&
                _settings.Enabled && _settings.PptBridgeEnabled && !_speculativeFileInFlight &&
                _readingFileSeq == 0 && _hostFileCoordinator.PendingSeq == _remotePptxSeq &&
                _virtualFileOwner != IntPtr.Zero && Win32Native.GetClipboardOwner() == _virtualFileOwner &&
                NativeClipboard.GetClipboardSequenceNumber() == _remotePptxSeq &&
                PptClipboardBridge.HasIncomingRemoteVirtualFile();
        }

        // Explicit alternative to native Explorer paste. The passive file-manager probe
        // must never start reading FileContents or compete with Explorer's paste.
        private async void ReceiveVerifiedPptxAsync()
        {
            if (!CanReceivePptx()) return;
            uint seq = _remotePptxSeq;
            var desc = _remotePptx;
            IntPtr owner = _virtualFileOwner;
            CancelPendingRemoteVirtualFileDispatch();
            long gen = Interlocked.Read(ref _remoteVirtualFileGen);
            _readingFileSeq = seq;
            Func<bool> stale = delegate {
                return Interlocked.Read(ref _remoteVirtualFileGen) != gen ||
                    Win32Native.GetClipboardOwner() != owner || NativeClipboard.GetClipboardSequenceNumber() != seq;
            };
            Func<bool> current = delegate { return !_timersDisposed && _settings.Enabled && _settings.PptBridgeEnabled && !stale(); };
            RemoteFileMaterializeResult files = null;
            bool delivered = false;
            try
            {
                UpdateUiState("正在校验接收 PPTX");
                for (int attempt = 0; attempt < 2 && current(); attempt++)
                {
                    if (attempt != 0) await Task.Delay(180);
                    if (!current()) return;
                    var result = await RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(false, stale, null,
                        RemoteFilePasteBridge.DefaultBatchTotalTimeoutMs, RemoteFilePasteBridge.DefaultChunkStallTimeoutMs,
                        null, true, true, false, false, null, seq);
                    files = result.FileResult;
                    if (result.Error=="office-package-invalid" && attempt==0 && current())
                    {
                        if (files!=null) files.Discard();
                        files=null;
                        continue;
                    }
                    if (!current() || result.Kind != RemoteVirtualFileKind.MaterializedFiles || files == null ||
                        !files.Handled || files.Descriptors.Count != 1 || files.LocalFilePaths.Count != 1) return;
                    var live = files.Descriptors[0];
                    if (live.RawFileName != desc.RawFileName || live.HasFileSize != desc.HasFileSize ||
                        live.ExpectedSize != desc.ExpectedSize || live.HasWriteTime != desc.HasWriteTime ||
                        live.WriteTimeUtc != desc.WriteTimeUtc) return;
                    string path = files.LocalFilePaths[0];
                    if (!await Task.Run(delegate { return RemoteFilePasteBridge.VerifyPptx(path, stale); }))
                    {
                        files.Discard();
                        files = null;
                        continue;
                    }
                    string digest = files.ActualFileSha256s[0];
                    delivered = await PublishLocalFilesAsync(files.LocalFilePaths, seq, current,
                        delegate { return RemoteFilePasteBridge.TryComputeFileSha256Hex(path) == digest; });
                    if (!delivered) return;
                    _shadowFolder = files.BatchDir;
                    _shadowFolderSeq = _lastOwnSequence;
                    RemoteFilePasteBridge.RecordMaterializedRemoteFiles(files.Descriptors, files.ActualFileSizes, files.ActualFileSha256s);
                    RemoteFilePasteBridge.CleanupStaleDropCacheBackground();
                    UpdateUiState("PPTX 已校验 · SHA-256 " + digest.Substring(0,12).ToUpperInvariant());
                    AppleHudToast.ShowNear("PPTX 校验通过，可以粘贴到本地文件夹", Cursor.Position);
                    return;
                }
            }
            catch (Exception ex) { AppLogger.Log("PPTX receive interrupted: " + ex.GetType().Name); }
            finally
            {
                if (!delivered && files != null) files.Discard();
                if (gen == Interlocked.Read(ref _remoteVirtualFileGen))
                {
                    _readingFileSeq = 0;
                    if (!delivered && current())
                    {
                        UpdateUiState("PPTX 未通过校验");
                        AppleHudToast.ShowNear("PPTX 未能校验接收，请在云电脑重新复制或使用 ZIP 传输", Cursor.Position);
                    }
                }
            }
        }

        private static bool IsGuestEarlyPasteAllowedTarget()
        {
            ForegroundWindowInfo fg = NativeClipboard.GetCurrentForegroundWindowInfo();
            return fg.Hwnd != IntPtr.Zero &&
                !NativeClipboard.IsTransientOverlayOrSelfProcess(fg.ProcessName) &&
                !RemoteFilePasteBridge.IsLocalHostFileManagerProcess(fg.ProcessName);
        }

        private void CancelStagedTtlTimer()
        {
            Interlocked.Increment(ref _stagedFileTtlGen);
            System.Threading.Timer t = Interlocked.Exchange(ref _stagedFileTtlTimer, null);
            if (t != null) { try { t.Dispose(); } catch { } }
        }

        private void ArmStagedTtlTimer()
        {
            CancelStagedTtlTimer();
            if (_timersDisposed) return;
            long ttlGen = Interlocked.Read(ref _stagedFileTtlGen);
            int ttlMs = _stagedFileTtlMs > 0 ? _stagedFileTtlMs : SpeculativeStageTtlMs;
            SynchronizationContext uiCtx = SynchronizationContext.Current;
            Action expireOnUi = delegate
            {
                if (Interlocked.Read(ref _stagedFileTtlGen) != ttlGen) return;
                if (_stagedPendingDwellGen != 0) return;
                DiscardStagedOnly();
            };
            System.Threading.Timer timer = null;
            timer = new System.Threading.Timer(delegate
            {
                if (Interlocked.CompareExchange(ref _stagedFileTtlTimer, null, timer) == timer)
                {
                    try { timer.Dispose(); } catch { }
                }
                if (Interlocked.Read(ref _stagedFileTtlGen) != ttlGen) return;
                if (uiCtx != null)
                {
                    try { uiCtx.Post(delegate { expireOnUi(); }, null); }
                    catch { }
                }
                else
                {
                    expireOnUi();
                }
            }, null, ttlMs, Timeout.Infinite);
            System.Threading.Timer prev = Interlocked.Exchange(ref _stagedFileTtlTimer, timer);
            if (prev != null) { try { prev.Dispose(); } catch { } }
            if (_timersDisposed || Interlocked.Read(ref _stagedFileTtlGen) != ttlGen)
            {
                if (Interlocked.CompareExchange(ref _stagedFileTtlTimer, null, timer) == timer)
                {
                    try { timer.Dispose(); } catch { }
                }
            }
        }

        private void StageDispatchResult(RemoteVirtualFileDispatchResult dispatch, uint effectiveSeq, IntPtr owner, bool isHost, DateTime arrivalUtc, Stopwatch sw)
        {
            if (dispatch == null) return;
            if (dispatch.FileResult != null) dispatch.FileResult.UseIncomingSnapshot();
            if (_stagedFileDispatch != null && _stagedFileDispatch != dispatch && _stagedFileDispatch.FileResult != null)
                _stagedFileDispatch.FileResult.Discard();
            _stagedFileDispatch = dispatch;
            _stagedFileSeq = effectiveSeq;
            _stagedFileOwner = owner;
            _stagedFileIsHost = isHost;
            _stagedFileArrivalUtc = arrivalUtc;
            _stagedFileSw = sw;
            _stagedFileUtcTicks = DateTime.UtcNow.Ticks;
            ArmStagedTtlTimer();
            if (WaitingForFilePaste)
            {
                if (_fgWatcher != null) _fgWatcher.SetMenuPopupWatchEnabled(true);
                if (_keyGuard != null && (_keyGuard.IsPlainCtrlDown || _keyGuard.IsShiftDown))
                    ArmRepeatedFilePaste(IntPtr.Zero);
            }
        }

        private void EndRepeatedFileWatch()
        {
            if (!WaitingForFilePaste) return;
            if (_remotePasteInput != null) _remotePasteInput.Cancel();
            if (_fgWatcher != null && !HasProjectableTable) _fgWatcher.SetMenuPopupWatchEnabled(false);
        }

        private void DiscardStagedOnly()
        {
            CancelStagedTtlTimer();
            // An expired repeat is still a pasteable source. Let the next gesture
            // read it again, subject to the normal sequence and owner checks.
            if (WaitingForFilePaste)
            {
                if (_lastScheduledFileSeq == _stagedFileSeq) _lastScheduledFileSeq = 0;
                if (_lastProcessedSequence == _stagedFileSeq) _lastProcessedSequence = 0;
            }
            EndRepeatedFileWatch();
            _stagedPendingDwellGen = 0;
            RemoteVirtualFileDispatchResult staged = _stagedFileDispatch;
            _stagedFileDispatch = null;
            _stagedFileSeq = 0;
            _stagedFileOwner = IntPtr.Zero;
            _stagedFileSw = null;
            _stagedFileUtcTicks = 0;
            if (staged != null && staged.FileResult != null)
                staged.FileResult.Discard();
        }

        private bool IsStagedCacheValidFor(uint seq, IntPtr owner)
        {
            if (_stagedFileDispatch == null) return false;
            bool expired = _stagedFileUtcTicks > 0 &&
                (DateTime.UtcNow.Ticks - _stagedFileUtcTicks) > SpeculativeStageTtlMs * TimeSpan.TicksPerMillisecond;
            if (expired || seq == 0 || _stagedFileSeq != seq || _stagedFileOwner != owner ||
                _timersDisposed || _settings == null || !_settings.Enabled || !_settings.PptBridgeEnabled ||
                !PptClipboardBridge.HasIncomingRemoteVirtualFile())
            {
                DiscardStagedOnly();
                return false;
            }
            return true;
        }

        private RemoteVirtualFileDispatchResult ClaimStagedDispatch(out DateTime arrivalUtc, out Stopwatch sw)
        {
            CancelStagedTtlTimer();
            EndRepeatedFileWatch();
            RemoteVirtualFileDispatchResult staged = _stagedFileDispatch;
            arrivalUtc = _stagedFileArrivalUtc;
            sw = _stagedFileSw ?? Stopwatch.StartNew();
            _stagedFileDispatch = null;
            _stagedFileSeq = 0;
            _stagedFileOwner = IntPtr.Zero;
            _stagedFileSw = null;
            _stagedFileUtcTicks = 0;
            return staged;
        }

        // Revokes early-publish eligibility without destroying a valid cached copy or killing a one-shot stream.
        // When includePromoted is false (plain key release / Ctrl+A / Ctrl+C), preserve an already-triggered passive dwell handoff.
        private void RevokeSpeculativeEarlyPublish(bool includePromoted)
        {
            if (includePromoted)
            {
                _stagedPendingDwellGen = 0;
                if (_speculativeFileInFlight && Interlocked.Read(ref _speculativePromotedGen) != 0)
                {
                    Interlocked.Exchange(ref _speculativePromotedGen, 0);
                    _speculativePromotedIsEarly = false;
                    if (_readingFileSeq == _speculativeFileSeq) _readingFileSeq = 0;
                }
            }
        }

        // Hard cleanup on source change / new copy / pause / Dispose: aborts in-flight prefetch and deletes staged temp dir.
        private void DiscardSpeculativeCache()
        {
            Interlocked.Increment(ref _speculativeFileGen);
            Interlocked.Exchange(ref _speculativePromotedGen, 0);
            _speculativePromotedIsEarly = false;
            _speculativeHostProbeGen = 0;
            _speculativeFileInFlight = false;
            _speculativeFileSeq = 0;
            _speculativeFileOwner = IntPtr.Zero;
            _guestEarlyDirectRevokedGen = 0;
            _guestEarlyDirectRevokedSeq = 0;
            _guestEarlyDirectRevokedOwner = IntPtr.Zero;
            Interlocked.Exchange(ref _guestEarlyDirectPromotedGen, 0);
            _guestEarlyDirectPromotedIsEarly = false;
            DiscardStagedOnly();
        }

        private void RestoreGuestPassiveDebounce(uint seqNow)
        {
            if (_timersDisposed || _settings == null || !_settings.Enabled || !_settings.PptBridgeEnabled) return;
            if (seqNow == 0 || seqNow == _lastOwnSequence || seqNow == _lastProcessedSequence) return;
            if (NativeClipboard.GetClipboardSequenceNumber() != seqNow || !PptClipboardBridge.HasIncomingRemoteVirtualFile()) return;
            _pendingRemoteVirtualFileGen = Interlocked.Increment(ref _remoteVirtualFileGen);
            _pendingRemoteVirtualFileSeq = seqNow;
            _lastScheduledFileSeq = seqNow;
            _virtualFileOwner = Win32Native.GetClipboardOwner();
            _remoteVirtualFileDebounceTimer.Stop();
            _remoteVirtualFileDebounceTimer.Interval = RemoteVirtualFileDebounceMs;
            _remoteVirtualFileDebounceTimer.Start();
        }

        private void RevokeGuestEarlyAuthorizationOnNonTarget()
        {
            _earlyFilePasteSeq = 0;
            uint seqNow = NativeClipboard.GetClipboardSequenceNumber();
            bool needRestoreDebounce = false;

            if (_speculativeFileInFlight && _speculativePromotedIsEarly && Interlocked.Read(ref _speculativePromotedGen) != 0)
            {
                Interlocked.Exchange(ref _speculativePromotedGen, 0);
                _speculativePromotedIsEarly = false;
                if (_readingFileSeq == _speculativeFileSeq) _readingFileSeq = 0;
                needRestoreDebounce = true;
            }
            if (_guestEarlyDirectGen != 0 && _guestEarlyDirectGen == Interlocked.Read(ref _remoteVirtualFileGen))
            {
                _guestEarlyDirectRevokedGen = _guestEarlyDirectGen;
                _guestEarlyDirectRevokedSeq = _guestEarlyDirectSeq;
                _guestEarlyDirectRevokedOwner = _guestEarlyDirectOwner;
                Interlocked.Exchange(ref _guestEarlyDirectPromotedGen, 0);
                _guestEarlyDirectPromotedIsEarly = false;
                _guestEarlyDirectGen = 0;
                _guestEarlyDirectSeq = 0;
                _guestEarlyDirectOwner = IntPtr.Zero;
                _readingFileSeq = 0;
                needRestoreDebounce = true;
            }
            if (_guestEarlyDirectRevokedGen != 0 && _guestEarlyDirectPromotedIsEarly &&
                Interlocked.Read(ref _guestEarlyDirectPromotedGen) != 0)
            {
                Interlocked.Exchange(ref _guestEarlyDirectPromotedGen, 0);
                _guestEarlyDirectPromotedIsEarly = false;
                if (_readingFileSeq == _guestEarlyDirectRevokedSeq) _readingFileSeq = 0;
                needRestoreDebounce = true;
            }
            if (_guestWriteRetryTick != null && _guestWriteRetryIsEarly)
            {
                RevokeGuestEarlyWriteRetry();
                needRestoreDebounce = true;
            }
            if (needRestoreDebounce)
                RestoreGuestPassiveDebounce(seqNow);
        }

        private void RevokeGuestEarlyWriteRetry()
        {
            if (!_timersDisposed && _fileWriteRetryTimer != null && _guestWriteRetryTick != null) _fileWriteRetryTimer.Stop();
            Action earlyRevoke = _guestWriteRetryEarlyRevoke;
            _guestWriteRetryTick = null;
            _guestWriteRetryAbort = null;
            _guestWriteRetryIsEarly = false;
            _guestWriteRetryEarlyRevoke = null;
            if (earlyRevoke != null) { try { earlyRevoke(); } catch { } }
        }

        private void AbortGuestFileWriteRetry()
        {
            if (!_timersDisposed && _fileWriteRetryTimer != null && _guestWriteRetryTick != null) _fileWriteRetryTimer.Stop();
            Action abort = _guestWriteRetryAbort;
            _guestWriteRetryTick = null;
            _guestWriteRetryAbort = null;
            _guestWriteRetryIsEarly = false;
            _guestWriteRetryEarlyRevoke = null;
            if (abort != null) { try { abort(); } catch { } }
        }

        private void OnHostFileDwellTick(object sender, EventArgs e)
        {
            if (_timersDisposed || _hostFileCoordinator == null) return;
            if (_hostFileDwellTimer.Interval == 1 && _hostFileCoordinator.IsDwelling &&
                !IsOriginalFilePasteTarget(_hostFileCoordinator.PendingSeq))
            {
                // A different window (possibly the same process) must earn its own dwell.
                _hostFileDwellTimer.Interval = LocalHostRemoteFileCoordinator.DefaultDwellMs;
                _hostFileDwellTimer.Start();
                return;
            }
            _hostFileCoordinator.OnDwellTimerElapsed();
        }

        private void OnFileWriteRetryTick(object sender, EventArgs e)
        {
            if (!_timersDisposed) _fileWriteRetryTimer.Stop();
            Action guestTick = _guestWriteRetryTick;
            if (guestTick != null) { guestTick(); return; }
            if (_hostFileCoordinator != null) _hostFileCoordinator.OnBusyWriteRetryTick();
        }

        private long StartLocalHostOnDemandMaterialize(uint seq, string liveFg)
        {
            long nextGen = Interlocked.Increment(ref _remoteVirtualFileGen);
            IntPtr owner = Win32Native.GetClipboardOwner();
            if (IsStagedCacheValidFor(seq, owner) && _stagedFileIsHost)
            {
                // Keep _stagedFileDispatch claimable until the yielded continuation runs so an
                // immediate PasteChord arriving before Task.Yield completes can publish synchronously once.
                _stagedPendingDwellGen = nextGen;
                AppLogger.Log(string.Format("FILE-BRIDGE dwell-confirmed staged publish on local host (fg={0} seq={1})", liveFg, seq));
                CompleteStagedHostDispatchAsync(seq, owner, nextGen);
                return nextGen;
            }
            if (_speculativeFileInFlight && _speculativeFileSeq == seq && _speculativeFileOwner == owner && _speculativeIsHost &&
                Interlocked.Read(ref _speculativePromotedGen) == 0)
            {
                _speculativeHostProbeGen = 0;
                _speculativePromotedIsEarly = false;
                Interlocked.Exchange(ref _speculativePromotedGen, nextGen);
                _readingFileSeq = seq;
                AppLogger.Log(string.Format("FILE-BRIDGE dwell-confirmed promoted prefetch on local host (fg={0} seq={1})", liveFg, seq));
                return nextGen;
            }
            var bounceCandidates = _hostFileCoordinator != null ? _hostFileCoordinator.CurrentBounceRecovery : null;
            AppLogger.Log(string.Format("FILE-BRIDGE dwell-confirmed trigger on local host (fg={0} seq={1} bounceCand={2})",
                liveFg, seq, bounceCandidates != null && bounceCandidates.Count > 0));
            StartRemoteVirtualFileDispatchAsync(seq, nextGen, true, bounceCandidates);
            return nextGen;
        }

        private async void CompleteStagedHostDispatchAsync(uint effectiveSeq, IntPtr owner, long gen)
        {
            await Task.Yield();
            if (gen != Interlocked.Read(ref _remoteVirtualFileGen) ||
                _stagedPendingDwellGen != gen ||
                _timersDisposed || _settings == null || !_settings.Enabled || !_settings.PptBridgeEnabled ||
                NativeClipboard.GetClipboardSequenceNumber() != effectiveSeq ||
                Win32Native.GetClipboardOwner() != owner ||
                _hostFileCoordinator == null || !_hostFileCoordinator.ValidatePreWriteTarget(effectiveSeq))
            {
                if (_stagedPendingDwellGen == gen) _stagedPendingDwellGen = 0;
                if (gen == Interlocked.Read(ref _remoteVirtualFileGen) && _hostFileCoordinator != null)
                    _hostFileCoordinator.OnMaterializeCompleted(effectiveSeq, gen, false);
                return;
            }
            if (!IsStagedCacheValidFor(effectiveSeq, owner) || !_stagedFileIsHost)
            {
                _stagedPendingDwellGen = 0;
                _hostFileCoordinator.OnMaterializeCompleted(effectiveSeq, gen, false);
                return;
            }
            _stagedPendingDwellGen = 0;
            DateTime arrivalUtc; Stopwatch sw;
            RemoteVirtualFileDispatchResult staged = ClaimStagedDispatch(out arrivalUtc, out sw);
            CompleteRemoteVirtualFileDispatch(staged, effectiveSeq, gen, false, true, true, arrivalUtc, sw, false);
        }

        // Silent background prefetch on plain Ctrl keydown:
        // - Only streams virtual files into a staged temp batch in memory/disk;
        // - NEVER empties/writes clipboard, NEVER shows HUD toasts, NEVER stops passive debounce/dwell timers,
        //   NEVER advances busy-write retries, and NEVER touches Explorer / remote viewers / Office / overlays.
        private bool TryStartSpeculativePrefetch()
        {
            if (_timersDisposed || _isWritingOwnClipboard || _settings == null || !_settings.Enabled || !_settings.PptBridgeEnabled)
                return false;
            uint seq = NativeClipboard.GetClipboardSequenceNumber();
            if (seq == 0 || seq == _lastOwnSequence) return false;
            if (!CanHandleRemotePaste()) return false;

            if (_readingFileSeq == seq) return false;
            if (_guestWriteRetryTick != null && _guestWriteRetrySeq == seq) return false;
            if (_hostFileCoordinator != null &&
                (_hostFileCoordinator.IsWriteRetryPending || _hostFileCoordinator.IsMaterializing) &&
                _hostFileCoordinator.PendingSeq == seq)
                return false;
            if (_hostFileCoordinator != null && _hostFileCoordinator.DeferredNoticeSeq == seq) return false;

            IntPtr owner = Win32Native.GetClipboardOwner();
            if (_speculativeFileInFlight && _speculativeFileSeq == seq && _speculativeFileOwner == owner) return true;
            if (_guestEarlyDirectRevokedGen != 0 && _guestEarlyDirectRevokedSeq == seq && _guestEarlyDirectRevokedOwner == owner) return true;
            if (IsStagedCacheValidFor(seq, owner)) return true;

            bool pendingDebounce = seq == _pendingRemoteVirtualFileSeq;
            bool pendingHost = _hostFileCoordinator != null && seq == _hostFileCoordinator.PendingSeq;
            bool unseen = seq != _lastScheduledFileSeq && seq != _lastProcessedSequence;
            if (!pendingDebounce && !pendingHost && !unseen) return false;

            bool isGuest = RemoteFilePasteBridge.IsCloudPcGuestEnvironment();
            ForegroundWindowInfo fg = NativeClipboard.GetCurrentForegroundWindowInfo();
            if (fg.Hwnd == IntPtr.Zero || NativeClipboard.IsTransientOverlayOrSelfProcess(fg.ProcessName))
                return false;
            if (!isGuest)
            {
                if (_hostFileCoordinator == null ||
                    !RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(fg.ProcessName) ||
                    NativeClipboard.GetClipboardSequenceNumber() != seq)
                    return false;
            }
            else if (RemoteFilePasteBridge.IsLocalHostFileManagerProcess(fg.ProcessName))
            {
                return false;
            }

            DiscardSpeculativeCache();
            long specGen = Interlocked.Increment(ref _speculativeFileGen);
            Interlocked.Exchange(ref _speculativePromotedGen, 0);
            _speculativePromotedIsEarly = false;
            _speculativeFileSeq = seq;
            _speculativeFileOwner = owner;
            _speculativeFileInFlight = true;
            _speculativeIsHost = !isGuest;
            var bounceCandidates = (!isGuest && _hostFileCoordinator != null) ? _hostFileCoordinator.CurrentBounceRecovery : null;
            StartSpeculativePrefetchAsync(seq, owner, specGen, isGuest, bounceCandidates);
            return true;
        }

        private async void StartSpeculativePrefetchAsync(
            uint triggerSeq, IntPtr ownerAtStart, long specGen, bool isGuest,
            List<RemoteFilePasteBridge.LocalOutgoingPathExpectation> bounceCandidates)
        {
            DateTime arrivalUtc = DateTime.UtcNow;
            Stopwatch sw = Stopwatch.StartNew();
            long activePromotedGen = 0;
            try
            {
                Func<bool> isCancelled = delegate
                {
                    if (Interlocked.Read(ref _speculativeFileGen) != specGen) return true;
                    uint cur = NativeClipboard.GetClipboardSequenceNumber();
                    if (cur == triggerSeq) return Win32Native.GetClipboardOwner() != ownerAtStart;
                    if (ownerAtStart != IntPtr.Zero && Win32Native.GetClipboardOwner() == ownerAtStart &&
                        PptClipboardBridge.HasIncomingRemoteVirtualFile())
                        return false;
                    return true;
                };

                var read = RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                    false, isCancelled, null,
                    RemoteFilePasteBridge.DefaultBatchTotalTimeoutMs, RemoteFilePasteBridge.DefaultChunkStallTimeoutMs,
                    null, true, false, true, false,
                    !isGuest ? bounceCandidates : null, triggerSeq);
                if (read.IsCompleted) await Task.Yield();
                RemoteVirtualFileDispatchResult dispatch = await read;

                activePromotedGen = Interlocked.Read(ref _speculativePromotedGen);
                bool promotedIsEarly = _speculativePromotedIsEarly;
                bool specValid = Interlocked.Read(ref _speculativeFileGen) == specGen;
                bool promotedValid = activePromotedGen != 0 && activePromotedGen == Interlocked.Read(ref _remoteVirtualFileGen);

                uint seqAfterAwait = NativeClipboard.GetClipboardSequenceNumber();
                uint effectiveSeq = triggerSeq;
                if (specValid && dispatch != null &&
                    dispatch.DelayedRenderSeqFollowed && dispatch.ObservedSequenceAfterRead == seqAfterAwait)
                {
                    effectiveSeq = seqAfterAwait;
                    // Advance matching pending debounce/host sequence without pushing the original deadline forward.
                    if (_pendingRemoteVirtualFileSeq == triggerSeq && _virtualFileOwner == ownerAtStart)
                    {
                        _pendingRemoteVirtualFileSeq = effectiveSeq;
                        _lastScheduledFileSeq = effectiveSeq;
                    }
                    if (!isGuest && _hostFileCoordinator != null)
                        _hostFileCoordinator.UpdatePendingSequenceOnDelayedRender(triggerSeq, effectiveSeq);
                    if (promotedValid && _earlyFilePasteSeq == triggerSeq)
                        _earlyFilePasteSeq = effectiveSeq;
                }

                if (!specValid || seqAfterAwait != effectiveSeq || _timersDisposed || _settings == null || !_settings.Enabled || !_settings.PptBridgeEnabled)
                {
                    if (dispatch != null && dispatch.FileResult != null) dispatch.FileResult.Discard();
                    if (promotedValid)
                    {
                        if (dispatch != null && dispatch.Error == "unconfirmed-source" &&
                            dispatch.ObservedSequenceAfterRead == seqAfterAwait && IsOriginalFilePasteTarget(triggerSeq) &&
                            ownerAtStart == Win32Native.GetClipboardOwner())
                            FinishPendingFilePaste(triggerSeq, activePromotedGen, seqAfterAwait,
                                "跨机内容有变化，上次读取已停止。若仍未就绪，请在来源端另存后重新复制");
                        if (!isGuest && activePromotedGen == Interlocked.Read(ref _remoteVirtualFileGen) && _hostFileCoordinator != null)
                            _hostFileCoordinator.OnMaterializeCompleted(effectiveSeq, activePromotedGen, false);
                    }
                    return;
                }

                // If early authorization was revoked (e.g. target switched to Explorer while in-flight),
                // demote back to silent staged cache instead of discarding a valid one-shot source.
                bool guestEarlyBlocked = isGuest && promotedValid && promotedIsEarly && !IsGuestEarlyPasteAllowedTarget();
                if (guestEarlyBlocked)
                {
                    promotedValid = false;
                    Interlocked.Exchange(ref _speculativePromotedGen, 0);
                    _speculativePromotedIsEarly = false;
                    _earlyFilePasteSeq = 0;
                    if (_readingFileSeq == triggerSeq || _readingFileSeq == effectiveSeq) _readingFileSeq = 0;
                    RestoreGuestPassiveDebounce(effectiveSeq);
                }

                // Unpromoted or demoted speculative prefetch:
                // - If Host passive 120ms probe elapsed while this prefetch was in-flight, complete passive PPT unpack
                //   or stage normal files and arm host dwell using the single in-flight result (zero second GetData!).
                // - Otherwise stage privately in memory/disk with ZERO clipboard writes or toasts.
                if (!promotedValid)
                {
                    long hostProbeGen = !isGuest ? _speculativeHostProbeGen : 0;
                    if (hostProbeGen != 0 && hostProbeGen == Interlocked.Read(ref _remoteVirtualFileGen))
                    {
                        _speculativeHostProbeGen = 0;
                        _speculativeFileInFlight = false;
                        _speculativeFileSeq = 0;
                        if (dispatch != null && (dispatch.Kind == RemoteVirtualFileKind.PptPacket ||
                            (dispatch.FileResult != null && dispatch.FileResult.DirectTicket != null)))
                        {
                            CompleteRemoteVirtualFileDispatch(dispatch, effectiveSeq, hostProbeGen, false, false, false, arrivalUtc, sw, false);
                        }
                        else if (dispatch != null && dispatch.Kind == RemoteVirtualFileKind.MaterializedFiles &&
                            dispatch.FileResult != null && dispatch.FileResult.Handled)
                        {
                            StageDispatchResult(dispatch, effectiveSeq, ownerAtStart, true, arrivalUtc, sw);
                            string fgNow = NativeClipboard.GetCurrentForegroundProcessName();
                            List<RemoteFilePasteBridge.LocalOutgoingPathExpectation> bounceRecovery =
                                dispatch.FileResult.Descriptors != null
                                    ? RemoteFilePasteBridge.TryMatchRecentOutgoingLocalPaths(dispatch.FileResult.Descriptors, arrivalUtc)
                                    : null;
                            RegisterHostFilePending(effectiveSeq, bounceRecovery, fgNow);
                        }
                        else
                        {
                            CompleteRemoteVirtualFileDispatch(dispatch, effectiveSeq, hostProbeGen, false, false, false, arrivalUtc, sw, false);
                        }
                        return;
                    }
                    if (dispatch != null &&
                        ((dispatch.Kind == RemoteVirtualFileKind.MaterializedFiles && dispatch.FileResult != null && dispatch.FileResult.Handled) ||
                         (dispatch.Kind == RemoteVirtualFileKind.PptPacket && dispatch.PptPacket != null && dispatch.PptPacket.IsBridgeFile)))
                    {
                        StageDispatchResult(dispatch, effectiveSeq, ownerAtStart, !isGuest, arrivalUtc, sw);
                    }
                    else if (dispatch != null && dispatch.FileResult != null)
                    {
                        dispatch.FileResult.Discard();
                    }
                    return;
                }

                // Promoted to explicit paste or passive timer expiry: complete visible publication once.
                _speculativeHostProbeGen = 0;
                Interlocked.Exchange(ref _speculativePromotedGen, 0);
                _speculativePromotedIsEarly = false;
                _speculativeFileInFlight = false;
                _speculativeFileSeq = 0;
                CompleteRemoteVirtualFileDispatch(dispatch, effectiveSeq, activePromotedGen, isGuest, true, !isGuest, arrivalUtc, sw, promotedIsEarly);
            }
            catch (Exception ex)
            {
                activePromotedGen = Interlocked.Read(ref _speculativePromotedGen);
                if (activePromotedGen != 0 && activePromotedGen == Interlocked.Read(ref _remoteVirtualFileGen))
                {
                    if (!isGuest && _hostFileCoordinator != null)
                        _hostFileCoordinator.OnMaterializeCompleted(triggerSeq, activePromotedGen, false);
                    NotifyFilePasteFailure(triggerSeq, activePromotedGen);
                }
                AppLogger.Log("StartSpeculativePrefetchAsync error: " + ex.Message);
            }
            finally
            {
                if (Interlocked.Read(ref _speculativeFileGen) == specGen)
                {
                    _speculativeFileInFlight = false;
                    _speculativePromotedIsEarly = false;
                    _speculativeHostProbeGen = 0;
                    long p = Interlocked.Exchange(ref _speculativePromotedGen, 0);
                    if (p != 0 && p == Interlocked.Read(ref _remoteVirtualFileGen)) _readingFileSeq = 0;
                    else if (activePromotedGen != 0 && activePromotedGen == Interlocked.Read(ref _remoteVirtualFileGen)) _readingFileSeq = 0;
                }
            }
        }

        // Explicit PasteChord (Ctrl+V / Shift+Insert) commit/acceleration:
        // - Verifies live foreground target on BOTH Host and Guest (never early-publishes in Explorer);
        // - If a matching staged prefetch is ready (including one awaiting dwell Task.Yield), claims & publishes synchronously (<1ms);
        // - If a speculative prefetch is in-flight, promotes it to publish-authorized without spawning a duplicate STA;
        // - Otherwise advances pending busy-retry/dwell/debounce directly without blocking UI or replaying keys.
        private bool TryCommitOrAcceleratePasteChord()
        {
            if (_timersDisposed || _isWritingOwnClipboard || _settings == null || !_settings.Enabled || !_settings.PptBridgeEnabled)
                return false;
            uint seq = NativeClipboard.GetClipboardSequenceNumber();
            if (seq == 0 || seq == _lastOwnSequence) return false;
            if (!CanHandleRemotePaste()) return false;

            bool isGuest = RemoteFilePasteBridge.IsCloudPcGuestEnvironment();
            IntPtr owner = Win32Native.GetClipboardOwner();
            ForegroundWindowInfo fg = NativeClipboard.GetCurrentForegroundWindowInfo();
            if (fg.Hwnd == IntPtr.Zero || NativeClipboard.IsTransientOverlayOrSelfProcess(fg.ProcessName) ||
                NativeClipboard.GetClipboardSequenceNumber() != seq)
                return false;

            if (isGuest)
            {
                if (RemoteFilePasteBridge.IsLocalHostFileManagerProcess(fg.ProcessName) &&
                    !(WaitingForFilePaste && !_stagedFileIsHost && IsStagedCacheValidFor(seq, owner)))
                {
                    RevokeGuestEarlyAuthorizationOnNonTarget();
                    return false;
                }
            }
            else
            {
                if (_hostFileCoordinator == null ||
                    !RemoteFilePasteBridge.ShouldMaterializeRemoteFilesForLocalTarget(fg.ProcessName))
                    return false;
            }

            if (_guestWriteRetryTick != null && _guestWriteRetrySeq == seq)
            {
                _guestWriteRetryTick();
                return true;
            }
            if (_hostFileCoordinator != null && _hostFileCoordinator.IsWriteRetryPending && _hostFileCoordinator.PendingSeq == seq)
            {
                _hostFileCoordinator.OnBusyWriteRetryTick();
                return true;
            }
            if (!isGuest && _hostFileCoordinator != null && _hostFileCoordinator.IsMaterializing && _hostFileCoordinator.PendingSeq == seq)
            {
                // Dwell already armed a yielded staged handoff: synchronously claim & publish NOW so V never gets an empty paste!
                if (_stagedPendingDwellGen != 0 && IsStagedCacheValidFor(seq, owner) && _stagedFileIsHost)
                {
                    long claimGen = _stagedPendingDwellGen;
                    _stagedPendingDwellGen = 0;
                    DateTime arrivalUtc; Stopwatch sw;
                    RemoteVirtualFileDispatchResult staged = ClaimStagedDispatch(out arrivalUtc, out sw);
                    CompleteRemoteVirtualFileDispatch(staged, seq, claimGen, false, true, true, arrivalUtc, sw, true, fg);
                    return true;
                }
                return true;
            }
            if (_readingFileSeq == seq) return true;

            // 1. Staged prefetch already materialized on disk -> verify live seq/owner/target and publish synchronously!
            if (IsStagedCacheValidFor(seq, owner) && _stagedFileIsHost == !isGuest)
            {
                if (!_timersDisposed && _remoteVirtualFileDebounceTimer != null) _remoteVirtualFileDebounceTimer.Stop();
                _pendingRemoteVirtualFileSeq = 0;
                _pendingRemoteVirtualFileGen = 0;
                _lastScheduledFileSeq = seq;
                _virtualFileOwner = owner;
                _stagedPendingDwellGen = 0;

                long gen = Interlocked.Increment(ref _remoteVirtualFileGen);
                if (!isGuest && !_hostFileCoordinator.AdoptInFlightMaterialize(seq, fg.ProcessName, gen))
                    return false;
                DateTime arrivalUtc; Stopwatch sw;
                RemoteVirtualFileDispatchResult staged = ClaimStagedDispatch(out arrivalUtc, out sw);
                CompleteRemoteVirtualFileDispatch(staged, seq, gen, isGuest, true, !isGuest, arrivalUtc, sw, true, fg);
                return true;
            }

            // 2. Speculative prefetch or revoked guest direct read still in-flight -> promote in place (0 duplicate STA reads!).
            if (_speculativeFileInFlight && _speculativeFileSeq == seq && _speculativeFileOwner == owner &&
                _speculativeIsHost == !isGuest && Interlocked.Read(ref _speculativePromotedGen) == 0)
            {
                if (!_timersDisposed && _remoteVirtualFileDebounceTimer != null) _remoteVirtualFileDebounceTimer.Stop();
                _pendingRemoteVirtualFileSeq = 0;
                _pendingRemoteVirtualFileGen = 0;
                _lastScheduledFileSeq = seq;
                _virtualFileOwner = owner;
                _speculativeHostProbeGen = 0;

                long gen = Interlocked.Increment(ref _remoteVirtualFileGen);
                if (!isGuest && !_hostFileCoordinator.AdoptInFlightMaterialize(seq, fg.ProcessName, gen))
                    return false;
                _speculativePromotedIsEarly = true;
                Interlocked.Exchange(ref _speculativePromotedGen, gen);
                _readingFileSeq = seq;
                return true;
            }
            if (isGuest && _guestEarlyDirectRevokedGen != 0 && _guestEarlyDirectRevokedSeq == seq &&
                _guestEarlyDirectRevokedOwner == owner && Interlocked.Read(ref _guestEarlyDirectPromotedGen) == 0)
            {
                if (!_timersDisposed && _remoteVirtualFileDebounceTimer != null) _remoteVirtualFileDebounceTimer.Stop();
                _pendingRemoteVirtualFileSeq = 0;
                _pendingRemoteVirtualFileGen = 0;
                _lastScheduledFileSeq = seq;
                _virtualFileOwner = owner;

                long gen = Interlocked.Increment(ref _remoteVirtualFileGen);
                _guestEarlyDirectPromotedIsEarly = true;
                Interlocked.Exchange(ref _guestEarlyDirectPromotedGen, gen);
                _readingFileSeq = seq;
                return true;
            }

            bool pendingDebounce = seq == _pendingRemoteVirtualFileSeq;
            bool pendingHost = _hostFileCoordinator != null && seq == _hostFileCoordinator.PendingSeq;
            bool pendingNotice = _hostFileCoordinator != null && seq == _hostFileCoordinator.DeferredNoticeSeq;
            if (pendingNotice)
            {
                _hostFileCoordinator.OnPasteIntentInTarget();
                return false;
            }
            bool unseen = seq != _lastScheduledFileSeq && seq != _lastProcessedSequence;
            if (!pendingDebounce && !pendingHost && !unseen) return false;

            if (isGuest)
            {
                if (!_timersDisposed && _remoteVirtualFileDebounceTimer != null) _remoteVirtualFileDebounceTimer.Stop();
                _pendingRemoteVirtualFileSeq = 0;
                _pendingRemoteVirtualFileGen = 0;
                _lastScheduledFileSeq = seq;
                _virtualFileOwner = owner;
                long gen = Interlocked.Increment(ref _remoteVirtualFileGen);
                _guestEarlyDirectGen = gen;
                _guestEarlyDirectSeq = seq;
                _guestEarlyDirectOwner = owner;
                StartRemoteVirtualFileDispatchAsync(seq, gen, true, null, true);
                return true;
            }

            if (!_timersDisposed && _remoteVirtualFileDebounceTimer != null) _remoteVirtualFileDebounceTimer.Stop();
            _pendingRemoteVirtualFileSeq = 0;
            _pendingRemoteVirtualFileGen = 0;
            _lastScheduledFileSeq = seq;
            _virtualFileOwner = owner;

            if (pendingHost)
            {
                _hostFileCoordinator.OnPasteIntentInTarget();
                return _hostFileCoordinator.IsMaterializing;
            }
            return _hostFileCoordinator.TryStartDirectMaterialize(seq, fg.ProcessName);
        }

        private void OnRemoteVirtualFileDebounceTick(object sender, EventArgs e)
        {
            if (!_timersDisposed) _remoteVirtualFileDebounceTimer.Stop();
            if (!_timersDisposed && _remoteVirtualFileDebounceTimer.Interval == 1 &&
                _pendingRemoteVirtualFileSeq != 0 && !IsOriginalFilePasteTarget(_pendingRemoteVirtualFileSeq))
            {
                _remoteVirtualFileDebounceTimer.Interval = RemoteVirtualFileDebounceMs;
                _remoteVirtualFileDebounceTimer.Start();
                return;
            }
            long gen = _pendingRemoteVirtualFileGen; uint scheduledSeq = _pendingRemoteVirtualFileSeq;
            _pendingRemoteVirtualFileGen = 0; _pendingRemoteVirtualFileSeq = 0;
            if (!_settings.Enabled || !_settings.PptBridgeEnabled || gen == 0 || gen != Interlocked.Read(ref _remoteVirtualFileGen)) return;
            uint seqNow = NativeClipboard.GetClipboardSequenceNumber();
            if (seqNow != scheduledSeq || Win32Native.GetClipboardOwner() != _virtualFileOwner)
            {
                // The timer can see B before its clipboard notification. Reclassify
                // the new source (including WeChat cuts) instead of inheriting A's route.
                OnClipboardChanged();
                return;
            }
            if (seqNow == _lastOwnSequence || seqNow == _lastProcessedSequence || !CanHandleRemotePaste()) return;
            bool isGuest = RemoteFilePasteBridge.IsCloudPcGuestEnvironment();
            IntPtr owner = Win32Native.GetClipboardOwner();

            // Reuse any valid staged PPT packet on BOTH Host and Guest (zero second GetData across 120ms!).
            if (IsStagedCacheValidFor(seqNow, owner) && (_stagedFileDispatch.Kind == RemoteVirtualFileKind.PptPacket ||
                (_stagedFileDispatch.FileResult!=null && _stagedFileDispatch.FileResult.DirectTicket!=null)))
            {
                DateTime arrivalUtc; Stopwatch sw;
                RemoteVirtualFileDispatchResult stagedPpt = ClaimStagedDispatch(out arrivalUtc, out sw);
                CompleteRemoteVirtualFileDispatch(stagedPpt, seqNow, gen, isGuest, isGuest, false, arrivalUtc, sw, false);
                return;
            }

            if (isGuest)
            {
                if (IsStagedCacheValidFor(seqNow, owner) && !_stagedFileIsHost)
                {
                    DateTime arrivalUtc; Stopwatch sw;
                    RemoteVirtualFileDispatchResult staged = ClaimStagedDispatch(out arrivalUtc, out sw);
                    CompleteRemoteVirtualFileDispatch(staged, seqNow, gen, true, true, false, arrivalUtc, sw, false);
                    return;
                }
                if (_speculativeFileInFlight && _speculativeFileSeq == seqNow && _speculativeFileOwner == owner && !_speculativeIsHost &&
                    Interlocked.Read(ref _speculativePromotedGen) == 0)
                {
                    _speculativePromotedIsEarly = false;
                    Interlocked.Exchange(ref _speculativePromotedGen, gen);
                    _readingFileSeq = seqNow;
                    return;
                }
                if (_guestEarlyDirectRevokedGen != 0 && _guestEarlyDirectRevokedSeq == seqNow && _guestEarlyDirectRevokedOwner == owner &&
                    Interlocked.Read(ref _guestEarlyDirectPromotedGen) == 0)
                {
                    _guestEarlyDirectPromotedIsEarly = false;
                    Interlocked.Exchange(ref _guestEarlyDirectPromotedGen, gen);
                    _readingFileSeq = seqNow;
                    return;
                }
            }
            else if (_hostFileCoordinator != null)
            {
                if (IsOriginalFilePasteTarget(seqNow))
                {
                    string liveFg = NativeClipboard.GetCurrentForegroundProcessName();
                    if (_hostFileCoordinator.TryStartDirectMaterialize(seqNow, liveFg)) return;
                }
                else if (IsStagedCacheValidFor(seqNow, owner) && _stagedFileIsHost &&
                    _stagedFileDispatch.Kind == RemoteVirtualFileKind.MaterializedFiles &&
                    _stagedFileDispatch.FileResult != null && _stagedFileDispatch.FileResult.Descriptors != null)
                {
                    string fgNow = NativeClipboard.GetCurrentForegroundProcessName();
                    List<RemoteFilePasteBridge.LocalOutgoingPathExpectation> bounceRecovery =
                        RemoteFilePasteBridge.TryMatchRecentOutgoingLocalPaths(_stagedFileDispatch.FileResult.Descriptors, _stagedFileArrivalUtc);
                    RegisterHostFilePending(seqNow, bounceRecovery, fgNow);
                    return;
                }
                else if (_speculativeFileInFlight && _speculativeFileSeq == seqNow && _speculativeFileOwner == owner &&
                    _speculativeIsHost && Interlocked.Read(ref _speculativePromotedGen) == 0)
                {
                    // Share the in-flight Host speculative read across the 120ms boundary for BOTH slow PPT and ZIP!
                    _speculativeHostProbeGen = gen;
                    return;
                }
            }
            StartRemoteVirtualFileDispatchAsync(seqNow, gen, isGuest);
        }

        internal static string FormatFileReadyNotice(RemoteFileMaterializeResult fileRes, bool early)
        {
            if (fileRes != null && fileRes.UsedDeclaredLength)
                return "跨机文件已按来源声明长度保存（仅内存块未核实尾长，存在截短风险，重要文件请核对原件或另存拖入/打包 ZIP 再复制）" +
                    (early ? "；若未贴出，请再按 Ctrl+V" : "");
            return early ? "跨机文件已就绪，若未贴出，请再按 Ctrl+V" :
                RemoteFilePasteBridge.FormatReadyToastText(fileRes != null ? fileRes.LocalFilePaths : null, fileRes != null ? fileRes.TotalBytes : 0L);
        }

        internal static string FormatFileLengthRejectNotice(string err)
        {
            if (string.IsNullOrEmpty(err)) return null;
            if (err=="link-verification-failed" || err=="office-package-invalid")
                return "跨机文件未通过完整性校验，请在来源端重新复制";
            if (err == "empty-document")
                return "收到的文档为 0 字节，请确认源文件已下载完成后重新复制";
            if (err == "hglobal-length-unconfirmed")
                return "跨机文件长度无法确认（内存块含额外数据），已保留原剪贴板内容；请另存后拖入或打包 ZIP 再复制";
            if (err == "hglobal-invalid-7z-header")
                return "跨机 7z 压缩包头部校验异常，已中止并保留原剪贴板内容；请重新复制或直接拖入";
            if (err == "hglobal-ambiguous-zip-end" ||
                err.IndexOf(":zip-end", StringComparison.Ordinal) >= 0 ||
                err.IndexOf(":7z-end", StringComparison.Ordinal) >= 0 ||
                err == "file-medium-mismatch" ||
                err.StartsWith("hglobal-overrun", StringComparison.Ordinal) ||
                err.StartsWith("hglobal-truncated", StringComparison.Ordinal) ||
                err.StartsWith("istream-overrun", StringComparison.Ordinal) ||
                err.StartsWith("istream-truncated", StringComparison.Ordinal))
                return "跨机文件长度校验冲突，已中止并保留原剪贴板内容；请重新复制或直接拖入";
            return null;
        }

        private async void StartRemoteVirtualFileDispatchAsync(
            uint triggerSeq, long gen, bool? allowNormalFileOverride = null,
            List<RemoteFilePasteBridge.LocalOutgoingPathExpectation> bounceCandidates = null, bool earlyAuthorized = false)
        {
            bool isGuest = RemoteFilePasteBridge.IsCloudPcGuestEnvironment();
            bool allowNormal = allowNormalFileOverride.HasValue ? allowNormalFileOverride.Value : isGuest;
            bool isHostOnDemand = !isGuest && allowNormal;
            DateTime arrivalUtc = DateTime.UtcNow;
            _readingFileSeq = triggerSeq;
            IntPtr ownerAtStart = Win32Native.GetClipboardOwner();
            long specGenAtStart = Interlocked.Read(ref _speculativeFileGen);
            long activeDirectPromotedGen = 0;
            try
            {
                bool singleAttemptFileMgrProbe = !isGuest && !allowNormal &&
                    RemoteFilePasteBridge.IsLocalHostFileManagerProcess(NativeClipboard.GetCurrentForegroundProcessName());

                Func<bool> isCancelled = delegate
                {
                    if (Interlocked.Read(ref _remoteVirtualFileGen) != gen)
                    {
                        if (!(isGuest && earlyAuthorized && _guestEarlyDirectRevokedGen == gen &&
                              Interlocked.Read(ref _speculativeFileGen) == specGenAtStart))
                            return true;
                    }
                    uint cur = NativeClipboard.GetClipboardSequenceNumber();
                    if (cur == triggerSeq) return Win32Native.GetClipboardOwner() != ownerAtStart;
                    // Defer same-window changes to the STA, which must verify OLE identity before following.
                    if (ownerAtStart != IntPtr.Zero && Win32Native.GetClipboardOwner() == ownerAtStart &&
                        PptClipboardBridge.HasIncomingRemoteVirtualFile())
                        return false;
                    return true;
                };

                Stopwatch sw = Stopwatch.StartNew();
                // The viewer can send our own WeChat snapshot back when focus
                // returns to the sender. Both directions must verify that echo.
                var read = RemoteFilePasteBridge.DispatchRemoteVirtualFileStaAsync(
                    false, isCancelled, null,
                    RemoteFilePasteBridge.DefaultBatchTotalTimeoutMs, RemoteFilePasteBridge.DefaultChunkStallTimeoutMs,
                    null, allowNormal, false, true, singleAttemptFileMgrProbe,
                    isHostOnDemand ? bounceCandidates : null, triggerSeq);
                // Even an immediately completed STA read must let the caller install its
                // generation and return from the paste callback before publishing.
                if (read.IsCompleted) await Task.Yield();
                RemoteVirtualFileDispatchResult dispatch = await read;

                uint seqAfterAwait = NativeClipboard.GetClipboardSequenceNumber();
                uint effectiveSeq = triggerSeq;
                if (isGuest && earlyAuthorized && _guestEarlyDirectRevokedGen == gen)
                {
                    activeDirectPromotedGen = Interlocked.Exchange(ref _guestEarlyDirectPromotedGen, 0);
                    bool promotedEarly = _guestEarlyDirectPromotedIsEarly;
                    _guestEarlyDirectPromotedIsEarly = false;
                    _guestEarlyDirectRevokedGen = 0;
                    _guestEarlyDirectRevokedSeq = 0;
                    _guestEarlyDirectRevokedOwner = IntPtr.Zero;

                    bool sameSourceValid = Interlocked.Read(ref _speculativeFileGen) == specGenAtStart &&
                        !_timersDisposed && _settings != null && _settings.Enabled && _settings.PptBridgeEnabled &&
                        ownerAtStart == Win32Native.GetClipboardOwner() && PptClipboardBridge.HasIncomingRemoteVirtualFile();
                    if (sameSourceValid && dispatch != null &&
                        dispatch.DelayedRenderSeqFollowed && dispatch.ObservedSequenceAfterRead == seqAfterAwait)
                    {
                        effectiveSeq = seqAfterAwait;
                        if (_pendingRemoteVirtualFileSeq == triggerSeq && _virtualFileOwner == ownerAtStart)
                        {
                            _pendingRemoteVirtualFileSeq = effectiveSeq;
                            _lastScheduledFileSeq = effectiveSeq;
                        }
                        if (activeDirectPromotedGen != 0 && _earlyFilePasteSeq == triggerSeq)
                            _earlyFilePasteSeq = effectiveSeq;
                    }
                    if (!sameSourceValid || seqAfterAwait != effectiveSeq)
                    {
                        if (dispatch != null && dispatch.FileResult != null) dispatch.FileResult.Discard();
                        return;
                    }
                    if (activeDirectPromotedGen != 0 && activeDirectPromotedGen == Interlocked.Read(ref _remoteVirtualFileGen))
                    {
                        if (promotedEarly && !IsGuestEarlyPasteAllowedTarget())
                        {
                            _earlyFilePasteSeq = 0;
                            if (dispatch != null &&
                                ((dispatch.Kind == RemoteVirtualFileKind.MaterializedFiles && dispatch.FileResult != null && dispatch.FileResult.Handled) ||
                                 (dispatch.Kind == RemoteVirtualFileKind.PptPacket && dispatch.PptPacket != null && dispatch.PptPacket.IsBridgeFile)))
                            {
                                StageDispatchResult(dispatch, effectiveSeq, ownerAtStart, false, arrivalUtc, sw);
                            }
                            else if (dispatch != null && dispatch.FileResult != null)
                            {
                                dispatch.FileResult.Discard();
                            }
                            RestoreGuestPassiveDebounce(effectiveSeq);
                            return;
                        }
                        CompleteRemoteVirtualFileDispatch(dispatch, effectiveSeq, activeDirectPromotedGen, true, true, false, arrivalUtc, sw, promotedEarly);
                        return;
                    }
                    if (dispatch != null &&
                        ((dispatch.Kind == RemoteVirtualFileKind.MaterializedFiles && dispatch.FileResult != null && dispatch.FileResult.Handled) ||
                         (dispatch.Kind == RemoteVirtualFileKind.PptPacket && dispatch.PptPacket != null && dispatch.PptPacket.IsBridgeFile)))
                    {
                        StageDispatchResult(dispatch, effectiveSeq, ownerAtStart, false, arrivalUtc, sw);
                    }
                    else if (dispatch != null && dispatch.FileResult != null)
                    {
                        dispatch.FileResult.Discard();
                    }
                    return;
                }

                if (gen == Interlocked.Read(ref _remoteVirtualFileGen) && dispatch != null &&
                    dispatch.DelayedRenderSeqFollowed && dispatch.ObservedSequenceAfterRead == seqAfterAwait)
                {
                    effectiveSeq = seqAfterAwait;
                    if (_earlyFilePasteSeq == triggerSeq) _earlyFilePasteSeq = effectiveSeq;
                    if (isHostOnDemand) _hostFileCoordinator.UpdatePendingSequenceOnDelayedRender(triggerSeq, effectiveSeq);
                }

                if (gen != Interlocked.Read(ref _remoteVirtualFileGen) || seqAfterAwait != effectiveSeq)
                {
                    if (dispatch != null && dispatch.FileResult != null) dispatch.FileResult.Discard();
                    if (dispatch != null && dispatch.Error == "unconfirmed-source" &&
                        dispatch.ObservedSequenceAfterRead == seqAfterAwait && IsOriginalFilePasteTarget(triggerSeq) &&
                        ownerAtStart == Win32Native.GetClipboardOwner())
                        FinishPendingFilePaste(triggerSeq, gen, seqAfterAwait,
                            "跨机内容有变化，上次读取已停止。若仍未就绪，请在来源端另存后重新复制");
                    if (isHostOnDemand && gen == Interlocked.Read(ref _remoteVirtualFileGen))
                        _hostFileCoordinator.OnMaterializeCompleted(effectiveSeq, gen, false);
                    return;
                }

                if (_guestEarlyDirectGen == gen) { _guestEarlyDirectGen = 0; _guestEarlyDirectSeq = 0; _guestEarlyDirectOwner = IntPtr.Zero; }
                CompleteRemoteVirtualFileDispatch(dispatch, effectiveSeq, gen, isGuest, allowNormal, isHostOnDemand, arrivalUtc, sw, earlyAuthorized);
            }
            catch (Exception ex)
            {
                if (isHostOnDemand && gen == Interlocked.Read(ref _remoteVirtualFileGen))
                    _hostFileCoordinator.OnMaterializeCompleted(triggerSeq, gen, false);
                NotifyFilePasteFailure(triggerSeq, gen);
                AppLogger.Log("StartRemoteVirtualFileDispatchAsync error: " + ex.Message);
            }
            finally
            {
                if (_guestEarlyDirectGen == gen) { _guestEarlyDirectGen = 0; _guestEarlyDirectSeq = 0; _guestEarlyDirectOwner = IntPtr.Zero; }
                if (_guestEarlyDirectRevokedGen == gen)
                {
                    _guestEarlyDirectRevokedGen = 0;
                    _guestEarlyDirectRevokedSeq = 0;
                    _guestEarlyDirectRevokedOwner = IntPtr.Zero;
                    _guestEarlyDirectPromotedIsEarly = false;
                    long p = Interlocked.Exchange(ref _guestEarlyDirectPromotedGen, 0);
                    if (p != 0 && p == Interlocked.Read(ref _remoteVirtualFileGen)) _readingFileSeq = 0;
                }
                if (activeDirectPromotedGen != 0 && activeDirectPromotedGen == Interlocked.Read(ref _remoteVirtualFileGen)) _readingFileSeq = 0;
                if (gen == Interlocked.Read(ref _remoteVirtualFileGen)) _readingFileSeq = 0;
            }
        }

        private void CompleteRemoteVirtualFileDispatch(
            RemoteVirtualFileDispatchResult dispatch, uint effectiveSeq, long gen,
            bool isGuest, bool allowNormal, bool isHostOnDemand, DateTime arrivalUtc, Stopwatch sw, bool earlyAuthorized = false,
            ForegroundWindowInfo? immediatePasteTarget = null)
        {
            if (dispatch == null)
            {
                if (isHostOnDemand) _hostFileCoordinator.OnMaterializeCompleted(effectiveSeq, gen, false);
                NotifyFilePasteFailure(effectiveSeq, gen);
                return;
            }

            if (dispatch.Kind == RemoteVirtualFileKind.PptPacket)
            {
                bool guestEarlyPpt = isGuest && earlyAuthorized;
                IntPtr pptSourceOwner = Win32Native.GetClipboardOwner();
                Func<bool> pptPreWriteGuard = guestEarlyPpt
                    ? (Func<bool>)delegate
                    {
                        return !_timersDisposed && _settings != null && _settings.Enabled && _settings.PptBridgeEnabled &&
                            gen == Interlocked.Read(ref _remoteVirtualFileGen) &&
                            IsGuestEarlyPasteAllowedTarget();
                    }
                    : null;
                if (guestEarlyPpt && !pptPreWriteGuard())
                {
                    _earlyFilePasteSeq = 0;
                    StageDispatchResult(dispatch, effectiveSeq, pptSourceOwner, false, arrivalUtc, sw);
                    RestoreGuestPassiveDebounce(effectiveSeq);
                    return;
                }
                if (isHostOnDemand) _hostFileCoordinator.OnMaterializeCompleted(effectiveSeq, gen, false);
                PptDecodedPacket pkt = dispatch.PptPacket;
                if (pkt != null && !pkt.IsBridgeFile) { _lastProcessedSequence = effectiveSeq; return; }
                PptUnpackResult unpackRes;
                _isWritingOwnClipboard = true;
                try
                {
                    unpackRes = PptClipboardBridge.CompleteUnpackOnCallerThread(_listener.Handle, pkt, sw, effectiveSeq, pptPreWriteGuard);
                    if (unpackRes != null && unpackRes.Handled) { _lastOwnSequence = _lastProcessedSequence = unpackRes.NewSequence; _lastUnpackedPptPacket = unpackRes.DecodedPacket; _lastUnpackedPptUtc = DateTime.UtcNow; }
                }
                finally { _isWritingOwnClipboard = false; }
                if (unpackRes != null && unpackRes.Handled)
                {
                    _pptBridgeCount++;
                    if (IsOriginalFilePasteTarget(effectiveSeq))
                        AppleHudToast.ShowNear("跨机幻灯片已就绪，若未贴出，请再按 Ctrl+V", Cursor.Position);
                    _earlyFilePasteSeq = 0;
                    UpdateUiState(string.Format("跨机{0}已还原 · {1}KB ({2}ms)", unpackRes.SummaryKind, Math.Max(1, unpackRes.RawBytes / 1024), unpackRes.ElapsedMs));
                    AppLogger.Log(string.Format("OK [PPT-UNPACK-v2] kind={0} fmts={1} raw={2}B {3}ms", unpackRes.SummaryKind, unpackRes.FormatCount, unpackRes.RawBytes, unpackRes.ElapsedMs));
                }
                else if (guestEarlyPpt && unpackRes != null && unpackRes.Error == "target-changed" &&
                    NativeClipboard.GetClipboardSequenceNumber() == effectiveSeq &&
                    Win32Native.GetClipboardOwner() == pptSourceOwner &&
                    PptClipboardBridge.HasIncomingRemoteVirtualFile())
                {
                    _earlyFilePasteSeq = 0;
                    StageDispatchResult(dispatch, effectiveSeq, pptSourceOwner, false, arrivalUtc, sw);
                    RestoreGuestPassiveDebounce(effectiveSeq);
                }
                else NotifyFilePasteFailure(effectiveSeq, gen);
                return;
            }

            if (dispatch.Kind == RemoteVirtualFileKind.IgnoredOwnPptEcho || dispatch.Kind == RemoteVirtualFileKind.Skipped)
            {
                _lastProcessedSequence = effectiveSeq;
                if (dispatch.Kind == RemoteVirtualFileKind.Skipped && dispatch.FileResult != null)
                {
                    if (!isGuest && dispatch.FileResult.SkipReason == "local-host-passthrough")
                    {
                        string rejectReason = null; long declaredBytes = 0;
                        string fgNow = NativeClipboard.GetCurrentForegroundProcessName();
                        if (dispatch.FileResult.Descriptors != null && dispatch.FileResult.Descriptors.Count > 0 &&
                            RemoteFilePasteBridge.ValidateDescriptorsForMaterialization(dispatch.FileResult.Descriptors, out rejectReason, out declaredBytes))
                        {
                            List<RemoteFilePasteBridge.LocalOutgoingPathExpectation> bounceRecovery =
                                RemoteFilePasteBridge.TryMatchRecentOutgoingLocalPaths(dispatch.FileResult.Descriptors, arrivalUtc);
                            var desc = dispatch.FileResult.Descriptors[0];
                            if (dispatch.FileResult.Descriptors.Count == 1 && desc.RawFileName != null &&
                                desc.RawFileName.EndsWith(".pptx", StringComparison.OrdinalIgnoreCase))
                            {
                                _remotePptxSeq = effectiveSeq;
                                _remotePptx = desc;
                            }
                            RegisterHostFilePending(effectiveSeq, bounceRecovery, fgNow);
                            AppLogger.Log(string.Format("FILE-BRIDGE deferred on local host (fg={0} files={1} seq={2} dwell={3} localBounce={4})",
                                string.IsNullOrEmpty(fgNow) ? "none" : fgNow, dispatch.FileResult.Descriptors.Count, effectiveSeq,
                                _hostFileCoordinator.IsDwelling, bounceRecovery != null));
                        }
                        else if (!string.IsNullOrEmpty(rejectReason))
                        {
                            AppLogger.Log("FILE-BRIDGE deferred-reject on local host: " + rejectReason);
                            string notice = RemoteFilePasteBridge.FormatSkipNoticeText(rejectReason, dispatch.FileResult.Descriptors, declaredBytes);
                            if (!string.IsNullOrEmpty(notice))
                                _hostFileCoordinator.RegisterSkippedNotice(effectiveSeq, rejectReason, notice, fgNow);
                            else NotifyFilePasteFailure(effectiveSeq, gen);
                        }
                        return;
                    }
                    if (!isGuest && dispatch.FileResult.SkipReason == "local-host-filemgr-busy")
                    {
                        string fgNow = NativeClipboard.GetCurrentForegroundProcessName();
                        RegisterHostFilePending(effectiveSeq, null, fgNow);
                        AppLogger.Log(string.Format("FILE-BRIDGE backed off on busy file manager (fg={0} seq={1}, pending preserved)",
                            string.IsNullOrEmpty(fgNow) ? "none" : fgNow, effectiveSeq));
                        return;
                    }
                    string reason = dispatch.FileResult.SkipReason ?? "";
                    AppLogger.Log("FILE-BRIDGE skipped: " + reason);
                    if (isHostOnDemand) _hostFileCoordinator.Reset();
                    string skip = RemoteFilePasteBridge.FormatSkipNoticeText(reason, dispatch.FileResult.Descriptors, 0);
                    if (!string.IsNullOrEmpty(skip))
                    {
                        if (reason == "exceeds-100mb-limit") UpdateUiState("跨机文件超100MB上限");
                        if (IsOriginalFilePasteTarget(effectiveSeq))
                            FinishPendingFilePaste(effectiveSeq, gen, effectiveSeq, skip);
                        else RememberFileWarning(effectiveSeq, skip);
                    }
                    else if (reason.EndsWith("-dedup", StringComparison.Ordinal) || reason.EndsWith("-echo", StringComparison.Ordinal))
                        FinishPendingFilePaste(effectiveSeq, gen, effectiveSeq, "跨机文件未就绪，已忽略重复内容。请直接拖入文件或稍后重新复制");
                    else NotifyFilePasteFailure(effectiveSeq, gen);
                }
                else
                {
                    if (isHostOnDemand) _hostFileCoordinator.Reset();
                    NotifyFilePasteFailure(effectiveSeq, gen);
                }
                return;
            }

            if (dispatch.Kind == RemoteVirtualFileKind.MaterializedFiles && dispatch.FileResult != null && dispatch.FileResult.Handled)
            {
                RemoteFileMaterializeResult fileRes = dispatch.FileResult;
                // Only a verified response to this exact request can skip foreground
                // gating. Explorer keeps exclusive access to native FileContents.
                bool direct = !string.IsNullOrEmpty(fileRes.DirectTicket);
                IntPtr sourceOwner = Win32Native.GetClipboardOwner();
                // A key during the read applies only to the window that received it.
                // A synchronous claim already carries the foreground captured at the key.
                if (fileRes.AwaitPaste && !immediatePasteTarget.HasValue &&
                    (sourceOwner != _earlyFilePasteOwner || !IsOriginalFilePasteTarget(effectiveSeq)))
                {
                    _earlyFilePasteSeq = 0;
                    if (isHostOnDemand) _hostFileCoordinator.Reset();
                    if (!_timersDisposed && _settings.Enabled && _settings.PptBridgeEnabled &&
                        gen == Interlocked.Read(ref _remoteVirtualFileGen) && NativeClipboard.GetClipboardSequenceNumber() == effectiveSeq &&
                        sourceOwner == _virtualFileOwner && PptClipboardBridge.HasIncomingRemoteVirtualFile())
                        StageDispatchResult(dispatch, effectiveSeq, sourceOwner, !isGuest, arrivalUtc, sw);
                    else fileRes.Discard();
                    return;
                }
                ForegroundWindowInfo repeatTarget = immediatePasteTarget ?? _earlyFilePasteTarget;
                // A consumer may open HDROP long after publication. Keep the verified
                // incoming bytes for both first delivery and retries, release user files now.
                fileRes.UseIncomingSnapshot();
                Func<bool> preWriteGuard = delegate
                {
                    if (fileRes.AwaitPaste)
                    {
                        var live = NativeClipboard.GetCurrentForegroundWindowInfo();
                        if (live.Hwnd == IntPtr.Zero || live.Hwnd != repeatTarget.Hwnd || live.ProcessId != repeatTarget.ProcessId ||
                            !string.Equals(live.ProcessName, repeatTarget.ProcessName, StringComparison.OrdinalIgnoreCase) ||
                            sourceOwner != _virtualFileOwner || Win32Native.GetClipboardOwner() != sourceOwner ||
                            !PptClipboardBridge.HasIncomingRemoteVirtualFile()) return false;
                    }
                    return !_timersDisposed && _settings.Enabled && _settings.PptBridgeEnabled &&
                        Win32Native.GetClipboardOwner() == sourceOwner &&
                        gen == Interlocked.Read(ref _remoteVirtualFileGen) &&
                        (direct ? sourceOwner==_virtualFileOwner && PptClipboardBridge.HasIncomingRemoteVirtualFile() :
                         isGuest ? (!earlyAuthorized || fileRes.AwaitPaste || IsGuestEarlyPasteAllowedTarget())
                                 : _hostFileCoordinator.ValidatePreWriteTarget(effectiveSeq));
                };

                uint refusedSequence = 0, deliveredSequence = 0;
                Func<ClipboardWriteStatus> tryWriteOnce = delegate
                {
                    uint newSeq;
                    ClipboardWriteStatus st = ClipboardWriteStatus.Failed;
                    _isWritingOwnClipboard = true;
                    try
                    {
                        st = RemoteFilePasteBridge.WriteDropFilesToClipboardWithStatus(_listener.Handle, fileRes.LocalFilePaths, effectiveSeq, out newSeq, preWriteGuard);
                        if (st == ClipboardWriteStatus.Success)
                        {
                            deliveredSequence = _lastOwnSequence = _lastProcessedSequence = newSeq;
                            RemoteFilePasteBridge.RecordMaterializedRemoteFiles(fileRes.Descriptors, fileRes.ActualFileSizes, fileRes.ActualFileSha256s);
                        }
                        else if (st == ClipboardWriteStatus.Failed) refusedSequence = newSeq;
                    }
                    catch (IOException ex) { AppLogger.Log("FILE-BRIDGE write interrupted: " + ex.Message); }
                    finally { _isWritingOwnClipboard = false; }
                    return st;
                };

                Action onWriteSucceeded = delegate
                {
                    if (gen != Interlocked.Read(ref _remoteVirtualFileGen) || _timersDisposed ||
                        NativeClipboard.GetOwnedSequence(_listener.Handle) != deliveredSequence) return;
                    _remoteFileBridgeCount++;
                    UpdateUiState(RemoteFilePasteBridge.FormatTrayStatusText(fileRes.LocalFilePaths, fileRes.TotalBytes, fileRes.ElapsedMs));
                    bool early = IsOriginalFilePasteTarget(effectiveSeq);
                    _earlyFilePasteSeq = 0;
                    if (early || (fileRes.UsedDeclaredLength && immediatePasteTarget.HasValue))
                        AppleHudToast.ShowNear(FormatFileReadyNotice(fileRes, early), Cursor.Position);
                    else if (fileRes.UsedDeclaredLength)
                        RememberFileWarning(deliveredSequence, FormatFileReadyNotice(fileRes, false));
                    if (direct)
                    {
                        _shadowFolder = fileRes.BatchDir;
                        _shadowFolderSeq = deliveredSequence;
                        AppLogger.Log("OK [FILE-LINK RECEIVE] id="+fileRes.DirectTicket.Substring(0,8)+" files="+
                            fileRes.LocalFilePaths.Count+" bytes="+fileRes.TotalBytes+" ms="+fileRes.ElapsedMs);
                        RemoteFilePasteBridge.CleanupStaleDropCacheBackground();
                        return;
                    }
                    string tag = isGuest ? "" : "-HOST-ONDEMAND";
                    AppLogger.Log(string.Format("OK [FILE-BRIDGE{0}] files={1} bytes={2} {3}ms first={4}",
                        tag, fileRes.LocalFilePaths.Count, fileRes.TotalBytes, fileRes.ElapsedMs, Path.GetFileName(fileRes.LocalFilePaths[0])) +
                        (fileRes.UsedDeclaredLength ? " length=declared" : ""));
                    RemoteFilePasteBridge.CleanupStaleDropCacheBackground();
                };

                Action onEarlyRevokePreserve = delegate
                {
                    if (!_timersDisposed && _settings != null && _settings.Enabled && _settings.PptBridgeEnabled &&
                        NativeClipboard.GetClipboardSequenceNumber() == effectiveSeq &&
                        Win32Native.GetClipboardOwner() == sourceOwner &&
                        PptClipboardBridge.HasIncomingRemoteVirtualFile())
                    {
                        StageDispatchResult(dispatch, effectiveSeq, sourceOwner, !isGuest, arrivalUtc, sw);
                    }
                    else
                    {
                        fileRes.Discard();
                    }
                };

                Action onWriteAborted = delegate
                {
                    if (fileRes.AwaitPaste && refusedSequence == 0 && !_timersDisposed &&
                        gen == Interlocked.Read(ref _remoteVirtualFileGen) &&
                        NativeClipboard.GetClipboardSequenceNumber() == effectiveSeq &&
                        Win32Native.GetClipboardOwner() == sourceOwner && PptClipboardBridge.HasIncomingRemoteVirtualFile() &&
                        _settings.Enabled && _settings.PptBridgeEnabled)
                    {
                        _earlyFilePasteSeq = 0;
                        StageDispatchResult(dispatch, effectiveSeq, sourceOwner, !isGuest, arrivalUtc, sw);
                        return;
                    }
                    if (refusedSequence == 0 && !isGuest &&
                        !_timersDisposed && _settings != null && _settings.Enabled && _settings.PptBridgeEnabled &&
                        NativeClipboard.GetClipboardSequenceNumber() == effectiveSeq &&
                        Win32Native.GetClipboardOwner() == sourceOwner &&
                        PptClipboardBridge.HasIncomingRemoteVirtualFile() &&
                        _hostFileCoordinator != null && !_hostFileCoordinator.ValidatePreWriteTarget(effectiveSeq))
                    {
                        // Host left allowed target while same valid virtual source remains active: preserve staged copy!
                        StageDispatchResult(dispatch, effectiveSeq, sourceOwner, true, arrivalUtc, sw);
                        return;
                    }
                    fileRes.Discard();
                    if (refusedSequence != 0 && NativeClipboard.GetOwnedSequence(_listener.Handle) == refusedSequence)
                        FinishPendingFilePaste(effectiveSeq, gen, refusedSequence, "跨机文件未就绪，剪贴板写入失败，请在来源端重新复制");
                    else if (isGuest || _hostFileCoordinator.ValidatePreWriteTarget(effectiveSeq))
                        NotifyFilePasteFailure(effectiveSeq, gen);
                };

                ClipboardWriteStatus firstStatus = tryWriteOnce();
                if (firstStatus == ClipboardWriteStatus.Success)
                {
                    if (isHostOnDemand) _hostFileCoordinator.OnMaterializeCompleted(effectiveSeq, gen, true);
                    onWriteSucceeded();
                    return;
                }

                if (firstStatus == ClipboardWriteStatus.TargetChanged && isGuest && earlyAuthorized &&
                    !IsGuestEarlyPasteAllowedTarget())
                {
                    _earlyFilePasteSeq = 0;
                    onEarlyRevokePreserve();
                    RestoreGuestPassiveDebounce(effectiveSeq);
                    return;
                }

                if (firstStatus == ClipboardWriteStatus.ClipboardBusy)
                {
                    if (isHostOnDemand)
                    {
                        AppLogger.Log(string.Format("FILE-BRIDGE clipboard busy on local host (seq={0}), scheduling bounded retry", effectiveSeq));
                        if (!_hostFileCoordinator.ScheduleBusyWriteRetry(effectiveSeq, gen, tryWriteOnce, onWriteSucceeded, onWriteAborted))
                            _hostFileCoordinator.OnMaterializeCompleted(effectiveSeq, gen, false);
                        return;
                    }
                    if (isGuest || direct)
                    {
                        AppLogger.Log(string.Format("FILE-BRIDGE clipboard busy (seq={0}), scheduling bounded retry", effectiveSeq));
                        ScheduleGuestFileWriteRetry(effectiveSeq, gen, tryWriteOnce, onWriteSucceeded, onWriteAborted, !direct && earlyAuthorized && !fileRes.AwaitPaste, onEarlyRevokePreserve);
                        return;
                    }
                }

                if (isHostOnDemand) _hostFileCoordinator.OnMaterializeCompleted(effectiveSeq, gen, false);
                onWriteAborted();
                if (!isGuest)
                    AppLogger.Log(string.Format("FILE-BRIDGE write aborted ({0} fg={1} seq={2})",
                        firstStatus, NativeClipboard.GetCurrentForegroundProcessName(), effectiveSeq));
                return;
            }

            // Passive Local Host probe failed transiently (e.g. Elink busy right after Ctrl+C):
            // still register PendingSeq so subsequent WeChat/browser dwell materializes cleanly!
            if (!isGuest && !allowNormal && dispatch.Kind == RemoteVirtualFileKind.Failed && dispatch.Error!="link-verification-failed" &&
                NativeClipboard.GetClipboardSequenceNumber() == effectiveSeq && PptClipboardBridge.HasIncomingRemoteVirtualFile())
            {
                string fgNow = NativeClipboard.GetCurrentForegroundProcessName();
                RegisterHostFilePending(effectiveSeq, null, fgNow);
                AppLogger.Log(string.Format("FILE-BRIDGE passive probe failed ({0}), pending preserved for local host (fg={1} seq={2})",
                    dispatch.Error ?? "unknown", string.IsNullOrEmpty(fgNow) ? "none" : fgNow, effectiveSeq));
                return;
            }

            if (dispatch.Kind == RemoteVirtualFileKind.Failed)
            {
                string err = dispatch.Error ?? "";
                bool deterministicLengthReject = err=="link-verification-failed" || err=="office-package-invalid" ||
                    err == "empty-document" || err == "hglobal-length-unconfirmed" ||
                    err == "hglobal-invalid-7z-header" ||
                    err == "hglobal-ambiguous-zip-end" ||
                    err.IndexOf(":zip-end", StringComparison.Ordinal) >= 0 ||
                    err.IndexOf(":7z-end", StringComparison.Ordinal) >= 0 ||
                    err == "file-medium-mismatch";
                if (deterministicLengthReject)
                {
                    _lastProcessedSequence = effectiveSeq;
                    if (isHostOnDemand) _hostFileCoordinator.Reset();
                }
                else if (isHostOnDemand) _hostFileCoordinator.OnMaterializeCompleted(effectiveSeq, gen, false);
                string msg = FormatFileLengthRejectNotice(err);
                if (err.StartsWith("chunk-stall-timeout-", StringComparison.Ordinal) ||
                    err.StartsWith("batch-total-timeout", StringComparison.Ordinal))
                    msg = "跨机文件传输超时，请在来源端重新复制";
                if (!string.IsNullOrEmpty(msg))
                {
                    if (IsOriginalFilePasteTarget(effectiveSeq))
                        FinishPendingFilePaste(effectiveSeq, gen, effectiveSeq, msg);
                    else if (gen == Interlocked.Read(ref _remoteVirtualFileGen))
                        RememberFileWarning(effectiveSeq, msg);
                }
                else NotifyFilePasteFailure(effectiveSeq, gen);
                AppLogger.Log("FILE-BRIDGE failed: " + (dispatch.Error ?? "unknown"));
            }
            else if (isHostOnDemand) _hostFileCoordinator.OnMaterializeCompleted(effectiveSeq, gen, false);
        }

        private void ScheduleGuestFileWriteRetry(
            uint seq, long gen, Func<ClipboardWriteStatus> tryWrite, Action onSuccess, Action onAbort,
            bool earlyAuthorized = false, Action onEarlyRevoke = null)
        {
            AbortGuestFileWriteRetry();
            int[] delays = { 40, 80, 120, 160 };
            int attempts = 0;
            _guestWriteRetrySeq = seq;
            _guestWriteRetryAbort = onAbort;
            _guestWriteRetryIsEarly = earlyAuthorized;
            _guestWriteRetryEarlyRevoke = onEarlyRevoke;
            _guestWriteRetryTick = delegate
            {
                if (_timersDisposed || !_settings.Enabled || !_settings.PptBridgeEnabled ||
                    gen != Interlocked.Read(ref _remoteVirtualFileGen) || NativeClipboard.GetClipboardSequenceNumber() != seq)
                {
                    AbortGuestFileWriteRetry();
                    return;
                }
                if (earlyAuthorized && !IsGuestEarlyPasteAllowedTarget())
                {
                    _earlyFilePasteSeq = 0;
                    RevokeGuestEarlyWriteRetry();
                    RestoreGuestPassiveDebounce(seq);
                    return;
                }
                attempts++;
                ClipboardWriteStatus st = tryWrite();
                if (st == ClipboardWriteStatus.Success)
                {
                    if (!_timersDisposed && _fileWriteRetryTimer != null) _fileWriteRetryTimer.Stop();
                    _guestWriteRetryTick = null;
                    _guestWriteRetryAbort = null;
                    _guestWriteRetryIsEarly = false;
                    _guestWriteRetryEarlyRevoke = null;
                    onSuccess();
                    return;
                }
                if (st == ClipboardWriteStatus.TargetChanged && earlyAuthorized && !IsGuestEarlyPasteAllowedTarget())
                {
                    _earlyFilePasteSeq = 0;
                    RevokeGuestEarlyWriteRetry();
                    RestoreGuestPassiveDebounce(seq);
                    return;
                }
                if (st == ClipboardWriteStatus.ClipboardBusy && attempts < delays.Length)
                {
                    _fileWriteRetryTimer.Interval = delays[attempts];
                    _fileWriteRetryTimer.Start();
                    return;
                }
                AbortGuestFileWriteRetry();
            };
            if (!_timersDisposed)
            {
                _fileWriteRetryTimer.Interval = delays[0];
                _fileWriteRetryTimer.Start();
            }
            else AbortGuestFileWriteRetry();
        }

        private void ScheduleRemoteImagePrefetch(uint seqNow)
        {
            long gen = Interlocked.Increment(ref _remoteImagePrefetchGen);
            if (Interlocked.CompareExchange(ref _remoteImagePrefetchInFlight, 0, 0) != 0)
            {
                if (!_timersDisposed) _remoteImagePrefetchDebounceTimer.Stop();
                _pendingRemoteImagePrefetchSeq = seqNow; _pendingRemoteImagePrefetchGen = 0; _remoteImagePrefetchReschedulePending = true;
                return;
            }
            _remoteImagePrefetchReschedulePending = false;
            _pendingRemoteImagePrefetchSeq = seqNow; _pendingRemoteImagePrefetchGen = gen;
            if (!_timersDisposed) { _remoteImagePrefetchDebounceTimer.Stop(); _remoteImagePrefetchDebounceTimer.Interval = RemoteImagePrefetchDebounceMs; _remoteImagePrefetchDebounceTimer.Start(); }
        }

        private void CancelPendingRemoteImagePrefetch()
        {
            if (!_timersDisposed) _remoteImagePrefetchDebounceTimer.Stop();
            _pendingRemoteImagePrefetchSeq = 0; _pendingRemoteImagePrefetchGen = 0; _remoteImagePrefetchReschedulePending = false;
            Interlocked.Increment(ref _remoteImagePrefetchGen);
        }

        private void OnRemoteImagePrefetchDebounceTick(object sender, EventArgs e)
        {
            if (!_timersDisposed) _remoteImagePrefetchDebounceTimer.Stop();
            long gen = _pendingRemoteImagePrefetchGen; uint scheduledSeq = _pendingRemoteImagePrefetchSeq;
            _pendingRemoteImagePrefetchGen = 0; _pendingRemoteImagePrefetchSeq = 0;
            if (!_settings.Enabled || !_settings.PptBridgeEnabled || !RemoteFilePasteBridge.IsCloudPcGuestEnvironment() ||
                gen == 0 || gen != Interlocked.Read(ref _remoteImagePrefetchGen)) return;

            uint seqNow = NativeClipboard.GetClipboardSequenceNumber();
            if (seqNow == _lastOwnSequence || seqNow == _lastPrefetchedRemoteDibSeq || seqNow == _lastPrefetchedRemoteDibSeqAfter) return;
            string ownerNow = NativeClipboard.GetClipboardOwnerProcessName();
            if (!RemoteFilePasteBridge.IsRemoteImagePrefetchOwner(ownerNow) || !NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_DIB) ||
                NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_HDROP) || PptClipboardBridge.HasIncomingRemoteVirtualFile()) return;
            if (seqNow != scheduledSeq) { ScheduleRemoteImagePrefetch(seqNow); return; }
            if (Interlocked.CompareExchange(ref _remoteImagePrefetchInFlight, 1, 0) != 0) { _remoteImagePrefetchReschedulePending = true; return; }
            _pendingRemoteImagePrefetchSeq = seqNow; // bind a chord during the STA read to this copy only
            StartRemoteImagePrefetchAsync(seqNow, gen);
        }

        private async void StartRemoteImagePrefetchAsync(uint triggerSeq, long gen)
        {
            try
            {
                Func<bool> isCancelled = delegate { return Interlocked.Read(ref _remoteImagePrefetchGen) != gen || NativeClipboard.GetClipboardSequenceNumber() != triggerSeq; };
                RemoteImagePrefetchResult res = await RemoteFilePasteBridge.PrefetchRemoteDibInPlaceStaAsync(triggerSeq, isCancelled);
                bool stillLatest = (gen == Interlocked.Read(ref _remoteImagePrefetchGen)) && !_remoteImagePrefetchReschedulePending;
                if (res == null) { if (stillLatest) _lastPrefetchedRemoteDibSeq = triggerSeq; return; }

                if (res.Prefetched)
                {
                    _lastPrefetchedRemoteDibSeq = triggerSeq;
                    _lastPrefetchedRemoteDibSeqAfter = res.SequenceAfterRenderLocked;
                    AppLogger.Log(string.Format("OK [REMOTE-IMG-PREFETCH] dib={0}KB {1}ms seq={2}->{3} tabular={4}",
                        Math.Max(1L, (res.DibBytes + 512L) / 1024L), res.ElapsedMs, triggerSeq, res.SequenceAfter, res.LooksLikeTabular));

                    // SnapDeck v3.3.12: ZERO passive clipboard rewrite on remote arrival (prevents Elink reverse echo
                    // that kills Local PC WPS/Excel marching ants & turns Ctrl+V into image!).
                    // Only registers & runs read-only memory prewarm; projects PURE_IMAGE exclusively on real paste intent!
                    if (stillLatest && res.LooksLikeTabular && _settings.Enabled && _settings.TableAutoImageEnabled && _settings.ChatPureImageLock &&
                        res.SequenceAfter != 0 && res.SequenceAfter == res.SequenceAfterRenderLocked &&
                        NativeClipboard.GetClipboardSequenceNumber() == res.SequenceAfter)
                    {
                        _projection.HandleRemotePrefetchTabularReady(triggerSeq, res.SequenceAfter, res.OwnerProcess, res.SequenceAfterRenderLocked);
                    }
                    else if (stillLatest && !res.LooksLikeTabular)
                    {
                        _projection.ClearRemotePasteIntent();
                    }
                    return;
                }
                if (res.EmptyOrFailed)
                {
                    _lastPrefetchedRemoteDibSeq = triggerSeq;
                    _lastPrefetchedRemoteDibSeqAfter = res.SequenceAfterRenderLocked;
                    AppLogger.Log(string.Format("REMOTE-IMG-PREFETCH failed: {0} ({1}ms)", res.Error ?? "unknown", res.ElapsedMs));
                    if (stillLatest && _settings.Enabled && _settings.TableAutoImageEnabled && _settings.ChatPureImageLock &&
                        triggerSeq != 0 && NativeClipboard.GetClipboardSequenceNumber() == triggerSeq &&
                        (NativeClipboard.HasRemoteTabularDualFormatCandidate() || NativeClipboard.HasRemoteTextTableCandidate()))
                    {
                        _projection.RegisterLazyTable(triggerSeq, LazyTableKind.RemoteTable, res.OwnerProcess);
                    }
                }
                else if (res.Skipped && stillLatest && res.SkipReason == "clipboard-busy") _lastPrefetchedRemoteDibSeq = triggerSeq;
            }
            catch (Exception ex) { _lastPrefetchedRemoteDibSeq = triggerSeq; AppLogger.Log("StartRemoteImagePrefetchAsync error: " + ex.Message); }
            finally
            {
                _pendingRemoteImagePrefetchSeq = 0;
                Interlocked.Exchange(ref _remoteImagePrefetchInFlight, 0);
                if (_remoteImagePrefetchReschedulePending)
                {
                    _remoteImagePrefetchReschedulePending = false;
                    if (!_timersDisposed && _settings.Enabled && _settings.PptBridgeEnabled && RemoteFilePasteBridge.IsCloudPcGuestEnvironment())
                    {
                        uint latestSeq = NativeClipboard.GetClipboardSequenceNumber();
                        if (latestSeq != _lastOwnSequence && latestSeq != _lastPrefetchedRemoteDibSeq && latestSeq != _lastPrefetchedRemoteDibSeqAfter &&
                            RemoteFilePasteBridge.IsRemoteImagePrefetchOwner(NativeClipboard.GetClipboardOwnerProcessName()) &&
                            NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_DIB) &&
                            !NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_HDROP) &&
                            !PptClipboardBridge.HasIncomingRemoteVirtualFile())
                            ScheduleRemoteImagePrefetch(latestSeq);
                    }
                }
            }
        }

        private async void OnDebounceTick(object sender, EventArgs e) { _debounceTimer.Stop(); await ProcessClipboardAsync(false, false); }

        private async void OnManualHotkey()
        {
            _debounceTimer.Stop();
            CancelPendingRemoteVirtualFileDispatch(); CancelPendingLockedFileShadow(); CancelPendingRemoteImagePrefetch();
            _hasCapturedSource = false;
            await ProcessClipboardAsync(true, false);
        }

        internal static bool ShouldAllowClipboardProcessing(AppSettings settings, bool forceManual)
        {
            return forceManual || (settings != null && settings.Enabled);
        }

        private bool IsTableRequestCurrent(long generation, bool forceManual, bool isStartupSweep)
        {
            return !_timersDisposed && !_exiting && generation == _tableGeneration &&
                (forceManual || (_settings.Enabled && _settings.TableAutoImageEnabled && (isStartupSweep || _settings.AutoMode)));
        }

        private async Task ProcessClipboardAsync(bool forceManual, bool isStartupSweep)
        {
            if (_timersDisposed || _exiting || !ShouldAllowClipboardProcessing(_settings, forceManual)) return;
            if (_isProcessing) { _pendingRetry = true; return; }
            if (forceManual) ++_tableGeneration;
            long generation = _tableGeneration;
            bool ownsProcessing = _isProcessing = true;
            try
            {
                uint seqNow = NativeClipboard.GetClipboardSequenceNumber();
                if (!forceManual && (seqNow == _lastOwnSequence || seqNow == _lastProcessedSequence)) return;
                if (!forceManual && !isStartupSweep && _hasCapturedSource && _capturedSourceSequence != seqNow)
                {
                    _hasCapturedSource = false;
                    return; // Let the new notification classify its own source and formats.
                }
                // Startup and table retries can see the same copy as the listener.
                // Use the same owner checks, cut handling and in-flight deduplication.
                if (!forceManual && _settings.PptBridgeEnabled && (PptClipboardBridge.HasIncomingRemoteVirtualFile() ||
                    (NativeClipboard.IsClipboardFormatAvailable(NativeClipboard.CF_HDROP) &&
                     RemoteFilePasteBridge.IsWeChatFileOwner(NativeClipboard.GetClipboardOwnerProcessName()))))
                {
                    OnClipboardChanged();
                    return;
                }
                if (!forceManual && _settings.PptBridgeEnabled && PptClipboardBridge.HasRawLocalPptToPack())
                {
                    string pptOwner = (!isStartupSweep && _hasCapturedSource) ? _capturedOwnerProc : NativeClipboard.GetClipboardOwnerProcessName();
                    _hasCapturedSource = false;
                    if (NativeClipboard.IsRemoteClipboardOwner(pptOwner)) { _lastProcessedSequence = seqNow; return; }
                    if (!TryExecuteLocalPptPackNow(seqNow, pptOwner)) _pendingRetry = true;
                    return;
                }
                if (!IsTableRequestCurrent(generation, forceManual, isStartupSweep)) return;

                string ownerProc, fgProc, rejectReason;
                if (!forceManual && !isStartupSweep && _hasCapturedSource)
                {
                    ownerProc = _capturedOwnerProc; fgProc = _capturedFgProc; _hasCapturedSource = false;
                    if (!NativeClipboard.ValidateCapturedSource(_settings.BrowserOnly, ownerProc, fgProc, out rejectReason)) return;
                }
                else
                {
                    _hasCapturedSource = false;
                    if (!NativeClipboard.IsSourceAllowed(_settings.BrowserOnly, forceManual, out ownerProc, out fgProc, out rejectReason)) return;
                }

                string preSkipReason;
                if (NativeClipboard.ShouldSkipBeforeOpen(forceManual, out preSkipReason)) { _lastProcessedSequence = seqNow; return; }

                ClipboardSnapshot snap = NativeClipboard.CaptureSnapshot(_listener.Handle, forceManual, seqNow);
                if (snap == null) return;
                _lastProcessedSequence = snap.SequenceNumber;
                if (snap.HasImageFormat && !forceManual) return;

                string candidateHtml = null, sourceUrl = "", modeTag = "HTML";
                if (snap.HtmlFormatBytes != null && snap.HtmlFormatBytes.Length > 0)
                {
                    ParsedCfHtml parsed = NativeClipboard.ParseCfHtml(snap.HtmlFormatBytes);
                    if (parsed != null)
                    {
                        sourceUrl = parsed.SourceUrl ?? "";
                        if (NativeClipboard.QuickContainsTableTag(parsed.FullHtml)) candidateHtml = parsed.FullHtml;
                        else if (NativeClipboard.QuickContainsTableTag(parsed.FragmentHtml)) candidateHtml = parsed.FragmentHtml;
                    }
                }
                if (candidateHtml == null && snap.RawTextHtmlBytes != null && snap.RawTextHtmlBytes.Length > 0)
                {
                    string rawTextHtml = Win32Native.DecodeUtf8OrUtf16(snap.RawTextHtmlBytes);
                    if (NativeClipboard.QuickContainsTableTag(rawTextHtml)) { candidateHtml = rawTextHtml; modeTag = "text/html"; }
                }
                bool isWordDocSource = NativeClipboard.IsWordProcessorProcess(ownerProc) || NativeClipboard.IsWordProcessorProcess(fgProc) || snap.HasMetafileFormat;
                if (candidateHtml == null && !isStartupSweep && !isWordDocSource && !string.IsNullOrEmpty(snap.PlainText))
                {
                    string tsvHtml = NativeClipboard.TryBuildHtmlFromTsv(snap.PlainText, forceManual || _settings.IncludeSingleCell, snap);
                    if (!string.IsNullOrEmpty(tsvHtml)) { candidateHtml = tsvHtml; modeTag = "TSV"; }
                }
                if (string.IsNullOrEmpty(candidateHtml))
                {
                    if (forceManual) _trayIcon.ShowBalloonTip(1800, "SnapDeck", "当前剪贴板里没有识别到表格内容。", ToolTipIcon.Info);
                    return;
                }

                // Browsers can publish plain text first, then replace it with a rich table.
                // The clipboard is closed. Let a newer notification or manual request run
                // immediately, without rendering or publishing this provisional snapshot.
                if (!forceManual && modeTag == "TSV")
                {
                    ownsProcessing = _isProcessing = false;
                    await Task.Delay(TsvGraceMs);
                    if (_isProcessing || !IsTableRequestCurrent(generation, forceManual, isStartupSweep) ||
                        NativeClipboard.GetClipboardSequenceNumber() != snap.SequenceNumber ||
                        !NativeClipboard.ValidateCapturedSource(_settings.BrowserOnly, ownerProc, fgProc, out rejectReason)) return;
                    ownsProcessing = _isProcessing = true;
                }

                RenderResult res = null;
                string engineTag = "Native";
                if (_settings.UseWebView2Engine)
                {
                    TableRenderer wv = await EnsureWebView2ReadyOnDemandAsync();
                    if (wv != null)
                    {
                        engineTag = "WV2";
                        res = await wv.RenderTableHtmlAsync(candidateHtml, sourceUrl, _settings, forceManual);
                        if (res == null || (res.Skipped && res.Reason != null && (res.Reason.StartsWith("exception:") || res.Reason.StartsWith("cdp-") || res.Reason == "meta-parse-failed")))
                            res = null;
                    }
                }
                if (res == null)
                {
                    if (engineTag == "WV2") engineTag = "Native-fb";
                    string htmlCopy = candidateHtml;
                    res = await Task.Run(delegate { return FastGdiTableRenderer.RenderTableHtml(htmlCopy, _settings, forceManual); });
                }

                if (res == null || res.Skipped || (res.DibBytes == null && res.PngBytes == null))
                {
                    if (forceManual) _trayIcon.ShowBalloonTip(2000, "SnapDeck", "未转换：" + (res != null ? res.Reason : "失败"), ToolTipIcon.Info);
                    return;
                }
                if (!IsTableRequestCurrent(generation, forceManual, isStartupSweep)) return;

                byte[] dibBytes = res.DibBytes ?? NativeClipboard.ConvertPngToWhiteBgDib24(res.PngBytes);
                uint newSeq; bool ok;
                _isWritingOwnClipboard = true;
                try
                {
                    // Always write FULL+IMG initially (lossless for spreadsheets/docs & ready for F3 pin);
                    // JIT projection switches to PURE_IMAGE in <1.5ms upon paste-intent inside AI/IM chat!
                    ok = NativeClipboard.WriteProjectedClipboard(_listener.Handle, snap, dibBytes, res.PngBytes, true, true, snap.SequenceNumber, out newSeq);
                    if (ok) _lastOwnSequence = _lastProcessedSequence = newSeq;
                }
                finally { _isWritingOwnClipboard = false; }

                if (ok)
                {
                    _successCount++;
                    _projection.SetMaterializedLocalTable(new ActiveTableCache
                    {
                        OriginalSnapshot = snap, DibBytes = dibBytes, PngBytes = res.PngBytes,
                        OwnedSequence = newSeq, IsCurrentlyPureImage = false, Rows = res.Rows, Cols = res.Cols
                    });
                    if (_settings.ChatPureImageLock)
                    {
                        ForegroundWindowInfo curFg = NativeClipboard.GetCurrentForegroundWindowInfo();
                        SyncTabTitleWatch(curFg);
                        if (NativeClipboard.ShouldProjectPureImageForTarget(curFg.ProcessName, curFg.WindowTitle))
                            _projection.EnsureProjectedForTargetInfo(curFg, ProjectionTrigger.PostRender);
                    }

                    UpdateUiState(string.Format("补图 {0}行×{1}列 · {2}ms（累计{3}次）", res.Rows, res.Cols, res.ElapsedMs, _successCount));
                    AppLogger.Log(string.Format("OK [{0}/{1}/FULL+IMG] {2}x{3} ({4}x{5}px) {6}ms fmts={7} fg={8}",
                        engineTag, modeTag, res.Rows, res.Cols, res.PixelWidth, res.PixelHeight, res.ElapsedMs, snap.Entries.Count, fgProc));

                    if (forceManual || _settings.ShowNotification)
                        _trayIcon.ShowBalloonTip(1500, "SnapDeck 表格补图完成", string.Format("已转换表格图片（{0}行×{1}列，{2}ms），可按 F3 贴图", res.Rows, res.Cols, res.ElapsedMs), ToolTipIcon.Info);
                }
                else _pendingRetry = true;
            }
            catch (Exception ex) { AppLogger.Log("ProcessClipboardAsync error: " + ex); }
            finally
            {
                // An expired TSV wait must never release a newer render's processing slot.
                if (ownsProcessing) _isProcessing = false;
                if (ownsProcessing && _pendingRetry && _settings.Enabled && !_timersDisposed && !_exiting)
                {
                    _pendingRetry = false;
                    uint latestSeq = NativeClipboard.GetClipboardSequenceNumber();
                    if (latestSeq != _lastOwnSequence && latestSeq != _lastProcessedSequence)
                    {
                        if (_settings.PptBridgeEnabled && PptClipboardBridge.HasIncomingRemoteVirtualFile()) OnClipboardChanged();
                        else
                        {
                            _debounceTimer.Stop();
                            _debounceTimer.Interval = (_settings.PptBridgeEnabled && PptClipboardBridge.HasRawLocalPptToPack())
                                ? PptRetryDebounceMs : (_settings.UseWebView2Engine ? WebViewDebounceMs : FastDebounceMs);
                            _debounceTimer.Start();
                        }
                    }
                }
            }
        }

        private void ExitApp()
        {
            if (_exiting) return;
            _exiting = true;
            ++_silentOcrRequest;
            _settings.SaveFailed -= OnSettingsSaveFailed;
            _settings.ReadRecovered -= OnSettingsReadRecovered;
            CancelAllPendingClipboardWork();
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
            DisposeTimersOnce();
            if (_activeUpdateDialog != null && !_activeUpdateDialog.IsDisposed) { try { _activeUpdateDialog.Close(); } catch { } }
            if (_activeSettingsForm != null && !_activeSettingsForm.IsDisposed) { try { _activeSettingsForm.Close(); } catch { } }
            foreach (OcrOverlayForm form in new List<OcrOverlayForm>(_ocrWindows)) form.Dispose();
            _pinManager.Dispose();
            _hotkeys.Dispose();
            _fgWatcher.Dispose();
            _remotePasteInput.Dispose();
            _keyGuard.Dispose();
            _trayIcon.Visible = false;
            _listener.Dispose();
            if (_uiMarshal != null && !_uiMarshal.IsDisposed) _uiMarshal.Dispose();
            if (_webViewRenderer != null) _webViewRenderer.Dispose();
            _trayIcon.Dispose(); _activeIcon.Dispose(); _pausedIcon.Dispose();
            AppLogger.Flush();
            ExitThread();
        }

        private void DisposeTimersOnce()
        {
            if (_timersDisposed) return;
            _timersDisposed = true;
            StopWire();
            MappedFileTransfer.Configure(false,false,null);
            CancelStagedTtlTimer();
            System.Windows.Forms.Timer[] timers = { _debounceTimer, _remoteVirtualFileDebounceTimer, _hostFileDwellTimer, _fileWriteRetryTimer, _remoteImagePrefetchDebounceTimer, _projectionRetryTimer, _ctrlTabCheckTimer, _tabTitleWatchTimer, _updateTimer };
            for (int i = 0; i < timers.Length; i++) { try { timers[i].Stop(); timers[i].Dispose(); } catch { } }
        }

        protected override void Dispose(bool disposing) { if (disposing) { CancelPendingRemoteVirtualFileDispatch(); DisposeTimersOnce(); } base.Dispose(disposing); }

        internal static Icon CreateTrayIcon(bool active)
        {
            int targetSize = 32;
            try { int s = SystemInformation.SmallIconSize.Width; if (s > targetSize && s <= 64) targetSize = s; } catch { }
            return AppleTheme.CreateSnapDeckIcon(targetSize, active);
        }
    }
}
