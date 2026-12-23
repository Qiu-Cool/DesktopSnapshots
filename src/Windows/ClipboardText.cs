using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

static class ClipboardText
{
    [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint format);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags, UIntPtr size);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr data);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr data);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr data);

    // 在同一次打开期间写入并核对，避免第二次打开又遇到占用。成功后内存归系统所有。
    internal static bool Write(IntPtr owner, string text)
    {
        const uint UnicodeText = 13, Movable = 2;
        if (owner == IntPtr.Zero || !OpenClipboard(owner)) return false;
        IntPtr memory = IntPtr.Zero;
        try
        {
            var chars = (text + '\0').ToCharArray();
            memory = GlobalAlloc(Movable, (UIntPtr)(chars.Length * 2));
            if (memory == IntPtr.Zero) return false;
            var buffer = GlobalLock(memory);
            if (buffer == IntPtr.Zero) return false;
            try { Marshal.Copy(chars, 0, buffer, chars.Length); }
            finally { GlobalUnlock(memory); }
            if (!EmptyClipboard() || SetClipboardData(UnicodeText, memory) == IntPtr.Zero) return false;
            memory = IntPtr.Zero;
            var saved = GetClipboardData(UnicodeText);
            if (saved == IntPtr.Zero) return false;
            buffer = GlobalLock(saved);
            if (buffer == IntPtr.Zero) return false;
            try { return Marshal.PtrToStringUni(buffer) == text; }
            finally { GlobalUnlock(saved); }
        }
        finally
        {
            if (memory != IntPtr.Zero) GlobalFree(memory);
            CloseClipboard();
        }
    }

    internal static async Task<bool> Copy(IntPtr owner, string text, CancellationToken token,
        Func<IntPtr, string, bool> write = null)
    {
        write ??= Write;
        for (int n = 0; !token.IsCancellationRequested; n++)
        {
            if (write(owner, text)) return true;
            if (n == 20) break;
            try { await Task.Delay(100, token); }
            catch (OperationCanceledException) { break; }
        }
        return false;
    }
}
