using System;
using System.IO;
using System.Runtime.InteropServices;

namespace CyrFlip
{
    /// <summary>Thrown when Media Foundation fails to write because the target disk is full.</summary>
    internal sealed class RecordingDiskFullException : IOException
    {
        public RecordingDiskFullException(string message, int hresult) : base(message, hresult) { }
    }

    /// <summary>
    /// Silent H.264 (<c>yuv420p</c>) MP4 writer over Windows Media Foundation <c>IMFSinkWriter</c>
    /// (ticket CYRFLP-0229), called through raw COM vtables verified against Windows SDK 10.0.28000.0
    /// (<c>mfobjects.h</c>, <c>mfreadwrite.h</c>, <c>mfapi.h</c>, <c>mfidl.h</c>): zero external packages.
    /// </summary>
    internal sealed class MediaFoundationMp4Writer : IDisposable
    {
        private const uint MfVersion = 0x00020070;
        private const uint MfStartupLite = 0x00000001;
        private const uint MfVideoInterlaceProgressive = 2;
        private const uint MfH264ProfileMain = 77;
        private const int HrDiskFull1 = unchecked((int)0x80070070); // ERROR_DISK_FULL
        private const int HrDiskFull2 = unchecked((int)0x80070027); // ERROR_HANDLE_DISK_FULL

        // Verified vtable slots from mfobjects.h and mfreadwrite.h (Windows SDK 10.0.28000.0):
        // IMFAttributes (inherits IUnknown 0..2)
        private const int SlotAttrSetUint32 = 21;
        private const int SlotAttrSetUint64 = 22;
        private const int SlotAttrSetGuid = 24;

        // IMFMediaBuffer (inherits IUnknown 0..2)
        private const int SlotBufferLock = 3;
        private const int SlotBufferUnlock = 4;
        private const int SlotBufferSetCurrentLength = 6;

        // IMFSample (inherits IMFAttributes 0..32)
        private const int SlotSampleSetSampleTime = 36;
        private const int SlotSampleSetSampleDuration = 38;
        private const int SlotSampleAddBuffer = 42;

        // IMFSinkWriter (inherits IUnknown 0..2)
        private const int SlotWriterAddStream = 3;
        private const int SlotWriterSetInputMediaType = 4;
        private const int SlotWriterBeginWriting = 5;
        private const int SlotWriterWriteSample = 6;
        private const int SlotWriterFinalize = 11;

        private static Guid s_mfMtMajorType = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static Guid s_mfMtSubtype = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static Guid s_mfMtAvgBitrate = new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
        private static Guid s_mfMtInterlaceMode = new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        private static Guid s_mfMtFrameSize = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        private static Guid s_mfMtFrameRate = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        private static Guid s_mfMtPixelAspectRatio = new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
        private static Guid s_mfMtDefaultStride = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        private static Guid s_mfMtMpeg2Profile = new Guid("ad76a80b-2d5c-4e0b-b375-64e520137036");
        private static Guid s_mfMediaTypeVideo = new Guid("73646976-0000-0010-8000-00aa00389b71");
        private static Guid s_mfVideoFormatH264 = new Guid("34363248-0000-0010-8000-00aa00389b71");
        private static Guid s_mfVideoFormatNv12 = new Guid("3231564e-0000-0010-8000-00aa00389b71");
        private static Guid s_mfTranscodeContainerType = new Guid("150ff23f-4abc-478b-ac4f-e1916fba1cca");
        private static Guid s_mfTranscodeContainerTypeMpeg4 = new Guid("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a");
        private static Guid s_mfSinkWriterDisableThrottling = new Guid("08b845d8-2b74-4afe-9d53-be16d2d5ae4f");
        private static Guid s_mfReadwriteEnableHardwareTransforms = new Guid("a634a91c-822b-41b9-a494-4de4643612b0");

        [DllImport("mfplat.dll")]
        private static extern int MFStartup(uint version, uint dwFlags);

        [DllImport("mfplat.dll")]
        private static extern int MFShutdown();

        [DllImport("mfplat.dll")]
        private static extern int MFCreateAttributes(out IntPtr ppMFAttributes, uint cInitialSize);

        [DllImport("mfplat.dll")]
        private static extern int MFCreateMediaType(out IntPtr ppMFType);

        [DllImport("mfplat.dll")]
        private static extern int MFCreateMemoryBuffer(uint cbMaxLength, out IntPtr ppBuffer);

