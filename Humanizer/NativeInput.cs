using System;
using System.Runtime.InteropServices;

namespace Humanizer;

// ctrl+<key> as a single SendInput batch. the four events have to reach the client contiguously:
// sent as separate calls - worse, separate frames, which is what awaiting between them does - the
// client can sample its modifier state mid-chord and ctrl+a arrives as a bare 'a' that selects
// nothing. then the typed digits append to the old value instead of replacing it. same approach
// SellMyShit used against this panel.
internal static class NativeInput
{
    const uint InputKeyboard = 1;
    const uint KeyEventKeyUp = 0x0002;
    const ushort VkControl = 0x11;

    [StructLayout(LayoutKind.Sequential)]
    struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion
    {
        // the union is sized by the mouse variant, so the padding has to stay even though only the
        // keyboard field is ever written
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public MouseInputPadding Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MouseInputPadding
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint inputCount, Input[] inputs, int inputSize);

    // false means the batch was rejected (usually a higher-integrity window has focus) - the caller
    // logs it rather than throwing, since this runs on the task thread where nothing would observe it
    public static bool ControlChord(ushort virtualKey)
    {
        var inputs = new[]
        {
            Key(VkControl, keyUp: false),
            Key(virtualKey, keyUp: false),
            Key(virtualKey, keyUp: true),
            Key(VkControl, keyUp: true),
        };

        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length;
    }

    static Input Key(ushort virtualKey, bool keyUp) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion
        {
            Keyboard = new KeyboardInput
            {
                VirtualKey = virtualKey,
                ScanCode = 0,
                Flags = keyUp ? KeyEventKeyUp : 0,
                Time = 0,
                ExtraInfo = UIntPtr.Zero,
            },
        },
    };
}
