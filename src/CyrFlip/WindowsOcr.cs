using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

namespace CyrFlip
{
    /// <summary>
    /// The text recognition Windows has (<c>Windows.Media.Ocr</c>), ticket CYRFLP-0228, called through its WinRT
    /// vtables: no package and no projection assembly, so both editions read it with the same code and the publish stays
    /// as small as it was. A slot number is 6 (IUnknown and IInspectable) plus the method's place in the interface as the
    /// system metadata lists it (<c>Windows.*.winmd</c>); a wrong one calls another method, so change them only against
    /// that metadata. Everything runs on the calling thread, which must not be a UI thread.
    /// </summary>
    internal static class WindowsOcr
    {
        private const int InspectableSlots = 6;
        private const int Bgra8 = 87;
        private const int AsyncStarted = 0;
        private const int AsyncCompleted = 1;

        private static Guid s_engineStatics = new Guid("5BFFA85A-3384-3540-9940-699120D428A8");
        private static Guid s_languageFactory = new Guid("9B0252AC-0C27-44F8-B792-9793FB66C63E");
        private static Guid s_bitmapStatics = new Guid("DF0385DB-672F-4A9D-806E-C2442F343E86");
        private static Guid s_bufferFactory = new Guid("71AF914D-C10F-484B-BC50-14BC623B3A27");
        private static Guid s_bufferBytes = new Guid("905A0FEF-BC53-11DF-8C49-001E4FC686DA");
        private static Guid s_asyncInfo = new Guid("00000036-0000-0000-C000-000000000046");

        [DllImport("combase.dll")]
        private static extern int RoInitialize(int initType);

        [DllImport("combase.dll")]
        private static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);

        [DllImport("combase.dll", CharSet = CharSet.Unicode)]
        private static extern int WindowsCreateString(string source, int length, out IntPtr hstring);

        [DllImport("combase.dll")]
        private static extern int WindowsDeleteString(IntPtr hstring);

