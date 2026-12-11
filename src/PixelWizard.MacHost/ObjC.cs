using System;
using System.Runtime.InteropServices;

namespace PixelWizard.MacHost;

/// <summary>Minimal Objective-C runtime P/Invoke surface (libobjc) for the ScreenCaptureKit capture.</summary>
internal static class ObjC
{
    private const string Lib = "/usr/lib/libobjc.A.dylib";

    [DllImport(Lib)] public static extern IntPtr objc_getClass(string name);
    [DllImport(Lib)] public static extern IntPtr sel_registerName(string name);
    [DllImport(Lib)] public static extern IntPtr objc_retain(IntPtr obj);
    [DllImport(Lib)] public static extern void objc_release(IntPtr obj);
    [DllImport(Lib)] public static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(Lib)] public static extern void objc_autoreleasePoolPop(IntPtr pool);
    [DllImport(Lib)] public static extern IntPtr class_getClassMethod(IntPtr cls, IntPtr sel);
    [DllImport(Lib)] public static extern IntPtr class_getInstanceMethod(IntPtr cls, IntPtr sel);

    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Msg(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Msg(IntPtr r, IntPtr s, IntPtr a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Msg(IntPtr r, IntPtr s, IntPtr a, IntPtr b);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Msg(IntPtr r, IntPtr s, IntPtr a, IntPtr b, IntPtr c);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr MsgBoolBoolPtr(IntPtr r, IntPtr s,
        [MarshalAs(UnmanagedType.I1)] bool a, [MarshalAs(UnmanagedType.I1)] bool b, IntPtr block);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr MsgIndex(IntPtr r, IntPtr s, nuint index);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void SetNUInt(IntPtr r, IntPtr s, nuint value);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void SetUInt(IntPtr r, IntPtr s, uint value);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void SetBool(IntPtr r, IntPtr s, [MarshalAs(UnmanagedType.I1)] bool value);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern nuint GetNUInt(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern uint GetUInt(IntPtr r, IntPtr s);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern nint GetNInt(IntPtr r, IntPtr s);

    public static IntPtr Sel(string name) => sel_registerName(name);

    /// <summary>[[cls alloc] init]; the caller owns the result.</summary>
    public static IntPtr New(IntPtr cls) => Msg(Msg(cls, Sel("alloc")), Sel("init"));
}
