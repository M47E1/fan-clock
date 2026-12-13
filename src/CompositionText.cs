using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace FanClock
{
    // x64 Windows SDK COM slots. No RCWs: each owned pointer is released on the UI thread.
    internal sealed class CompositionText : IDisposable
    {
        [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid id, out IntPtr factory);
        [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software,
            uint flags, IntPtr levels, uint count, uint sdk, out IntPtr device, IntPtr level, IntPtr context);
        [DllImport("dcomp.dll")] private static extern int DCompositionCreateDevice(IntPtr dxgi, ref Guid id, out IntPtr device);
        [DllImport("d2d1.dll")] private static extern int D2D1CreateFactory(int type, ref Guid id, IntPtr options, out IntPtr factory);
        [DllImport("dwrite.dll")] private static extern int DWriteCreateFactory(int type, ref Guid id, out IntPtr factory);

        [StructLayout(LayoutKind.Sequential)]
        private struct Props { public int Type, Format, Alpha; public float X, Y; public int Usage, Level; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Box { public float L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Rgba { public float R, G, B, A; }

        private delegate int Warp(IntPtr self, ref Guid id, out IntPtr adapter);
        private delegate int Target(IntPtr self, IntPtr window, int top, out IntPtr target);
        private delegate int Visual(IntPtr self, out IntPtr visual);
        private delegate int Set(IntPtr self, IntPtr value);
        private delegate int Surface(IntPtr self, int w, int h, int format, int alpha, out IntPtr surface);
        private delegate int Begin(IntPtr self, IntPtr area, ref Guid id, out IntPtr texture, out Point offset);
        private delegate int Call(IntPtr self);
        private delegate int Render(IntPtr self, IntPtr texture, ref Props props, out IntPtr context);
        private delegate int Format(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string family, IntPtr fonts,
            int weight, int style, int stretch, float size, [MarshalAs(UnmanagedType.LPWStr)] string locale, out IntPtr format);
        private delegate void Start(IntPtr self);
        private delegate void Clip(IntPtr self, ref Box bounds, int mode);
        private delegate void Clear(IntPtr self, ref Rgba rgba);
        private delegate void Antialias(IntPtr self, int mode);
        private delegate int Brush(IntPtr self, ref Rgba color, IntPtr properties, out IntPtr brush);
        private delegate void Text(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string text, int count,
            IntPtr format, ref Box layout, IntPtr brush, int options, int measuring);
        private delegate int Finish(IntPtr self, IntPtr tag1, IntPtr tag2);

        private static T Method<T>(IntPtr self, int index) where T : class
        {
            IntPtr address = Marshal.ReadIntPtr(Marshal.ReadIntPtr(self), index * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
        }
        private static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr, new IntPtr(-1)); }
        private static void Drop(ref IntPtr value)
        {
            if (value != IntPtr.Zero) Marshal.Release(value);
            value = IntPtr.Zero;
        }

        private IntPtr d3d, device, target, visual, surface, d2d, write, format;
        private int font;
        private Size dimensions;

        internal void Initialize(IntPtr window)
        {
            // Use software rasterization for this tiny surface, never select a physical GPU.
            IntPtr factory = IntPtr.Zero, adapter = IntPtr.Zero, dxgi = IntPtr.Zero;
            try
            {
                var id = new Guid("1bc6ea02-ef36-464f-bf0c-21ca39e5168a"); // IDXGIFactory4
                Check(CreateDXGIFactory1(ref id, out factory));
                id = new Guid("2411e7e1-12ac-4ccf-bd14-9798e8534dc0"); // IDXGIAdapter
                Check(Method<Warp>(factory, 27)(factory, ref id, out adapter));
                Check(D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out d3d, IntPtr.Zero, IntPtr.Zero));
                id = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
                Check(Marshal.QueryInterface(d3d, ref id, out dxgi));
                id = new Guid("c37ea93a-e7aa-450d-b16f-9746cb0407f3");
                Check(DCompositionCreateDevice(dxgi, ref id, out device));
            }
            finally { Drop(ref dxgi); Drop(ref adapter); Drop(ref factory); }
            Check(Method<Target>(device, 6)(device, window, 1, out target));
            Check(Method<Visual>(device, 7)(device, out visual));
            Check(Method<Set>(target, 3)(target, visual));
            var iid = new Guid("06152247-6f50-465a-9245-118bfd3b6007");
            Check(D2D1CreateFactory(0, ref iid, IntPtr.Zero, out d2d));
            iid = new Guid("b859ee5a-d838-4b5b-a2e8-1adc7d93db48");
            Check(DWriteCreateFactory(0, ref iid, out write));
        }

        internal void Draw(Size size, int pixels, string[] lines)
        {
            if (font != pixels || dimensions != size)
            {
                Drop(ref format);
                Drop(ref surface);
                Check(Method<Format>(write, 15)(write, "Consolas", IntPtr.Zero, 700, 0, 5, pixels, "zh-CN", out format));
                Check(Method<Surface>(device, 8)(device, size.Width, size.Height, 87, 1, out surface));
                Check(Method<Set>(visual, 15)(visual, surface)); // SetContent
                font = pixels;
                dimensions = size;
            }
            var iid = new Guid("cafcb56c-6ac3-4889-bf47-9e23bbd260ec"); // IDXGISurface
            IntPtr texture, dc = IntPtr.Zero;
            Point offset;
            Check(Method<Begin>(surface, 3)(surface, IntPtr.Zero, ref iid, out texture, out offset));
            try
            {
                var props = new Props { Format = 87, Alpha = 1, X = 96, Y = 96 };
                Check(Method<Render>(d2d, 15)(d2d, texture, ref props, out dc));
                Method<Start>(dc, 48)(dc);
                try
                {
                    // DirectComposition may give us an offset into a larger atlas.
                    var clip = new Box { L = offset.X, T = offset.Y, R = offset.X + size.Width, B = offset.Y + size.Height };
                    Method<Clip>(dc, 45)(dc, ref clip, 1);
                    try { Paint(dc, offset, lines); }
                    finally { Method<Start>(dc, 46)(dc); }
                }
                finally { Check(Method<Finish>(dc, 49)(dc, IntPtr.Zero, IntPtr.Zero)); }
            }
            finally
            {
                Drop(ref dc);
                Drop(ref texture);
                Check(Method<Call>(surface, 4)(surface)); // EndDraw
            }
            Check(Method<Call>(device, 3)(device)); // Commit
        }

        private void Paint(IntPtr dc, Point origin, string[] lines)
        {
            var empty = new Rgba();
            Method<Clear>(dc, 47)(dc, ref empty);
            Method<Antialias>(dc, 34)(dc, 2); // grayscale for premultiplied alpha
            var draw = Method<Text>(dc, 27);
            var make = Method<Brush>(dc, 8);
            for (int i = -1; i < 3; i++)
            {
                Color c = i < 0 ? Color.Black : GameOverlay.Ink[i];
                var color = new Rgba { R = c.R / 255f, G = c.G / 255f, B = c.B / 255f, A = 1 };
                IntPtr brush;
                Check(make(dc, ref color, IntPtr.Zero, out brush));
                try
                {
                    int radius = i < 0 ? Math.Max(1, font / 20) : 0;
                    for (int row = 0; row < 3; row++)
                    {
                        if (i >= 0 && i != row) continue;
                        for (int x = -radius; x <= radius; x += Math.Max(1, radius))
                        for (int y = -radius; y <= radius; y += Math.Max(1, radius))
                        {
                            Point at = GameOverlay.RunOrigin(row,dimensions);
                            var box = new Box { L = origin.X + at.X + x, T = origin.Y + at.Y + y,
                                R = origin.X + dimensions.Width, B = origin.Y + dimensions.Height };
                            draw(dc, lines[row], lines[row].Length, format, ref box, brush, 0, 0);
                        }
                    }
                }
                finally { Drop(ref brush); }
            }
        }

        public void Dispose()
        {
            Drop(ref format); Drop(ref write); Drop(ref d2d); Drop(ref surface);
            Drop(ref visual); Drop(ref target); Drop(ref device); Drop(ref d3d);
        }
    }
}