        [DllImport("combase.dll")]
        private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);

        [StructLayout(LayoutKind.Sequential)]
        private struct WinRtRect
        {
            public float X, Y, Width, Height;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetPointer(IntPtr self, out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetUInt(IntPtr self, out uint value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetInt(IntPtr self, out int value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int MakeFromPointer(IntPtr self, IntPtr argument, out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int MakeFromUInt(IntPtr self, uint argument, out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetUInt(IntPtr self, uint value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetRect(IntPtr self, out WinRtRect value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CopyFromBuffer(IntPtr self, IntPtr buffer, int format, int width, int height, out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Plain(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int QueryFor(IntPtr self, ref Guid iid, out IntPtr value);

        /// <summary>One interface pointer, released when it goes out of use.</summary>
        private sealed class Com : IDisposable
        {
            private IntPtr _pointer;

            public Com(IntPtr pointer)
            {
                if (pointer == IntPtr.Zero) throw new InvalidOperationException("The recognition gave no object.");
                _pointer = pointer;
            }

            public IntPtr Pointer => _pointer;

            public TDelegate Slot<TDelegate>(int slot) where TDelegate : Delegate
            {
                IntPtr table = Marshal.ReadIntPtr(_pointer);
                return Marshal.GetDelegateForFunctionPointer<TDelegate>(Marshal.ReadIntPtr(table, slot * IntPtr.Size));
            }

            public Com Query(Guid iid)
            {
                // IUnknown's own slot: Marshal.QueryInterface takes the id by ref on one edition and by in on the other.
                Check(Slot<QueryFor>(0)(_pointer, ref iid, out IntPtr other));
                return new Com(other);
            }

            public Com Get(int slot)
            {
                Check(Slot<GetPointer>(slot)(_pointer, out IntPtr value));
                return new Com(value);
            }

            public void Dispose()
            {
                IntPtr pointer = Interlocked.Exchange(ref _pointer, IntPtr.Zero);
                if (pointer != IntPtr.Zero) Marshal.Release(pointer);
            }
        }

        /// <summary>One HSTRING built from managed text, deleted when it goes out of use.</summary>
        private sealed class Text : IDisposable
        {
            public Text(string value)
            {
                Check(WindowsCreateString(value, value.Length, out IntPtr handle));
                Handle = handle;
            }

            public IntPtr Handle { get; }
            public void Dispose() => WindowsDeleteString(Handle);

            /// <summary>The string an HSTRING out-parameter holds; the HSTRING is deleted.</summary>
            public static string Take(Com source, int slot)
            {
                Check(source.Slot<GetPointer>(slot)(source.Pointer, out IntPtr handle));
                try
                {
                    IntPtr buffer = WindowsGetStringRawBuffer(handle, out uint length);
                    return length == 0 ? "" : Marshal.PtrToStringUni(buffer, (int)length);
                }
                finally { WindowsDeleteString(handle); }
            }
        }

        private static void Check(int result)
        {
            if (result < 0) Marshal.ThrowExceptionForHR(result);
        }

        private static Com Factory(string runtimeClass, Guid iid)
        {
            // Already initialized, in any apartment, is as good: the classes used here are agile.
            RoInitialize(1);
            using var name = new Text(runtimeClass);
            Check(RoGetActivationFactory(name.Handle, ref iid, out IntPtr factory));
            return new Com(factory);
        }

        private static Com EngineStatics() => Factory("Windows.Media.Ocr.OcrEngine", s_engineStatics);

        /// <summary>The language tags Windows can recognize on this computer, in its own order.</summary>
        public static IReadOnlyList<string> Languages()
        {
            using Com statics = EngineStatics();
            using Com list = statics.Get(InspectableSlots + 1);
            var tags = new List<string>();
            foreach (Com language in Items(list))
                using (language)
                    tags.Add(Text.Take(language, InspectableSlots));
            return tags;
        }

        /// <summary>The longest side the recognizer takes, in pixels.</summary>
        public static int MaxImageDimension()
        {
            using Com statics = EngineStatics();
            Check(statics.Slot<GetUInt>(InspectableSlots)(statics.Pointer, out uint side));
            return (int)Math.Min(side, int.MaxValue);
        }

        /// <summary>The lines the recognizer of <paramref name="languageTag"/> reads in the picture, with each word's place.</summary>
        public static List<OcrLine> Recognize(PixelImage picture, string languageTag, CancellationToken token)
        {
            using Com statics = EngineStatics();
            using Com languages = Factory("Windows.Globalization.Language", s_languageFactory);
            IntPtr made;
            using (var tag = new Text(languageTag))
                Check(languages.Slot<MakeFromPointer>(InspectableSlots)(languages.Pointer, tag.Handle, out made));
            using var language = new Com(made);
            Check(statics.Slot<MakeFromPointer>(InspectableSlots + 3)(statics.Pointer, language.Pointer, out IntPtr enginePointer));
            using var engine = new Com(enginePointer);

            using Com bitmap = SoftwareBitmap(picture);
            Check(engine.Slot<MakeFromPointer>(InspectableSlots)(engine.Pointer, bitmap.Pointer, out IntPtr operationPointer));
            using var operation = new Com(operationPointer);
            Await(operation, token);

            // IAsyncOperation<T>: put_Completed, get_Completed, GetResults.
            using Com result = operation.Get(InspectableSlots + 2);
            using Com lineList = result.Get(InspectableSlots);
            var lines = new List<OcrLine>();
            foreach (Com line in Items(lineList))
            {
                using (line)
                using (Com wordList = line.Get(InspectableSlots))
                {
                    var words = new List<OcrWord>();
                    foreach (Com word in Items(wordList))
                    {
                        using (word)
                        {
                            Check(word.Slot<GetRect>(InspectableSlots)(word.Pointer, out WinRtRect r));
                            var box = Rectangle.FromLTRB((int)Math.Floor(r.X), (int)Math.Floor(r.Y),
                                (int)Math.Ceiling(r.X + r.Width), (int)Math.Ceiling(r.Y + r.Height));
                            words.Add(new OcrWord(Text.Take(word, InspectableSlots + 1), box));
                        }
                    }
                    lines.Add(new OcrLine(words));
                }
            }
            return lines;
        }

        /// <summary>The items of an <c>IVectorView</c> (GetAt, get_Size); the caller disposes each.</summary>
        private static IEnumerable<Com> Items(Com view)
        {
            Check(view.Slot<GetUInt>(InspectableSlots + 1)(view.Pointer, out uint count));
            MakeFromUInt at = view.Slot<MakeFromUInt>(InspectableSlots);
            for (uint i = 0; i < count; i++)
            {
                Check(at(view.Pointer, i, out IntPtr item));
                yield return new Com(item);
            }
        }

        /// <summary>The pixels as a SoftwareBitmap: an ARGB int in little-endian memory is exactly BGRA8.</summary>
        private static Com SoftwareBitmap(PixelImage picture)
        {
            using Com buffers = Factory("Windows.Storage.Streams.Buffer", s_bufferFactory);
            uint length = checked((uint)picture.Argb.Length * 4);
            Check(buffers.Slot<MakeFromUInt>(InspectableSlots)(buffers.Pointer, length, out IntPtr bufferPointer));
            using var buffer = new Com(bufferPointer);
            // IBufferByteAccess is a plain COM interface: its one method follows IUnknown.
            using (Com access = buffer.Query(s_bufferBytes))
            {
                Check(access.Slot<GetPointer>(3)(access.Pointer, out IntPtr bytes));
                Marshal.Copy(picture.Argb, 0, bytes, picture.Argb.Length);
            }
            // IBuffer: get_Capacity, get_Length, put_Length.
            Check(buffer.Slot<SetUInt>(InspectableSlots + 2)(buffer.Pointer, length));

            using Com statics = Factory("Windows.Graphics.Imaging.SoftwareBitmap", s_bitmapStatics);
            Check(statics.Slot<CopyFromBuffer>(InspectableSlots + 3)(statics.Pointer, buffer.Pointer, Bgra8,
                picture.Width, picture.Height, out IntPtr bitmap));
            return new Com(bitmap);
        }

        private static void Await(Com operation, CancellationToken token)
        {
            using Com info = operation.Query(s_asyncInfo);
            GetInt status = info.Slot<GetInt>(InspectableSlots + 1);
            while (true)
            {
                Check(status(info.Pointer, out int state));
                if (state == AsyncCompleted) return;
                if (state != AsyncStarted)
                {
                    Check(info.Slot<GetInt>(InspectableSlots + 2)(info.Pointer, out int error));
                    Check(error);
                    throw new InvalidOperationException("The recognition did not complete.");
                }
                if (token.IsCancellationRequested)
                {
                    info.Slot<Plain>(InspectableSlots + 3)(info.Pointer);
                    token.ThrowIfCancellationRequested();
                }
                Thread.Sleep(5);
            }
        }
    }
}
