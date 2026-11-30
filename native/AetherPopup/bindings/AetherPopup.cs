#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Aether.Popup
{
    [Flags]
    public enum PopupItemFlags : uint
    {
        Enabled = 1,
        Checked = 2,
        Master = 4,
        Checkable = 8,
        Section = 16,
        Meter = 32,
        Secondary = 64
    }

    public enum PopupActionKind : uint
    {
        Volume = 1,
        Mute = 2,
        Select = 3,
        Invoke = 4,
        Opened = 5,
        Closed = 6,
        Viewport = 7,
        Failed = 8,
        Drag = 9,
        Menu = 10,
        Landed = 11
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PopupAction
    {
        public PopupActionKind Kind;
        public uint Id;
        public int Value;
        public int Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PopupAnchor
    {
        public int Left, Top, Right, Bottom;
        public PopupAnchor(int left, int top, int right, int bottom)
        {
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PopupLevel
    {
        public uint Id;
        public int Level;
        public PopupLevel(uint id, int level) { Id = id; Level = level; }
    }

    public sealed class PopupItem
    {
        public readonly uint Id;
        public readonly PopupItemFlags Flags;
        public readonly uint Color;
        public readonly int Value;
        public readonly int Level;
        public readonly string Label;
        public readonly string Detail;
        public readonly string ValueText;
        public readonly string RightDetail;

        public PopupItem(uint id, string label, PopupItemFlags flags, uint color = 0,
            int value = 0, int level = 0, string detail = "", string valueText = "", string rightDetail = "")
        {
            Id = id;
            Label = label;
            Flags = flags;
            Color = color;
            Value = value;
            Level = level;
            Detail = detail;
            ValueText = valueText;
            RightDetail = rightDetail;
        }
    }

    /// Methods belong to the creating thread. The action target runs on the native
    /// window thread and must dispatch to its owner without waiting or throwing.
    public sealed class NativePopup : IDisposable
    {
        private const string Library = "aether_popup";
        private const uint Abi = 2;
        private readonly Callback callback;
        private IntPtr handle;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void Callback(UIntPtr context, PopupAction action);

        [StructLayout(LayoutKind.Sequential)]
        private struct Options
        {
            public uint Size, Version, Width, Height, Layout, Flags;
            public UIntPtr Context;
            public IntPtr Callback;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Text
        {
            public IntPtr Data;
            public uint Length;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Entry
        {
            public uint Id, Flags, Color;
            public int Value, Level;
            public Text Label, Detail, ValueText, RightDetail;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Model
        {
            public uint Size, Flags, Selected, Reserved;
            public Text Title, Status;
            public IntPtr Entries, Choices, Options;
            public uint EntryCount, ChoiceCount, OptionCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Image
        {
            public IntPtr Data;
            public uint Width, Height;
        }

        public NativePopup(uint width, uint height, bool rows, Action<PopupAction> action,
            bool keepOpen = false, bool reducedMotion = false, bool activate = true)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            if (aether_popup_abi_version() != Abi)
                throw new NotSupportedException("Aether Popup ABI version mismatch.");
            callback = (_, value) => action(value);
            var options = new Options
            {
                Size = (uint)Marshal.SizeOf(typeof(Options)), Version = Abi, Width = width, Height = height,
                Layout = rows ? 1u : 0u, Flags = (keepOpen ? 1u : 0u) | (reducedMotion ? 2u : 0u) | (activate ? 0u : 4u),
                Callback = Marshal.GetFunctionPointerForDelegate(callback)
            };
            handle = aether_popup_create(ref options);
            if (handle == IntPtr.Zero) throw new InvalidOperationException("Aether Popup could not initialize.");
        }

        private IntPtr Handle => handle != IntPtr.Zero ? handle : throw new ObjectDisposedException(nameof(NativePopup));

        private static void Check(int result)
        {
            if (result != 0) throw new InvalidOperationException("Aether Popup returned " + result + ".");
        }

        public void Anchor(PopupAnchor anchor) => Check(aether_popup_anchor(Handle, anchor));
        public void SetHeight(uint height) => Check(aether_popup_height(Handle, height));
        public void Show() => Check(aether_popup_show(Handle));
        public void Hide() => Check(aether_popup_hide(Handle));
        public void Levels(PopupLevel[] values) => Check(aether_popup_levels(Handle, values, (uint)values.Length));

        public void SetIcon(uint slot, uint width, uint height, byte[] pbgra32)
        {
            if (width < 1 || width > 128 || height < 1 || height > 128 || pbgra32.LongLength != (long)width * height * 4)
                throw new ArgumentException("Expected tightly packed premultiplied BGRA pixels.", nameof(pbgra32));
            var pin = GCHandle.Alloc(pbgra32, GCHandleType.Pinned);
            try
            {
                var image = new Image { Data = pin.AddrOfPinnedObject(), Width = width, Height = height };
                Check(aether_popup_set_icon(Handle, slot, ref image));
            }
            finally { pin.Free(); }
        }

        public void Submit(string title, string status, bool selectorEnabled, uint selected,
            IReadOnlyList<PopupItem> entries, IReadOnlyList<PopupItem> choices, IReadOnlyList<PopupItem> options, bool dark = false)
        {
            using (var scope = new Input())
            {
                var model = new Model
                {
                    Size = (uint)Marshal.SizeOf(typeof(Model)), Flags = (selectorEnabled ? 1u : 0u) | (dark ? 2u : 0u), Selected = selected,
                    Title = scope.Provide(title), Status = scope.Provide(status),
                    Entries = scope.Provide(entries), EntryCount = (uint)entries.Count,
                    Choices = scope.Provide(choices), ChoiceCount = (uint)choices.Count,
                    Options = scope.Provide(options), OptionCount = (uint)options.Count
                };
                Check(aether_popup_submit(Handle, ref model));
            }
        }

        public void Dispose()
        {
            if (handle == IntPtr.Zero) return;
            var live = handle;
            handle = IntPtr.Zero;
            aether_popup_release(live);
            GC.KeepAlive(callback);
        }

        private sealed class Input : IDisposable
        {
            private readonly List<IntPtr> allocations = new List<IntPtr>();

            public Text Provide(string str)
            {
                if (string.IsNullOrEmpty(str)) return default;
                var data = Marshal.StringToHGlobalUni(str);
                allocations.Add(data);
                return new Text { Data = data, Length = (uint)str.Length };
            }

            public IntPtr Provide(IReadOnlyList<PopupItem> items)
            {
                if (items.Count == 0) return IntPtr.Zero;
                var stride = Marshal.SizeOf(typeof(Entry));
                var array = Marshal.AllocHGlobal(checked(stride * items.Count));
                allocations.Add(array);
                for (var i = 0; i < items.Count; ++i)
                {
                    var item = items[i];
                    var entry = new Entry { Id = item.Id, Flags = (uint)item.Flags, Color = item.Color,
                        Value = item.Value, Level = item.Level, Label = Provide(item.Label), Detail = Provide(item.Detail),
                        ValueText = Provide(item.ValueText), RightDetail = Provide(item.RightDetail) };
                    Marshal.StructureToPtr(entry, IntPtr.Add(array, i * stride), false);
                }
                return array;
            }

            public void Dispose()
            {
                foreach (var value in allocations) Marshal.FreeHGlobal(value);
            }
        }

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern uint aether_popup_abi_version();
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr aether_popup_create(ref Options options);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int aether_popup_height(IntPtr handle, uint height);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int aether_popup_anchor(IntPtr handle, PopupAnchor anchor);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int aether_popup_submit(IntPtr handle, ref Model model);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int aether_popup_levels(IntPtr handle, [In] PopupLevel[] values, uint count);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int aether_popup_set_icon(IntPtr handle, uint slot, ref Image image);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int aether_popup_show(IntPtr handle);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int aether_popup_hide(IntPtr handle);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern void aether_popup_release(IntPtr handle);
    }
}