        [DllImport("mfplat.dll")]
        private static extern int MFCreateSample(out IntPtr ppIMFSample);

        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
        private static extern int MFCreateSinkWriterFromURL(
            string pwszOutputURL, IntPtr pByteStream, IntPtr pAttributes, out IntPtr ppSinkWriter);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnSetUint32(IntPtr self, ref Guid guidKey, uint value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnSetUint64(IntPtr self, ref Guid guidKey, ulong value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnSetGuid(IntPtr self, ref Guid guidKey, ref Guid guidValue);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnBufferLock(IntPtr self, out IntPtr ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnBufferUnlock(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnBufferSetCurrentLength(IntPtr self, uint cbCurrentLength);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnSampleSetTime(IntPtr self, long hnsSampleTime);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnSampleSetDuration(IntPtr self, long hnsSampleDuration);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnSampleAddBuffer(IntPtr self, IntPtr pBuffer);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnWriterAddStream(IntPtr self, IntPtr pTargetMediaType, out uint pdwStreamIndex);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnWriterSetInputMediaType(IntPtr self, uint dwStreamIndex, IntPtr pInputMediaType, IntPtr pEncodingParameters);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnWriterPlain(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int FnWriterWriteSample(IntPtr self, uint dwStreamIndex, IntPtr pSample);

        private readonly int _width;
        private readonly int _height;
        private readonly int _fps;
        private readonly byte[] _nv12;
        private IntPtr _writer;
        private uint _streamIndex;
        private bool _started;
        private bool _finalized;
        private bool _disposed;

        public MediaFoundationMp4Writer(string tempOutputPath, int width, int height, int fps)
        {
            if ((width & 1) != 0 || (height & 1) != 0 || width < RecordingMath.Mp4MinDimension || height < RecordingMath.Mp4MinDimension)
                throw new ArgumentException("MP4 dimensions must be even and at least 64 px.");

            _width = width;
            _height = height;
            _fps = Math.Max(RecordingMath.MinFps, Math.Min(RecordingMath.MaxFps, fps));
            _nv12 = new byte[width * height * 3 / 2];

            CheckHr(MFStartup(MfVersion, MfStartupLite));
            _started = true;

            try
            {
                if (!TryInitializeWriter(tempOutputPath, hardwareTransforms: true, out int hr))
                {
                    ReleaseCom(ref _writer);
                    TryDeletePartial(tempOutputPath);
                    if (!TryInitializeWriter(tempOutputPath, hardwareTransforms: false, out hr))
                    {
                        ReleaseCom(ref _writer);
                        CheckHr(hr);
                    }
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private bool TryInitializeWriter(string outputPath, bool hardwareTransforms, out int hr)
        {
            IntPtr attrs = IntPtr.Zero;
            IntPtr outType = IntPtr.Zero;
            IntPtr inType = IntPtr.Zero;
            try
            {
                hr = MFCreateAttributes(out attrs, 4);
                if (hr < 0) return false;

                hr = SetGuid(attrs, ref s_mfTranscodeContainerType, ref s_mfTranscodeContainerTypeMpeg4);
                if (hr < 0) return false;
                hr = SetUint32(attrs, ref s_mfSinkWriterDisableThrottling, 1);
                if (hr < 0) return false;
                if (hardwareTransforms)
                {
                    hr = SetUint32(attrs, ref s_mfReadwriteEnableHardwareTransforms, 1);
                    if (hr < 0) return false;
                }

                hr = MFCreateSinkWriterFromURL(outputPath, IntPtr.Zero, attrs, out _writer);
                if (hr < 0) return false;

                hr = MFCreateMediaType(out outType);
                if (hr < 0) return false;
                uint bitrate = EstimateBitrate(_width, _height, _fps);
                hr = ConfigureVideoType(outType, ref s_mfVideoFormatH264, bitrate, setProfile: true, setStride: false);
                if (hr < 0) return false;

                hr = Slot<FnWriterAddStream>(_writer, SlotWriterAddStream)(_writer, outType, out _streamIndex);
                if (hr < 0) return false;

                hr = MFCreateMediaType(out inType);
                if (hr < 0) return false;
                hr = ConfigureVideoType(inType, ref s_mfVideoFormatNv12, 0, setProfile: false, setStride: true);
                if (hr < 0) return false;

                hr = Slot<FnWriterSetInputMediaType>(_writer, SlotWriterSetInputMediaType)(_writer, _streamIndex, inType, IntPtr.Zero);
                if (hr < 0) return false;

                hr = Slot<FnWriterPlain>(_writer, SlotWriterBeginWriting)(_writer);
                return hr >= 0;
            }
            finally
            {
                ReleaseCom(ref inType);
                ReleaseCom(ref outType);
                ReleaseCom(ref attrs);
            }
        }

        private int ConfigureVideoType(IntPtr mediaType, ref Guid subtype, uint bitrate, bool setProfile, bool setStride)
        {
            int hr = SetGuid(mediaType, ref s_mfMtMajorType, ref s_mfMediaTypeVideo);
            if (hr < 0) return hr;
            hr = SetGuid(mediaType, ref s_mfMtSubtype, ref subtype);
            if (hr < 0) return hr;
            hr = SetUint32(mediaType, ref s_mfMtInterlaceMode, MfVideoInterlaceProgressive);
            if (hr < 0) return hr;
            hr = SetUint64(mediaType, ref s_mfMtFrameSize, PackSize((uint)_width, (uint)_height));
            if (hr < 0) return hr;
            hr = SetUint64(mediaType, ref s_mfMtFrameRate, PackSize((uint)_fps, 1));
            if (hr < 0) return hr;
            hr = SetUint64(mediaType, ref s_mfMtPixelAspectRatio, PackSize(1, 1));
            if (hr < 0) return hr;
            if (bitrate > 0)
            {
                hr = SetUint32(mediaType, ref s_mfMtAvgBitrate, bitrate);
                if (hr < 0) return hr;
            }
            if (setProfile)
            {
                hr = SetUint32(mediaType, ref s_mfMtMpeg2Profile, MfH264ProfileMain);
                if (hr < 0) return hr;
            }
            if (setStride)
            {
                hr = SetUint32(mediaType, ref s_mfMtDefaultStride, unchecked((uint)_width));
                if (hr < 0) return hr;
            }
            return 0;
        }

        public void WriteBgraFrame(byte[] bgra, int stride, long timestamp100Ns, long duration100Ns)
        {
            if (_disposed || _finalized || _writer == IntPtr.Zero)
                throw new ObjectDisposedException(nameof(MediaFoundationMp4Writer));

            RecordingMath.BgraToNv12(bgra, stride, _width, _height, _nv12);

            IntPtr buffer = IntPtr.Zero;
            IntPtr sample = IntPtr.Zero;
            try
            {
                CheckHr(MFCreateMemoryBuffer((uint)_nv12.Length, out buffer));
                CheckHr(Slot<FnBufferLock>(buffer, SlotBufferLock)(buffer, out IntPtr dst, out _, out _));
                try
                {
                    Marshal.Copy(_nv12, 0, dst, _nv12.Length);
                }
                finally
                {
                    Slot<FnBufferUnlock>(buffer, SlotBufferUnlock)(buffer);
                }
                CheckHr(Slot<FnBufferSetCurrentLength>(buffer, SlotBufferSetCurrentLength)(buffer, (uint)_nv12.Length));

                CheckHr(MFCreateSample(out sample));
                CheckHr(Slot<FnSampleAddBuffer>(sample, SlotSampleAddBuffer)(sample, buffer));
                CheckHr(Slot<FnSampleSetTime>(sample, SlotSampleSetSampleTime)(sample, timestamp100Ns));
                CheckHr(Slot<FnSampleSetDuration>(sample, SlotSampleSetSampleDuration)(sample, duration100Ns));

                int hr = Slot<FnWriterWriteSample>(_writer, SlotWriterWriteSample)(_writer, _streamIndex, sample);
                if (hr == HrDiskFull1 || hr == HrDiskFull2)
                    throw new RecordingDiskFullException("Target disk is full.", hr);
                CheckHr(hr);
            }
            finally
            {
                ReleaseCom(ref sample);
                ReleaseCom(ref buffer);
            }
        }

        public void FinalizeVideo()
        {
            if (_disposed || _finalized || _writer == IntPtr.Zero) return;
            _finalized = true;
            int hr = Slot<FnWriterPlain>(_writer, SlotWriterFinalize)(_writer);
            if (hr == HrDiskFull1 || hr == HrDiskFull2)
                throw new RecordingDiskFullException("Target disk is full while finalizing video.", hr);
            CheckHr(hr);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseCom(ref _writer);
            if (_started)
            {
                _started = false;
                MFShutdown();
            }
        }

        private static uint EstimateBitrate(int width, int height, int fps)
        {
            long pixelsPerSecond = (long)width * height * fps;
            long bps = Math.Max(800_000L, Math.Min(16_000_000L, pixelsPerSecond / 5));
            return (uint)bps;
        }

        private static ulong PackSize(uint high, uint low) => ((ulong)high << 32) | low;

        private static int SetUint32(IntPtr attrs, ref Guid key, uint value)
            => Slot<FnSetUint32>(attrs, SlotAttrSetUint32)(attrs, ref key, value);

        private static int SetUint64(IntPtr attrs, ref Guid key, ulong value)
            => Slot<FnSetUint64>(attrs, SlotAttrSetUint64)(attrs, ref key, value);

        private static int SetGuid(IntPtr attrs, ref Guid key, ref Guid value)
            => Slot<FnSetGuid>(attrs, SlotAttrSetGuid)(attrs, ref key, ref value);

        private static TDelegate Slot<TDelegate>(IntPtr comObject, int slot) where TDelegate : Delegate
        {
            IntPtr vtable = Marshal.ReadIntPtr(comObject);
            IntPtr fnPtr = Marshal.ReadIntPtr(vtable, slot * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer<TDelegate>(fnPtr);
        }

        private static void CheckHr(int hr)
        {
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        }

        private static void ReleaseCom(ref IntPtr ptr)
        {
            if (ptr != IntPtr.Zero)
            {
                Marshal.Release(ptr);
                ptr = IntPtr.Zero;
            }
        }

        private static void TryDeletePartial(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                ScreenshotLog.Log("MP4 retry temp delete failed: " + ex.GetType().Name);
            }
        }
    }
}
