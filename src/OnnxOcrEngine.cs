using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace TableClipImg
{
    /// <summary>
    /// Industrial-grade offline OCR engine powered by Microsoft-signed onnxruntime.dll (official OrtApi C API)
    /// and RapidOCR / PaddleOCR PP-OCRv5 mobile ONNX models (DBNet detector + SVTR/CRNN recognizer).
    /// Zero third-party unsigned native DLLs, zero extra managed dependencies, automatic 15-minute idle memory release,
    /// and exact character/word original-pixel BoundingRect reconstruction for interactive overlay selection.
    /// </summary>
    public static class OnnxOcrEngine
    {
        private const uint ORT_API_VERSION = 17;
        private const int ORT_LOGGING_LEVEL_ERROR = 3;
        private const int ORT_ENABLE_ALL = 99;
        private const int ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT = 1;
        private const int ORT_ARENA_ALLOCATOR = 1;
        private const int ORT_MEM_TYPE_DEFAULT = 0;

        private const uint LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR = 0x00000100;
        private const uint LOAD_LIBRARY_SEARCH_DEFAULT_DIRS = 0x00001000;

        private const int DetMaxSide = 1280;
        private const float DetThresh = 0.30f;
        private const float DetBoxThresh = 0.45f;
        private const float DetCompMeanThresh = 0.55f;
        private const float DetUnclipRatio = 1.50f;

        private const int RecImgHeight = 48;
        private const int RecMaxWidth = 1600;
        private const float RecMinConfidence = 0.35f;

        private const int IdleReleaseMinutes = 15;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string lpFileName, IntPtr hFile, uint dwFlags);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtGetApiBaseDelegate();

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtGetApiDelegate(uint version);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtGetErrorMessageDelegate(IntPtr status);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtCreateEnvDelegate(int logLevel, byte[] logIdUtf8, out IntPtr env);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtCreateSessionDelegate(
            IntPtr env,
            [MarshalAs(UnmanagedType.LPWStr)] string modelPath,
            IntPtr sessionOptions,
            out IntPtr session);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtRunDelegate(
            IntPtr session,
            IntPtr runOptions,
            IntPtr[] inputNames,
            IntPtr[] inputs,
            UIntPtr inputLen,
            IntPtr[] outputNames,
            UIntPtr outputNamesLen,
            IntPtr[] outputs);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtCreateSessionOptionsDelegate(out IntPtr options);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtSetSessionGraphOptimizationLevelDelegate(IntPtr options, int level);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtSetIntraOpNumThreadsDelegate(IntPtr options, int threads);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtSetInterOpNumThreadsDelegate(IntPtr options, int threads);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtSessionGetNameDelegate(IntPtr session, UIntPtr index, IntPtr allocator, out IntPtr namePtr);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtCreateTensorWithDataAsOrtValueDelegate(
            IntPtr memInfo,
            IntPtr pData,
            UIntPtr pDataLen,
            long[] shape,
            UIntPtr shapeLen,
            int elemType,
            out IntPtr outVal);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtGetTensorMutableDataDelegate(IntPtr value, out IntPtr dataPtr);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtGetDimensionsCountDelegate(IntPtr info, out UIntPtr count);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtGetDimensionsDelegate(IntPtr info, long[] dims, UIntPtr len);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtGetTensorTypeAndShapeDelegate(IntPtr value, out IntPtr info);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtCreateCpuMemoryInfoDelegate(int allocType, int memType, out IntPtr memInfo);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtAllocatorFreeDelegate(IntPtr allocator, IntPtr ptr);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtGetAllocatorWithDefaultOptionsDelegate(out IntPtr allocator);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void OrtReleaseDelegate(IntPtr obj);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtSessionGetModelMetadataDelegate(IntPtr session, out IntPtr metadata);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr OrtModelMetadataLookupCustomMetadataMapDelegate(
            IntPtr metadata, IntPtr allocator, byte[] keyUtf8, out IntPtr valuePtr);

        private sealed class OrtApiTable
        {
            public OrtGetErrorMessageDelegate GetErrorMessage;
            public OrtCreateEnvDelegate CreateEnv;
            public OrtCreateSessionDelegate CreateSession;
            public OrtRunDelegate Run;
            public OrtCreateSessionOptionsDelegate CreateSessionOptions;
            public OrtSetSessionGraphOptimizationLevelDelegate SetSessionGraphOptimizationLevel;
            public OrtSetIntraOpNumThreadsDelegate SetIntraOpNumThreads;
            public OrtSetInterOpNumThreadsDelegate SetInterOpNumThreads;
            public OrtSessionGetNameDelegate SessionGetInputName;
            public OrtSessionGetNameDelegate SessionGetOutputName;
            public OrtCreateTensorWithDataAsOrtValueDelegate CreateTensorWithDataAsOrtValue;
            public OrtGetTensorMutableDataDelegate GetTensorMutableData;
            public OrtGetDimensionsCountDelegate GetDimensionsCount;
            public OrtGetDimensionsDelegate GetDimensions;
            public OrtGetTensorTypeAndShapeDelegate GetTensorTypeAndShape;
            public OrtCreateCpuMemoryInfoDelegate CreateCpuMemoryInfo;
            public OrtAllocatorFreeDelegate AllocatorFree;
            public OrtGetAllocatorWithDefaultOptionsDelegate GetAllocatorWithDefaultOptions;
            public OrtReleaseDelegate ReleaseEnv;
            public OrtReleaseDelegate ReleaseStatus;
            public OrtReleaseDelegate ReleaseMemoryInfo;
            public OrtReleaseDelegate ReleaseSession;
            public OrtReleaseDelegate ReleaseValue;
            public OrtReleaseDelegate ReleaseTensorTypeAndShapeInfo;
            public OrtReleaseDelegate ReleaseSessionOptions;
            public OrtSessionGetModelMetadataDelegate SessionGetModelMetadata;
            public OrtModelMetadataLookupCustomMetadataMapDelegate ModelMetadataLookupCustomMetadataMap;
            public OrtReleaseDelegate ReleaseModelMetadata;
        }

        private sealed class DetectedBox
        {
            public float PadX1, PadY1, PadX2, PadY2;
            public float OrigX1, OrigY1, OrigX2, OrigY2;
            public float Score;
        }

        private sealed class DecodedChar
        {
            public string Text;
            public int TStart;
            public int TEnd;
            public float Prob;
        }

        private sealed class RecognizedSegment
        {
            public string Text;
            public float Confidence;
            public RectangleF Bounds; // original image coordinates
            public List<OcrWordBox> Words = new List<OcrWordBox>();
        }

        private static readonly object _engineLock = new object();
        private static IntPtr _hOrtDll = IntPtr.Zero;
        private static OrtApiTable _api = null;
        private static IntPtr _env = IntPtr.Zero;
        private static IntPtr _allocator = IntPtr.Zero;
        private static IntPtr _cpuMemInfo = IntPtr.Zero;

        private static IntPtr _detSession = IntPtr.Zero;
        private static IntPtr _detInputNamePtr = IntPtr.Zero;
        private static IntPtr _detOutputNamePtr = IntPtr.Zero;

        private static IntPtr _recSession = IntPtr.Zero;
        private static IntPtr _recInputNamePtr = IntPtr.Zero;
        private static IntPtr _recOutputNamePtr = IntPtr.Zero;

        private static string[] _charDict = null;
        private static string _loadedFromDir = null;
        private static long _lastUsedUtcTicks = 0;
        private static Timer _idleTimer = null;

        public static bool IsSessionsLoaded
        {
            get
            {
                lock (_engineLock)
                {
                    return _detSession != IntPtr.Zero && _recSession != IntPtr.Zero;
                }
            }
        }

        /// <summary>
        /// Releases cached ONNX inference sessions to reclaim memory during idle periods.
        /// Next Recognize() call transparently reloads them on demand.
        /// </summary>
        public static void ReleaseSessions()
        {
            lock (_engineLock)
            {
                ReleaseSessionsLocked();
                if (_idleTimer != null) { _idleTimer.Dispose(); _idleTimer = null; }
            }
        }

        private static void ReleaseSessionsLocked()
        {
            if (_api != null)
            {
                if (_detSession != IntPtr.Zero) { try { _api.ReleaseSession(_detSession); } catch { } _detSession = IntPtr.Zero; }
                if (_recSession != IntPtr.Zero) { try { _api.ReleaseSession(_recSession); } catch { } _recSession = IntPtr.Zero; }
                if (_cpuMemInfo != IntPtr.Zero) { try { _api.ReleaseMemoryInfo(_cpuMemInfo); } catch { } _cpuMemInfo = IntPtr.Zero; }
            }
            FreeHGlobalSafe(ref _detInputNamePtr);
            FreeHGlobalSafe(ref _detOutputNamePtr);
            FreeHGlobalSafe(ref _recInputNamePtr);
            FreeHGlobalSafe(ref _recOutputNamePtr);
            _loadedFromDir = null;
        }

        private static void FreeHGlobalSafe(ref IntPtr ptr)
        {
            if (ptr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(ptr);
                ptr = IntPtr.Zero;
            }
        }

        private static void OnIdleTimerTick(object state)
        {
            lock (_engineLock)
            {
                if (_detSession == IntPtr.Zero && _recSession == IntPtr.Zero)
                {
                    if (_idleTimer != null) { try { _idleTimer.Dispose(); } catch { } _idleTimer = null; }
                    return;
                }
                long elapsedTicks = DateTime.UtcNow.Ticks - _lastUsedUtcTicks;
                if (elapsedTicks >= TimeSpan.FromMinutes(IdleReleaseMinutes).Ticks)
                {
                    ReleaseSessionsLocked();
                    if (_idleTimer != null) { try { _idleTimer.Dispose(); } catch { } _idleTimer = null; }
                    AppLogger.Log("OnnxOcrEngine released idle PP-OCRv5 sessions & timer after 15m inactivity.");
                }
            }
        }

        public static OcrRecognitionResult Recognize(Bitmap sourceBitmap)
        {
            OcrRecognitionResult output = new OcrRecognitionResult();
            output.EngineName = "PP-OCRv5";
            output.EngineDisplayLabel = "PP-OCRv5 离线高精度";
            output.LanguageTag = "PP-OCRv5 离线高精度";

            if (sourceBitmap == null || sourceBitmap.Width < 2 || sourceBitmap.Height < 2)
            {
                output.ErrorMessage = "图片尺寸过小，无法识别。";
                return output;
            }

            if (!OcrPackManager.IsPackReady())
            {
                output.ErrorMessage = "PP-OCRv5 离线高精度模型包尚未就绪。";
                return output;
            }

            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                lock (_engineLock)
                {
                    EnsureInitializedLocked(OcrPackManager.OcrDir);
                    _lastUsedUtcTicks = DateTime.UtcNow.Ticks;
                    RunFullPipelineLocked(sourceBitmap, output);
                    _lastUsedUtcTicks = DateTime.UtcNow.Ticks;
                }

                sw.Stop();
                output.ElapsedMs = sw.ElapsedMilliseconds;
                output.Success = true;
                return output;
            }
            catch (Exception ex)
            {
                sw.Stop();
                output.ElapsedMs = sw.ElapsedMilliseconds;
                AppLogger.Log("OnnxOcrEngine error: " + ex.ToString());
                output.Success = false;
                output.ErrorMessage = "PP-OCRv5 推理异常：" + ex.Message;
                return output;
            }
        }

        private static void EnsureInitializedLocked(string ocrDir)
        {
            if (_detSession != IntPtr.Zero && _recSession != IntPtr.Zero &&
                string.Equals(_loadedFromDir, ocrDir, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (_hOrtDll == IntPtr.Zero)
            {
                // Pre-load Microsoft-signed VC++ 14 runtime companions explicitly from ocrDir before onnxruntime.dll
                // so bare Windows machines without VC++ Redistributable load cleanly without mutating SetDllDirectory.
                string[] vcDeps = new string[] { "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "msvcp140_1.dll" };
                for (int i = 0; i < vcDeps.Length; i++)
                {
                    string depPath = Path.Combine(ocrDir, vcDeps[i]);
                    if (File.Exists(depPath))
                    {
                        LoadLibraryEx(depPath, IntPtr.Zero, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
                    }
                }

                string ortPath = Path.Combine(ocrDir, "onnxruntime.dll");
                _hOrtDll = LoadLibraryEx(ortPath, IntPtr.Zero, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
                if (_hOrtDll == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    throw new IOException("无法加载 onnxruntime.dll (Win32=" + err + ")");
                }

                IntPtr getApiBasePtr = GetProcAddress(_hOrtDll, "OrtGetApiBase");
                if (getApiBasePtr == IntPtr.Zero)
                {
                    throw new EntryPointNotFoundException("OrtGetApiBase not found in onnxruntime.dll");
                }

                OrtGetApiBaseDelegate getApiBase = (OrtGetApiBaseDelegate)Marshal.GetDelegateForFunctionPointer(
                    getApiBasePtr, typeof(OrtGetApiBaseDelegate));
                IntPtr apiBasePtr = getApiBase();
                if (apiBasePtr == IntPtr.Zero)
                {
                    throw new InvalidOperationException("OrtGetApiBase returned null");
                }

                IntPtr getApiPtr = Marshal.ReadIntPtr(apiBasePtr, 0);
                OrtGetApiDelegate getApi = (OrtGetApiDelegate)Marshal.GetDelegateForFunctionPointer(
                    getApiPtr, typeof(OrtGetApiDelegate));
                IntPtr apiPtr = getApi(ORT_API_VERSION);
                if (apiPtr == IntPtr.Zero)
                {
                    throw new InvalidOperationException("OrtApi v" + ORT_API_VERSION + " unsupported by onnxruntime.dll");
                }

                _api = BindOrtApi(apiPtr);
                byte[] logId = Encoding.UTF8.GetBytes("snapdeck_ocr\0");
                CheckOrt(_api.CreateEnv(ORT_LOGGING_LEVEL_ERROR, logId, out _env), "CreateEnv");
                CheckOrt(_api.GetAllocatorWithDefaultOptions(out _allocator), "GetAllocatorWithDefaultOptions");
            }

            ReleaseSessionsLocked();

            CheckOrt(_api.CreateCpuMemoryInfo(ORT_ARENA_ALLOCATOR, ORT_MEM_TYPE_DEFAULT, out _cpuMemInfo), "CreateCpuMemoryInfo");

            IntPtr opts = IntPtr.Zero;
            try
            {
                CheckOrt(_api.CreateSessionOptions(out opts), "CreateSessionOptions");
                int threads = Math.Max(1, Math.Min(4, Environment.ProcessorCount));
                CheckOrt(_api.SetIntraOpNumThreads(opts, threads), "SetIntraOpNumThreads");
                CheckOrt(_api.SetInterOpNumThreads(opts, 1), "SetInterOpNumThreads");
                CheckOrt(_api.SetSessionGraphOptimizationLevel(opts, ORT_ENABLE_ALL), "SetSessionGraphOptimizationLevel");

                string detPath = Path.Combine(ocrDir, "ch_PP-OCRv5_det_mobile.onnx");
                string recPath = Path.Combine(ocrDir, "ch_PP-OCRv5_rec_mobile.onnx");
                CheckOrt(_api.CreateSession(_env, detPath, opts, out _detSession), "CreateSession(det)");
                CheckOrt(_api.CreateSession(_env, recPath, opts, out _recSession), "CreateSession(rec)");

                _detInputNamePtr = AllocUtf8String(GetSessionIoName(_detSession, true, 0));
                _detOutputNamePtr = AllocUtf8String(GetSessionIoName(_detSession, false, 0));
                _recInputNamePtr = AllocUtf8String(GetSessionIoName(_recSession, true, 0));
                _recOutputNamePtr = AllocUtf8String(GetSessionIoName(_recSession, false, 0));

                if (_charDict == null || _charDict.Length < 100)
                {
                    _charDict = LoadRecCharacterDictionary(_recSession);
                }

                _loadedFromDir = ocrDir;
                if (_idleTimer == null)
                {
                    _idleTimer = new Timer(OnIdleTimerTick, null, 60000, 60000);
                }
            }
            catch
            {
                ReleaseSessionsLocked();
                throw;
            }
            finally
            {
                if (opts != IntPtr.Zero)
                {
                    try { _api.ReleaseSessionOptions(opts); } catch { }
                }
            }
        }

        private static OrtApiTable BindOrtApi(IntPtr apiPtr)
        {
            OrtApiTable t = new OrtApiTable();
            t.GetErrorMessage = ReadSlot<OrtGetErrorMessageDelegate>(apiPtr, 2);
            t.CreateEnv = ReadSlot<OrtCreateEnvDelegate>(apiPtr, 3);
            t.CreateSession = ReadSlot<OrtCreateSessionDelegate>(apiPtr, 7);
            t.Run = ReadSlot<OrtRunDelegate>(apiPtr, 9);
            t.CreateSessionOptions = ReadSlot<OrtCreateSessionOptionsDelegate>(apiPtr, 10);
            t.SetSessionGraphOptimizationLevel = ReadSlot<OrtSetSessionGraphOptimizationLevelDelegate>(apiPtr, 23);
            t.SetIntraOpNumThreads = ReadSlot<OrtSetIntraOpNumThreadsDelegate>(apiPtr, 24);
            t.SetInterOpNumThreads = ReadSlot<OrtSetInterOpNumThreadsDelegate>(apiPtr, 25);
            t.SessionGetInputName = ReadSlot<OrtSessionGetNameDelegate>(apiPtr, 36);
            t.SessionGetOutputName = ReadSlot<OrtSessionGetNameDelegate>(apiPtr, 37);
            t.CreateTensorWithDataAsOrtValue = ReadSlot<OrtCreateTensorWithDataAsOrtValueDelegate>(apiPtr, 49);
            t.GetTensorMutableData = ReadSlot<OrtGetTensorMutableDataDelegate>(apiPtr, 51);
            t.GetDimensionsCount = ReadSlot<OrtGetDimensionsCountDelegate>(apiPtr, 61);
            t.GetDimensions = ReadSlot<OrtGetDimensionsDelegate>(apiPtr, 62);
            t.GetTensorTypeAndShape = ReadSlot<OrtGetTensorTypeAndShapeDelegate>(apiPtr, 65);
            t.CreateCpuMemoryInfo = ReadSlot<OrtCreateCpuMemoryInfoDelegate>(apiPtr, 69);
            t.AllocatorFree = ReadSlot<OrtAllocatorFreeDelegate>(apiPtr, 76);
            t.GetAllocatorWithDefaultOptions = ReadSlot<OrtGetAllocatorWithDefaultOptionsDelegate>(apiPtr, 78);
            t.ReleaseEnv = ReadSlot<OrtReleaseDelegate>(apiPtr, 92);
            t.ReleaseStatus = ReadSlot<OrtReleaseDelegate>(apiPtr, 93);
            t.ReleaseMemoryInfo = ReadSlot<OrtReleaseDelegate>(apiPtr, 94);
            t.ReleaseSession = ReadSlot<OrtReleaseDelegate>(apiPtr, 95);
            t.ReleaseValue = ReadSlot<OrtReleaseDelegate>(apiPtr, 96);
            t.ReleaseTensorTypeAndShapeInfo = ReadSlot<OrtReleaseDelegate>(apiPtr, 99);
            t.ReleaseSessionOptions = ReadSlot<OrtReleaseDelegate>(apiPtr, 100);
            t.SessionGetModelMetadata = ReadSlot<OrtSessionGetModelMetadataDelegate>(apiPtr, 111);
            t.ModelMetadataLookupCustomMetadataMap = ReadSlot<OrtModelMetadataLookupCustomMetadataMapDelegate>(apiPtr, 116);
            t.ReleaseModelMetadata = ReadSlot<OrtReleaseDelegate>(apiPtr, 118);
            return t;
        }

        private static T ReadSlot<T>(IntPtr apiPtr, int slotIndex) where T : class
        {
            IntPtr fnPtr = Marshal.ReadIntPtr(apiPtr, slotIndex * IntPtr.Size);
            if (fnPtr == IntPtr.Zero)
            {
                throw new InvalidOperationException("OrtApi slot " + slotIndex + " is null");
            }
            return Marshal.GetDelegateForFunctionPointer(fnPtr, typeof(T)) as T;
        }

        private static void CheckOrt(IntPtr status, string context)
        {
            if (status == IntPtr.Zero) return;
            string msg = "unknown error";
            try
            {
                IntPtr msgPtr = _api.GetErrorMessage(status);
                if (msgPtr != IntPtr.Zero) msg = PtrToUtf8String(msgPtr);
            }
            finally
            {
                _api.ReleaseStatus(status);
            }
            throw new InvalidOperationException("ORT " + context + " failed: " + msg);
        }

        private static string GetSessionIoName(IntPtr session, bool isInput, int index)
        {
            IntPtr namePtr = IntPtr.Zero;
            IntPtr st = isInput
                ? _api.SessionGetInputName(session, (UIntPtr)index, _allocator, out namePtr)
                : _api.SessionGetOutputName(session, (UIntPtr)index, _allocator, out namePtr);
            CheckOrt(st, isInput ? "SessionGetInputName" : "SessionGetOutputName");
            try
            {
                return PtrToUtf8String(namePtr);
            }
            finally
            {
                if (namePtr != IntPtr.Zero)
                {
                    IntPtr fst = _api.AllocatorFree(_allocator, namePtr);
                    if (fst != IntPtr.Zero) _api.ReleaseStatus(fst);
                }
            }
        }

        private static string[] LoadRecCharacterDictionary(IntPtr recSession)
        {
            IntPtr meta = IntPtr.Zero;
            IntPtr valPtr = IntPtr.Zero;
            CheckOrt(_api.SessionGetModelMetadata(recSession, out meta), "SessionGetModelMetadata");
            try
            {
                byte[] key = Encoding.UTF8.GetBytes("character\0");
                CheckOrt(_api.ModelMetadataLookupCustomMetadataMap(meta, _allocator, key, out valPtr), "LookupCustomMetadata(character)");
                if (valPtr == IntPtr.Zero)
                {
                    throw new InvalidOperationException("PP-OCRv5 rec model missing embedded 'character' metadata");
                }
                string raw = PtrToUtf8String(valPtr);
                // Split strictly on '\n' and strip only '\r' (NEVER Trim whitespace, because entry 0 is U+3000!)
                string[] lines = raw.Split('\n');
                // Remove trailing empty element only if raw ended with a trailing newline
                int count = lines.Length;
                if (count > 0 && lines[count - 1].Length == 0) count--;

                // PP-OCRv5 CTC dictionary layout (18,385 total classes):
                // [0] = "" (CTC blank), [1..count] = metadata characters (18,383), [count+1] = " " (ASCII space)
                string[] dict = new string[count + 2];
                dict[0] = "";
                for (int i = 0; i < count; i++)
                {
                    string s = lines[i];
                    if (s.Length > 0 && s[s.Length - 1] == '\r') s = s.Substring(0, s.Length - 1);
                    dict[i + 1] = s;
                }
                dict[count + 1] = " ";
                return dict;
            }
            finally
            {
                if (valPtr != IntPtr.Zero)
                {
                    IntPtr fst = _api.AllocatorFree(_allocator, valPtr);
                    if (fst != IntPtr.Zero) _api.ReleaseStatus(fst);
                }
                if (meta != IntPtr.Zero) _api.ReleaseModelMetadata(meta);
            }
        }

        private static IntPtr AllocUtf8String(string s)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(s + "\0");
            IntPtr p = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, p, bytes.Length);
            return p;
        }

        private static string PtrToUtf8String(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return "";
            int len = 0;
            while (Marshal.ReadByte(ptr, len) != 0) len++;
            if (len == 0) return "";
            byte[] buf = new byte[len];
            Marshal.Copy(ptr, buf, 0, len);
            return Encoding.UTF8.GetString(buf);
        }

        private static float[] RunSessionFloatTensor(
            IntPtr session, IntPtr inputNamePtr, IntPtr outputNamePtr,
            float[] inputData, long[] inputShape, out long[] outputShape)
        {
            GCHandle pin = GCHandle.Alloc(inputData, GCHandleType.Pinned);
            IntPtr inputVal = IntPtr.Zero;
            IntPtr outputVal = IntPtr.Zero;
            IntPtr shapeInfo = IntPtr.Zero;
            try
            {
                UIntPtr byteLen = (UIntPtr)((ulong)inputData.Length * 4UL);
                CheckOrt(_api.CreateTensorWithDataAsOrtValue(
                    _cpuMemInfo,
                    pin.AddrOfPinnedObject(),
                    byteLen,
                    inputShape,
                    (UIntPtr)inputShape.Length,
                    ONNX_TENSOR_ELEMENT_DATA_TYPE_FLOAT,
                    out inputVal), "CreateTensorWithDataAsOrtValue");

                IntPtr[] inNames = new IntPtr[] { inputNamePtr };
                IntPtr[] inVals = new IntPtr[] { inputVal };
                IntPtr[] outNames = new IntPtr[] { outputNamePtr };
                IntPtr[] outVals = new IntPtr[] { IntPtr.Zero };

                CheckOrt(_api.Run(
                    session,
                    IntPtr.Zero,
                    inNames,
                    inVals,
                    (UIntPtr)1,
                    outNames,
                    (UIntPtr)1,
                    outVals), "Run");

                outputVal = outVals[0];
                CheckOrt(_api.GetTensorTypeAndShape(outputVal, out shapeInfo), "GetTensorTypeAndShape");

                UIntPtr dimCountU;
                CheckOrt(_api.GetDimensionsCount(shapeInfo, out dimCountU), "GetDimensionsCount");
                int dimCount = (int)dimCountU;
                outputShape = new long[dimCount];
                CheckOrt(_api.GetDimensions(shapeInfo, outputShape, dimCountU), "GetDimensions");

                long totalElems = 1;
                for (int i = 0; i < dimCount; i++) totalElems *= outputShape[i];

                IntPtr outDataPtr;
                CheckOrt(_api.GetTensorMutableData(outputVal, out outDataPtr), "GetTensorMutableData");

                float[] result = new float[totalElems];
                if (totalElems > 0)
                {
                    Marshal.Copy(outDataPtr, result, 0, (int)totalElems);
                }
                return result;
            }
            finally
            {
                if (shapeInfo != IntPtr.Zero) _api.ReleaseTensorTypeAndShapeInfo(shapeInfo);
                if (outputVal != IntPtr.Zero) _api.ReleaseValue(outputVal);
                if (inputVal != IntPtr.Zero) _api.ReleaseValue(inputVal);
                if (pin.IsAllocated) pin.Free();
            }
        }

        // =========================================================================
        // Full PP-OCRv5 Detection + Recognition + Reading-Order Layout Pipeline
        // =========================================================================

        private static void RunFullPipelineLocked(Bitmap sourceBitmap, OcrRecognitionResult output)
        {
            int origW = sourceBitmap.Width;
            int origH = sourceBitmap.Height;

            // Sample border median background color (handles light mode, dark mode, colored UI strips cleanly)
            Color bgColor = EstimateBorderBackgroundColor(sourceBitmap);

            // Protective edge padding prevents DBNet from missing or clipping tight single-line / edge-aligned text
            int pad = (origH < 96 || origW < 160) ? 32 : 16;
            int padW = origW + pad * 2;
            int padH = origH + pad * 2;

            using (Bitmap paddedBmp = new Bitmap(padW, padH, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(paddedBmp))
                {
                    g.Clear(bgColor);
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.None;
                    g.DrawImage(sourceBitmap, new Rectangle(pad, pad, origW, origH), new Rectangle(0, 0, origW, origH), GraphicsUnit.Pixel);
                }

                List<DetectedBox> boxes = DetectTextBoxesLocked(paddedBmp, pad, origW, origH);

                List<RecognizedSegment> segments = new List<RecognizedSegment>();
                for (int i = 0; i < boxes.Count; i++)
                {
                    RecognizedSegment seg = RecognizeBoxLocked(paddedBmp, boxes[i], bgColor, pad, origW, origH);
                    if (seg != null)
                    {
                        segments.Add(seg);
                    }
                }

                // Zero-detection fallback: if DBNet found no boxes (e.g. ultra-tiny crop of 1-3 big glyphs),
                // directly feed the full image crop into SVTR/CRNN recognizer once.
                if (segments.Count == 0 && origW <= 1200 && origH <= 260)
                {
                    DetectedBox fullBox = new DetectedBox
                    {
                        PadX1 = Math.Max(0, pad - 4),
                        PadY1 = Math.Max(0, pad - 4),
                        PadX2 = Math.Min(padW, pad + origW + 4),
                        PadY2 = Math.Min(padH, pad + origH + 4),
                        OrigX1 = 0,
                        OrigY1 = 0,
                        OrigX2 = origW,
                        OrigY2 = origH,
                        Score = 1.0f
                    };
                    RecognizedSegment fallbackSeg = RecognizeBoxLocked(paddedBmp, fullBox, bgColor, pad, origW, origH);
                    if (fallbackSeg != null && fallbackSeg.Confidence >= 0.45f)
                    {
                        segments.Add(fallbackSeg);
                    }
                }

                BuildStructuredOutput(segments, origW, origH, output);
            }
        }

        private static Color EstimateBorderBackgroundColor(Bitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            int[,] pts = new int[,]
            {
                { 0, 0 }, { w - 1, 0 }, { 0, h - 1 }, { w - 1, h - 1 },
                { w / 2, 0 }, { w / 2, h - 1 }, { 0, h / 2 }, { w - 1, h / 2 }
            };
            byte[] rs = new byte[8];
            byte[] gs = new byte[8];
            byte[] bs = new byte[8];
            for (int i = 0; i < 8; i++)
            {
                Color c = bmp.GetPixel(pts[i, 0], pts[i, 1]);
                rs[i] = c.R;
                gs[i] = c.G;
                bs[i] = c.B;
            }
            Array.Sort(rs);
            Array.Sort(gs);
            Array.Sort(bs);
            return Color.FromArgb(255, rs[4], gs[4], bs[4]);
        }

        private static List<DetectedBox> DetectTextBoxesLocked(Bitmap paddedBmp, int pad, int origW, int origH)
        {
            int padW = paddedBmp.Width;
            int padH = paddedBmp.Height;

            float ratio = 1.0f;
            int maxSide = Math.Max(padW, padH);
            if (maxSide > DetMaxSide)
            {
                ratio = (float)DetMaxSide / maxSide;
            }

            int detW = Math.Max(32, ((int)Math.Round(padW * ratio / 32.0)) * 32);
            int detH = Math.Max(32, ((int)Math.Round(padH * ratio / 32.0)) * 32);

            float[] inputTensor;
            if (detW == padW && detH == padH)
            {
                inputTensor = ExtractDetNchwFloat(paddedBmp);
            }
            else
            {
                using (Bitmap resized = new Bitmap(detW, detH, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(resized))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(paddedBmp, new Rectangle(0, 0, detW, detH),
                            new Rectangle(0, 0, padW, padH), GraphicsUnit.Pixel);
                    }
                    inputTensor = ExtractDetNchwFloat(resized);
                }
            }

            long[] outShape;
            float[] probMap = RunSessionFloatTensor(
                _detSession, _detInputNamePtr, _detOutputNamePtr,
                inputTensor, new long[] { 1, 3, detH, detW }, out outShape);

            int outH = outShape.Length >= 4 ? (int)outShape[2] : detH;
            int outW = outShape.Length >= 4 ? (int)outShape[3] : detW;

            return ExtractBoxesFromProbMap(probMap, outW, outH, padW, padH, pad, origW, origH);
        }

        private static float[] ExtractDetNchwFloat(Bitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            int plane = w * h;
            float[] tensor = new float[3 * plane];

            // PaddleOCR / RapidOCR DBNet normalization (BGR channel order with ImageNet mean/std)
            const float inv255 = 1.0f / 255.0f;
            const float mean0 = 0.485f, invStd0 = 1.0f / 0.229f;
            const float mean1 = 0.456f, invStd1 = 1.0f / 0.224f;
            const float mean2 = 0.406f, invStd2 = 1.0f / 0.225f;

            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = bd.Stride;
                byte[] row = new byte[w * 4];
                int p1 = plane;
                int p2 = plane * 2;
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy(IntPtr.Add(bd.Scan0, y * stride), row, 0, w * 4);
                    int dstRow = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int si = x * 4;
                        int di = dstRow + x;
                        tensor[di] = (row[si] * inv255 - mean0) * invStd0;          // B
                        tensor[p1 + di] = (row[si + 1] * inv255 - mean1) * invStd1; // G
                        tensor[p2 + di] = (row[si + 2] * inv255 - mean2) * invStd2; // R
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
            return tensor;
        }

        private static List<DetectedBox> ExtractBoxesFromProbMap(
            float[] prob, int w, int h, int padW, int padH, int pad, int origW, int origH)
        {
            List<DetectedBox> rawBoxes = new List<DetectedBox>();
            int total = w * h;
            if (prob == null || prob.Length < total) return rawBoxes;

            byte[] visited = new byte[total];
            int[] queue = new int[Math.Min(total, 65536)];

            float scaleX = (float)padW / w;
            float scaleY = (float)padH / h;

            for (int startIdx = 0; startIdx < total; startIdx++)
            {
                if (visited[startIdx] != 0 || prob[startIdx] <= DetThresh) continue;

                // 8-connected BFS flood fill
                int qHead = 0, qTail = 0;
                visited[startIdx] = 1;
                if (qTail >= queue.Length) Array.Resize(ref queue, queue.Length * 2);
                queue[qTail++] = startIdx;

                int minX = startIdx % w;
                int maxX = minX;
                int minY = startIdx / w;
                int maxY = minY;
                int pixelArea = 0;
                double compProbSum = 0.0;

                while (qHead < qTail)
                {
                    int cur = queue[qHead++];
                    int cx = cur % w;
                    int cy = cur / w;

                    if (cx < minX) minX = cx;
                    if (cx > maxX) maxX = cx;
                    if (cy < minY) minY = cy;
                    if (cy > maxY) maxY = cy;
                    pixelArea++;
                    compProbSum += prob[cur];

                    int y0 = cy > 0 ? cy - 1 : 0;
                    int y1 = cy + 1 < h ? cy + 1 : h - 1;
                    int x0 = cx > 0 ? cx - 1 : 0;
                    int x1 = cx + 1 < w ? cx + 1 : w - 1;

                    for (int ny = y0; ny <= y1; ny++)
                    {
                        int rowOff = ny * w;
                        for (int nx = x0; nx <= x1; nx++)
                        {
                            int nIdx = rowOff + nx;
                            if (visited[nIdx] == 0 && prob[nIdx] > DetThresh)
                            {
                                visited[nIdx] = 1;
                                if (qTail >= queue.Length) Array.Resize(ref queue, queue.Length * 2);
                                queue[qTail++] = nIdx;
                            }
                        }
                    }
                }

                int bw = maxX - minX + 1;
                int bh = maxY - minY + 1;
                if (bw < 3 || bh < 3 || pixelArea < 8) continue;

                // Bounding box mean probability (DBNet box_score_fast) + component mean probability
                double bboxSum = 0.0;
                for (int y = minY; y <= maxY; y++)
                {
                    int ro = y * w;
                    for (int x = minX; x <= maxX; x++) bboxSum += prob[ro + x];
                }
                float boxScore = (float)(bboxSum / (bw * bh));
                float compMean = (float)(compProbSum / pixelArea);
                if (boxScore < DetBoxThresh || compMean < DetCompMeanThresh) continue;

                // Standard DBNet unclip expansion: d = area * unclip_ratio / perimeter
                float area = (float)bw * bh;
                float perimeter = 2.0f * (bw + bh);
                float d = Math.Max(1.5f, area * DetUnclipRatio / perimeter);

                // Expand in padded-image space cleanly without over-inflating into adjacent columns/lines
                float px1 = (minX - d) * scaleX - 1.0f;
                float py1 = (minY - d) * scaleY - 0.5f;
                float px2 = (maxX + 1 + d) * scaleX + 1.0f;
                float py2 = (maxY + 1 + d) * scaleY + 0.5f;

                px1 = Math.Max(0f, Math.Min(padW - 1f, px1));
                py1 = Math.Max(0f, Math.Min(padH - 1f, py1));
                px2 = Math.Max(px1 + 2f, Math.Min(padW, px2));
                py2 = Math.Max(py1 + 2f, Math.Min(padH, py2));

                float ox1 = Math.Max(0f, Math.Min(origW - 1f, px1 - pad));
                float oy1 = Math.Max(0f, Math.Min(origH - 1f, py1 - pad));
                float ox2 = Math.Max(ox1, Math.Min(origW, px2 - pad));
                float oy2 = Math.Max(oy1, Math.Min(origH, py2 - pad));

                if (ox2 - ox1 < 4f || oy2 - oy1 < 4f) continue;

                rawBoxes.Add(new DetectedBox
                {
                    PadX1 = px1,
                    PadY1 = py1,
                    PadX2 = px2,
                    PadY2 = py2,
                    OrigX1 = ox1,
                    OrigY1 = oy1,
                    OrigX2 = ox2,
                    OrigY2 = oy2,
                    Score = Math.Max(boxScore, compMean)
                });
            }

            if (rawBoxes.Count <= 1) return rawBoxes;

            // Deduplicate heavily overlapping / nested boxes while preserving distinct lines & columns
            rawBoxes.Sort(delegate(DetectedBox a, DetectedBox b)
            {
                float areaA = (a.OrigX2 - a.OrigX1) * (a.OrigY2 - a.OrigY1);
                float areaB = (b.OrigX2 - b.OrigX1) * (b.OrigY2 - b.OrigY1);
                return areaB.CompareTo(areaA);
            });

            List<DetectedBox> kept = new List<DetectedBox>(rawBoxes.Count);
            for (int i = 0; i < rawBoxes.Count; i++)
            {
                DetectedBox cand = rawBoxes[i];
                bool redundant = false;
                float candArea = (cand.OrigX2 - cand.OrigX1) * (cand.OrigY2 - cand.OrigY1);
                for (int j = 0; j < kept.Count; j++)
                {
                    DetectedBox k = kept[j];
                    float ix1 = Math.Max(cand.OrigX1, k.OrigX1);
                    float iy1 = Math.Max(cand.OrigY1, k.OrigY1);
                    float ix2 = Math.Min(cand.OrigX2, k.OrigX2);
                    float iy2 = Math.Min(cand.OrigY2, k.OrigY2);
                    if (ix2 > ix1 && iy2 > iy1)
                    {
                        float inter = (ix2 - ix1) * (iy2 - iy1);
                        if (candArea > 0 && (inter / candArea) > 0.80f)
                        {
                            redundant = true;
                            break;
                        }
                    }
                }
                if (!redundant) kept.Add(cand);
            }
            return kept;
        }

        private static RecognizedSegment RecognizeBoxLocked(
            Bitmap paddedBmp, DetectedBox box, Color bgColor, int pad, int origW, int origH)
        {
            int cx = (int)Math.Floor(box.PadX1);
            int cy = (int)Math.Floor(box.PadY1);
            int cw = (int)Math.Ceiling(box.PadX2) - cx;
            int ch = (int)Math.Ceiling(box.PadY2) - cy;
            if (cx < 0) { cw += cx; cx = 0; }
            if (cy < 0) { ch += cy; cy = 0; }
            if (cx + cw > paddedBmp.Width) cw = paddedBmp.Width - cx;
            if (cy + ch > paddedBmp.Height) ch = paddedBmp.Height - cy;
            if (cw < 4 || ch < 4) return null;

            double aspect = (double)cw / ch;
            int resizedW = Math.Max(16, Math.Min(RecMaxWidth - 4, (int)Math.Ceiling(RecImgHeight * aspect)));
            // Pad slightly on the right (4..7px, rounded to multiple of 4) with matching background color
            int imgW = ((resizedW + 4 + 3) / 4) * 4;
            if (imgW < 32) imgW = 32;
            if (imgW > RecMaxWidth) imgW = RecMaxWidth;

            float[] inputTensor;
            using (Bitmap recBmp = new Bitmap(imgW, RecImgHeight, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(recBmp))
                {
                    g.Clear(bgColor);
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(paddedBmp,
                        new Rectangle(0, 0, resizedW, RecImgHeight),
                        new Rectangle(cx, cy, cw, ch),
                        GraphicsUnit.Pixel);
                }
                inputTensor = ExtractRecNchwFloat(recBmp);
            }

            long[] outShape;
            float[] probs = RunSessionFloatTensor(
                _recSession, _recInputNamePtr, _recOutputNamePtr,
                inputTensor, new long[] { 1, 3, RecImgHeight, imgW }, out outShape);

            if (outShape == null || outShape.Length < 3) return null;
            int timeSteps = (int)outShape[1];
            int numClasses = (int)outShape[2];
            if (timeSteps <= 0 || numClasses <= 1) return null;

            // CTC Greedy Decode (model output is already post-Softmax probabilities in [0, 1])
            List<DecodedChar> chars = new List<DecodedChar>(timeSteps / 2);
            int prevIdx = 0;
            int dictLen = _charDict.Length;

            for (int t = 0; t < timeSteps; t++)
            {
                int rowOff = t * numClasses;
                int bestIdx = 0;
                float bestVal = probs[rowOff];
                for (int c = 1; c < numClasses; c++)
                {
                    float v = probs[rowOff + c];
                    if (v > bestVal)
                    {
                        bestVal = v;
                        bestIdx = c;
                    }
                }

                if (bestIdx == 0)
                {
                    prevIdx = 0;
                    continue;
                }

                if (bestIdx == prevIdx)
                {
                    if (chars.Count > 0)
                    {
                        DecodedChar last = chars[chars.Count - 1];
                        last.TEnd = t;
                        if (bestVal > last.Prob) last.Prob = bestVal;
                    }
                    continue;
                }

                prevIdx = bestIdx;
                string glyph = (bestIdx < dictLen) ? _charDict[bestIdx] : "";
                if (string.IsNullOrEmpty(glyph)) continue;
                chars.Add(new DecodedChar
                {
                    Text = glyph,
                    TStart = t,
                    TEnd = t,
                    Prob = bestVal
                });
            }

            // Trim leading/trailing pure spaces
            int start = 0;
            int end = chars.Count - 1;
            while (start <= end && string.IsNullOrWhiteSpace(chars[start].Text)) start++;
            while (end >= start && string.IsNullOrWhiteSpace(chars[end].Text)) end--;
            if (start > end) return null;

            StringBuilder rawSb = new StringBuilder();
            double confSum = 0.0;
            int confCount = 0;
            for (int i = start; i <= end; i++)
            {
                if (!string.IsNullOrWhiteSpace(chars[i].Text))
                {
                    confSum += chars[i].Prob;
                    confCount++;
                }
            }

            if (confCount == 0) return null;
            float avgConf = (float)(confSum / confCount);
            if (avgConf < RecMinConfidence) return null;

            // Convert crop rect in paddedBmp back to original-image coordinate frame
            float cropOrigX = cx - pad;
            float cropOrigW = cw;

            float visY1 = Math.Max(0f, Math.Min(origH - 1f, box.OrigY1));
            float visY2 = Math.Max(visY1 + 2f, Math.Min(origH, box.OrigY2));
            float visH = visY2 - visY1;

            // Precompute per-character visual center X and half-width in original image coordinates,
            // expanding single-timestep CTC spikes into full-glyph boxes that tile cleanly without overlap.
            float scaleTimeToCrop = (float)imgW / Math.Max(1, resizedW);
            int spanLen = end - start + 1;
            float[] chLeft = new float[spanLen];
            float[] chRight = new float[spanLen];
            float[] chCenter = new float[spanLen];
            float[] chHalfW = new float[spanLen];

            for (int idx = 0; idx < spanLen; idx++)
            {
                DecodedChar dc = chars[start + idx];
                float fL = Math.Max(0f, Math.Min(1f, ((float)dc.TStart / timeSteps) * scaleTimeToCrop));
                float fR = Math.Max(fL, Math.Min(1f, ((float)(dc.TEnd + 1) / timeSteps) * scaleTimeToCrop));
                float spikeL = cropOrigX + fL * cropOrigW;
                float spikeR = cropOrigX + fR * cropOrigW;
                float center = 0.5f * (spikeL + spikeR);

                bool isCjk = dc.Text.Length > 0 && IsCjkGlyph(dc.Text[0]);
                // Typical rendered glyph width relative to DBNet box height (box height ~= 1.25x glyph height)
                float halfW = Math.Max(0.5f * (spikeR - spikeL), visH * (isCjk ? 0.42f : 0.25f));
                chCenter[idx] = center;
                chHalfW[idx] = halfW;
                chLeft[idx] = center - halfW;
                chRight[idx] = center + halfW;
            }

            // Clamp neighboring non-space characters at their visual midpoint so adjacent highlights never overlap
            for (int idx = 0; idx < spanLen - 1; idx++)
            {
                if (string.IsNullOrWhiteSpace(chars[start + idx].Text) ||
                    string.IsNullOrWhiteSpace(chars[start + idx + 1].Text)) continue;
                if (chRight[idx] > chLeft[idx + 1])
                {
                    float mid = 0.5f * (chCenter[idx] + chCenter[idx + 1]);
                    chRight[idx] = mid;
                    chLeft[idx + 1] = mid;
                }
            }

            RecognizedSegment seg = new RecognizedSegment();
            seg.Confidence = avgConf;

            StringBuilder tokenSb = new StringBuilder();
            string pendingSpace = "";
            float tokLeft = float.MaxValue;
            float tokRight = float.MinValue;
            int prevNonSpaceIdx = -1;

            float segMinX = float.MaxValue;
            float segMaxX = float.MinValue;

            Action flushToken = delegate()
            {
                if (tokenSb.Length == 0) return;
                float wx1 = Math.Max(0f, Math.Min(origW - 2f, tokLeft));
                float wx2 = Math.Max(wx1 + 2f, Math.Min(origW, tokRight));

                if (wx1 < segMinX) segMinX = wx1;
                if (wx2 > segMaxX) segMaxX = wx2;

                if (rawSb.Length > 0 && pendingSpace.Length > 0)
                {
                    rawSb.Append(pendingSpace);
                }
                rawSb.Append(tokenSb.ToString());

                seg.Words.Add(new OcrWordBox
                {
                    Text = tokenSb.ToString(),
                    Bounds = new RectangleF(wx1, visY1, wx2 - wx1, visH),
                    PrecedingSpace = pendingSpace
                });
                tokenSb.Length = 0;
                pendingSpace = "";
                tokLeft = float.MaxValue;
                tokRight = float.MinValue;
            };

            for (int idx = 0; idx < spanLen; idx++)
            {
                DecodedChar dc = chars[start + idx];
                if (string.IsNullOrWhiteSpace(dc.Text))
                {
                    flushToken();
                    pendingSpace += dc.Text;
                    continue;
                }

                // Recover wide horizontal column gaps (e.g. multi-space KPI / table columns inside a single DBNet line)
                // when PP-OCRv5 skips emitting explicit spaces around CJK transitions.
                if (prevNonSpaceIdx >= 0 && pendingSpace.Length == 0)
                {
                    float emptyGap = (chCenter[idx] - chCenter[prevNonSpaceIdx]) - (chHalfW[idx] + chHalfW[prevNonSpaceIdx]);
                    if (emptyGap >= visH * 0.48f)
                    {
                        flushToken();
                        pendingSpace = "  ";
                    }
                }

                char firstCh = dc.Text[0];
                bool isCjk = IsCjkGlyph(firstCh);

                if (isCjk)
                {
                    flushToken();
                    tokenSb.Append(dc.Text);
                    tokLeft = chLeft[idx];
                    tokRight = chRight[idx];
                    flushToken();
                }
                else
                {
                    if (tokenSb.Length == 0)
                    {
                        tokLeft = chLeft[idx];
                        tokRight = chRight[idx];
                    }
                    else
                    {
                        if (chLeft[idx] < tokLeft) tokLeft = chLeft[idx];
                        if (chRight[idx] > tokRight) tokRight = chRight[idx];
                    }
                    tokenSb.Append(dc.Text);
                }

                prevNonSpaceIdx = idx;
            }
            flushToken();

            if (seg.Words.Count == 0) return null;

            seg.Text = rawSb.ToString();
            float finalX1 = segMinX < float.MaxValue ? segMinX : box.OrigX1;
            float finalX2 = segMaxX > float.MinValue ? segMaxX : box.OrigX2;
            seg.Bounds = new RectangleF(finalX1, visY1, Math.Max(2f, finalX2 - finalX1), visH);
            return seg;
        }

        private static float[] ExtractRecNchwFloat(Bitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            int plane = w * h;
            float[] tensor = new float[3 * plane];

            // PP-OCRv5 Rec normalization: (pixel / 255.0 - 0.5) / 0.5 in BGR order
            const float scale = 2.0f / 255.0f;

            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = bd.Stride;
                byte[] row = new byte[w * 4];
                int p1 = plane;
                int p2 = plane * 2;
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy(IntPtr.Add(bd.Scan0, y * stride), row, 0, w * 4);
                    int dstRow = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int si = x * 4;
                        int di = dstRow + x;
                        tensor[di] = row[si] * scale - 1.0f;          // B
                        tensor[p1 + di] = row[si + 1] * scale - 1.0f; // G
                        tensor[p2 + di] = row[si + 2] * scale - 1.0f; // R
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
            return tensor;
        }

        private static void BuildStructuredOutput(
            List<RecognizedSegment> segments, int origW, int origH, OcrRecognitionResult output)
        {
            if (segments == null || segments.Count == 0)
            {
                output.FullText = "";
                return;
            }

            // Sort segments top-to-bottom by vertical center first so row clustering is deterministic
            segments.Sort(delegate(RecognizedSegment a, RecognizedSegment b)
            {
                float cyA = a.Bounds.Y + a.Bounds.Height * 0.5f;
                float cyB = b.Bounds.Y + b.Bounds.Height * 0.5f;
                int cmp = cyA.CompareTo(cyB);
                return cmp != 0 ? cmp : a.Bounds.X.CompareTo(b.Bounds.X);
            });

            // Cluster segments into visual lines when vertical overlap > 50% of shorter box height
            List<List<RecognizedSegment>> rows = new List<List<RecognizedSegment>>();
            List<float> rowTop = new List<float>();
            List<float> rowBot = new List<float>();

            for (int i = 0; i < segments.Count; i++)
            {
                RecognizedSegment seg = segments[i];
                int bestRow = -1;
                float bestOverlap = 0f;

                for (int r = 0; r < rows.Count; r++)
                {
                    float rTop = rowTop[r];
                    float rBot = rowBot[r];
                    float inter = Math.Min(seg.Bounds.Bottom, rBot) - Math.Max(seg.Bounds.Top, rTop);
                    float minH = Math.Min(seg.Bounds.Height, rBot - rTop);
                    if (minH > 0f && inter > 0f)
                    {
                        float overlapRatio = inter / minH;
                        if (overlapRatio >= 0.50f && overlapRatio > bestOverlap)
                        {
                            bestOverlap = overlapRatio;
                            bestRow = r;
                        }
                    }
                }

                if (bestRow >= 0)
                {
                    rows[bestRow].Add(seg);
                    if (seg.Bounds.Top < rowTop[bestRow]) rowTop[bestRow] = seg.Bounds.Top;
                    if (seg.Bounds.Bottom > rowBot[bestRow]) rowBot[bestRow] = seg.Bounds.Bottom;
                }
                else
                {
                    List<RecognizedSegment> newRow = new List<RecognizedSegment>();
                    newRow.Add(seg);
                    rows.Add(newRow);
                    rowTop.Add(seg.Bounds.Top);
                    rowBot.Add(seg.Bounds.Bottom);
                }
            }

            // Sort rows top-to-bottom
            List<int> rowOrder = new List<int>(rows.Count);
            for (int r = 0; r < rows.Count; r++) rowOrder.Add(r);
            rowOrder.Sort(delegate(int a, int b)
            {
                float cyA = 0.5f * (rowTop[a] + rowBot[a]);
                float cyB = 0.5f * (rowTop[b] + rowBot[b]);
                return cyA.CompareTo(cyB);
            });

            StringBuilder fullSb = new StringBuilder();
            for (int li = 0; li < rowOrder.Count; li++)
            {
                List<RecognizedSegment> row = rows[rowOrder[li]];
                row.Sort(delegate(RecognizedSegment a, RecognizedSegment b) { return a.Bounds.X.CompareTo(b.Bounds.X); });

                OcrLineBox lineBox = new OcrLineBox();
                StringBuilder lineSb = new StringBuilder();
                float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;

                for (int si = 0; si < row.Count; si++)
                {
                    RecognizedSegment seg = row[si];
                    string sep = "";
                    if (si > 0)
                    {
                        RecognizedSegment prev = row[si - 1];
                        float gap = seg.Bounds.Left - prev.Bounds.Right;
                        float refH = 0.5f * (prev.Bounds.Height + seg.Bounds.Height);
                        if (gap >= refH * 0.65f)
                        {
                            sep = "  ";
                        }
                        else if (gap >= refH * 0.18f)
                        {
                            sep = " ";
                        }
                        else if (prev.Text.Length > 0 && seg.Text.Length > 0 &&
                                 IsAsciiAlphaNum(prev.Text[prev.Text.Length - 1]) &&
                                 IsAsciiAlphaNum(seg.Text[0]))
                        {
                            sep = " ";
                        }
                    }

                    lineSb.Append(sep);
                    lineSb.Append(seg.Text);

                    for (int wi = 0; wi < seg.Words.Count; wi++)
                    {
                        OcrWordBox wb = seg.Words[wi];
                        if (wi == 0 && si > 0 && sep.Length > 0)
                        {
                            wb.PrecedingSpace = sep;
                        }
                        wb.LineIndex = li;
                        wb.WordIndexInLine = lineBox.Words.Count;
                        lineBox.Words.Add(wb);
                        output.AllWords.Add(wb);

                        if (wb.Bounds.Left < minX) minX = wb.Bounds.Left;
                        if (wb.Bounds.Top < minY) minY = wb.Bounds.Top;
                        if (wb.Bounds.Right > maxX) maxX = wb.Bounds.Right;
                        if (wb.Bounds.Bottom > maxY) maxY = wb.Bounds.Bottom;
                    }
                }

                lineBox.FormattedText = lineSb.ToString();
                lineBox.Bounds = minX < float.MaxValue
                    ? new RectangleF(minX, minY, Math.Max(2f, maxX - minX), Math.Max(2f, maxY - minY))
                    : new RectangleF(0, 0, origW, origH);

                output.Lines.Add(lineBox);
                if (li > 0) fullSb.AppendLine();
                fullSb.Append(lineBox.FormattedText);
            }

            output.FullText = fullSb.ToString();
        }

        private static bool IsCjkGlyph(char c)
        {
            return (c >= 0x4E00 && c <= 0x9FFF) ||
                   (c >= 0x3400 && c <= 0x4DBF) ||
                   (c >= 0xF900 && c <= 0xFAFF) ||
                   (c >= 0x3000 && c <= 0x303F) ||
                   (c >= 0xFF01 && c <= 0xFF60);
        }

        private static bool IsAsciiAlphaNum(char c)
        {
            return (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
        }
    }
}
